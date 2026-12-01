"""Deterministic tests for Phase H1: Python Main AI Agent (LangChain + LangGraph)."""

from typing import Any

import pytest

from apps.agent.worker.capability_client import CapabilityClient, UnavailableCapabilityClient
from apps.agent.worker.context_resolver import resolve_context
from apps.agent.worker.errors import UnauthorizedContextError
from apps.agent.worker.intent_classifier import IntentClassifier
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    CapabilitySpec,
    IntentResult,
    IntentType,
    MainAgentRequest,
    TaskStatus,
)
from apps.agent.worker.agent import MainAIAgent


class MockIntentRunnable:
    def __init__(self, handler) -> None:
        self._handler = handler

    async def ainvoke(self, input_data: dict[str, Any]) -> Any:
        return self._handler(input_data)


class MockCapabilityClient(CapabilityClient):
    def __init__(self, specs: list[CapabilitySpec]) -> None:
        self._specs = specs

    async def discover_capabilities(
        self,
        user_context: AuthenticatedUserContext,
        intent: IntentResult,
        page_context: dict[str, Any] | None = None,
    ) -> list[CapabilitySpec]:
        return [s for s in self._specs if user_context.user_role in s.allowed_roles]


def _default_specs() -> list[CapabilitySpec]:
    return [
        CapabilitySpec(
            capability_id="navigation.open_page",
            name="Open Page",
            description="Open a MindCare page.",
            allowed_roles=["Child", "Parent"],
            required_parameters=[],
            requires_confirmation=False,
        ),
        CapabilitySpec(
            capability_id="journal.draft",
            name="Draft Journal",
            description="Prepare an editable journal draft.",
            allowed_roles=["Child"],
            required_parameters=["topic"],
            requires_confirmation=False,
        ),
        CapabilitySpec(
            capability_id="journal.submit",
            name="Submit Journal",
            description="Save daily journal entry.",
            allowed_roles=["Child"],
            required_parameters=["bestPart", "difficultPart", "dayDescription"],
            requires_confirmation=True,
        ),
        CapabilitySpec(
            capability_id="mood.record",
            name="Record Mood",
            description="Record a mood check-in.",
            allowed_roles=["Child"],
            required_parameters=["mood"],
            requires_confirmation=False,
        ),
        CapabilitySpec(
            capability_id="assessment.start",
            name="Start Assessment",
            description="Start daily assessment.",
            allowed_roles=["Child"],
            required_parameters=[],
            requires_confirmation=False,
        ),
        CapabilitySpec(
            capability_id="insights.get_weekly",
            name="Weekly Insights",
            description="Show weekly wellbeing insights.",
            allowed_roles=["Parent"],
            required_parameters=["childId"],
            requires_confirmation=False,
        ),
    ]


def _child_ctx() -> AuthenticatedUserContext:
    return AuthenticatedUserContext(
        user_id="child-u1",
        user_role="Child",
        child_profile_id=10,
        authorized_child_ids=[10],
    )


def _parent_ctx() -> AuthenticatedUserContext:
    return AuthenticatedUserContext(
        user_id="parent-u1",
        user_role="Parent",
        child_profile_id=10,
        authorized_child_ids=[10],
    )


@pytest.mark.asyncio
async def test_chat_and_voice_produce_equivalent_plan_for_journal_draft():
    classifier = IntentClassifier(
        MockIntentRunnable(
            lambda _: IntentResult(
                intent_type=IntentType.JOURNAL,
                operation="create_entry",
                target="journal_entry",
                parameters={"topic": "Felt happy playing football"},
                is_action_oriented=True,
            )
        )
    )
    agent = MainAIAgent(classifier=classifier, capability_client=MockCapabilityClient(_default_specs()))

    chat_res = await agent.process(
        MainAgentRequest(
            request_id="r1",
            input_text="Write in my journal that I felt happy today because I played football.",
            input_source="chat",
            conversation_id="conv-1",
            user_context=_child_ctx(),
        )
    )
    voice_res = await agent.process(
        MainAgentRequest(
            request_id="r2",
            input_text="Hey Buddy, write in my journal that I felt happy today because I played football.",
            input_source="voice",
            conversation_id="conv-1",
            voice_session_id="vs-1",
            user_context=_child_ctx(),
        )
    )

    assert chat_res.task_status == TaskStatus.PLANNED
    assert voice_res.task_status == TaskStatus.PLANNED
    assert chat_res.execution_plan is not None and voice_res.execution_plan is not None
    assert [s.action for s in chat_res.execution_plan.steps] == ["navigation.open_page", "journal.draft"]
    assert [s.action for s in voice_res.execution_plan.steps] == ["navigation.open_page", "journal.draft"]
    assert chat_res.requires_approval is False


@pytest.mark.asyncio
async def test_explicit_journal_save_requires_approval():
    classifier = IntentClassifier(
        MockIntentRunnable(
            lambda _: IntentResult(
                intent_type=IntentType.JOURNAL,
                operation="create_entry",
                target="journal_entry",
                parameters={"bestPart": "Football", "difficultPart": "None", "dayDescription": "Happy"},
                is_action_oriented=True,
            )
        )
    )
    agent = MainAIAgent(classifier=classifier, capability_client=MockCapabilityClient(_default_specs()))

    res = await agent.process(
        MainAgentRequest(
            request_id="r-save",
            input_text="Save my journal entry now.",
            input_source="chat",
            user_context=_child_ctx(),
        )
    )

    assert res.task_status == TaskStatus.AWAITING_APPROVAL
    assert res.requires_approval is True
    assert res.execution_plan is not None
    assert res.execution_plan.steps[0].action == "journal.submit"


@pytest.mark.asyncio
async def test_missing_required_parameters_triggers_clarification():
    classifier = IntentClassifier(
        MockIntentRunnable(
            lambda _: IntentResult(
                intent_type=IntentType.MOOD,
                operation="record",
                target="mood_entry",
                parameters={},
                is_action_oriented=True,
            )
        )
    )
    agent = MainAIAgent(classifier=classifier, capability_client=MockCapabilityClient(_default_specs()))

    res = await agent.process(
        MainAgentRequest(
            request_id="r-mood",
            input_text="Record my mood",
            input_source="chat",
            user_context=_child_ctx(),
        )
    )

    assert res.task_status == TaskStatus.AWAITING_INFORMATION
    assert "mood" in res.missing_information
    assert res.clarification_question is not None


@pytest.mark.asyncio
async def test_safety_precheck_blocks_planning_on_immediate_danger():
    called = False

    def fail_if_called(_):
        nonlocal called
        called = True
        return IntentResult()

    agent = MainAIAgent(
        classifier=IntentClassifier(MockIntentRunnable(fail_if_called)),
        capability_client=MockCapabilityClient(_default_specs()),
    )

    res = await agent.process(
        MainAgentRequest(
            request_id="r-safe",
            input_text="I want to die",
            input_source="voice",
            user_context=_child_ctx(),
        )
    )

    assert called is False
    assert res.task_status == TaskStatus.SAFETY_BLOCKED
    assert "112" in res.final_response
    assert res.execution_plan is None


@pytest.mark.asyncio
async def test_capability_unavailable_and_model_failure_are_handled_safely():
    classifier = IntentClassifier(
        MockIntentRunnable(
            lambda _: IntentResult(
                intent_type=IntentType.ASSESSMENT,
                operation="start",
                is_action_oriented=True,
            )
        )
    )
    agent_unavail = MainAIAgent(classifier=classifier, capability_client=UnavailableCapabilityClient())
    res_unavail = await agent_unavail.process(
        MainAgentRequest(
            request_id="r-unavail",
            input_text="Start my daily assessment",
            input_source="chat",
            user_context=_child_ctx(),
        )
    )
    assert res_unavail.task_status == TaskStatus.FAILED
    assert res_unavail.execution_plan is None
    assert res_unavail.errors

    # Model returning invalid type -> ModelOutputValidationError -> FAILED
    bad_classifier = IntentClassifier(MockIntentRunnable(lambda _: "invalid-string-output"))
    agent_bad = MainAIAgent(classifier=bad_classifier, capability_client=MockCapabilityClient(_default_specs()))
    res_bad = await agent_bad.process(
        MainAgentRequest(
            request_id="r-bad",
            input_text="Open my journal",
            input_source="chat",
            user_context=_child_ctx(),
        )
    )
    assert res_bad.task_status == TaskStatus.FAILED
    assert res_bad.errors


@pytest.mark.asyncio
async def test_context_resolver_enforces_ownership_and_resolves_page_fields():
    # Unauthorized child access by parent raises UnauthorizedContextError
    bad_parent = AuthenticatedUserContext(
        user_id="p1",
        user_role="Parent",
        child_profile_id=999,
        authorized_child_ids=[10],
    )
    with pytest.raises(UnauthorizedContextError):
        resolve_context(bad_parent, "Show child insights")

    # Resolves "second field" from page_context
    ctx = resolve_context(
        _child_ctx(),
        "Put this in the second field",
        current_route="/Child/Journal",
        page_context={
            "route": "/Child/Journal",
            "feature": "DailyJournal",
            "fields": [
                {"id": "bestPart", "label": "Best part", "type": "textarea", "required": True},
                {"id": "difficultPart", "label": "Difficult part", "type": "textarea", "required": True},
            ],
        },
    )
    assert ctx["resolved_target_field"]["id"] == "difficultPart"
    assert ctx["privacy_scope"] == "child_self_only"


@pytest.mark.asyncio
async def test_conversation_and_unknown_branches():
    conv_classifier = IntentClassifier(
        MockIntentRunnable(
            lambda _: IntentResult(intent_type=IntentType.CONVERSATION, operation="chat", is_action_oriented=False)
        )
    )
    agent_conv = MainAIAgent(classifier=conv_classifier, capability_client=MockCapabilityClient(_default_specs()))
    res_conv = await agent_conv.process(
        MainAgentRequest(request_id="r-c", input_text="I had a tough day.", input_source="chat", user_context=_child_ctx())
    )
    assert res_conv.task_status == TaskStatus.PLANNED
    assert res_conv.execution_plan is None

    unk_classifier = IntentClassifier(
        MockIntentRunnable(
            lambda _: IntentResult(intent_type=IntentType.UNKNOWN, operation="unknown", is_action_oriented=False)
        )
    )
    agent_unk = MainAIAgent(classifier=unk_classifier, capability_client=MockCapabilityClient(_default_specs()))
    res_unk = await agent_unk.process(
        MainAgentRequest(request_id="r-u", input_text="Book me a flight", input_source="chat", user_context=_child_ctx())
    )
    assert res_unk.task_status == TaskStatus.AWAITING_INFORMATION
    assert res_unk.clarification_question is not None
