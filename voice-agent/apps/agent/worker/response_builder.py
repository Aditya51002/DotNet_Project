"""Response formatting for MindCare Main AI Agent."""

from apps.agent.worker.schemas import ExecutionPlan, IntentResult, IntentType, TaskStatus


def build_clarification_question(missing: list[str], intent: IntentResult | None) -> str:
    if missing:
        fields = ", ".join(missing)
        return f"Could you share a bit more detail so I can help? I still need: {fields}."
    if intent and intent.intent_type == IntentType.UNKNOWN:
        return "I'm not sure how to do that in MindCare yet. Would you like to try a mood check-in, journal entry, or relaxation activity?"
    return "Could you clarify what you'd like me to help with?"


def build_final_response(
    task_status: str,
    intent: IntentResult | None,
    plan: ExecutionPlan | None,
    clarification_question: str | None,
    approval_reason: str | None,
    errors: list[str],
) -> str:
    if task_status == TaskStatus.AWAITING_INFORMATION.value and clarification_question:
        return clarification_question
    if task_status == TaskStatus.AWAITING_APPROVAL.value and plan:
        return f"I've prepared this plan ({plan.task_type}). {approval_reason or 'Please confirm before I proceed.'}"
    if task_status == TaskStatus.PLANNED.value and plan:
        steps_desc = "; ".join(f"{s.step}. {s.description}" for s in plan.steps)
        return f"Ready to proceed with {plan.task_type}: {steps_desc}"
    if task_status == TaskStatus.FAILED.value and errors:
        return "I ran into a problem preparing that request. You can continue chatting or try again."
    if intent and intent.intent_type == IntentType.CONVERSATION:
        return "I hear you. I'm here to listen and support you."
    return "I'm not able to perform that action right now, but I'm here to chat whenever you'd like."
