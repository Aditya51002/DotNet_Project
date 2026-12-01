"""Capability execution adapter interface for Phase H2 Worker Orchestrator."""

import uuid
from abc import ABC, abstractmethod
from typing import Any

import httpx

from apps.agent.worker.orchestrator_schemas import CapabilityExecutionResult, ErrorCategory


class CapabilityExecutor(ABC):
    """Abstract adapter between LangGraph Worker Orchestrator and ASP.NET ActionExecutor."""

    @abstractmethod
    async def execute(
        self,
        capability_id: str,
        parameters: dict[str, Any],
        execution_context: dict[str, Any],
    ) -> CapabilityExecutionResult:
        """Execute a single capability step and return a structured result."""


class UnavailableCapabilityExecutor(CapabilityExecutor):
    """Production fallback when ASP.NET ActionExecutor is unavailable."""

    async def execute(
        self,
        capability_id: str,
        parameters: dict[str, Any],
        execution_context: dict[str, Any],
    ) -> CapabilityExecutionResult:
        return CapabilityExecutionResult(
            execution_id=f"exec-{uuid.uuid4().hex[:10]}",
            capability_id=capability_id,
            success=False,
            error_code="CAPABILITY_UNAVAILABLE",
            error_message="ASP.NET ActionExecutor is not available.",
            error_category=ErrorCategory.CAPABILITY_UNAVAILABLE,
            retryable=False,
        )


class HttpCapabilityExecutor(CapabilityExecutor):
    """Production HTTP adapter to ASP.NET POST /api/worker/actions/execute (H4)."""

    def __init__(self, base_url: str, service_token: str = "", timeout: float = 5.0) -> None:
        self._base_url = base_url.rstrip("/")
        self._service_token = service_token
        self._timeout = timeout

    async def execute(
        self,
        capability_id: str,
        parameters: dict[str, Any],
        execution_context: dict[str, Any],
    ) -> CapabilityExecutionResult:
        exec_id = f"exec-{uuid.uuid4().hex[:10]}"
        headers = {}
        if self._service_token:
            headers["X-MindCare-Service-Token"] = self._service_token
        if execution_context.get("execution_token"):
            headers["X-MindCare-Execution-Token"] = str(execution_context["execution_token"])
        if execution_context.get("correlation_id"):
            headers["X-Correlation-ID"] = str(execution_context["correlation_id"])

        task_id = str(execution_context.get("task_id") or "")
        step_id = str(execution_context.get("step_id") or "")
        idempotency_key = execution_context.get("idempotency_key") or (
            f"{task_id}:{step_id}" if task_id and step_id else ""
        )

        payload = {
            "taskId": task_id,
            "stepId": step_id,
            "capabilityId": capability_id,
            "idempotencyKey": idempotency_key,
            "input": parameters,
            "conversationId": execution_context.get("conversation_id"),
            "sessionId": execution_context.get("voice_session_id"),
            "childProfileId": execution_context.get("child_profile_id"),
            "confirmationToken": execution_context.get("confirmation_token"),
            "correlationId": execution_context.get("correlation_id"),
        }

        try:
            async with httpx.AsyncClient(timeout=self._timeout) as client:
                res = await client.post(
                    f"{self._base_url}/api/worker/actions/execute",
                    headers=headers,
                    json=payload,
                )
        except httpx.TimeoutException:
            return CapabilityExecutionResult(
                execution_id=exec_id,
                capability_id=capability_id,
                success=False,
                error_code="TIMEOUT",
                error_message="ASP.NET ActionExecutor timed out.",
                error_category=ErrorCategory.TIMEOUT,
                retryable=True,
            )
        except httpx.RequestError as exc:
            return CapabilityExecutionResult(
                execution_id=exec_id,
                capability_id=capability_id,
                success=False,
                error_code="NETWORK_FAILURE",
                error_message=str(exc),
                error_category=ErrorCategory.NETWORK_FAILURE,
                retryable=True,
            )

        if res.status_code == 401:
            return CapabilityExecutionResult(
                execution_id=exec_id,
                capability_id=capability_id,
                success=False,
                error_code="AUTHENTICATION_FAILURE",
                error_message="Authentication failed.",
                error_category=ErrorCategory.AUTHENTICATION_FAILURE,
                retryable=False,
            )

        data = res.json() if res.content else {}
        status = data.get("status")
        already_executed = bool(data.get("alreadyExecuted", False)) or status == "AlreadyExecuted"
        ok = res.is_success and status in ("Succeeded", "AlreadyExecuted")

        raw_cat = data.get("errorCategory")
        mapped_cat: ErrorCategory | None = None
        if not ok:
            if res.status_code == 403:
                mapped_cat = ErrorCategory.AUTHORIZATION_FAILURE
            elif raw_cat:
                try:
                    mapped_cat = ErrorCategory(raw_cat)
                except ValueError:
                    mapped_cat = ErrorCategory.CAPABILITY_EXECUTION_FAILURE
            else:
                mapped_cat = ErrorCategory.CAPABILITY_EXECUTION_FAILURE

        result_data = dict(data.get("data") or {})
        if status == "AwaitingConfirmation" and data.get("confirmationToken"):
            result_data.setdefault("confirmationToken", data.get("confirmationToken"))

        return CapabilityExecutionResult(
            execution_id=data.get("executionId") or exec_id,
            capability_id=capability_id,
            success=ok,
            already_executed=already_executed,
            result_data=result_data,
            summary=data.get("summary"),
            error_code=data.get("errorCode"),
            error_message=data.get("summary"),
            error_category=mapped_cat,
            retryable=res.status_code >= 500,
        )
