"""Context-aware capability & workflow planner with strict role isolation."""

import re
from dataclasses import dataclass, field

from apps.agent.language import Language
from apps.agent.mindcare_client import AgentMode, MindCareMemoryItem, MindCareSessionContext


@dataclass(frozen=True)
class PlanExplanation:
    """Safe internal reasoning metadata (never raw chain-of-thought or private journals)."""

    selected_type: str  # "workflow" | "capability" | "offer" | "conversation"
    selected_name: str
    reason_code: str
    context_signals_used: list[str] = field(default_factory=list)
    language: Language = Language.ENGLISH


class ContextAwarePlanner:
    """Selects approved workflows or capabilities using role-scoped context & memories."""

    def plan(
        self,
        user_text: str,
        mode: AgentMode,
        language: Language,
        session_context: MindCareSessionContext | None = None,
        memories: list[MindCareMemoryItem] | None = None,
        has_active_workflow: bool = False,
    ) -> PlanExplanation:
        lower = (user_text or "").strip().lower()
        signals: list[str] = []

        if session_context is not None:
            if session_context.active_activities:
                signals.append("active_activities")
            if session_context.recent_conversation:
                signals.append("recent_conversation")

        active_memories = memories or (session_context.memories if session_context else [])
        preferred_breathing = False
        for mem in active_memories:
            if mem.category in ("ActivityPreference", "PreferredActivity", "Interest", "HelpfulCoping") and "breath" in mem.value.lower():
                preferred_breathing = True
                signals.append("memory:preferred_activity")
                break

        if has_active_workflow:
            return PlanExplanation(
                selected_type="workflow",
                selected_name="continue_active",
                reason_code="ACTIVE_WORKFLOW_IN_PROGRESS",
                context_signals_used=signals,
                language=language,
            )

        if mode != "child_buddy":
            return PlanExplanation(
                selected_type="conversation",
                selected_name="parent_buddy_chat",
                reason_code="PARENT_MODE_ISOLATION",
                context_signals_used=signals,
                language=language,
            )

        if any(p in lower for p in ("daily wellbeing", "wellbeing routine", "daily check-in routine", "daily routine")):
            return PlanExplanation(
                selected_type="workflow",
                selected_name="daily_wellbeing_routine",
                reason_code="EXPLICIT_DAILY_ROUTINE",
                context_signals_used=signals,
                language=language,
            )

        if re.search(r"\b(stressed and want to feel better|calm down routine|relax routine|help me feel better)\b", lower):
            style_hint = "Box" if preferred_breathing and "box" in lower else "Gentle"
            signals.append(f"style:{style_hint}")
            return PlanExplanation(
                selected_type="workflow",
                selected_name="calm_relax_routine",
                reason_code="STRESS_RELAX_WORKFLOW",
                context_signals_used=signals,
                language=language,
            )

        if any(p in lower for p in ("guide me through journaling", "journal workflow", "help me write and save")):
            return PlanExplanation(
                selected_type="workflow",
                selected_name="journal_guided_routine",
                reason_code="GUIDED_JOURNAL_WORKFLOW",
                context_signals_used=signals,
                language=language,
            )

        return PlanExplanation(
            selected_type="conversation",
            selected_name="standard_or_single_capability",
            reason_code="DEFAULT_EVALUATION",
            context_signals_used=signals,
            language=language,
        )
