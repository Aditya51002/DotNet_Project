"""Tests for H1 Main AI capability reasoning & Worker Orchestrator contract."""

import pytest
from livekit.agents import ModelSettings, llm
from pydantic import ValidationError

from apps.agent.capabilities import CapabilityRequest, CapabilityStatus
from apps.agent.language import Language
from apps.agent.mindcare_assistant import MindCareAssistant
from apps.agent.orchestrator import StubWorkerOrchestrator
from packages.core.config import Settings


def h1_settings() -> Settings:
    return Settings(
        _env_file=None,
        livekit_url="ws://127.0.0.1:7880",
        livekit_api_key="devkey",
        livekit_api_secret="secret-secret-secret-secret-secret",
        sarvam_api_key="test",
        gemini_api_key="test",
    )


def test_capability_request_enforces_role_isolation_and_param_limits():
    # Child cannot request parent-only capability
    with pytest.raises(ValidationError, match="not permitted"):
        CapabilityRequest(
            session_id="s1",
            mode="child_buddy",
            user_id="c1",
            capability="get_child_wellbeing_summary",
            parameters={"child_profile_id": 1},
        )

    # Parent cannot request child-only capability
    with pytest.raises(ValidationError, match="not permitted"):
        CapabilityRequest(
            session_id="s2",
            mode="parent_buddy",
            user_id="p1",
            capability="log_mood_checkin",
            parameters={"mood": "Happy"},
        )

    # Support request automatically sets requires_confirmation=True
    req = CapabilityRequest(
        session_id="s1",
        mode="child_buddy",
        user_id="c1",
        capability="create_support_request",
        parameters={"reason": "Need help"},
    )
    assert req.requires_confirmation is True


async def test_stub_orchestrator_validates_params_and_confirmation():
    orch = StubWorkerOrchestrator()

    # Missing mood -> needs_clarification
    missing_req = CapabilityRequest(
        session_id="s1",
        mode="child_buddy",
        user_id="c1",
        capability="log_mood_checkin",
        parameters={},
    )
    res1 = await orch.dispatch(missing_req)
    assert res1.status == CapabilityStatus.NEEDS_CLARIFICATION
    assert "mood" in res1.missing_parameters
    assert res1.clarification_question

    # Unconfirmed support request -> needs_confirmation
    confirm_req = CapabilityRequest(
        session_id="s1",
        mode="child_buddy",
        user_id="c1",
        capability="create_support_request",
        parameters={"reason": "Need to talk"},
        confirmed_by_user=False,
    )
    res2 = await orch.dispatch(confirm_req)
    assert res2.status == CapabilityStatus.NEEDS_CONFIRMATION
    assert res2.confirmation_prompt

    # Valid confirmed request -> H1 unavailable stub with validated params
    valid_req = CapabilityRequest(
        session_id="s1",
        mode="child_buddy",
        user_id="c1",
        capability="log_mood_checkin",
        parameters={"mood": "Happy"},
    )
    res3 = await orch.dispatch(valid_req)
    assert res3.status == CapabilityStatus.UNAVAILABLE
    assert res3.data["validated_parameters"] == {"mood": "Happy"}


async def test_mindcare_assistant_routes_capabilities_clarifications_and_safety():
    assistant = MindCareAssistant(
        h1_settings(),
        mode="child_buddy",
        user_id="c1",
        session_id="s1",
        child_profile_id=5,
        orchestrator=StubWorkerOrchestrator(),
    )

    # Normal conversation does not trigger capability
    normal = await assistant.evaluate_capability("I had a nice lunch with my friends today.")
    assert normal.requires_capability is False

    # Missing parameter triggers clarification in llm_node without hitting Gemini
    ctx = llm.ChatContext.empty()
    ctx.add_message(role="user", content=["Please log my mood"])
    chunks = [c async for c in assistant.llm_node(ctx, [], ModelSettings())]
    assert len(chunks) == 1 and chunks[0].id == "capability-orchestrator"
    assert "mood" in (chunks[0].delta.content or "").lower()

    # Support request triggers confirmation prompt
    ctx2 = llm.ChatContext.empty()
    ctx2.add_message(role="user", content=["I want to send a support request to my parent"])
    chunks2 = [c async for c in assistant.llm_node(ctx2, [], ModelSettings())]
    assert len(chunks2) == 1 and chunks2[0].id == "capability-orchestrator"
    assert "confirm" in (chunks2[0].delta.content or "").lower()

    # Immediate danger still overrides capability reasoning
    ctx3 = llm.ChatContext.empty()
    ctx3.add_message(role="user", content=["I want to hurt myself, log my mood"])
    chunks3 = [c async for c in assistant.llm_node(ctx3, [], ModelSettings())]
    assert len(chunks3) == 1 and chunks3[0].id == "safety-override"

    # Hinglish mood check-in works
    hinglish = await assistant.evaluate_capability("mera mood log karo, main bahut khush hoon")
    assert hinglish.requires_capability is True
    assert hinglish.capability_request is not None
    assert hinglish.capability_request.capability == "log_mood_checkin"
    assert hinglish.capability_request.parameters["mood"] == "Happy"
