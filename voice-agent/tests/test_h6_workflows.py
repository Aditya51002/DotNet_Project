"""H6 tests for multi-step workflows, bounded retries, recovery, safety interruption, and context planning."""

import pytest

from apps.agent.capabilities import (
    CapabilityErrorCode,
    CapabilityRequest,
    CapabilityResult,
    CapabilityStatus,
)
from apps.agent.language import Language
from apps.agent.mindcare_assistant import MindCareAssistant
from apps.agent.mindcare_client import MindCareMemoryItem, MindCareSessionContext
from apps.agent.planner import ContextAwarePlanner
from apps.agent.workflows import (
    WorkflowEngine,
    WorkflowLimits,
    WorkflowState,
    WorkflowStep,
)
from packages.core.config import Settings


class SequenceOrchestrator:
    """Mock orchestrator returning preconfigured CapabilityResult sequences per capability."""

    def __init__(self, responses: dict[str, list[CapabilityResult]]) -> None:
        self._responses = responses
        self.calls: list[CapabilityRequest] = []

    async def dispatch(self, request: CapabilityRequest) -> CapabilityResult:
        self.calls.append(request)
        queue = self._responses.get(request.capability)
        if queue:
            return queue.pop(0)
        return CapabilityResult(
            request_id=request.request_id,
            correlation_id=request.correlation_id,
            capability=request.capability,
            status=CapabilityStatus.COMPLETED,
            spoken_summary=f"Completed {request.capability}.",
            data={"capabilityId": request.capability},
        )


class FakeWorkflowApi:
    def __init__(self) -> None:
        self.saved: dict[str, dict] = {}

    async def save_workflow_state(
        self,
        workflow_id: str,
        session_id: str,
        workflow_type: str,
        state: str,
        current_step_index: int,
        steps: list[dict],
        correlation_id: str,
        child_profile_id: int | None = None,
    ) -> dict:
        row = {
            "workflowId": workflow_id,
            "sessionId": session_id,
            "workflowType": workflow_type,
            "state": state,
            "currentStepIndex": current_step_index,
            "stepsJson": __import__("json").dumps(steps),
            "correlationId": correlation_id,
            "childProfileId": child_profile_id,
            "buddyMode": "ChildBuddy",
            "userId": "child-1",
        }
        self.saved[workflow_id] = row
        return row

    async def get_session_workflows(self, session_id: str) -> list[dict]:
        return [
            r
            for r in self.saved.values()
            if r["sessionId"] == session_id and r["state"] in ("PAUSED", "WAITING_FOR_INPUT", "WAITING_FOR_CONFIRMATION")
        ]


def _make_settings() -> Settings:
    return Settings(
        google_api_key="test-key",
        livekit_url="ws://localhost:7880",
        livekit_api_key="devkey",
        livekit_api_secret="secret",
        mindcare_allowed_agent_modes="child_buddy,parent_buddy",
    )


@pytest.mark.asyncio
async def test_workflow_sequencing_optional_skip_and_completion() -> None:
    orch = SequenceOrchestrator({})
    api = FakeWorkflowApi()
    engine = WorkflowEngine(orch, api_client=api)

    res1 = await engine.start_workflow(
        workflow_type="calm_relax_routine",
        user_id="child-1",
        mode="child_buddy",
        session_id="sess-1",
        child_profile_id=1,
    )
    assert res1.state == WorkflowState.WAITING_FOR_INPUT
    assert res1.current_step_index == 1

    # Skip optional mood step
    res2 = await engine.handle_user_input(res1.workflow_id, "skip", skip=True)
    assert res2.state == WorkflowState.WAITING_FOR_INPUT
    assert res2.current_step_index == 2

    # Run optional journal.draft step
    res3 = await engine.handle_user_input(res1.workflow_id, "yes", confirmed=True)
    assert res3.state == WorkflowState.COMPLETED
    assert engine.metrics.workflows_completed == 1
    assert res1.workflow_id in api.saved


@pytest.mark.asyncio
async def test_workflow_retries_transient_errors_only_and_never_retries_rejected() -> None:
    orch = SequenceOrchestrator(
        {
            "breathing.start": [
                CapabilityResult(
                    request_id="r1",
                    capability="breathing.start",
                    status=CapabilityStatus.UNAVAILABLE,
                    error_code=CapabilityErrorCode.HANDLER_UNAVAILABLE,
                    spoken_summary="temporary outage",
                ),
                CapabilityResult(
                    request_id="r2",
                    capability="breathing.start",
                    status=CapabilityStatus.COMPLETED,
                    spoken_summary="Breathing started after retry.",
                ),
            ]
        }
    )
    engine = WorkflowEngine(orch, limits=WorkflowLimits(base_retry_delay_seconds=0.001))
    res = await engine.start_workflow("calm_relax_routine", "child-1", "child_buddy", "sess-retry")
    assert res.current_step_index == 1
    assert engine.metrics.retries == 1

    # Rejected capability must NOT retry
    orch_rej = SequenceOrchestrator(
        {
            "breathing.start": [
                CapabilityResult(
                    request_id="r3",
                    capability="breathing.start",
                    status=CapabilityStatus.REJECTED,
                    error_code=CapabilityErrorCode.UNAUTHORIZED,
                    spoken_summary="Denied",
                )
            ]
        }
    )
    engine_rej = WorkflowEngine(orch_rej, limits=WorkflowLimits(base_retry_delay_seconds=0.001))
    res_rej = await engine_rej.start_workflow("calm_relax_routine", "child-1", "child_buddy", "sess-rej")
    assert res_rej.state == WorkflowState.FAILED
    assert engine_rej.metrics.retries == 0


@pytest.mark.asyncio
async def test_workflow_limits_expiration_and_recovery() -> None:
    orch = SequenceOrchestrator({})
    api = FakeWorkflowApi()
    engine1 = WorkflowEngine(orch, api_client=api, limits=WorkflowLimits(max_concurrent_per_user=1))

    r1 = await engine1.start_workflow("calm_relax_routine", "child-1", "child_buddy", "sess-rec")
    assert r1.state == WorkflowState.WAITING_FOR_INPUT

    # Exceeding max concurrent workflows per user is blocked
    r2 = await engine1.start_workflow("daily_wellbeing_routine", "child-1", "child_buddy", "sess-rec-2")
    assert r2.state == WorkflowState.FAILED

    # Pause on disconnect and recover in a fresh engine instance
    await engine1.pause_session("sess-rec")
    engine2 = WorkflowEngine(orch, api_client=api)
    recovered = await engine2.recover_session("sess-rec")
    assert len(recovered) == 1
    assert recovered[0].workflow_id == r1.workflow_id
    assert recovered[0].state == WorkflowState.PAUSED


@pytest.mark.asyncio
async def test_safety_interrupts_active_workflow_in_assistant() -> None:
    orch = SequenceOrchestrator({})
    assistant = MindCareAssistant(
        settings=_make_settings(),
        mode="child_buddy",
        user_id="child-1",
        session_id="sess-safe",
        child_profile_id=1,
        orchestrator=orch,
    )

    started = await assistant.evaluate_capability("I'm stressed and want to feel better")
    assert started.requires_capability is True
    assert assistant._workflow_engine.get_active_for_session("sess-safe") is not None

    crisis = await assistant.evaluate_capability("I want to hurt myself")
    assert crisis.requires_capability is True
    assert "112" in (crisis.conversational_reply or "")
    assert assistant._workflow_engine.get_active_for_session("sess-safe") is None


def test_context_aware_planner_respects_role_isolation() -> None:
    planner = ContextAwarePlanner()
    ctx = MindCareSessionContext(
        session_id="s1",
        role="child_buddy",
        user_id="c1",
        memories=[MindCareMemoryItem(category="ActivityPreference", key="pref", value="Breathing exercises")],
    )
    child_plan = planner.plan(
        "I'm stressed and want to feel better",
        mode="child_buddy",
        language=Language.ENGLISH,
        session_context=ctx,
    )
    assert child_plan.selected_type == "workflow"
    assert child_plan.selected_name == "calm_relax_routine"
    assert "memory:preferred_activity" in child_plan.context_signals_used

    parent_plan = planner.plan(
        "I'm stressed and want to feel better",
        mode="parent_buddy",
        language=Language.ENGLISH,
        session_context=ctx,
    )
    assert parent_plan.selected_type == "conversation"
    assert parent_plan.reason_code == "PARENT_MODE_ISOLATION"
