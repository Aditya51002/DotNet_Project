"""Multi-step workflow engine with durable checkpointing, bounded retries, and safety interruption."""

import asyncio
import logging
import random
import time
import uuid
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
from enum import Enum
from typing import Any

from pydantic import BaseModel, Field

from apps.agent import safety
from apps.agent.capabilities import (
    CHILD_CAPABILITIES,
    CONFIRMATION_REQUIRED_CAPABILITIES,
    PARENT_CAPABILITIES,
    CapabilityName,
    CapabilityRequest,
    CapabilityResult,
    CapabilityStatus,
)
from apps.agent.language import Language
from apps.agent.mindcare_client import AgentMode
from apps.agent.orchestrator import WorkerOrchestratorProtocol

logger = logging.getLogger("mindcare-workflow-engine")


class WorkflowState(str, Enum):
    CREATED = "CREATED"
    PLANNING = "PLANNING"
    WAITING_FOR_INPUT = "WAITING_FOR_INPUT"
    WAITING_FOR_CONFIRMATION = "WAITING_FOR_CONFIRMATION"
    RUNNING = "RUNNING"
    PAUSED = "PAUSED"
    COMPLETED = "COMPLETED"
    FAILED = "FAILED"
    CANCELLED = "CANCELLED"
    EXPIRED = "EXPIRED"


_ACTIVE_STATES = frozenset(
    {
        WorkflowState.CREATED,
        WorkflowState.PLANNING,
        WorkflowState.WAITING_FOR_INPUT,
        WorkflowState.WAITING_FOR_CONFIRMATION,
        WorkflowState.RUNNING,
        WorkflowState.PAUSED,
    }
)
_PENDING_STATES = frozenset(
    {
        WorkflowState.WAITING_FOR_INPUT,
        WorkflowState.WAITING_FOR_CONFIRMATION,
        WorkflowState.PAUSED,
    }
)


@dataclass(frozen=True)
class WorkflowLimits:
    max_steps: int = 6
    max_duration_seconds: float = 300.0
    max_retries: int = 2
    max_concurrent_per_user: int = 3
    max_pending_per_session: int = 2
    confirmation_ttl_seconds: float = 300.0
    base_retry_delay_seconds: float = 0.05


class WorkflowStep(BaseModel):
    step_id: str = Field(default_factory=lambda: uuid.uuid4().hex[:12])
    capability: CapabilityName
    parameters: dict[str, Any] = Field(default_factory=dict)
    optional: bool = False
    requires_confirmation: bool = False
    prompt_before_step: str | None = None
    status: str = "pending"  # pending | waiting_confirmation | completed | skipped | failed | cancelled
    retry_count: int = 0
    result_summary: str = ""
    correlation_id: str = Field(default_factory=lambda: uuid.uuid4().hex)


class WorkflowInstance(BaseModel):
    workflow_id: str = Field(default_factory=lambda: f"wf-{uuid.uuid4().hex[:12]}")
    workflow_type: str
    user_id: str
    mode: AgentMode
    child_profile_id: int | None = None
    session_id: str
    language: Language = Language.ENGLISH
    state: WorkflowState = WorkflowState.CREATED
    current_step_index: int = 0
    steps: list[WorkflowStep] = Field(default_factory=list)
    correlation_id: str = Field(default_factory=lambda: uuid.uuid4().hex)
    confirmation_expires_at: float | None = None
    created_at: float = Field(default_factory=time.monotonic)
    expires_at_utc: datetime = Field(
        default_factory=lambda: datetime.now(timezone.utc) + timedelta(minutes=30)
    )


class WorkflowResult(BaseModel):
    workflow_id: str
    workflow_type: str
    state: WorkflowState
    current_step_index: int
    spoken_summary: str
    step_result: CapabilityResult | None = None
    correlation_id: str = ""


@dataclass
class WorkflowMetrics:
    workflows_created: int = 0
    workflows_completed: int = 0
    workflows_failed: int = 0
    workflows_cancelled: int = 0
    workflows_expired: int = 0
    step_executions: int = 0
    retries: int = 0
    timeouts: int = 0
    safety_interruptions: int = 0


def build_approved_workflow_steps(
    workflow_type: str,
    mode: AgentMode,
    preferred_style: str = "Gentle",
) -> list[WorkflowStep]:
    """Return deterministic, catalogue-approved steps (never arbitrary LLM code)."""
    if mode != "child_buddy":
        raise ValueError(f"Workflow '{workflow_type}' is only available in child_buddy mode.")

    if workflow_type == "calm_relax_routine":
        return [
            WorkflowStep(
                capability="breathing.start",
                parameters={"style": preferred_style, "durationMinutes": 3},
                optional=False,
            ),
            WorkflowStep(
                capability="mood.record",
                parameters={"mood": "Okay", "reason": "After breathing exercise"},
                optional=True,
                prompt_before_step="Would you like to record how you feel now, or say skip?",
            ),
            WorkflowStep(
                capability="journal.draft",
                parameters={"topic": "calming down"},
                optional=True,
                prompt_before_step="Would you like a private journal draft to express your feelings, or say skip?",
            ),
        ]

    if workflow_type == "daily_wellbeing_routine":
        return [
            WorkflowStep(
                capability="mood.record",
                parameters={"mood": "Good", "reason": "Daily wellbeing check-in"},
                optional=True,
                prompt_before_step="Would you like to do a quick mood check-in first, or say skip?",
            ),
            WorkflowStep(
                capability="game.start",
                parameters={"gameType": "Grounding"},
                optional=True,
                prompt_before_step="Would you like to try a grounding activity, or say skip?",
            ),
            WorkflowStep(
                capability="journal.draft",
                parameters={"topic": "your day"},
                optional=True,
                prompt_before_step="Would you like help starting a journal draft, or say skip?",
            ),
        ]

    if workflow_type == "journal_guided_routine":
        return [
            WorkflowStep(
                capability="journal.draft",
                parameters={"topic": "your day"},
                optional=False,
            ),
            WorkflowStep(
                capability="journal.submit",
                parameters={},
                optional=True,
                requires_confirmation=True,
                prompt_before_step="Would you like to save this entry to your private journal? Say yes to confirm or cancel.",
            ),
        ]

    raise ValueError(f"Unsupported workflow type '{workflow_type}'.")


class WorkflowEngine:
    """Coordinates multi-step workflows with safety, bounded retries, and recovery."""

    def __init__(
        self,
        orchestrator: WorkerOrchestratorProtocol,
        api_client: Any | None = None,
        limits: WorkflowLimits | None = None,
    ) -> None:
        self._orchestrator = orchestrator
        self._api = api_client
        self._limits = limits or WorkflowLimits()
        self._workflows: dict[str, WorkflowInstance] = {}
        self.metrics = WorkflowMetrics()

    def get_active_for_session(self, session_id: str) -> WorkflowInstance | None:
        now = time.monotonic()
        for wf in self._workflows.values():
            if wf.session_id == session_id and wf.state in _ACTIVE_STATES:
                if now - wf.created_at > self._limits.max_duration_seconds:
                    wf.state = WorkflowState.EXPIRED
                    self.metrics.workflows_expired += 1
                    continue
                return wf
        return None

    async def start_workflow(
        self,
        workflow_type: str,
        user_id: str,
        mode: AgentMode,
        session_id: str,
        child_profile_id: int | None = None,
        language: Language = Language.ENGLISH,
        steps: list[WorkflowStep] | None = None,
        user_utterance: str = "",
    ) -> WorkflowResult:
        if user_utterance and safety.classify_utterance(user_utterance) == safety.SafetyTier.IMMEDIATE_DANGER:
            self.metrics.safety_interruptions += 1
            return WorkflowResult(
                workflow_id="",
                workflow_type=workflow_type,
                state=WorkflowState.CANCELLED,
                current_step_index=0,
                spoken_summary=safety.immediate_danger_response(mode, language),
            )

        active_for_user = sum(
            1 for w in self._workflows.values() if w.user_id == user_id and w.state in _ACTIVE_STATES
        )
        if active_for_user >= self._limits.max_concurrent_per_user:
            return WorkflowResult(
                workflow_id="",
                workflow_type=workflow_type,
                state=WorkflowState.FAILED,
                current_step_index=0,
                spoken_summary="You already have a few activities open right now. Let's finish or close one first.",
            )

        pending_for_session = sum(
            1 for w in self._workflows.values() if w.session_id == session_id and w.state in _PENDING_STATES
        )
        if pending_for_session >= self._limits.max_pending_per_session:
            return WorkflowResult(
                workflow_id="",
                workflow_type=workflow_type,
                state=WorkflowState.FAILED,
                current_step_index=0,
                spoken_summary="Let's finish or cancel the current activity before starting another.",
            )

        resolved_steps = steps if steps is not None else build_approved_workflow_steps(workflow_type, mode)
        if not resolved_steps or len(resolved_steps) > self._limits.max_steps:
            return WorkflowResult(
                workflow_id="",
                workflow_type=workflow_type,
                state=WorkflowState.FAILED,
                current_step_index=0,
                spoken_summary="That routine couldn't be started because its steps were out of bounds.",
            )

        allowed = CHILD_CAPABILITIES if mode == "child_buddy" else PARENT_CAPABILITIES
        for step in resolved_steps:
            if step.capability not in allowed:
                return WorkflowResult(
                    workflow_id="",
                    workflow_type=workflow_type,
                    state=WorkflowState.FAILED,
                    current_step_index=0,
                    spoken_summary="One of those steps isn't allowed for your role.",
                )
            if step.capability in CONFIRMATION_REQUIRED_CAPABILITIES:
                step.requires_confirmation = True

        wf = WorkflowInstance(
            workflow_type=workflow_type,
            user_id=user_id,
            mode=mode,
            child_profile_id=child_profile_id,
            session_id=session_id,
            language=language,
            state=WorkflowState.RUNNING,
            steps=resolved_steps,
        )
        self._workflows[wf.workflow_id] = wf
        self.metrics.workflows_created += 1
        logger.info(
            "workflow_started workflow_id=%s type=%s correlation_id=%s",
            wf.workflow_id, wf.workflow_type, wf.correlation_id,
        )
        return await self._advance(wf, confirmed=False)

    async def handle_user_input(
        self,
        workflow_id: str,
        user_text: str,
        confirmed: bool = False,
        skip: bool = False,
    ) -> WorkflowResult:
        wf = self._workflows.get(workflow_id)
        if wf is None:
            return WorkflowResult(
                workflow_id=workflow_id,
                workflow_type="",
                state=WorkflowState.FAILED,
                current_step_index=0,
                spoken_summary="I couldn't find that activity anymore.",
            )

        if safety.classify_utterance(user_text) == safety.SafetyTier.IMMEDIATE_DANGER:
            await self.cancel(workflow_id)
            self.metrics.safety_interruptions += 1
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=WorkflowState.CANCELLED,
                current_step_index=wf.current_step_index,
                spoken_summary=safety.immediate_danger_response(wf.mode, wf.language),
                correlation_id=wf.correlation_id,
            )

        if time.monotonic() - wf.created_at > self._limits.max_duration_seconds:
            wf.state = WorkflowState.EXPIRED
            self.metrics.workflows_expired += 1
            await self._checkpoint(wf)
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=wf.state,
                current_step_index=wf.current_step_index,
                spoken_summary="That routine timed out. You can start a fresh one anytime.",
                correlation_id=wf.correlation_id,
            )

        if wf.state == WorkflowState.WAITING_FOR_CONFIRMATION:
            if wf.confirmation_expires_at is not None and time.monotonic() > wf.confirmation_expires_at:
                wf.state = WorkflowState.EXPIRED
                self.metrics.workflows_expired += 1
                await self._checkpoint(wf)
                return WorkflowResult(
                    workflow_id=wf.workflow_id,
                    workflow_type=wf.workflow_type,
                    state=wf.state,
                    current_step_index=wf.current_step_index,
                    spoken_summary="That confirmation expired. Please ask again if you'd still like to save it.",
                    correlation_id=wf.correlation_id,
                )
            if skip:
                return await self.skip_current_step(workflow_id)
            if not confirmed:
                return WorkflowResult(
                    workflow_id=wf.workflow_id,
                    workflow_type=wf.workflow_type,
                    state=wf.state,
                    current_step_index=wf.current_step_index,
                    spoken_summary="Please say yes to confirm, skip to move on, or cancel to stop.",
                    correlation_id=wf.correlation_id,
                )
            wf.confirmation_expires_at = None
            return await self._advance(wf, confirmed=True)

        if skip:
            return await self.skip_current_step(workflow_id)

        wf.state = WorkflowState.RUNNING
        return await self._advance(wf, confirmed=confirmed)

    async def skip_current_step(self, workflow_id: str) -> WorkflowResult:
        wf = self._workflows.get(workflow_id)
        if wf is None or wf.current_step_index >= len(wf.steps):
            return WorkflowResult(
                workflow_id=workflow_id,
                workflow_type=wf.workflow_type if wf else "",
                state=WorkflowState.COMPLETED if wf else WorkflowState.FAILED,
                current_step_index=wf.current_step_index if wf else 0,
                spoken_summary="All done for now.",
            )

        step = wf.steps[wf.current_step_index]
        if not step.optional:
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=wf.state,
                current_step_index=wf.current_step_index,
                spoken_summary="This step is needed before continuing, or you can say cancel to stop.",
                correlation_id=wf.correlation_id,
            )

        step.status = "skipped"
        wf.current_step_index += 1
        wf.state = WorkflowState.RUNNING
        wf.confirmation_expires_at = None
        return await self._advance(wf, confirmed=False)

    async def cancel(self, workflow_id: str) -> WorkflowResult:
        wf = self._workflows.get(workflow_id)
        if wf is None:
            return WorkflowResult(
                workflow_id=workflow_id,
                workflow_type="",
                state=WorkflowState.CANCELLED,
                current_step_index=0,
                spoken_summary="Cancelled.",
            )
        for step in wf.steps[wf.current_step_index :]:
            if step.status in ("pending", "waiting_confirmation"):
                step.status = "cancelled"
        wf.state = WorkflowState.CANCELLED
        wf.confirmation_expires_at = None
        self.metrics.workflows_cancelled += 1
        await self._checkpoint(wf)
        return WorkflowResult(
            workflow_id=wf.workflow_id,
            workflow_type=wf.workflow_type,
            state=WorkflowState.CANCELLED,
            current_step_index=wf.current_step_index,
            spoken_summary="Okay, I've cancelled that routine. We can just chat whenever you want.",
            correlation_id=wf.correlation_id,
        )

    async def pause_session(self, session_id: str) -> None:
        for wf in self._workflows.values():
            if wf.session_id == session_id and wf.state in _ACTIVE_STATES:
                wf.state = WorkflowState.PAUSED
                await self._checkpoint(wf)

    async def recover_session(self, session_id: str) -> list[WorkflowInstance]:
        if self._api is not None and hasattr(self._api, "get_session_workflows"):
            rows = await self._api.get_session_workflows(session_id)
            for row in rows or []:
                wf_id = row.get("workflowId")
                if not wf_id or wf_id in self._workflows:
                    continue
                try:
                    import json

                    steps_raw = json.loads(row.get("stepsJson") or "[]")
                    steps = [WorkflowStep(**s) for s in steps_raw]
                    wf = WorkflowInstance(
                        workflow_id=wf_id,
                        workflow_type=row.get("workflowType", "calm_relax_routine"),
                        user_id=row.get("userId", ""),
                        mode="parent_buddy" if row.get("buddyMode") == "ParentBuddy" else "child_buddy",
                        child_profile_id=row.get("childProfileId"),
                        session_id=session_id,
                        state=WorkflowState(row.get("state", "PAUSED")),
                        current_step_index=int(row.get("currentStepIndex", 0)),
                        steps=steps,
                        correlation_id=row.get("correlationId") or uuid.uuid4().hex,
                    )
                    self._workflows[wf.workflow_id] = wf
                except Exception as err:
                    logger.warning("Failed to hydrate workflow %s: %s", wf_id, type(err).__name__)
        return [
            w for w in self._workflows.values() if w.session_id == session_id and w.state in _ACTIVE_STATES
        ]

    async def _advance(self, wf: WorkflowInstance, confirmed: bool) -> WorkflowResult:
        if wf.current_step_index >= len(wf.steps):
            wf.state = WorkflowState.COMPLETED
            self.metrics.workflows_completed += 1
            await self._checkpoint(wf)
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=WorkflowState.COMPLETED,
                current_step_index=wf.current_step_index,
                spoken_summary="You finished all the steps in this routine! How are you feeling now?",
                correlation_id=wf.correlation_id,
            )

        step = wf.steps[wf.current_step_index]

        if step.prompt_before_step and wf.state != WorkflowState.WAITING_FOR_INPUT and not confirmed:
            wf.state = (
                WorkflowState.WAITING_FOR_CONFIRMATION
                if step.requires_confirmation
                else WorkflowState.WAITING_FOR_INPUT
            )
            if step.requires_confirmation:
                wf.confirmation_expires_at = time.monotonic() + self._limits.confirmation_ttl_seconds
            await self._checkpoint(wf)
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=wf.state,
                current_step_index=wf.current_step_index,
                spoken_summary=step.prompt_before_step,
                correlation_id=wf.correlation_id,
            )

        if step.requires_confirmation and not confirmed:
            step.status = "waiting_confirmation"
            wf.state = WorkflowState.WAITING_FOR_CONFIRMATION
            wf.confirmation_expires_at = time.monotonic() + self._limits.confirmation_ttl_seconds
            await self._checkpoint(wf)
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=wf.state,
                current_step_index=wf.current_step_index,
                spoken_summary=f"Please confirm before I run {step.capability}.",
                correlation_id=wf.correlation_id,
            )

        # Execute step with bounded retries ONLY for transient failures (never confirmation/auth/validation).
        result = await self._execute_step_with_retry(wf, step, confirmed=confirmed)
        step.result_summary = result.spoken_summary

        if result.status == CapabilityStatus.COMPLETED:
            step.status = "completed"
            wf.current_step_index += 1
            if wf.current_step_index >= len(wf.steps):
                wf.state = WorkflowState.COMPLETED
                self.metrics.workflows_completed += 1
            else:
                next_step = wf.steps[wf.current_step_index]
                wf.state = (
                    WorkflowState.WAITING_FOR_CONFIRMATION
                    if next_step.requires_confirmation
                    else WorkflowState.WAITING_FOR_INPUT
                )
            await self._checkpoint(wf)
            next_prompt = (
                f" {wf.steps[wf.current_step_index].prompt_before_step}"
                if wf.current_step_index < len(wf.steps) and wf.steps[wf.current_step_index].prompt_before_step
                else ""
            )
            return WorkflowResult(
                workflow_id=wf.workflow_id,
                workflow_type=wf.workflow_type,
                state=wf.state,
                current_step_index=wf.current_step_index,
                spoken_summary=f"{result.spoken_summary}{next_prompt}".strip(),
                step_result=result,
                correlation_id=wf.correlation_id,
            )

        if step.optional:
            step.status = "skipped"
            wf.current_step_index += 1
            await self._checkpoint(wf)
            return await self._advance(wf, confirmed=False)

        step.status = "failed"
        wf.state = WorkflowState.FAILED
        self.metrics.workflows_failed += 1
        await self._checkpoint(wf)
        return WorkflowResult(
            workflow_id=wf.workflow_id,
            workflow_type=wf.workflow_type,
            state=WorkflowState.FAILED,
            current_step_index=wf.current_step_index,
            spoken_summary=result.spoken_summary or "That step could not be completed right now.",
            step_result=result,
            correlation_id=wf.correlation_id,
        )

    async def _execute_step_with_retry(
        self, wf: WorkflowInstance, step: WorkflowStep, confirmed: bool
    ) -> CapabilityResult:
        is_idempotent = step.capability != "journal.submit"
        max_attempts = (self._limits.max_retries + 1) if is_idempotent else 1

        last_result: CapabilityResult | None = None
        for attempt in range(max_attempts):
            self.metrics.step_executions += 1
            req = CapabilityRequest(
                request_id=f"{step.step_id}-{attempt}",
                correlation_id=step.correlation_id,
                session_id=wf.session_id,
                mode=wf.mode,
                user_id=wf.user_id,
                child_profile_id=wf.child_profile_id,
                capability=step.capability,
                parameters=step.parameters,
                language=wf.language,
                requires_confirmation=step.requires_confirmation,
                confirmed_by_user=confirmed,
                rationale=f"Workflow {wf.workflow_type} step {wf.current_step_index}",
            )
            last_result = await self._orchestrator.dispatch(req)
            if last_result.status == CapabilityStatus.COMPLETED:
                return last_result

            is_transient = last_result.status in (CapabilityStatus.UNAVAILABLE,) or (
                last_result.error_code is not None
                and last_result.error_code.value in ("TIMEOUT", "HANDLER_UNAVAILABLE")
            )
            if not is_transient or attempt + 1 >= max_attempts:
                return last_result

            step.retry_count += 1
            self.metrics.retries += 1
            delay = self._limits.base_retry_delay_seconds * (2**attempt) + random.uniform(0, 0.02)
            await asyncio.sleep(delay)

        assert last_result is not None
        return last_result

    async def _checkpoint(self, wf: WorkflowInstance) -> None:
        if self._api is None or not hasattr(self._api, "save_workflow_state"):
            return
        try:
            await self._api.save_workflow_state(
                workflow_id=wf.workflow_id,
                session_id=wf.session_id,
                workflow_type=wf.workflow_type,
                state=wf.state.value,
                current_step_index=wf.current_step_index,
                steps=[s.model_dump(mode="json") for s in wf.steps],
                correlation_id=wf.correlation_id,
                child_profile_id=wf.child_profile_id,
            )
        except Exception as err:
            logger.warning("workflow_checkpoint_failed workflow_id=%s err=%s", wf.workflow_id, type(err).__name__)
