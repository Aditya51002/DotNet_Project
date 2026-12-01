"""Main AI Agent entry point (H1) using LangChain + LangGraph."""

import uuid

from apps.agent.worker.capability_client import CapabilityClient
from apps.agent.worker.graph import build_main_agent_graph
from apps.agent.worker.intent_classifier import IntentClassifier
from apps.agent.worker.schemas import (
    ExecutionPlan,
    IntentResult,
    MainAgentRequest,
    MainAgentResponse,
    TaskStatus,
)
from apps.agent.worker.state import WorkerAgentState


class MainAIAgent:
    """Modality-independent reasoning and planning agent for Chat and Voice."""

    def __init__(
        self,
        classifier: IntentClassifier | None = None,
        capability_client: CapabilityClient | None = None,
    ) -> None:
        self._classifier = classifier or IntentClassifier()
        self._graph = build_main_agent_graph(self._classifier, capability_client)

    async def process(self, request: MainAgentRequest) -> MainAgentResponse:
        task_id = f"task-{uuid.uuid4().hex[:12]}"
        initial_state: WorkerAgentState = {
            "request_id": request.request_id,
            "task_id": task_id,
            "user_id": request.user_context.user_id,
            "user_role": request.user_context.user_role,
            "child_profile_id": request.user_context.child_profile_id,
            "authorized_child_ids": list(request.user_context.authorized_child_ids),
            "execution_token": request.user_context.execution_token,
            "conversation_id": request.conversation_id,
            "voice_session_id": request.voice_session_id,
            "input_text": request.input_text,
            "input_source": request.input_source,
            "current_route": request.current_route,
            "page_context": request.page_context,
            "safety_tier": "ordinary",
            "intent": None,
            "relevant_context": None,
            "discovered_capabilities": [],
            "execution_plan": None,
            "missing_information": [],
            "clarification_question": None,
            "requires_approval": False,
            "approval_reason": None,
            "task_status": TaskStatus.RECEIVED.value,
            "final_response": None,
            "errors": [],
        }

        final_state = await self._graph.ainvoke(initial_state)

        return MainAgentResponse(
            request_id=request.request_id,
            task_id=task_id,
            task_status=TaskStatus(final_state["task_status"]),
            intent=IntentResult.model_validate(final_state["intent"]) if final_state.get("intent") else None,
            execution_plan=ExecutionPlan.model_validate(final_state["execution_plan"]) if final_state.get("execution_plan") else None,
            missing_information=list(final_state.get("missing_information") or []),
            clarification_question=final_state.get("clarification_question"),
            requires_approval=bool(final_state.get("requires_approval", False)),
            approval_reason=final_state.get("approval_reason"),
            final_response=final_state.get("final_response") or "",
            errors=list(final_state.get("errors") or []),
        )
