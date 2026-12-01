"""LangGraph state graph for the MindCare Main AI Agent (H1)."""

from typing import Any

from langgraph.graph import END, START, StateGraph

from apps.agent.language import Language
from apps.agent.safety import SafetyTier, classify_utterance, immediate_danger_response
from apps.agent.worker.approval_policy import evaluate_approval
from apps.agent.worker.capability_client import CapabilityClient, UnavailableCapabilityClient
from apps.agent.worker.context_resolver import resolve_context
from apps.agent.worker.errors import (
    CapabilityRegistryUnavailableError,
    ModelOutputValidationError,
    UnauthorizedContextError,
)
from apps.agent.worker.intent_classifier import IntentClassifier
from apps.agent.worker.planner import build_execution_plan
from apps.agent.worker.response_builder import build_clarification_question, build_final_response
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    CapabilitySpec,
    ExecutionPlan,
    IntentResult,
    IntentType,
    TaskStatus,
)
from apps.agent.worker.state import WorkerAgentState


def build_main_agent_graph(
    classifier: IntentClassifier,
    capability_client: CapabilityClient | None = None,
):
    """Compile the LangGraph StateGraph for the MindCare Main AI Agent."""
    cap_client = capability_client or UnavailableCapabilityClient()

    def resolve_auth_context(state: WorkerAgentState) -> dict[str, Any]:
        # Identity comes strictly from authenticated application context, never the LLM.
        return {
            "task_status": TaskStatus.UNDERSTANDING.value,
            "errors": list(state.get("errors") or []),
        }

    def safety_precheck(state: WorkerAgentState) -> dict[str, Any]:
        tier = classify_utterance(state["input_text"])
        if tier == SafetyTier.IMMEDIATE_DANGER:
            mode = "parent_buddy" if state["user_role"] == "Parent" else "child_buddy"
            return {
                "safety_tier": tier.value,
                "task_status": TaskStatus.SAFETY_BLOCKED.value,
                "final_response": immediate_danger_response(mode, Language.ENGLISH),
            }
        return {"safety_tier": tier.value}

    def route_after_safety(state: WorkerAgentState) -> str:
        if state.get("safety_tier") == SafetyTier.IMMEDIATE_DANGER.value:
            return END
        return "understand_request"

    async def understand_request(state: WorkerAgentState) -> dict[str, Any]:
        try:
            intent = await classifier.classify(
                input_text=state["input_text"],
                user_role=state["user_role"],
                current_route=state.get("current_route"),
                page_context=state.get("page_context"),
            )
            return {"intent": intent.model_dump(mode="json")}
        except ModelOutputValidationError as exc:
            errors = list(state.get("errors") or []) + [str(exc)]
            return {
                "intent": None,
                "task_status": TaskStatus.FAILED.value,
                "errors": errors,
            }

    def route_after_understand(state: WorkerAgentState) -> str:
        if state.get("task_status") == TaskStatus.FAILED.value or not state.get("intent"):
            return "prepare_response"
        return "resolve_relevant_context"

    def resolve_relevant_context(state: WorkerAgentState) -> dict[str, Any]:
        user_ctx = AuthenticatedUserContext(
            user_id=state["user_id"],
            user_role=state["user_role"],  # type: ignore[arg-type]
            child_profile_id=state.get("child_profile_id"),
            authorized_child_ids=list(state.get("authorized_child_ids") or []),
        )
        try:
            resolved = resolve_context(
                user_context=user_ctx,
                input_text=state["input_text"],
                conversation_id=state.get("conversation_id"),
                current_route=state.get("current_route"),
                page_context=state.get("page_context"),
            )
            return {"relevant_context": resolved}
        except UnauthorizedContextError as exc:
            errors = list(state.get("errors") or []) + [str(exc)]
            return {
                "task_status": TaskStatus.FAILED.value,
                "errors": errors,
            }

    def route_after_context(state: WorkerAgentState) -> str:
        if state.get("task_status") == TaskStatus.FAILED.value:
            return "prepare_response"
        intent = IntentResult.model_validate(state["intent"])
        if not intent.is_action_oriented or intent.intent_type in (
            IntentType.CONVERSATION,
            IntentType.UNKNOWN,
        ):
            return "validate_plan"
        return "discover_capabilities"

    async def discover_capabilities(state: WorkerAgentState) -> dict[str, Any]:
        user_ctx = AuthenticatedUserContext(
            user_id=state["user_id"],
            user_role=state["user_role"],  # type: ignore[arg-type]
            child_profile_id=state.get("child_profile_id"),
            authorized_child_ids=list(state.get("authorized_child_ids") or []),
            execution_token=state.get("execution_token"),
        )
        intent = IntentResult.model_validate(state["intent"])
        try:
            voice_sid = state.get("voice_session_id")
            if voice_sid:
                try:
                    specs = await cap_client.discover_capabilities(
                        user_context=user_ctx,
                        intent=intent,
                        page_context=state.get("page_context"),
                        session_id=voice_sid,  # type: ignore[call-arg]
                    )
                except TypeError:
                    specs = await cap_client.discover_capabilities(
                        user_context=user_ctx,
                        intent=intent,
                        page_context=state.get("page_context"),
                    )
            else:
                specs = await cap_client.discover_capabilities(
                    user_context=user_ctx,
                    intent=intent,
                    page_context=state.get("page_context"),
                )
            return {"discovered_capabilities": [s.model_dump(mode="json") for s in specs]}
        except CapabilityRegistryUnavailableError as exc:
            errors = list(state.get("errors") or []) + [str(exc)]
            return {
                "discovered_capabilities": [],
                "errors": errors,
            }

    def generate_plan(state: WorkerAgentState) -> dict[str, Any]:
        intent = IntentResult.model_validate(state["intent"])
        specs = [CapabilitySpec.model_validate(c) for c in (state.get("discovered_capabilities") or [])]
        plan, missing = build_execution_plan(intent, specs, state["input_text"])
        return {
            "execution_plan": plan.model_dump(mode="json") if plan else None,
            "missing_information": missing,
            "task_status": TaskStatus.PLANNING.value,
        }

    def validate_plan(state: WorkerAgentState) -> dict[str, Any]:
        intent = IntentResult.model_validate(state["intent"]) if state.get("intent") else None
        missing = list(state.get("missing_information") or (intent.missing_information if intent else []))
        if intent and (intent.requires_clarification or intent.is_ambiguous or missing):
            return {"missing_information": missing, "task_status": TaskStatus.AWAITING_INFORMATION.value}
        if intent and intent.intent_type == IntentType.UNKNOWN:
            return {"task_status": TaskStatus.AWAITING_INFORMATION.value}
        if intent and intent.is_action_oriented and not state.get("execution_plan"):
            errors = list(state.get("errors") or [])
            if not errors:
                errors.append("No matching authorized capability is available for this request.")
            return {"errors": errors, "task_status": TaskStatus.FAILED.value}
        return {}

    def route_after_validate(state: WorkerAgentState) -> str:
        status = state.get("task_status")
        if status == TaskStatus.AWAITING_INFORMATION.value:
            return "ask_clarification"
        if status == TaskStatus.FAILED.value:
            return "prepare_response"
        if state.get("execution_plan"):
            return "evaluate_approval"
        return "prepare_response"

    def ask_clarification(state: WorkerAgentState) -> dict[str, Any]:
        intent = IntentResult.model_validate(state["intent"]) if state.get("intent") else None
        question = build_clarification_question(list(state.get("missing_information") or []), intent)
        return {
            "clarification_question": question,
            "task_status": TaskStatus.AWAITING_INFORMATION.value,
        }

    def evaluate_approval_node(state: WorkerAgentState) -> dict[str, Any]:
        plan = ExecutionPlan.model_validate(state["execution_plan"])
        specs = [CapabilitySpec.model_validate(c) for c in (state.get("discovered_capabilities") or [])]
        req_approval, reason = evaluate_approval(plan, specs)
        plan.requires_approval = req_approval
        plan.approval_reason = reason
        return {
            "execution_plan": plan.model_dump(mode="json"),
            "requires_approval": req_approval,
            "approval_reason": reason,
            "task_status": TaskStatus.AWAITING_APPROVAL.value if req_approval else TaskStatus.PLANNED.value,
        }

    def prepare_response(state: WorkerAgentState) -> dict[str, Any]:
        intent = IntentResult.model_validate(state["intent"]) if state.get("intent") else None
        plan = ExecutionPlan.model_validate(state["execution_plan"]) if state.get("execution_plan") else None
        status = state.get("task_status") or TaskStatus.PLANNED.value
        if status == TaskStatus.UNDERSTANDING.value:
            status = TaskStatus.PLANNED.value
        text = build_final_response(
            task_status=status,
            intent=intent,
            plan=plan,
            clarification_question=state.get("clarification_question"),
            approval_reason=state.get("approval_reason"),
            errors=list(state.get("errors") or []),
        )
        return {"task_status": status, "final_response": text}

    graph = StateGraph(WorkerAgentState)
    graph.add_node("resolve_auth_context", resolve_auth_context)
    graph.add_node("safety_precheck", safety_precheck)
    graph.add_node("understand_request", understand_request)
    graph.add_node("resolve_relevant_context", resolve_relevant_context)
    graph.add_node("discover_capabilities", discover_capabilities)
    graph.add_node("generate_plan", generate_plan)
    graph.add_node("validate_plan", validate_plan)
    graph.add_node("ask_clarification", ask_clarification)
    graph.add_node("evaluate_approval", evaluate_approval_node)
    graph.add_node("prepare_response", prepare_response)

    graph.add_edge(START, "resolve_auth_context")
    graph.add_edge("resolve_auth_context", "safety_precheck")
    graph.add_conditional_edges("safety_precheck", route_after_safety)
    graph.add_conditional_edges("understand_request", route_after_understand)
    graph.add_conditional_edges("resolve_relevant_context", route_after_context)
    graph.add_edge("discover_capabilities", "generate_plan")
    graph.add_edge("generate_plan", "validate_plan")
    graph.add_conditional_edges("validate_plan", route_after_validate)
    graph.add_edge("ask_clarification", "prepare_response")
    graph.add_edge("evaluate_approval", "prepare_response")
    graph.add_edge("prepare_response", END)

    return graph.compile()
