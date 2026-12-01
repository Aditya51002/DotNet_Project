"""H6 hardening regression tests: navigation allowlist, planner capability IDs, correlation IDs."""

import pytest
from fastapi.testclient import TestClient

from apps.agent.worker.capability_client import CapabilityClient
from apps.agent.worker.capability_executor import UnavailableCapabilityExecutor
from apps.agent.worker.http_server import create_worker_app
from apps.agent.worker.orchestrator_schemas import (
    CapabilityExecutionResult,
    OrchestratorTaskStatus,
    TaskExecutionResult,
)
from apps.agent.worker.planner import build_execution_plan
from apps.agent.worker.runtime import WorkerRuntimeService
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    CapabilitySpec,
    IntentResult,
    IntentType,
)
from apps.agent.worker.workflow_persistence import InMemoryWorkflowStateStore


class _DummyCapClient(CapabilityClient):
    async def discover_capabilities(self, user_context, intent, page_context=None):
        return []


@pytest.mark.parametrize(
    ("candidate", "expected"),
    [
        ("//evil.com", None),
        ("/\\evil.com", None),
        ("https://evil.com/phish", None),
        ("/Admin/Users", None),
        ("/Child/Journal", "/Child/Journal"),
    ],
)
def test_runtime_navigation_route_strict_allowlist(candidate: str, expected: str | None) -> None:
    res = TaskExecutionResult(
        task_id="t1",
        request_id="r1",
        task_status=OrchestratorTaskStatus.COMPLETED,
        step_results={
            "step-1": CapabilityExecutionResult(
                execution_id="e1",
                capability_id="navigation.open_page",
                success=True,
                result_data={"route": candidate},
            )
        },
        final_response="Done",
    )
    out = WorkerRuntimeService._from_orchestrator(res)
    assert out.navigation_route == expected


def test_planner_uses_authoritative_h3_capability_ids() -> None:
    specs = [
        CapabilitySpec(capability_id="journal.get_entries", name="Get Journal", description="d", allowed_roles=["Child"]),
        CapabilitySpec(capability_id="insights.get_child_summary", name="Child Insights", description="d", allowed_roles=["Child"]),
        CapabilitySpec(capability_id="parent.get_linked_children", name="Children", description="d", allowed_roles=["Parent"]),
        CapabilitySpec(capability_id="profile.get_current", name="Profile", description="d", allowed_roles=["Child", "Parent"]),
    ]

    cases = [
        (IntentResult(intent_type=IntentType.JOURNAL, operation="get_history", is_action_oriented=True), "journal.get_entries"),
        (IntentResult(intent_type=IntentType.INSIGHTS, operation="get_child", is_action_oriented=True), "insights.get_child_summary"),
        (IntentResult(intent_type=IntentType.PARENT_DASHBOARD, operation="list_children", is_action_oriented=True), "parent.get_linked_children"),
        (IntentResult(intent_type=IntentType.PROFILE, operation="get_summary", is_action_oriented=True), "profile.get_current"),
    ]
    for intent, expected_cap in cases:
        plan, missing = build_execution_plan(intent, specs, "test")
        assert plan is not None
        assert missing == []
        assert plan.steps[0].action == expected_cap


def test_http_server_propagates_correlation_id() -> None:
    runtime = WorkerRuntimeService(
        capability_client=_DummyCapClient(),
        executor=UnavailableCapabilityExecutor(),
        state_store=InMemoryWorkflowStateStore(),
    )
    client = TestClient(create_worker_app(runtime))
    res = client.get("/health", headers={"X-Correlation-ID": "corr-h6-123"})
    assert res.status_code == 200
    assert res.headers.get("X-Correlation-ID") == "corr-h6-123"
