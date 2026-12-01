"""Typed LangGraph state definition for the MindCare Main AI Agent."""

from typing import Any, TypedDict


class WorkerAgentState(TypedDict):
    request_id: str
    task_id: str

    user_id: str
    user_role: str
    child_profile_id: int | None
    authorized_child_ids: list[int]
    execution_token: str | None

    conversation_id: str | None
    voice_session_id: str | None

    input_text: str
    input_source: str

    current_route: str | None
    page_context: dict[str, Any] | None

    safety_tier: str
    intent: dict[str, Any] | None
    relevant_context: dict[str, Any] | None

    discovered_capabilities: list[dict[str, Any]]
    execution_plan: dict[str, Any] | None

    missing_information: list[str]
    clarification_question: str | None

    requires_approval: bool
    approval_reason: str | None

    task_status: str
    final_response: str | None

    errors: list[str]
