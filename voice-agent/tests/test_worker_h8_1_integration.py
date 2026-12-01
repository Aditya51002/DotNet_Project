"""H8.1 Integration & Regression Tests: Routing, Evidence Grounding, Auth & Voice Continuity."""

from types import SimpleNamespace
from typing import Any
from unittest.mock import AsyncMock, MagicMock

import pytest

from apps.agent.main import parse_mindcare_dispatch_metadata
from apps.agent.mindcare_assistant import MindCareAssistant
from apps.agent.worker.agent import MainAIAgent
from apps.agent.worker.capability_client import HttpCapabilityClient
from apps.agent.worker.capability_executor import CapabilityExecutor, HttpCapabilityExecutor
from apps.agent.worker.errors import ModelOutputValidationError
from apps.agent.worker.evidence import EvidenceResponseGenerator, _extract_llm_text
from apps.agent.worker.intent_classifier import IntentClassifier
from apps.agent.worker.orchestrator_schemas import CapabilityExecutionResult, ErrorCategory
from apps.agent.worker.runtime import WorkerRuntimeService
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    CapabilitySpec,
    IntentResult,
    IntentType,
    LastReportContext,
    LinkedChildContext,
    MainAgentRequest,
    RoutingCategory,
    RoutingStatus,
)
from apps.agent.worker.workflow_persistence import HttpWorkflowStateStore, InMemoryWorkflowStateStore
from packages.core.config import Settings


class _MockIntentRunnable:
    async def ainvoke(self, data: dict[str, Any]) -> IntentResult:
        txt = (data.get("input_text") or "").lower()
        if "fail_classifier" in txt:
            raise ModelOutputValidationError("Simulated classifier outage")
        if "weekly insight" in txt or "weekly report" in txt:
            return IntentResult(
                intent_type=IntentType.INSIGHTS,
                operation="get_weekly",
                target="insights",
                parameters={"childName": "Shreyansh"} if "shreyansh" in txt else {},
                is_action_oriented=True,
            )
        if "take me" in txt or "open" in txt:
            return IntentResult(
                intent_type=IntentType.NAVIGATION,
                operation="open_page",
                target="navigation",
                parameters={"routeKey": "that_page"},
                is_action_oriented=True,
            )
        if "assessment history" in txt:
            return IntentResult(
                intent_type=IntentType.ASSESSMENT,
                operation="get_history",
                target="assessment",
                is_action_oriented=True,
            )
        return IntentResult(
            intent_type=IntentType.CONVERSATION,
            operation="chat",
            target="buddy",
            is_action_oriented=False,
        )


class _FakeCapClient:
    async def discover_capabilities(self, user_context, intent, page_context=None, session_id=None):
        return [
            CapabilitySpec(
                capability_id="insights.get_weekly",
                name="Weekly Insights",
                allowed_roles=["Parent"],
                allowed_parameters=["childProfileId", "childName", "weekStart"],
            ),
            CapabilitySpec(
                capability_id="assessment.get_history",
                name="Assessment History",
                allowed_roles=["Parent", "Child"],
                allowed_parameters=["childProfileId", "childName", "limit"],
            ),
            CapabilitySpec(
                capability_id="navigation.open_page",
                name="Open Page",
                allowed_roles=["Parent", "Child"],
                required_parameters=["routeKey"],
                allowed_parameters=["routeKey", "childProfileId", "childName"],
            ),
        ]


class _FakeExecutor(CapabilityExecutor):
    def __init__(self, result_state: str = "Success") -> None:
        self.result_state = result_state
        self.last_ctx: dict[str, Any] | None = None

    async def execute(self, capability_id: str, parameters: dict[str, Any], execution_context: dict[str, Any]) -> CapabilityExecutionResult:
        self.last_ctx = execution_context
        if capability_id == "insights.get_weekly":
            if self.result_state == "NoData":
                return CapabilityExecutionResult(
                    execution_id="ex-1",
                    capability_id=capability_id,
                    success=True,
                    result_data={
                        "resultState": "NoData",
                        "childProfileId": 1,
                        "childName": "Shreyansh",
                        "periodStart": "2026-11-23",
                        "periodEnd": "2026-11-29",
                        "hasData": False,
                        "routeKey": "parent_weekly_insights",
                        "source": "WeeklyInsightService",
                    },
                    summary="No mood check-ins or journal entries were recorded for Shreyansh yet.",
                )
            if self.result_state == "NotGenerated":
                return CapabilityExecutionResult(
                    execution_id="ex-1b",
                    capability_id=capability_id,
                    success=True,
                    result_data={
                        "resultState": "NotGenerated",
                        "childProfileId": 1,
                        "childName": "Shreyansh",
                        "hasData": False,
                        "routeKey": "parent_weekly_insights",
                        "source": "WeeklyInsightService",
                    },
                    summary="Weekly insights report has not been generated for Shreyansh yet.",
                )
            return CapabilityExecutionResult(
                execution_id="ex-2",
                capability_id=capability_id,
                success=True,
                result_data={
                    "contractVersion": "2.0",
                    "resultState": "Success",
                    "childProfileId": 1,
                    "childName": "Shreyansh",
                    "reportId": 42,
                    "periodStart": "2026-11-23",
                    "periodEnd": "2026-11-29",
                    "weekStartDate": "2026-11-23",
                    "weekEndDate": "2026-11-29",
                    "hasData": True,
                    "totalMoodCheckIns": 5,
                    "totalJournalEntries": 3,
                    "mostCommonMood": "Calm",
                    "moodCounts": {"Calm": 3, "Happy": 2},
                    "observations": ["Shreyansh logged Calm moods mid-week and 3 journals."],
                    "areasForSupport": ["Encourage evening wind-down before school days."],
                    "recommendations": [{"activity": "Box Breathing", "reason": "Supports calm focus"}],
                    "findings": [{"title": "Mood stability", "observation": "5 mood check-ins completed."}],
                    "previousWeekComparison": {
                        "previousWeekStart": "2026-11-16",
                        "previousWeekEnd": "2026-11-22",
                        "previousTotalMoodCheckIns": 2,
                        "moodCheckInDelta": 3,
                        "previousTotalJournalEntries": 1,
                        "previousMostCommonMood": "Happy",
                    },
                    "routeKey": "parent_weekly_insights",
                    "retrievedAtUtc": "2026-11-30T10:00:00Z",
                    "source": "WeeklyInsightService",
                    "summary": "Shreyansh had a calm, engaged week with 5 check-ins.",
                },
                summary="Retrieved Shreyansh's weekly insights.",
            )
        if capability_id == "navigation.open_page":
            cid = parameters.get("childProfileId") or 1
            return CapabilityExecutionResult(
                execution_id="ex-nav",
                capability_id=capability_id,
                success=True,
                result_data={
                    "route": f"/Parent/WeeklyInsights?childId={cid}",
                    "page": "parent_weekly_insights",
                    "childProfileId": cid,
                },
                summary="Opening weekly insights.",
            )
        return CapabilityExecutionResult(
            execution_id="ex-other",
            capability_id=capability_id,
            success=False,
            error_code="NOT_FOUND",
            error_message="Unknown",
            error_category=ErrorCategory.CAPABILITY_EXECUTION_FAILURE,
        )


def _parent_user(execution_token: str = "exec-tok-1") -> AuthenticatedUserContext:
    return AuthenticatedUserContext(
        user_id="parent-1",
        user_role="Parent",
        authorized_child_ids=[1, 2],
        linked_children=[
            LinkedChildContext(child_profile_id=1, child_name="Shreyansh"),
            LinkedChildContext(child_profile_id=2, child_name="Aarav"),
        ],
        execution_token=execution_token,
    )


def test_h8_1_extract_llm_text_handles_thinking_content_blocks() -> None:
    blocks = [
        {"type": "thinking", "thinking": "internal"},
        {"type": "text", "text": "Shreyansh completed 5 check-ins.", "extras": {"signature": "abc"}},
    ]
    assert _extract_llm_text(blocks) == "Shreyansh completed 5 check-ins."
    assert _extract_llm_text("Plain reply") == "Plain reply"


def test_h8_1_dispatch_metadata_extracts_authoritative_conversation_id() -> None:
    settings = Settings(mindcare_allowed_agent_modes="child_buddy,parent_buddy")
    meta = '{"mode":"parent_buddy","session_id":"vs-1","user_id":"u-1","child_profile_id":1,"conversation_id":"pconv-abc"}'
    mode, sid, uid, cid, conv_id = parse_mindcare_dispatch_metadata(meta, settings)
    assert (mode, sid, uid, cid, conv_id) == ("parent_buddy", "vs-1", "u-1", 1, "pconv-abc")

    # Rejects "default"
    _, _, _, _, bad_conv = parse_mindcare_dispatch_metadata('{"conversation_id":"default"}', settings)
    assert bad_conv is None


@pytest.mark.asyncio
async def test_h8_1_never_uses_default_conversation_id() -> None:
    runtime = WorkerRuntimeService(
        capability_client=_FakeCapClient(),
        executor=_FakeExecutor(),
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(IntentClassifier(_MockIntentRunnable()), _FakeCapClient()),
    )
    res = await runtime.handle_turn(
        MainAgentRequest(
            request_id="req-nodefault",
            input_text="Hello Nidhi",
            input_source="voice",
            conversation_id="default",
            voice_session_id="sess-99",
            user_context=_parent_user(),
        )
    )
    assert res.updated_context is not None
    assert res.updated_context.conversation_id != "default"
    assert res.updated_context.conversation_id.startswith("vconv-sess-99")
    assert res.routing_category == RoutingCategory.ORDINARY_CONVERSATION
    assert res.handled_by_worker is False


@pytest.mark.asyncio
async def test_h8_1_routing_blocks_silent_fallback_on_application_failures() -> None:
    runtime = WorkerRuntimeService(
        capability_client=_FakeCapClient(),
        executor=_FakeExecutor(),
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(IntentClassifier(_MockIntentRunnable()), _FakeCapClient()),
    )
    # Force classifier failure while input asks for weekly insights
    res = await runtime.handle_turn(
        MainAgentRequest(
            request_id="req-failapp",
            input_text="Fetch weekly insights of Shreyansh fail_classifier",
            input_source="chat",
            conversation_id="pconv-1",
            user_context=_parent_user(),
        )
    )
    assert res.handled_by_worker is True
    assert res.routing_category == RoutingCategory.APPLICATION_SPECIFIC
    assert res.routing_status == RoutingStatus.EXECUTION_FAILED
    assert res.task_status == "failed"


@pytest.mark.asyncio
async def test_h8_1_evidence_grounding_validates_gemini_and_rejects_hallucinations() -> None:
    async def hallucinating_gemini(_inputs: dict[str, Any]) -> str:
        # 99 check-ins is NOT in the evidence (which has 5) -> validator must reject!
        return "Shreyansh completed 99 mood check-ins and was mostly Angry."

    gen_bad = EvidenceResponseGenerator(llm_fn=hallucinating_gemini)
    executor = _FakeExecutor(result_state="Success")
    runtime = WorkerRuntimeService(
        capability_client=_FakeCapClient(),
        executor=executor,
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(IntentClassifier(_MockIntentRunnable()), _FakeCapClient()),
        evidence_generator=gen_bad,
    )

    r1 = await runtime.handle_turn(
        MainAgentRequest(
            request_id="req-ev1",
            input_text="Fetch weekly insights of Shreyansh.",
            input_source="chat",
            conversation_id="pconv-ev1",
            user_context=_parent_user(),
        )
    )
    assert r1.handled_by_worker is True
    assert r1.routing_status == RoutingStatus.EXECUTED
    assert len(r1.evidence_used) == 1
    assert r1.evidence_used[0].report_id == 42
    # Hallucinated "99" must NEVER survive validation!
    assert "99" not in r1.final_response
    assert executor.last_ctx is not None
    assert executor.last_ctx["execution_token"] == "exec-tok-1"

    # Now test grounded follow-up queries with valid Gemini mock
    async def faithful_gemini(inputs: dict[str, Any]) -> str:
        q = inputs["question"].lower()
        if "most common mood" in q:
            return "Shreyansh's most common mood was Calm with 3 check-ins out of 5 total."
        return "Shreyansh had 5 check-ins, compared to 2 previously."

    runtime_good = WorkerRuntimeService(
        capability_client=_FakeCapClient(),
        executor=executor,
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(IntentClassifier(_MockIntentRunnable()), _FakeCapClient()),
        evidence_generator=EvidenceResponseGenerator(llm_fn=faithful_gemini),
    )

    for q, expected in [
        ("What was his most common mood?", "Calm"),
        ("What changed compared to the previous week?", "2"),
        ("How many mood check-ins did he complete?", "5"),
        ("What are the important findings?", "5"),
        ("Tell me more about his report.", "2"),
        ("What should I discuss with him?", "Box Breathing"),
    ]:
        # Follow-up using deterministic generator directly on saved context when needed
        if q == "What should I discuss with him?":
            r = await runtime.handle_turn(
                MainAgentRequest(
                    request_id="req-fu",
                    input_text=q,
                    input_source="chat",
                    conversation_id="pconv-ev1",
                    user_context=_parent_user().model_copy(
                        update={"conversation_context": r1.updated_context}
                    ),
                )
            )
        else:
            r = await runtime_good.handle_turn(
                MainAgentRequest(
                    request_id="req-fu",
                    input_text=q,
                    input_source="chat",
                    conversation_id="pconv-ev1",
                    user_context=_parent_user().model_copy(
                        update={"conversation_context": r1.updated_context}
                    ),
                )
            )
        assert r.handled_by_worker is True
        assert expected.lower() in r.final_response.lower()


@pytest.mark.asyncio
async def test_h8_1_nodata_and_not_generated_never_invoke_gemini() -> None:
    called = False

    async def should_not_be_called(_inputs: dict[str, Any]) -> str:
        nonlocal called
        called = True
        return "Fabricated report"

    gen = EvidenceResponseGenerator(llm_fn=should_not_be_called)
    for state, phrase in [("NoData", "no"), ("NotGenerated", "not been generated")]:
        runtime = WorkerRuntimeService(
            capability_client=_FakeCapClient(),
            executor=_FakeExecutor(result_state=state),
            state_store=InMemoryWorkflowStateStore(),
            main_agent=MainAIAgent(IntentClassifier(_MockIntentRunnable()), _FakeCapClient()),
            evidence_generator=gen,
        )
        res = await runtime.handle_turn(
            MainAgentRequest(
                request_id=f"req-{state}",
                input_text="Fetch weekly insights of Shreyansh.",
                input_source="voice",
                conversation_id="pconv-empty",
                user_context=_parent_user(),
            )
        )
        assert called is False
        assert phrase in res.final_response.lower()


@pytest.mark.asyncio
async def test_h8_1_voice_assistant_emits_structured_navigation_and_shared_conv_id() -> None:
    runtime = WorkerRuntimeService(
        capability_client=_FakeCapClient(),
        executor=_FakeExecutor(),
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(IntentClassifier(_MockIntentRunnable()), _FakeCapClient()),
    )
    nav_events: list[dict[str, Any]] = []
    assistant = MindCareAssistant(
        settings=Settings(mindcare_allowed_agent_modes="child_buddy,parent_buddy"),
        mode="parent_buddy",
        user_id="parent-1",
        session_id="vs-1",
        worker_runtime=runtime,
        conversation_id="pconv-shared-42",
        on_navigation_event=nav_events.append,
    )
    assistant._linked_children = [LinkedChildContext(child_profile_id=1, child_name="Shreyansh")]

    d1 = await assistant.evaluate_capability("Fetch weekly insights of Shreyansh.")
    assert d1.requires_capability is True
    assert assistant._conversation_id == "pconv-shared-42"

    d2 = await assistant.evaluate_capability("Take me to that report.")
    assert d2.requires_capability is True
    assert len(nav_events) == 1
    assert nav_events[0]["route"] == "/Parent/WeeklyInsights?childId=1"
    assert nav_events[0]["conversationId"] == "pconv-shared-42"
    assert nav_events[0]["requiresConfirmation"] is True
    assert "opening" in (d2.conversational_reply or "").lower()


@pytest.mark.asyncio
async def test_h8_1_http_clients_send_execution_token_and_steps_json(monkeypatch: pytest.MonkeyPatch) -> None:
    captured: list[tuple[str, str, dict[str, str], Any]] = []

    class _FakeHttpClient:
        def __init__(self, *args, **kwargs) -> None:
            pass

        async def __aenter__(self):
            return self

        async def __aexit__(self, *args):
            return False

        async def get(self, url: str, headers: dict[str, str] | None = None, params: dict[str, Any] | None = None):
            captured.append(("GET", url, dict(headers or {}), dict(params or {})))
            req_mock = MagicMock()
            req_mock.status_code = 200
            req_mock.raise_for_status = lambda: None
            req_mock.json = lambda: []
            return req_mock

        async def post(self, url: str, headers: dict[str, str] | None = None, json: Any = None):
            captured.append(("POST", url, dict(headers or {}), json))
            req_mock = MagicMock()
            req_mock.status_code = 200
            req_mock.is_success = True
            req_mock.content = b"{}"
            req_mock.raise_for_status = lambda: None
            req_mock.json = lambda: {"status": "Succeeded", "executionId": "ex-http"}
            return req_mock

    monkeypatch.setattr("httpx.AsyncClient", _FakeHttpClient)

    cap_client = HttpCapabilityClient("http://localhost:5000", service_token="svc-secret")
    await cap_client.discover_capabilities(_parent_user("tok-cap"), IntentResult())
    assert captured[-1][2]["X-MindCare-Execution-Token"] == "tok-cap"

    exec_client = HttpCapabilityExecutor("http://localhost:5000", service_token="svc-secret")
    await exec_client.execute("insights.get_weekly", {}, {"task_id": "t1", "step_id": "s1", "execution_token": "tok-exec"})
    assert captured[-1][2]["X-MindCare-Execution-Token"] == "tok-exec"

    wf_store = HttpWorkflowStateStore("http://localhost:5000", service_token="svc-secret")
    await wf_store.save_checkpoint(
        "wf-1",
        "parent-1",
        {"conversation_id": "pconv-1", "task_status": "running", "execution_token": "tok-wf"},
    )
    assert "stepsJson" in captured[-1][3]
    assert "stateJson" not in captured[-1][3]
    assert captured[-1][2]["X-MindCare-Execution-Token"] == "tok-wf"
