"""Durable workflow state persistence interface for Phase H2 Worker Orchestrator."""

import json
from abc import ABC, abstractmethod
from typing import Any

import httpx

from apps.agent.worker.errors import WorkerAgentError


class PersistenceUnavailableError(WorkerAgentError):
    """Raised when durable workflow persistence is required but unavailable."""


class WorkflowStateStore(ABC):
    """Abstract store for persisting LangGraph task checkpoints via ASP.NET."""

    @abstractmethod
    async def save_checkpoint(self, task_id: str, user_id: str, state: dict[str, Any]) -> None:
        """Persist task state checkpoint."""

    @abstractmethod
    async def load_checkpoint(self, task_id: str, user_id: str) -> dict[str, Any] | None:
        """Load task state checkpoint scoped to user_id."""


class UnavailableWorkflowStateStore(WorkflowStateStore):
    """Explicitly fails when durable persistence is required but not configured."""

    async def save_checkpoint(self, task_id: str, user_id: str, state: dict[str, Any]) -> None:
        raise PersistenceUnavailableError("Durable workflow persistence is unavailable.")

    async def load_checkpoint(self, task_id: str, user_id: str) -> dict[str, Any] | None:
        raise PersistenceUnavailableError("Durable workflow persistence is unavailable.")


class InMemoryWorkflowStateStore(WorkflowStateStore):
    """Test-only in-memory workflow store (never used silently in production)."""

    def __init__(self) -> None:
        self._records: dict[str, tuple[str, dict[str, Any]]] = {}

    async def save_checkpoint(self, task_id: str, user_id: str, state: dict[str, Any]) -> None:
        self._records[task_id] = (user_id, json.loads(json.dumps(state)))

    async def load_checkpoint(self, task_id: str, user_id: str) -> dict[str, Any] | None:
        entry = self._records.get(task_id)
        if not entry:
            return None
        owner_id, data = entry
        if owner_id != user_id:
            return None
        return json.loads(json.dumps(data))


class HttpWorkflowStateStore(WorkflowStateStore):
    """HTTP adapter to ASP.NET /api/capabilities/workflows (WorkflowPersistenceService)."""

    def __init__(self, base_url: str, service_token: str = "", timeout: float = 3.0) -> None:
        self._base_url = base_url.rstrip("/")
        self._service_token = service_token
        self._timeout = timeout

    async def save_checkpoint(self, task_id: str, user_id: str, state: dict[str, Any]) -> None:
        headers = {"X-MindCare-Service-Token": self._service_token} if self._service_token else {}
        if state.get("execution_token"):
            headers["X-MindCare-Execution-Token"] = str(state["execution_token"])
        sid = state.get("voice_session_id") or ("" if state.get("execution_token") else (state.get("conversation_id") or task_id))
        payload = {
            "workflowId": task_id,
            "sessionId": sid,
            "workflowType": (state.get("execution_plan") or {}).get("task_type", "worker_task"),
            "state": state.get("task_status", "running"),
            "stepsJson": json.dumps(state),
            "childProfileId": state.get("child_profile_id"),
            "correlationId": state.get("request_id"),
        }
        try:
            async with httpx.AsyncClient(timeout=self._timeout) as client:
                res = await client.post(f"{self._base_url}/api/capabilities/workflows", headers=headers, json=payload)
                res.raise_for_status()
        except Exception as exc:
            raise PersistenceUnavailableError(f"Failed to save workflow checkpoint: {exc}") from exc

    async def load_checkpoint(
        self,
        task_id: str,
        user_id: str,
        session_id: str | None = None,
        execution_token: str | None = None,
    ) -> dict[str, Any] | None:
        headers = {"X-MindCare-Service-Token": self._service_token} if self._service_token else {}
        if execution_token:
            headers["X-MindCare-Execution-Token"] = execution_token
        params = {"sessionId": session_id} if session_id else {}
        try:
            async with httpx.AsyncClient(timeout=self._timeout) as client:
                res = await client.get(
                    f"{self._base_url}/api/capabilities/workflows/{task_id}",
                    headers=headers,
                    params=params,
                )
                if res.status_code == 404:
                    return None
                res.raise_for_status()
                body = res.json()
                raw = body.get("stepsJson") or body.get("stateJson")
                return json.loads(raw) if raw else None
        except PersistenceUnavailableError:
            raise
        except Exception as exc:
            raise PersistenceUnavailableError(f"Failed to load workflow checkpoint: {exc}") from exc
