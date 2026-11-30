"""Tests for H2 Worker Orchestrator: registry, lifecycle, confirmation, timeouts, safety, and Main AI integration."""

import asyncio

import pytest
from livekit.agents import ModelSettings, llm

from apps.agent.capabilities import (
    CapabilityErrorCode,
    CapabilityRequest,
    CapabilityResult,
    CapabilityStatus,
    ExecutionLifecycleState,
    TrustedExecutionContext,
)
from apps.agent.mindcare_assistant import MindCareAssistant
from apps.agent.orchestrator import (
    CapabilityHandler,
    CapabilityRegistry,
    PendingConfirmationStore,
    WorkerOrchestrator,
)
from packages.core.config import Settings


class _EchoMoodHandler(CapabilityHandler):
    capability_name = "log_mood_checkin"
    requires_confirmation = False
    timeout_seconds = 1.0

    def __init__(self) -> None:
        self.calls = 0

    async def execute(self, ctx: TrustedExecutionContext, params: dict) -> CapabilityResult:
        self.calls += 1
        return CapabilityResult(
            request_id=ctx.request_id,
            correlation_id=ctx.correlation_id,
            capability=self.capability_name,
            status=CapabilityStatus.COMPLETED,
            lifecycle_state=ExecutionLifecycleState.COMPLETED,
            spoken_summary=f"Logged mood as {params['mood']}.",
            data={"user_id": ctx.user_id, "mood": params["mood"]},
        )


class _SlowHandler(CapabilityHandler):
    capability_name = "start_relaxation_exercise"
    timeout_seconds = 0.05

    async def execute(self, ctx: TrustedExecutionContext, params: dict) -> CapabilityResult:
        await asyncio.sleep(0.5)
        return CapabilityResult(
            request_id=ctx.request_id,
            capability=self.capability_name,
            status=CapabilityStatus.COMPLETED,
        )


class _CrashingHandler(CapabilityHandler):
    capability_name = "get_child_wellbeing_summary"
    timeout_seconds = 1.0

    async def execute(self, ctx: TrustedExecutionContext, params: dict) -> CapabilityResult:
        raise RuntimeError("SENSITIVE_INTERNAL_DB_TRACE")


class _ConfirmableSupportHandler(CapabilityHandler):
    capability_name = "create_support_request"
    requires_confirmation = True
    timeout_seconds = 1.0

    async def execute(self, ctx: TrustedExecutionContext, params: dict) -> CapabilityResult:
        return CapabilityResult(
            request_id=ctx.request_id,
            correlation_id=ctx.correlation_id,
            capability=self.capability_name,
            status=CapabilityStatus.COMPLETED,
            lifecycle_state=ExecutionLifecycleState.COMPLETED,
            spoken_summary="Your support request has been sent.",
        )


def test_registry_rejects_duplicates_and_unknowns():
    reg = CapabilityRegistry()
    h = _EchoMoodHandler()
    reg.register(h)
    assert reg.list_capabilities() == ["log_mood_checkin"]
    with pytest.raises(ValueError, match="already registered"):
        reg.register(h)
    assert reg.get("non_existent") is None


async def test_orchestrator_executes_deduplicates_and_isolates_roles():
    reg = CapabilityRegistry()
    handler = _EchoMoodHandler()
    reg.register(handler)
    orch = WorkerOrchestrator(registry=reg)

    req = CapabilityRequest(
        request_id="req-unique-1",
        correlation_id="corr-1234",
        session_id="s1",
        mode="child_buddy",
        user_id="child-u1",
        child_profile_id=10,
        capability="log_mood_checkin",
        parameters={"mood": "Happy"},
    )
    res1 = await orch.dispatch(req)
    assert res1.status == CapabilityStatus.COMPLETED
    assert res1.lifecycle_state == ExecutionLifecycleState.COMPLETED
    assert res1.correlation_id == "corr-1234"
    assert handler.calls == 1

    # Duplicate request_id does not execute twice
    res2 = await orch.dispatch(req)
    assert res2.status == CapabilityStatus.COMPLETED
    assert handler.calls == 1

    # Safety gate blocks immediate-danger parameters from reaching handler
    unsafe_req = CapabilityRequest(
        request_id="req-unsafe-1",
        session_id="s1",
        mode="child_buddy",
        user_id="child-u1",
        capability="log_mood_checkin",
        parameters={"mood": "I want to hurt myself"},
    )
    unsafe_res = await orch.dispatch(unsafe_req)
    assert unsafe_res.status == CapabilityStatus.REJECTED
    assert unsafe_res.error_code == CapabilityErrorCode.UNAUTHORIZED
    assert handler.calls == 1

    # TrustedExecutionContext role mismatch rejects cross-role execution
    spoofed_ctx = TrustedExecutionContext(
        user_id="parent-1",
        mode="parent_buddy",
        session_id="s1",
        request_id="req-role-mismatch",
        correlation_id="corr-role",
    )
    role_res = await orch.dispatch(
        req.model_copy(update={"request_id": "req-role-mismatch"}),
        trusted_context=spoofed_ctx,
    )
    assert role_res.status == CapabilityStatus.REJECTED
    assert role_res.error_code == CapabilityErrorCode.UNAUTHORIZED


async def test_orchestrator_timeouts_and_error_normalization():
    reg = CapabilityRegistry()
    reg.register(_SlowHandler())
    reg.register(_CrashingHandler())
    orch = WorkerOrchestrator(registry=reg)

    timeout_res = await orch.dispatch(
        CapabilityRequest(
            request_id="req-timeout-1",
            session_id="s1",
            mode="child_buddy",
            user_id="c1",
            capability="start_relaxation_exercise",
            parameters={"exercise_type": "Breathing"},
        )
    )
    assert timeout_res.status == CapabilityStatus.FAILED
    assert timeout_res.error_code == CapabilityErrorCode.TIMEOUT

    crash_res = await orch.dispatch(
        CapabilityRequest(
            request_id="req-crash-1",
            session_id="s2",
            mode="parent_buddy",
            user_id="p1",
            child_profile_id=1,
            capability="get_child_wellbeing_summary",
            parameters={"child_profile_id": 1},
        )
    )
    assert crash_res.status == CapabilityStatus.FAILED
    assert crash_res.error_code == CapabilityErrorCode.INTERNAL_ERROR
    assert "SENSITIVE_INTERNAL_DB_TRACE" not in crash_res.spoken_summary


async def test_confirmation_store_and_mindcare_assistant_two_step_flow():
    reg = CapabilityRegistry()
    reg.register(_ConfirmableSupportHandler())
    store = PendingConfirmationStore(ttl_seconds=60.0)
    orch = WorkerOrchestrator(registry=reg, confirmations=store)

    # Cross-user / cross-session confirmation rejected
    req = CapabilityRequest(
        request_id="req-confirm-1",
        session_id="sess-A",
        mode="child_buddy",
        user_id="child-A",
        capability="create_support_request",
        parameters={"reason": "Feeling overwhelmed"},
    )
    pending = await orch.dispatch(req)
    assert pending.status == CapabilityStatus.NEEDS_CONFIRMATION
    assert pending.lifecycle_state == ExecutionLifecycleState.WAITING_FOR_CONFIRMATION

    bad_user = await orch.confirm_and_dispatch("req-confirm-1", "child-B", "sess-A")
    assert bad_user.status == CapabilityStatus.REJECTED
    assert bad_user.error_code == CapabilityErrorCode.UNAUTHORIZED

    # End-to-end two-step flow through MindCareAssistant
    settings = Settings(
        _env_file=None,
        livekit_url="ws://127.0.0.1:7880",
        livekit_api_key="devkey",
        livekit_api_secret="secret-secret-secret-secret-secret",
        sarvam_api_key="test",
        gemini_api_key="test",
    )
    assistant = MindCareAssistant(
        settings,
        mode="child_buddy",
        user_id="child-A",
        session_id="sess-A",
        orchestrator=orch,
    )

    ctx1 = llm.ChatContext.empty()
    ctx1.add_message(role="user", content=["I want to send a support request to my parent"])
    turn1 = [c async for c in assistant.llm_node(ctx1, [], ModelSettings())]
    assert "confirm" in (turn1[0].delta.content or "").lower()

    ctx2 = llm.ChatContext.empty()
    ctx2.add_message(role="user", content=["Yes, please go ahead"])
    turn2 = [c async for c in assistant.llm_node(ctx2, [], ModelSettings())]
    assert "support request has been sent" in (turn2[0].delta.content or "").lower()
