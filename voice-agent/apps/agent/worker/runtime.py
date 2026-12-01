"""Unified H1 + H2 runtime service shared by Text (HTTP) and Voice (MindCareAssistant)."""

import os
import re
from typing import Any

from pydantic import BaseModel, Field

from apps.agent import safety
from apps.agent.worker.agent import MainAIAgent
from apps.agent.worker.capability_client import CapabilityClient, HttpCapabilityClient
from apps.agent.worker.capability_executor import CapabilityExecutor, HttpCapabilityExecutor
from apps.agent.worker.orchestrator import WorkerOrchestrator
from apps.agent.worker.orchestrator_schemas import (
    ApprovalDecision,
    ApprovalRequest,
    CapabilityExecutionResult,
    OrchestratorTaskStatus,
    ProgressEvent,
    TaskExecutionResult,
)
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    ConversationContextModel,
    ExecutionPlan,
    LastReportContext,
    LinkedChildContext,
    MainAgentRequest,
    PendingClarificationContext,
    PlanStep,
    TaskStatus,
)
from apps.agent.worker.workflow_persistence import HttpWorkflowStateStore, WorkflowStateStore


_APPROVED_NAV_ROUTES: frozenset[str] = frozenset({
    "/Child/Index",
    "/Child/Journal",
    "/Child/Mood",
    "/Child/Insights",
    "/Child/Relaxation",
    "/Assessment/Index",
    "/Parent/Index",
    "/Parent/WeeklyInsights",
    "/Parent/DailyWellbeingSummary",
    "/Parent/Report",
    "/Parent/History",
    "/Parent/Buddy",
    "/Parent/ChildDetails",
    "/Parent/DailyActivity",
})


class WorkerTurnResponse(BaseModel):
    request_id: str
    task_id: str
    task_status: str
    handled_by_worker: bool = False
    requires_information: bool = False
    missing_information: list[str] = Field(default_factory=list)
    clarification_question: str | None = None
    requires_approval: bool = False
    approval_request: ApprovalRequest | None = None
    progress_events: list[ProgressEvent] = Field(default_factory=list)
    step_results: dict[str, CapabilityExecutionResult] = Field(default_factory=dict)
    navigation_route: str | None = None
    final_response: str = ""
    errors: list[str] = Field(default_factory=list)
    updated_context: ConversationContextModel | None = None


_CAPABILITY_TO_ROUTE_KEY: dict[str, str] = {
    "insights.get_weekly": "parent_weekly_insights",
    "insights.get_daily_summary": "parent_daily_summary",
    "reports.get_latest": "parent_report",
    "assessment.get_history": "parent_assessment_history",
    "mood.get_trends": "parent_weekly_insights",
    "parent.get_child_summary": "parent_dashboard",
    "parent.get_linked_children": "parent_dashboard",
    "insights.get_child_summary": "child_insights",
    "journal.draft": "journal",
    "journal.submit": "journal",
    "journal.get_entries": "journal",
    "mood.record": "mood",
    "mood.get_today": "mood",
    "assessment.start": "assessment",
}

_CHILD_SENSITIVE_CAPABILITIES: frozenset[str] = frozenset({
    "insights.get_weekly",
    "insights.get_daily_summary",
    "reports.get_latest",
    "assessment.get_history",
    "mood.get_trends",
    "parent.get_child_summary",
})

_NON_NAME_WORDS: frozenset[str] = frozenset({
    "the", "my", "his", "her", "their", "a", "an", "this", "that",
    "weekly", "daily", "latest", "insights", "insight", "report", "summary",
    "mood", "assessment", "history", "page", "today", "yesterday", "me", "us",
})


def _is_approved_nav_route(route: str | None) -> bool:
    if not isinstance(route, str) or not route.strip():
        return False
    path = route.strip().split("?", 1)[0]
    return path in _APPROVED_NAV_ROUTES


class WorkerRuntimeService:
    """Single shared pipeline: H1 MainAIAgent -> H2 WorkerOrchestrator -> H4 ActionExecutor."""

    def __init__(
        self,
        capability_client: CapabilityClient | None = None,
        executor: CapabilityExecutor | None = None,
        state_store: WorkflowStateStore | None = None,
        main_agent: MainAIAgent | None = None,
        base_url: str | None = None,
        service_token: str | None = None,
    ) -> None:
        resolved_url = base_url or os.getenv("MINDCARE_API_BASE_URL", "http://localhost:5000")
        resolved_tok = service_token if service_token is not None else os.getenv("MINDCARE_SERVICE_TOKEN", "")
        self._capability_client = capability_client or HttpCapabilityClient(resolved_url, resolved_tok)
        self._executor = executor or HttpCapabilityExecutor(resolved_url, resolved_tok)
        self._state_store = state_store or HttpWorkflowStateStore(resolved_url, resolved_tok)
        self._main_agent = main_agent or MainAIAgent(capability_client=self._capability_client)
        self._orchestrator = WorkerOrchestrator(
            executor=self._executor,
            state_store=self._state_store,
        )
        self._conv_context: dict[str, ConversationContextModel] = {}

    def _get_conv_context(self, request: MainAgentRequest) -> tuple[str, ConversationContextModel]:
        conv_id = request.conversation_id or "default"
        conv_key = f"{request.user_context.user_id}:{conv_id}"
        durable = request.user_context.conversation_context
        cached = self._conv_context.get(conv_key)
        if durable is not None:
            ctx = durable.model_copy(deep=True)
            if not ctx.conversation_id:
                ctx.conversation_id = conv_id
            # Merge any in-memory fields if durable was empty on a field
            if cached is not None:
                if ctx.active_child_profile_id is None and cached.active_child_profile_id is not None:
                    ctx.active_child_profile_id = cached.active_child_profile_id
                    ctx.active_child_name = cached.active_child_name
                if ctx.last_report is None and cached.last_report is not None:
                    ctx.last_report = cached.last_report
                if not ctx.last_route_key and cached.last_route_key:
                    ctx.last_route_key = cached.last_route_key
                if ctx.pending_clarification is None and cached.pending_clarification is not None:
                    ctx.pending_clarification = cached.pending_clarification
        elif cached is not None:
            ctx = cached.model_copy(deep=True)
        else:
            ctx = ConversationContextModel(conversation_id=conv_id)

        if request.user_context.user_role == "Parent" and request.user_context.authorized_child_ids:
            if ctx.active_child_profile_id is not None and ctx.active_child_profile_id not in request.user_context.authorized_child_ids:
                ctx.active_child_profile_id = None
                ctx.active_child_name = None
                ctx.last_report = None

        self._conv_context[conv_key] = ctx
        return conv_key, ctx

    @staticmethod
    def _match_linked_child(text: str, linked: list[LinkedChildContext]) -> tuple[list[LinkedChildContext], str | None]:
        """Match linked children by full or first name. Returns (matches, unknown_named_child)."""
        clean = (text or "").strip()
        if not clean or not linked:
            return [], None

        lower = clean.lower()
        exact_matches: list[LinkedChildContext] = []
        first_name_matches: list[LinkedChildContext] = []

        for child in linked:
            full = child.child_name.strip().lower()
            if not full:
                continue
            if re.search(rf"\b{re.escape(full)}\b", lower):
                exact_matches.append(child)
                continue
            first = full.split()[0]
            if len(first) >= 2 and re.search(rf"\b{re.escape(first)}\b", lower):
                first_name_matches.append(child)

        matches = exact_matches or first_name_matches
        if matches:
            return matches, None

        # Detect if parent explicitly named an unknown child (e.g. "of Aarav" / "for Aarav")
        m = re.search(r"\b(?:of|for)\s+([A-Z][a-z]{1,30})\b", clean)
        if m:
            candidate = m.group(1)
            if candidate.lower() not in _NON_NAME_WORDS:
                return [], candidate
        return [], None

    def _resolve_parent_child(
        self,
        input_text: str,
        user_ctx: AuthenticatedUserContext,
        conv_ctx: ConversationContextModel,
        param_child_name: str | None = None,
    ) -> tuple[int | None, str | None, str | None]:
        """Returns (child_profile_id, child_name, clarification_or_error_message)."""
        if user_ctx.user_role != "Parent":
            return user_ctx.child_profile_id, None, None

        linked = list(user_ctx.linked_children or [])
        lower = (input_text or "").lower()

        # Handle "the other child" / "other child"
        if re.search(r"\b(the\s+)?other\s+child\b", lower) and len(linked) >= 2:
            others = [c for c in linked if c.child_profile_id != conv_ctx.active_child_profile_id]
            if others:
                chosen = others[0]
                return chosen.child_profile_id, chosen.child_name, None

        # Check explicit childName parameter or input_text against linked children
        search_text = f"{param_child_name or ''} {input_text}".strip()
        matches, unknown_name = self._match_linked_child(search_text, linked)

        if len(matches) == 1:
            return matches[0].child_profile_id, matches[0].child_name, None
        if len(matches) > 1:
            names = ", ".join(m.child_name for m in matches)
            return None, None, f"I found multiple children matching that name ({names}). Which child did you mean?"
        if unknown_name:
            return None, None, f"I couldn't find a child named {unknown_name} among your linked MindCare accounts."

        # If no linked_children list was supplied, fall back to authorized child_profile_id if valid
        if not linked:
            if user_ctx.child_profile_id and (
                not user_ctx.authorized_child_ids or user_ctx.child_profile_id in user_ctx.authorized_child_ids
            ):
                return user_ctx.child_profile_id, conv_ctx.active_child_name, None
            return None, None, None

        # Reuse active child in conversation
        if conv_ctx.active_child_profile_id is not None:
            matched_active = next(
                (c for c in linked if c.child_profile_id == conv_ctx.active_child_profile_id), None
            )
            if matched_active is not None:
                return matched_active.child_profile_id, matched_active.child_name, None

        # Auto-select sole linked child
        if len(linked) == 1:
            return linked[0].child_profile_id, linked[0].child_name, None

        return None, None, None

    async def handle_turn(self, request: MainAgentRequest) -> WorkerTurnResponse:
        # Safety takes precedence over all workflows
        if safety.classify_utterance(request.input_text) == safety.SafetyTier.IMMEDIATE_DANGER:
            mode = "ParentBuddy" if request.user_context.user_role == "Parent" else "ChildBuddy"
            return WorkerTurnResponse(
                request_id=request.request_id,
                task_id=f"safety-{request.request_id}",
                task_status=OrchestratorTaskStatus.COMPLETED.value,
                handled_by_worker=True,
                final_response=safety.immediate_danger_response(mode),
            )

        conv_key, conv_ctx = self._get_conv_context(request)

        # 1. Resume pending clarification if one is waiting (e.g. parent replied "Shreyansh.")
        if conv_ctx.pending_clarification is not None and request.user_context.user_role == "Parent":
            pending = conv_ctx.pending_clarification
            if any(m in ("childProfileId", "childName", "child") for m in pending.missing_information) or not pending.missing_information:
                resolved_id, resolved_name, child_err = self._resolve_parent_child(
                    request.input_text, request.user_context, conv_ctx
                )
                if child_err:
                    return WorkerTurnResponse(
                        request_id=request.request_id,
                        task_id=pending.task_id or f"clarify-{request.request_id}",
                        task_status=OrchestratorTaskStatus.AWAITING_INFORMATION.value,
                        handled_by_worker=True,
                        requires_information=True,
                        missing_information=pending.missing_information or ["childProfileId"],
                        clarification_question=child_err,
                        final_response=child_err,
                        updated_context=conv_ctx,
                    )
                if resolved_id is not None and pending.capability_id:
                    conv_ctx.active_child_profile_id = resolved_id
                    conv_ctx.active_child_name = resolved_name
                    conv_ctx.pending_clarification = None
                    updated_user = request.user_context.model_copy(update={"child_profile_id": resolved_id})
                    params = dict(pending.parameters or {})
                    params["childProfileId"] = resolved_id
                    if resolved_name:
                        params["childName"] = resolved_name
                    resume_plan = ExecutionPlan(
                        task_type=pending.capability_id,
                        steps=[
                            PlanStep(
                                step=1,
                                action=pending.capability_id,
                                description=f"Execute {pending.capability_id}",
                                parameters=params,
                            )
                        ],
                    )
                    orch_res = await self._orchestrator.start_task(
                        plan=resume_plan,
                        user_context=updated_user,
                        request_id=request.request_id,
                        conversation_id=request.conversation_id,
                        voice_session_id=request.voice_session_id,
                        task_id=pending.task_id or None,
                    )
                    self._record_turn_context(conv_key, conv_ctx, orch_res, resolved_id, resolved_name)
                    return self._from_orchestrator(orch_res, conv_ctx)

        # 2. Resolve active child for this turn before running intent/planner
        resolved_child_id, resolved_child_name, child_err = self._resolve_parent_child(
            request.input_text, request.user_context, conv_ctx
        )
        if child_err:
            return WorkerTurnResponse(
                request_id=request.request_id,
                task_id=f"child-resolve-{request.request_id}",
                task_status=OrchestratorTaskStatus.COMPLETED.value,
                handled_by_worker=True,
                final_response=child_err,
                updated_context=conv_ctx,
            )

        effective_user_ctx = request.user_context
        if resolved_child_id is not None:
            conv_ctx.active_child_profile_id = resolved_child_id
            if resolved_child_name:
                conv_ctx.active_child_name = resolved_child_name
            effective_user_ctx = request.user_context.model_copy(update={"child_profile_id": resolved_child_id})

        # Merge durable conversation context into page_context for classifier visibility
        merged_ctx = dict(request.page_context or {})
        if conv_ctx.last_route_key:
            merged_ctx.setdefault("lastRouteKey", conv_ctx.last_route_key)
        if conv_ctx.last_report is not None:
            merged_ctx.setdefault("lastReportSummary", conv_ctx.last_report.summary)
        if conv_ctx.active_child_name:
            merged_ctx.setdefault("activeChildName", conv_ctx.active_child_name)
        enriched_request = request.model_copy(
            update={"user_context": effective_user_ctx, "page_context": merged_ctx}
        )

        agent_res = await self._main_agent.process(enriched_request)

        # Re-check childName from intent parameters if classifier extracted one
        if agent_res.intent and agent_res.intent.parameters.get("childName"):
            cid2, cname2, cerr2 = self._resolve_parent_child(
                request.input_text,
                request.user_context,
                conv_ctx,
                param_child_name=str(agent_res.intent.parameters.get("childName")),
            )
            if cerr2:
                return WorkerTurnResponse(
                    request_id=request.request_id,
                    task_id=agent_res.task_id,
                    task_status=OrchestratorTaskStatus.COMPLETED.value,
                    handled_by_worker=True,
                    final_response=cerr2,
                    updated_context=conv_ctx,
                )
            if cid2 is not None:
                resolved_child_id = cid2
                resolved_child_name = cname2
                conv_ctx.active_child_profile_id = cid2
                if cname2:
                    conv_ctx.active_child_name = cname2
                effective_user_ctx = request.user_context.model_copy(update={"child_profile_id": cid2})

        # Resolve follow-up navigation ("take me to that page" / "open that report")
        if agent_res.execution_plan and agent_res.execution_plan.steps:
            last_rk = (conv_ctx.last_report.route_key if conv_ctx.last_report else None) or conv_ctx.last_route_key
            for step in agent_res.execution_plan.steps:
                if step.action == "navigation.open_page":
                    rk = str((step.parameters or {}).get("routeKey") or "").strip().lower()
                    if (not rk or rk in ("that", "that_page", "that_report", "report", "this")) and last_rk:
                        step.parameters["routeKey"] = last_rk
                    if resolved_child_id is not None:
                        step.parameters.setdefault("childProfileId", resolved_child_id)
                elif step.action in _CHILD_SENSITIVE_CAPABILITIES:
                    if resolved_child_id is not None:
                        step.parameters["childProfileId"] = resolved_child_id
                        if resolved_child_name:
                            step.parameters.setdefault("childName", resolved_child_name)

        # Handle AWAITING_INFORMATION from MainAIAgent
        if agent_res.task_status == TaskStatus.AWAITING_INFORMATION:
            # 1) Follow-up navigation ("that page")
            if (
                agent_res.intent
                and agent_res.intent.intent_type.value == "navigation"
                and (conv_ctx.last_route_key or (conv_ctx.last_report and conv_ctx.last_report.route_key))
            ):
                target_rk = (conv_ctx.last_report.route_key if conv_ctx.last_report else None) or conv_ctx.last_route_key
                nav_params: dict[str, Any] = {"routeKey": target_rk}
                if resolved_child_id is not None:
                    nav_params["childProfileId"] = resolved_child_id
                fallback_plan = ExecutionPlan(
                    task_type="navigation.open_page",
                    steps=[
                        PlanStep(
                            step=1,
                            action="navigation.open_page",
                            description="Open the referenced MindCare page.",
                            parameters=nav_params,
                        )
                    ],
                )
                orch_res = await self._orchestrator.start_task(
                    plan=fallback_plan,
                    user_context=effective_user_ctx,
                    request_id=request.request_id,
                    conversation_id=request.conversation_id,
                    voice_session_id=request.voice_session_id,
                    task_id=agent_res.task_id,
                )
                self._record_turn_context(conv_key, conv_ctx, orch_res, resolved_child_id, resolved_child_name)
                return self._from_orchestrator(orch_res, conv_ctx)

            # 2) If MainAIAgent only asked for childProfileId/childName but we already resolved it, execute directly!
            if agent_res.execution_plan and agent_res.execution_plan.steps and resolved_child_id is not None:
                only_child_missing = all(
                    m in ("childProfileId", "childName", "child") for m in (agent_res.missing_information or [])
                )
                if only_child_missing:
                    orch_res = await self._orchestrator.start_task(
                        plan=agent_res.execution_plan,
                        user_context=effective_user_ctx,
                        request_id=request.request_id,
                        conversation_id=request.conversation_id,
                        voice_session_id=request.voice_session_id,
                        task_id=agent_res.task_id,
                    )
                    self._record_turn_context(conv_key, conv_ctx, orch_res, resolved_child_id, resolved_child_name)
                    return self._from_orchestrator(orch_res, conv_ctx)

            # 3) Otherwise store durable pending_clarification so next turn resumes cleanly
            primary_cap = (
                agent_res.execution_plan.steps[0].action
                if agent_res.execution_plan and agent_res.execution_plan.steps
                else self._infer_capability_from_intent(agent_res.intent)
            )
            question = self._format_child_clarification(
                agent_res.missing_information,
                request.user_context.linked_children,
                agent_res.clarification_question or agent_res.final_response,
            )
            conv_ctx.pending_clarification = PendingClarificationContext(
                task_id=agent_res.task_id,
                intent_type=agent_res.intent.intent_type.value if agent_res.intent else "",
                operation=agent_res.intent.operation if agent_res.intent else "",
                capability_id=primary_cap,
                parameters=dict(agent_res.intent.parameters) if agent_res.intent else {},
                missing_information=list(agent_res.missing_information or ["childProfileId"]),
                question=question,
            )
            return WorkerTurnResponse(
                request_id=request.request_id,
                task_id=agent_res.task_id,
                task_status=OrchestratorTaskStatus.AWAITING_INFORMATION.value,
                handled_by_worker=True,
                requires_information=True,
                missing_information=conv_ctx.pending_clarification.missing_information,
                clarification_question=question,
                final_response=question,
                updated_context=conv_ctx,
            )

        # Execute planned capability steps
        if agent_res.execution_plan and agent_res.execution_plan.steps:
            # If a parent has 2+ children and none is resolved for a child-sensitive capability, ask which child
            needs_child = any(s.action in _CHILD_SENSITIVE_CAPABILITIES for s in agent_res.execution_plan.steps)
            if (
                request.user_context.user_role == "Parent"
                and needs_child
                and resolved_child_id is None
                and len(request.user_context.linked_children) > 1
            ):
                question = self._format_child_clarification(
                    ["childProfileId"], request.user_context.linked_children, None
                )
                conv_ctx.pending_clarification = PendingClarificationContext(
                    task_id=agent_res.task_id,
                    intent_type=agent_res.intent.intent_type.value if agent_res.intent else "",
                    operation=agent_res.intent.operation if agent_res.intent else "",
                    capability_id=agent_res.execution_plan.steps[0].action,
                    parameters=dict(agent_res.execution_plan.steps[0].parameters or {}),
                    missing_information=["childProfileId"],
                    question=question,
                )
                return WorkerTurnResponse(
                    request_id=request.request_id,
                    task_id=agent_res.task_id,
                    task_status=OrchestratorTaskStatus.AWAITING_INFORMATION.value,
                    handled_by_worker=True,
                    requires_information=True,
                    missing_information=["childProfileId"],
                    clarification_question=question,
                    final_response=question,
                    updated_context=conv_ctx,
                )

            orch_res = await self._orchestrator.start_task(
                plan=agent_res.execution_plan,
                user_context=effective_user_ctx,
                request_id=request.request_id,
                conversation_id=request.conversation_id,
                voice_session_id=request.voice_session_id,
                task_id=agent_res.task_id,
            )
            self._record_turn_context(conv_key, conv_ctx, orch_res, resolved_child_id, resolved_child_name)
            return self._from_orchestrator(orch_res, conv_ctx)

        # Follow-up question grounded in last retrieved report (e.g. "What was his most common mood?")
        grounded_reply = self._answer_from_last_report(request.input_text, conv_ctx)
        if grounded_reply is not None:
            return WorkerTurnResponse(
                request_id=request.request_id,
                task_id=agent_res.task_id,
                task_status=OrchestratorTaskStatus.COMPLETED.value,
                handled_by_worker=True,
                final_response=grounded_reply,
                updated_context=conv_ctx,
            )

        return WorkerTurnResponse(
            request_id=request.request_id,
            task_id=agent_res.task_id,
            task_status=OrchestratorTaskStatus.COMPLETED.value,
            handled_by_worker=False,
            final_response=agent_res.final_response,
            errors=agent_res.errors,
            updated_context=conv_ctx,
        )

    async def resume_information(
        self,
        task_id: str,
        user_context: AuthenticatedUserContext,
        provided_params: dict[str, Any],
    ) -> WorkerTurnResponse:
        orch_res = await self._orchestrator.resume_with_information(task_id, user_context, provided_params)
        return self._from_orchestrator(orch_res)

    async def resume_approval(
        self,
        task_id: str,
        user_context: AuthenticatedUserContext,
        decision: ApprovalDecision,
    ) -> WorkerTurnResponse:
        orch_res = await self._orchestrator.resume_with_approval(task_id, user_context, decision)
        return self._from_orchestrator(orch_res)

    async def cancel_task(
        self,
        task_id: str,
        user_context: AuthenticatedUserContext,
    ) -> WorkerTurnResponse:
        orch_res = await self._orchestrator.cancel_task(task_id, user_context)
        return self._from_orchestrator(orch_res)

    @staticmethod
    def _infer_capability_from_intent(intent: Any) -> str | None:
        if intent is None:
            return None
        from apps.agent.worker.planner import _INTENT_TO_CAPABILITIES
        cands = _INTENT_TO_CAPABILITIES.get((intent.intent_type, intent.operation), [])
        return cands[0] if cands else None

    @staticmethod
    def _format_child_clarification(
        missing: list[str],
        linked: list[LinkedChildContext],
        default_question: str | None,
    ) -> str:
        if linked and (not missing or any(m in ("childProfileId", "childName", "child") for m in missing)):
            names = ", ".join(c.child_name for c in linked)
            return f"Which child would you like me to look up ({names})?"
        return default_question or "Which child would you like me to look up?"

    @staticmethod
    def _answer_from_last_report(input_text: str, conv_ctx: ConversationContextModel) -> str | None:
        report = conv_ctx.last_report
        if report is None:
            return None
        lower = (input_text or "").lower()
        data = report.data or {}
        child = report.child_name or conv_ctx.active_child_name or "your child"

        if any(k in lower for k in ("common mood", "most mood", "mood", "feeling")):
            most_common = data.get("mostCommonMood")
            counts = data.get("moodCounts")
            if most_common:
                count_str = ""
                if isinstance(counts, dict) and most_common in counts:
                    count_str = f" ({counts[most_common]} check-in(s))"
                return f"Based on {child}'s retrieved report, the most common mood was {most_common}{count_str}."
            if data.get("resultState") in ("NoData", "NotGenerated"):
                return f"There is no mood check-in data recorded in {child}'s retrieved report yet."

        if any(k in lower for k in ("weekly report", "in the report", "tell me more", "what is in", "summary")):
            if report.summary:
                return f"From {child}'s retrieved report: {report.summary}"
        return None

    def _record_turn_context(
        self,
        conv_key: str,
        ctx: ConversationContextModel,
        res: TaskExecutionResult,
        resolved_child_id: int | None,
        resolved_child_name: str | None,
    ) -> None:
        if resolved_child_id is not None:
            ctx.active_child_profile_id = resolved_child_id
        if resolved_child_name:
            ctx.active_child_name = resolved_child_name
        ctx.pending_clarification = None

        for step_res in res.step_results.values():
            if not step_res.success:
                continue
            ctx.last_capability_id = step_res.capability_id
            data = step_res.result_data if isinstance(step_res.result_data, dict) else {}
            rk = data.get("routeKey") or _CAPABILITY_TO_ROUTE_KEY.get(step_res.capability_id)
            if isinstance(rk, str) and rk:
                ctx.last_route_key = rk
            if step_res.capability_id in (
                "insights.get_weekly",
                "insights.get_daily_summary",
                "reports.get_latest",
                "assessment.get_history",
                "mood.get_trends",
            ):
                cid = data.get("childProfileId") or ctx.active_child_profile_id or 0
                cname = data.get("childName") or ctx.active_child_name or ""
                if isinstance(cid, int) and cid > 0:
                    ctx.active_child_profile_id = cid
                if isinstance(cname, str) and cname:
                    ctx.active_child_name = cname
                ctx.last_report = LastReportContext(
                    resource_type=step_res.capability_id,
                    child_profile_id=int(cid) if isinstance(cid, int) else 0,
                    child_name=str(cname),
                    period_start=str(data.get("weekStartDate") or data.get("reportDate") or "") or None,
                    period_end=str(data.get("weekEndDate") or "") or None,
                    route_key=str(rk) if rk else None,
                    summary=step_res.summary or str(data.get("summary") or ""),
                    data=dict(data),
                    retrieved_at_utc=str(data.get("retrievedAtUtc") or "") or None,
                )

        self._conv_context[conv_key] = ctx

    @staticmethod
    def _from_orchestrator(
        res: TaskExecutionResult,
        conv_ctx: ConversationContextModel | None = None,
    ) -> WorkerTurnResponse:
        nav_route: str | None = None
        summaries: list[str] = []
        for step_res in res.step_results.values():
            if step_res.success and step_res.summary:
                summaries.append(step_res.summary)
            if step_res.success and isinstance(step_res.result_data, dict):
                route = step_res.result_data.get("route")
                if isinstance(route, str) and _is_approved_nav_route(route):
                    nav_route = route

        final_text = res.final_response
        if res.task_status == OrchestratorTaskStatus.COMPLETED and summaries:
            final_text = " ".join(summaries)

        return WorkerTurnResponse(
            request_id=res.request_id,
            task_id=res.task_id,
            task_status=res.task_status.value,
            handled_by_worker=True,
            requires_information=res.task_status == OrchestratorTaskStatus.AWAITING_INFORMATION,
            missing_information=res.missing_information,
            clarification_question=res.final_response if res.task_status == OrchestratorTaskStatus.AWAITING_INFORMATION else None,
            requires_approval=res.task_status == OrchestratorTaskStatus.AWAITING_APPROVAL,
            approval_request=res.approval_request,
            progress_events=res.progress_events,
            step_results=res.step_results,
            navigation_route=nav_route,
            final_response=final_text,
            errors=res.errors,
            updated_context=conv_ctx,
        )
