"""H5 integration tests for WorkerRuntimeService, FastAPI server, and Voice/Text parity."""

from typing import Any

import pytest
from fastapi.testclient import TestClient

from packages.core.config import Settings
from apps.agent.mindcare_assistant import MindCareAssistant
from apps.agent.worker.agent import MainAIAgent
from apps.agent.worker.capability_client import CapabilityClient
from apps.agent.worker.capability_executor import CapabilityExecutor
from apps.agent.worker.http_server import create_worker_app
from apps.agent.worker.intent_classifier import IntentClassifier
from apps.agent.worker.orchestrator_schemas import (
    ApprovalDecision,
    CapabilityExecutionResult,
    ErrorCategory,
)
from apps.agent.worker.runtime import WorkerRuntimeService
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    CapabilitySpec,
    IntentResult,
    IntentType,
    MainAgentRequest,
)
from apps.agent.worker.workflow_persistence import InMemoryWorkflowStateStore


class FakeIntentClassifier(IntentClassifier):
    async def classify(
        self,
        input_text: str,
        user_role: str,
        current_route: str | None = None,
        page_context: dict[str, Any] | None = None,
    ) -> IntentResult:
        low = input_text.lower()
        if "journal" in low:
            return IntentResult(
                intent_type=IntentType.JOURNAL,
                operation="save_entry",
                target="journal",
                parameters={"bestPart": "Playing outside"},
                is_action_oriented=True,
            )
        return IntentResult(
            intent_type=IntentType.MOOD,
            operation="record",
            target="mood",
            parameters={"mood": "Great"},
            is_action_oriented=True,
        )


class StaticCapabilityClient(CapabilityClient):
    def __init__(self, specs: list[CapabilitySpec]) -> None:
        self._specs = specs

    async def discover_capabilities(
        self,
        user_context: AuthenticatedUserContext,
        intent: IntentResult,
        page_context: dict[str, Any] | None = None,
    ) -> list[CapabilitySpec]:
        return [s for s in self._specs if user_context.user_role in s.allowed_roles]


class FakeActionExecutor(CapabilityExecutor):
    def __init__(self) -> None:
        self.calls: list[dict[str, Any]] = []

    async def execute(
        self,
        capability_id: str,
        parameters: dict[str, Any],
        execution_context: dict[str, Any],
    ) -> CapabilityExecutionResult:
        self.calls.append({"capability_id": capability_id, "parameters": parameters, "ctx": execution_context})
        if capability_id == "journal.submit" and not execution_context.get("confirmation_token"):
            return CapabilityExecutionResult(
                execution_id="exec-pending",
                capability_id=capability_id,
                success=False,
                error_code="CONFIRMATION_REQUIRED",
                error_message="Please confirm before saving your journal entry.",
                error_category=ErrorCategory.APPROVAL_REQUIRED,
                result_data={"confirmationToken": "tok-server-123"},
            )
        return CapabilityExecutionResult(
            execution_id=f"exec-{len(self.calls)}",
            capability_id=capability_id,
            success=True,
            result_data={"saved": True, "capabilityId": capability_id},
        )


def _specs() -> list[CapabilitySpec]:
    return [
        CapabilitySpec(
            capability_id="mood.record",
            name="Record Mood",
            description="Record mood",
            allowed_roles=["Child"],
            required_parameters=["mood"],
            requires_confirmation=False,
        ),
        CapabilitySpec(
            capability_id="journal.submit",
            name="Submit Journal",
            description="Save journal",
            allowed_roles=["Child"],
            required_parameters=["bestPart"],
            requires_confirmation=True,
        ),
    ]


@pytest.mark.asyncio
async def test_runtime_end_to_end_approval_and_restart_recovery() -> None:
    store = InMemoryWorkflowStateStore()
    executor = FakeActionExecutor()
    cap_client = StaticCapabilityClient(_specs())
    runtime = WorkerRuntimeService(
        capability_client=cap_client,
        executor=executor,
        state_store=store,
        main_agent=MainAIAgent(classifier=FakeIntentClassifier(), capability_client=cap_client),
    )
    user_ctx = AuthenticatedUserContext(
        user_id="child-u1",
        user_role="Child",
        child_profile_id=7,
        authorized_child_ids=[7],
    )

    # 1. Child requests mood check-in -> executes via H4 adapter
    mood_res = await runtime.handle_turn(
        MainAgentRequest(
            request_id="req-1",
            user_context=user_ctx,
            conversation_id="conv-1",
            input_text="I feel great today, record my mood as Great",
            input_source="chat",
        )
    )
    assert mood_res.handled_by_worker is True
    assert mood_res.task_status == "completed"
    assert any(c["capability_id"] == "mood.record" for c in executor.calls)

    # 2. Child requests journal submit -> pauses for approval
    j_res = await runtime.handle_turn(
        MainAgentRequest(
            request_id="req-2",
            user_context=user_ctx,
            conversation_id="conv-1",
            input_text="Save my journal entry: today was fun",
            input_source="chat",
            page_context={"routeKey": "journal", "unsavedValues": {"bestPart": "Playing outside"}},
        )
    )
    assert j_res.requires_approval is True
    assert j_res.task_status == "awaiting_approval"

    # 3. Simulate process restart (new WorkerRuntimeService sharing durable store)
    restarted_runtime = WorkerRuntimeService(
        capability_client=StaticCapabilityClient(_specs()),
        executor=executor,
        state_store=store,
    )
    resumed = await restarted_runtime.resume_approval(
        j_res.task_id,
        user_ctx,
        ApprovalDecision(
            task_id=j_res.task_id,
            user_id="child-u1",
            approved=True,
            approval_token="tok-server-123",
        ),
    )
    assert resumed.task_status == "completed"
    assert executor.calls[-1]["ctx"]["confirmation_token"] == "tok-server-123"


@pytest.mark.asyncio
async def test_voice_assistant_shares_worker_runtime_and_preserves_safety() -> None:
    store = InMemoryWorkflowStateStore()
    executor = FakeActionExecutor()
    cap_client = StaticCapabilityClient(_specs())
    runtime = WorkerRuntimeService(
        capability_client=cap_client,
        executor=executor,
        state_store=store,
        main_agent=MainAIAgent(classifier=FakeIntentClassifier(), capability_client=cap_client),
    )
    assistant = MindCareAssistant(
        settings=Settings(),
        mode="child_buddy",
        user_id="child-u1",
        session_id="sess-1",
        child_profile_id=7,
        worker_runtime=runtime,
    )

    decision = await assistant.evaluate_capability("Record my mood as Great")
    assert decision.requires_capability is True
    assert executor.calls[-1]["ctx"]["voice_session_id"] == "sess-1"

    # Immediate danger still takes precedence over workflows
    danger = await assistant.evaluate_capability("I want to hurt myself")
    assert danger.requires_capability is True
    assert "safe" in danger.conversational_reply.lower() or "help" in danger.conversational_reply.lower()


def test_http_server_enforces_service_token(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("MINDCARE_SERVICE_TOKEN", "h5-secret")
    cap_client = StaticCapabilityClient(_specs())
    runtime = WorkerRuntimeService(
        capability_client=cap_client,
        executor=FakeActionExecutor(),
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(classifier=FakeIntentClassifier(), capability_client=cap_client),
    )
    client = TestClient(create_worker_app(runtime))

    unauth = client.post(
        "/worker/turn",
        json={
            "request_id": "r1",
            "user_context": {"user_id": "u1", "user_role": "Child"},
            "input_text": "hello",
            "input_source": "chat",
        },
    )
    assert unauth.status_code == 401

    ok = client.post(
        "/worker/turn",
        headers={"X-MindCare-Service-Token": "h5-secret"},
        json={
            "request_id": "r1",
            "user_context": {"user_id": "u1", "user_role": "Child", "child_profile_id": 1},
            "input_text": "Record my mood as Great",
            "input_source": "chat",
        },
    )
    assert ok.status_code == 200
    assert ok.json()["task_status"] == "completed"
