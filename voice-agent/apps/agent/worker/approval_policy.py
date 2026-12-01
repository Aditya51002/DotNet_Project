"""Confirmation & approval policy evaluation for planned MindCare actions."""

from apps.agent.worker.schemas import CapabilitySpec, ExecutionPlan

_CONFIRMATION_REQUIRED_ACTIONS = frozenset(
    {
        "journal.submit",
        "assessment.submit",
        "action_plan.create",
        "memory.delete",
        "profile.update_sensitive",
    }
)


def evaluate_approval(
    plan: ExecutionPlan,
    capabilities: list[CapabilitySpec],
) -> tuple[bool, str | None]:
    """Determine whether any step in the plan requires explicit user approval."""
    cap_map = {c.capability_id: c for c in capabilities}
    for step in plan.steps:
        spec = cap_map.get(step.action)
        if (spec and spec.requires_confirmation) or step.action in _CONFIRMATION_REQUIRED_ACTIONS:
            return (
                True,
                f"Action '{step.action}' modifies or shares personal data and requires explicit confirmation.",
            )
    return False, None
