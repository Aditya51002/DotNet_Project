"""Typed LangGraph state for Phase H2: Worker Orchestrator."""

from typing import Any, TypedDict


class WorkerTaskState(TypedDict):
    task_id: str
    request_id: str

    user_id: str
    user_role: str
    child_profile_id: int | None
    authorized_child_ids: list[int]
    execution_token: str | None

    conversation_id: str | None
    voice_session_id: str | None

    execution_plan: dict[str, Any]

    current_step_id: str | None
    completed_steps: list[str]
    pending_steps: list[str]
    failed_steps: list[str]

    step_results: dict[str, dict[str, Any]]

    missing_information: list[str]
    approval_request: dict[str, Any] | None
    approval_result: dict[str, Any] | None

    task_status: str

    retry_counts: dict[str, int]
    errors: list[str]
    progress_events: list[dict[str, Any]]

    final_result: dict[str, Any] | None
    final_response: str | None
