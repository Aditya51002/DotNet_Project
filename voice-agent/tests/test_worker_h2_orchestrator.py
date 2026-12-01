"""Deterministic tests for Phase H2: LangGraph Worker Orchestrator."""

import uuid
from typing import Any

import pytest

from apps.agent.worker.capability_executor import CapabilityExecutor, UnavailableCapabilityExecutor
from apps.agent.worker.errors import UnauthorizedContextError
from apps.agent.worker.orchestrator import WorkerOrchestrator
from apps.agent.worker.orchestrator_schemas import (
    ApprovalDecision,
    CapabilityExecutionResult,
    ErrorCategory,
    OrchestratorTaskStatus,
    validate_task_transition,
)
from apps.agent.worker.schemas import AuthenticatedUserContext, CapabilitySpec, ExecutionPlan, PlanStep
from apps.agent.worker.workflow_persistence import InMemoryWorkflowStateStore, PersistenceUnavailableError


class MockCapabilityExecutor(CapabilityExecutor):
    def __init__(self, handler=None) -> None:
        self.calls: list[tuple[str, dict[str, Any], dict[str, Any]]] = []
        self._handler = handler

    async def execute(
        self,
        capability_id: str,
        parameters: dict[str, Any],
        execution_context: dict[str, Any],
    ) -> CapabilityExecutionResult:
        self.calls.append((capability_id, parameters, execution_context))
        if self._handler:
            return self._handler(capability_id, parameters, execution_context, len(self.calls))
        return CapabilityExecutionResult(
            execution_id=f"exec-{uuid.uuid4().hex[:8]}",
            capability_id=capability_id,
            success=True,
            result_data={"ok": True},
            is_mock=True,
        )


def _child() -> AuthenticatedUserContext:
    return AuthenticatedUserContext(user_id="child-1", user_role="Child", child_profile_id=5, authorized_child_ids=[5])


def _specs() -> list[CapabilitySpec]:
    return [
        CapabilitySpec(capability_id="navigation.open_page", name="Open Page", allowed_roles=["Child", "Parent"]),
        CapabilitySpec(capability_id="journal.draft", name="Draft", allowed_roles=["Child"], required_parameters=["topic"]),
        CapabilitySpec(
            capability_id="journal.submit",
            name="Submit",
            allowed_roles=["Child"],
            required_parameters=["bestPart"],
            requires_confirmation=True,
        ),
        CapabilitySpec(capability_id="insights.get_weekly", name="Weekly", allowed_roles=["Parent"]),
    ]


def test_task_lifecycle_transition_validation():
    validate_task_transition(OrchestratorTaskStatus.QUEUED, OrchestratorTaskStatus.RUNNING)
    validate_task_transition(OrchestratorTaskStatus.RUNNING, OrchestratorTaskStatus.COMPLETED)
    with pytest.raises(ValueError):
        validate_task_transition(OrchestratorTaskStatus.COMPLETED, OrchestratorTaskStatus.RUNNING)
    with pytest.raises(ValueError):
        validate_task_transition(OrchestratorTaskStatus.CANCELLED, OrchestratorTaskStatus.COMPLETED)


@pytest.mark.asyncio
async def test_sequential_dependent_steps_and_dependency_validation():
    executor = MockCapabilityExecutor()
    orch = WorkerOrchestrator(executor=executor, capabilities=_specs(), state_store=InMemoryWorkflowStateStore())

    plan = ExecutionPlan(
        task_type="journal.draft",
        steps=[
            PlanStep(step=1, action="navigation.open_page", description="Open", parameters={"routeKey": "journal"}),
            PlanStep(step=2, action="journal.draft", description="Draft", parameters={"topic": "Soccer"}, depends_on=[1]),
        ],
    )
    res = await orch.start_task(plan, _child(), request_id="req-1", conversation_id="conv-1")
    assert res.task_status == OrchestratorTaskStatus.COMPLETED
    assert res.completed_steps == ["step-1", "step-2"]
    assert [c[0] for c in executor.calls] == ["navigation.open_page", "journal.draft"]

    # Circular dependency rejected
    cyc_plan = ExecutionPlan(
        task_type="bad",
        steps=[
            PlanStep(step=1, action="navigation.open_page", description="A", depends_on=[2]),
            PlanStep(step=2, action="journal.draft", description="B", depends_on=[1]),
        ],
    )
    cyc_res = await orch.start_task(cyc_plan, _child(), request_id="req-cyc")
    assert cyc_res.task_status == OrchestratorTaskStatus.FAILED
    assert any("Circular" in e for e in cyc_res.errors)

    # Missing dependency rejected
    miss_plan = ExecutionPlan(
        task_type="bad",
        steps=[PlanStep(step=1, action="navigation.open_page", description="A", depends_on=[99])],
    )
    miss_res = await orch.start_task(miss_plan, _child(), request_id="req-miss")
    assert miss_res.task_status == OrchestratorTaskStatus.FAILED


@pytest.mark.asyncio
async def test_missing_information_interrupt_and_resume():
    executor = MockCapabilityExecutor()
    orch = WorkerOrchestrator(executor=executor, capabilities=_specs(), state_store=InMemoryWorkflowStateStore())

    plan = ExecutionPlan(
        task_type="journal.draft",
        steps=[PlanStep(step=1, action="journal.draft", description="Draft", parameters={})],
    )
    paused = await orch.start_task(plan, _child(), request_id="req-info")
    assert paused.task_status == OrchestratorTaskStatus.AWAITING_INFORMATION
    assert "topic" in paused.missing_information
    assert len(executor.calls) == 0

    resumed = await orch.resume_with_information(paused.task_id, _child(), {"topic": "Played football"})
    assert resumed.task_status == OrchestratorTaskStatus.COMPLETED
    assert resumed.completed_steps == ["step-1"]
    assert executor.calls[0][1]["topic"] == "Played football"


@pytest.mark.asyncio
async def test_approval_interrupt_resume_and_cross_user_rejection():
    executor = MockCapabilityExecutor()
    orch = WorkerOrchestrator(executor=executor, capabilities=_specs(), state_store=InMemoryWorkflowStateStore())

    plan = ExecutionPlan(
        task_type="journal.submit",
        requires_approval=True,
        steps=[PlanStep(step=1, action="journal.submit", description="Save", parameters={"bestPart": "Soccer"})],
    )
    paused = await orch.start_task(plan, _child(), request_id="req-apr")
    assert paused.task_status == OrchestratorTaskStatus.AWAITING_APPROVAL
    assert paused.approval_request is not None
    assert paused.approval_request.capability_id == "journal.submit"

    # Another user cannot approve/resume
    other_user = AuthenticatedUserContext(user_id="other-user", user_role="Child", child_profile_id=9, authorized_child_ids=[9])
    with pytest.raises(UnauthorizedContextError):
        await orch.resume_with_approval(
            paused.task_id,
            other_user,
            ApprovalDecision(task_id=paused.task_id, user_id="other-user", approved=True),
        )

    # Authorized user approves -> executes with confirmed_by_user=True
    done = await orch.resume_with_approval(
        paused.task_id,
        _child(),
        ApprovalDecision(task_id=paused.task_id, user_id="child-1", approved=True, approval_token="tok-1"),
    )
    assert done.task_status == OrchestratorTaskStatus.COMPLETED
    assert executor.calls[0][2]["confirmed_by_user"] is True


@pytest.mark.asyncio
async def test_retries_role_guard_unavailable_executor_and_persistence_requirement():
    # Retryable transient failure succeeds on 2nd attempt
    def flaky(cap_id, params, ctx, attempt):
        if attempt == 1:
            return CapabilityExecutionResult(
                execution_id="e1",
                capability_id=cap_id,
                success=False,
                error_message="Network hiccup",
                error_category=ErrorCategory.NETWORK_FAILURE,
                retryable=True,
            )
        return CapabilityExecutionResult(execution_id="e2", capability_id=cap_id, success=True, is_mock=True)

    flaky_exec = MockCapabilityExecutor(flaky)
    orch = WorkerOrchestrator(executor=flaky_exec, capabilities=_specs(), state_store=InMemoryWorkflowStateStore(), max_retries=2)
    res = await orch.start_task(
        ExecutionPlan(task_type="navigation.open_page", steps=[PlanStep(step=1, action="navigation.open_page", description="Open")]),
        _child(),
        request_id="req-retry",
    )
    assert res.task_status == OrchestratorTaskStatus.COMPLETED
    assert len(flaky_exec.calls) == 2

    # Child cannot execute Parent-only capability
    role_res = await orch.start_task(
        ExecutionPlan(task_type="insights.get_weekly", steps=[PlanStep(step=1, action="insights.get_weekly", description="Weekly")]),
        _child(),
        request_id="req-role",
    )
    assert role_res.task_status == OrchestratorTaskStatus.FAILED
    assert role_res.step_results["step-1"].error_category == ErrorCategory.AUTHORIZATION_FAILURE

    # Unavailable executor fails clearly
    unavail_orch = WorkerOrchestrator(
        executor=UnavailableCapabilityExecutor(),
        capabilities=_specs(),
        state_store=InMemoryWorkflowStateStore(),
    )
    unavail_res = await unavail_orch.start_task(
        ExecutionPlan(task_type="navigation.open_page", steps=[PlanStep(step=1, action="navigation.open_page", description="Open")]),
        _child(),
        request_id="req-unavail",
    )
    assert unavail_res.task_status == OrchestratorTaskStatus.FAILED

    # Production default (no store) raises PersistenceUnavailableError instead of silently using memory
    no_store_orch = WorkerOrchestrator(executor=MockCapabilityExecutor(), capabilities=_specs())
    with pytest.raises(PersistenceUnavailableError):
        await no_store_orch.start_task(
            ExecutionPlan(task_type="navigation.open_page", steps=[PlanStep(step=1, action="navigation.open_page", description="Open")]),
            _child(),
            request_id="req-nostore",
        )


@pytest.mark.asyncio
async def test_task_cancellation():
    orch = WorkerOrchestrator(executor=MockCapabilityExecutor(), capabilities=_specs(), state_store=InMemoryWorkflowStateStore())
    plan = ExecutionPlan(
        task_type="journal.draft",
        steps=[PlanStep(step=1, action="journal.draft", description="Draft", parameters={})],
    )
    paused = await orch.start_task(plan, _child(), request_id="req-cancel")
    assert paused.task_status == OrchestratorTaskStatus.AWAITING_INFORMATION

    cancelled = await orch.cancel_task(paused.task_id, _child())
    assert cancelled.task_status == OrchestratorTaskStatus.CANCELLED
