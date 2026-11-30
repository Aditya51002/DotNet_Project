"""Worker Orchestrator: registry, trusted context, confirmation store, and async execution."""

import asyncio
import logging
import time
from abc import ABC, abstractmethod
from dataclasses import dataclass
from typing import Any, Protocol

from apps.agent import safety
from apps.agent.capabilities import (
    CHILD_CAPABILITIES,
    CONFIRMATION_REQUIRED_CAPABILITIES,
    PARENT_CAPABILITIES,
    CapabilityErrorCode,
    CapabilityName,
    CapabilityRequest,
    CapabilityResult,
    CapabilityStatus,
    ExecutionLifecycleState,
    TrustedExecutionContext,
)

logger = logging.getLogger("mindcare-voice-agent")

REQUIRED_PARAMETERS: dict[str, tuple[str, ...]] = {
    "log_mood_checkin": ("mood",),
    "start_relaxation_exercise": ("exercise_type",),
    "complete_action_item": ("action_item_id",),
    "create_support_request": ("reason",),
    "get_child_wellbeing_summary": ("child_profile_id",),
    "request_action_plan_suggestions": ("child_profile_id",),
    "approve_action_plan_suggestion": ("suggestion_id",),
    "acknowledge_support_request": ("support_request_id",),
    "save_memory_preference": ("category", "value"),
}

_CLARIFICATION_PROMPTS: dict[str, str] = {
    "mood": "How are you feeling right now so I can log your mood—for example, happy, calm, sad, or stressed?",
    "exercise_type": "Would you like to try a breathing exercise or a grounding exercise?",
    "child_profile_id": "Which child's wellbeing summary would you like me to look up?",
    "action_item_id": "Which activity from your action plan did you finish?",
    "suggestion_id": "Which suggested activity would you like to approve?",
    "support_request_id": "Which support request would you like to acknowledge?",
    "reason": "What short note would you like to share with your parent?",
}


class WorkerOrchestratorProtocol(Protocol):
    async def dispatch(self, request: CapabilityRequest) -> CapabilityResult: ...


class CapabilityHandler(ABC):
    """Abstract base class for MindCare capability handlers."""

    capability_name: CapabilityName
    requires_confirmation: bool = False
    timeout_seconds: float = 5.0

    def validate_parameters(self, params: dict[str, Any]) -> list[str]:
        required = REQUIRED_PARAMETERS.get(self.capability_name, ())
        return [key for key in required if params.get(key) in (None, "", [])]

    @abstractmethod
    async def execute(
        self, ctx: TrustedExecutionContext, params: dict[str, Any]
    ) -> CapabilityResult: ...


class CapabilityRegistry:
    """Explicit allowlist registry mapping capability names to handlers."""

    def __init__(self) -> None:
        self._handlers: dict[str, CapabilityHandler] = {}

    def register(self, handler: CapabilityHandler, *, allow_override: bool = False) -> None:
        name = handler.capability_name
        if name in self._handlers and not allow_override:
            raise ValueError(f"Capability '{name}' is already registered.")
        self._handlers[name] = handler

    def get(self, capability_name: str) -> CapabilityHandler | None:
        return self._handlers.get(capability_name)

    def list_capabilities(self) -> list[str]:
        return sorted(self._handlers.keys())


@dataclass
class _PendingConfirmation:
    request: CapabilityRequest
    expires_at: float


class PendingConfirmationStore:
    """In-memory TTL store for requests awaiting explicit user confirmation."""

    def __init__(self, ttl_seconds: float = 300.0) -> None:
        self._ttl = ttl_seconds
        self._pending: dict[str, _PendingConfirmation] = {}

    def create(self, request: CapabilityRequest) -> None:
        self._purge_expired()
        self._pending[request.request_id] = _PendingConfirmation(
            request=request, expires_at=time.monotonic() + self._ttl
        )

    def resolve(
        self, request_id: str, user_id: str, session_id: str
    ) -> tuple[CapabilityRequest | None, CapabilityErrorCode | None]:
        entry = self._pending.get(request_id)
        if entry is None:
            return None, CapabilityErrorCode.INVALID_REQUEST
        if time.monotonic() > entry.expires_at:
            self._pending.pop(request_id, None)
            return None, CapabilityErrorCode.CONFIRMATION_EXPIRED
        if entry.request.user_id != user_id or entry.request.session_id != session_id:
            return None, CapabilityErrorCode.UNAUTHORIZED
        self._pending.pop(request_id, None)
        confirmed = entry.request.model_copy(update={"confirmed_by_user": True})
        return confirmed, None

    def _purge_expired(self) -> None:
        now = time.monotonic()
        expired = [k for k, v in self._pending.items() if now > v.expires_at]
        for k in expired:
            self._pending.pop(k, None)


class WorkerOrchestrator:
    """In-process async orchestrator coordinating validation, safety, confirmation, and execution."""

    def __init__(
        self,
        registry: CapabilityRegistry | None = None,
        confirmations: PendingConfirmationStore | None = None,
    ) -> None:
        self._registry = registry or CapabilityRegistry()
        self._confirmations = confirmations or PendingConfirmationStore()
        self._completed: dict[str, CapabilityResult] = {}
        self._in_flight: dict[str, asyncio.Task[CapabilityResult]] = {}

    async def dispatch(
        self,
        request: CapabilityRequest,
        trusted_context: TrustedExecutionContext | None = None,
    ) -> CapabilityResult:
        if request.request_id in self._completed:
            return self._completed[request.request_id]
        if request.request_id in self._in_flight:
            return self._error(
                request,
                CapabilityStatus.REJECTED,
                ExecutionLifecycleState.REJECTED,
                CapabilityErrorCode.INVALID_REQUEST,
                "This request is already being processed.",
            )

        # 1. Safety gate: block any immediate-danger content from reaching handlers
        for val in request.parameters.values():
            if isinstance(val, str) and safety.classify_utterance(val) == safety.SafetyTier.IMMEDIATE_DANGER:
                return self._error(
                    request,
                    CapabilityStatus.REJECTED,
                    ExecutionLifecycleState.REJECTED,
                    CapabilityErrorCode.UNAUTHORIZED,
                    "Please talk to a trusted adult or call 112 or Childline 1098 right away.",
                )

        # 2. Trusted context & role authorization (never trust LLM-supplied identity)
        ctx = trusted_context or TrustedExecutionContext(
            user_id=request.user_id,
            mode=request.mode,
            child_profile_id=request.child_profile_id,
            session_id=request.session_id,
            request_id=request.request_id,
            correlation_id=request.correlation_id,
            language=request.language,
            confirmed_by_user=request.confirmed_by_user,
        )
        allowed = CHILD_CAPABILITIES if ctx.mode == "child_buddy" else PARENT_CAPABILITIES
        if request.capability not in allowed:
            return self._error(
                request,
                CapabilityStatus.REJECTED,
                ExecutionLifecycleState.REJECTED,
                CapabilityErrorCode.UNAUTHORIZED,
                "That action is not available for your account role.",
            )

        # 3. Registry lookup & parameter validation
        handler = self._registry.get(request.capability)
        missing = (
            handler.validate_parameters(request.parameters)
            if handler is not None
            else [
                k
                for k in REQUIRED_PARAMETERS.get(request.capability, ())
                if request.parameters.get(k) in (None, "", [])
            ]
        )
        if missing:
            prompt = _CLARIFICATION_PROMPTS.get(
                missing[0], f"Could you share the {missing[0].replace('_', ' ')}?"
            )
            return CapabilityResult(
                request_id=request.request_id,
                correlation_id=request.correlation_id,
                capability=request.capability,
                status=CapabilityStatus.NEEDS_CLARIFICATION,
                lifecycle_state=ExecutionLifecycleState.VALIDATING,
                error_code=CapabilityErrorCode.INVALID_PARAMETERS,
                clarification_question=prompt,
                missing_parameters=missing,
            )

        # 4. Confirmation gate
        needs_confirm = (
            request.capability in CONFIRMATION_REQUIRED_CAPABILITIES
            or request.requires_confirmation
            or (handler is not None and handler.requires_confirmation)
        )
        if needs_confirm and not ctx.confirmed_by_user:
            self._confirmations.create(request)
            return CapabilityResult(
                request_id=request.request_id,
                correlation_id=request.correlation_id,
                capability=request.capability,
                status=CapabilityStatus.NEEDS_CONFIRMATION,
                lifecycle_state=ExecutionLifecycleState.WAITING_FOR_CONFIRMATION,
                error_code=CapabilityErrorCode.CONFIRMATION_REQUIRED,
                confirmation_prompt="Just to confirm, would you like me to go ahead and send that request now?",
            )

        if handler is None:
            return self._error(
                request,
                CapabilityStatus.UNAVAILABLE,
                ExecutionLifecycleState.REJECTED,
                CapabilityErrorCode.UNKNOWN_CAPABILITY,
                "I understood your request, and the capability execution service will be connected in the next phase.",
                data={"validated_parameters": request.parameters},
            )

        # 5. Async bounded execution
        task = asyncio.create_task(handler.execute(ctx, dict(request.parameters)))
        self._in_flight[request.request_id] = task
        try:
            result = await asyncio.wait_for(task, timeout=handler.timeout_seconds)
            if not result.correlation_id:
                result.correlation_id = request.correlation_id
            self._record_completed(request.request_id, result)
            return result
        except asyncio.TimeoutError:
            task.cancel()
            return self._error(
                request,
                CapabilityStatus.FAILED,
                ExecutionLifecycleState.FAILED,
                CapabilityErrorCode.TIMEOUT,
                "That action took too long. Please try again in a moment.",
            )
        except asyncio.CancelledError:
            return self._error(
                request,
                CapabilityStatus.CANCELLED,
                ExecutionLifecycleState.CANCELLED,
                CapabilityErrorCode.EXECUTION_FAILED,
                "That action was cancelled.",
            )
        except Exception as error:
            logger.warning(
                "capability execution failed (%s) correlation_id=%s",
                type(error).__name__,
                request.correlation_id,
            )
            return self._error(
                request,
                CapabilityStatus.FAILED,
                ExecutionLifecycleState.FAILED,
                CapabilityErrorCode.INTERNAL_ERROR,
                "Something went wrong while running that action. Please try again.",
            )
        finally:
            self._in_flight.pop(request.request_id, None)

    async def confirm_and_dispatch(
        self,
        request_id: str,
        user_id: str,
        session_id: str,
        trusted_context: TrustedExecutionContext | None = None,
    ) -> CapabilityResult:
        confirmed_req, err = self._confirmations.resolve(request_id, user_id, session_id)
        if err is not None or confirmed_req is None:
            msg = (
                "That confirmation expired. Please ask again if you still want to do that."
                if err == CapabilityErrorCode.CONFIRMATION_EXPIRED
                else "I could not verify that confirmation for this session."
            )
            return CapabilityResult(
                request_id=request_id,
                correlation_id=request_id,
                capability="create_support_request",
                status=CapabilityStatus.REJECTED,
                lifecycle_state=ExecutionLifecycleState.REJECTED,
                error_code=err or CapabilityErrorCode.INVALID_REQUEST,
                spoken_summary=msg,
            )
        return await self.dispatch(confirmed_req, trusted_context=trusted_context)

    def cancel(self, request_id: str) -> bool:
        task = self._in_flight.get(request_id)
        if task is None or task.done():
            return False
        task.cancel()
        return True

    def _record_completed(self, request_id: str, result: CapabilityResult) -> None:
        if len(self._completed) > 1000:
            self._completed.clear()
        self._completed[request_id] = result

    @staticmethod
    def _error(
        request: CapabilityRequest,
        status: CapabilityStatus,
        lifecycle: ExecutionLifecycleState,
        code: CapabilityErrorCode,
        message: str,
        data: dict[str, Any] | None = None,
    ) -> CapabilityResult:
        return CapabilityResult(
            request_id=request.request_id,
            correlation_id=request.correlation_id,
            capability=request.capability,
            status=status,
            lifecycle_state=lifecycle,
            error_code=code,
            spoken_summary=message,
            data=data or {},
        )


class StubWorkerOrchestrator(WorkerOrchestrator):
    """H1-compatible alias backed by the H2 WorkerOrchestrator with an empty registry."""


_LEGACY_MOOD_MAP = {
    "happy": "Great",
    "great": "Great",
    "good": "Good",
    "calm": "Okay",
    "okay": "Okay",
    "sad": "Low",
    "low": "Low",
    "tired": "Low",
    "stressed": "Worried",
    "worried": "Worried",
    "angry": "Low",
}


class AspNetCapabilityHandler(CapabilityHandler):
    """Forwards validated child capabilities to ASP.NET POST /api/capabilities/execute."""

    def __init__(self, capability_name: CapabilityName, api_client: Any, requires_confirmation: bool = False) -> None:
        self.capability_name = capability_name
        self._api = api_client
        self.requires_confirmation = requires_confirmation

    def validate_parameters(self, parameters: dict[str, Any]) -> list[str]:
        if self.capability_name in ("mood.record", "log_mood_checkin"):
            mood = parameters.get("mood")
            if not mood or not isinstance(mood, str):
                return ["mood"]
        return []

    async def execute(self, context: TrustedExecutionContext, parameters: dict[str, Any]) -> CapabilityResult:
        target_id = self.capability_name
        target_params = dict(parameters)

        if self.capability_name == "log_mood_checkin":
            target_id = "mood.record"
            raw_mood = str(target_params.get("mood", "")).strip().lower()
            target_params["mood"] = _LEGACY_MOOD_MAP.get(raw_mood, target_params.get("mood", ""))
        elif self.capability_name == "start_relaxation_exercise":
            ex_type = str(target_params.get("exercise_type", "Breathing"))
            if ex_type.lower() == "grounding":
                target_id = "game.start"
                target_params = {"gameType": "Grounding"}
            else:
                target_id = "breathing.start"
                target_params = {"style": "Gentle", "durationMinutes": 3}

        raw = await self._api.execute_capability(
            capability_id=target_id,
            parameters=target_params,
            session_id=context.session_id,
            correlation_id=context.correlation_id,
            confirmed_by_user=context.confirmed_by_user,
            child_profile_id=context.child_profile_id,
        )
        if not raw:
            return CapabilityResult(
                request_id=context.request_id,
                correlation_id=context.correlation_id,
                capability=self.capability_name,
                status=CapabilityStatus.UNAVAILABLE,
                lifecycle_state=ExecutionLifecycleState.FAILED,
                error_code=CapabilityErrorCode.HANDLER_UNAVAILABLE,
                spoken_summary="I could not reach the MindCare activity service right now. Please try again in a moment.",
            )

        status_raw = str(raw.get("status", "Failed"))
        status_map = {
            "Completed": (CapabilityStatus.COMPLETED, ExecutionLifecycleState.COMPLETED),
            "NeedsConfirmation": (CapabilityStatus.NEEDS_CONFIRMATION, ExecutionLifecycleState.WAITING_FOR_CONFIRMATION),
            "Rejected": (CapabilityStatus.REJECTED, ExecutionLifecycleState.REJECTED),
            "ValidationFailed": (CapabilityStatus.NEEDS_CLARIFICATION, ExecutionLifecycleState.FAILED),
        }
        cap_status, lifecycle = status_map.get(
            status_raw, (CapabilityStatus.FAILED, ExecutionLifecycleState.FAILED)
        )
        return CapabilityResult(
            request_id=context.request_id,
            correlation_id=str(raw.get("correlationId") or context.correlation_id),
            capability=self.capability_name,
            status=cap_status,
            lifecycle_state=lifecycle,
            spoken_summary=str(raw.get("spokenSummary") or ""),
            data=raw.get("data") if isinstance(raw.get("data"), dict) else {},
        )


def build_child_orchestrator(api_client: Any | None) -> WorkerOrchestrator:
    """Build a WorkerOrchestrator wired to ASP.NET ActionExecutor for child capabilities."""
    registry = CapabilityRegistry()
    if api_client is not None:
        for cap_name in (
            "breathing.start",
            "game.start",
            "journal.draft",
            "mood.record",
            "log_mood_checkin",
            "start_relaxation_exercise",
        ):
            registry.register(AspNetCapabilityHandler(cap_name, api_client, requires_confirmation=False))
        registry.register(AspNetCapabilityHandler("journal.submit", api_client, requires_confirmation=True))
    return WorkerOrchestrator(registry=registry)
