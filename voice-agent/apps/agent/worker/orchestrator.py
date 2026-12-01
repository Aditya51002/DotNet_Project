"""Worker Orchestrator entry point (H2) built on LangGraph."""

import uuid
from typing import Any

from langgraph.checkpoint.memory import MemorySaver
from langgraph.types import Command

from apps.agent.worker.capability_executor import CapabilityExecutor
from apps.agent.worker.errors import UnauthorizedContextError
from apps.agent.worker.orchestrator_graph import build_worker_orchestrator_graph
from apps.agent.worker.orchestrator_schemas import (
    ApprovalDecision,
    ApprovalRequest,
    CapabilityExecutionResult,
    OrchestratorTaskStatus,
    ProgressEvent,
    TaskExecutionResult,
    validate_task_transition,
)
from apps.agent.worker.orchestrator_state import WorkerTaskState
from apps.agent.worker.schemas import AuthenticatedUserContext, CapabilitySpec, ExecutionPlan
from apps.agent.worker.workflow_persistence import UnavailableWorkflowStateStore, WorkflowStateStore


class WorkerOrchestrator:
    """Coordinates multi-step H1 ExecutionPlans via LangGraph with interrupt/resume."""

    def __init__(
        self,
        executor: CapabilityExecutor | None = None,
        capabilities: list[CapabilitySpec] | None = None,
        state_store: WorkflowStateStore | None = None,
        max_retries: int = 2,
    ) -> None:
        self._checkpointer = MemorySaver()
        self._graph = build_worker_orchestrator_graph(
            executor=executor,
            capabilities=capabilities,
            max_retries=max_retries,
            checkpointer=self._checkpointer,
        )
        self._store = state_store or UnavailableWorkflowStateStore()

    async def start_task(
        self,
        plan: ExecutionPlan,
        user_context: AuthenticatedUserContext,
        request_id: str,
        conversation_id: str | None = None,
        voice_session_id: str | None = None,
        task_id: str | None = None,
    ) -> TaskExecutionResult:
        tid = task_id or f"wf-{uuid.uuid4().hex[:12]}"
        initial: WorkerTaskState = {
            "task_id": tid,
            "request_id": request_id,
            "user_id": user_context.user_id,
            "user_role": user_context.user_role,
            "child_profile_id": user_context.child_profile_id,
            "authorized_child_ids": list(user_context.authorized_child_ids),
            "execution_token": user_context.execution_token,
            "conversation_id": conversation_id,
            "voice_session_id": voice_session_id,
            "execution_plan": plan.model_dump(mode="json"),
            "current_step_id": None,
            "completed_steps": [],
            "pending_steps": [],
            "failed_steps": [],
            "step_results": {},
            "missing_information": [],
            "approval_request": None,
            "approval_result": None,
            "task_status": OrchestratorTaskStatus.QUEUED.value,
            "retry_counts": {},
            "errors": [],
            "progress_events": [],
            "final_result": None,
            "final_response": None,
        }
        config = {"configurable": {"thread_id": tid}}
        raw = await self._graph.ainvoke(initial, config=config)
        return await self._finalize(tid, user_context.user_id, raw, config)

    async def resume_with_information(
        self,
        task_id: str,
        user_context: AuthenticatedUserContext,
        provided_params: dict[str, Any],
    ) -> TaskExecutionResult:
        saved = await self._verify_owner(task_id, user_context.user_id)
        config = {"configurable": {"thread_id": task_id}}
        graph_state = await self._graph.aget_state(config)
        if graph_state.values:
            raw = await self._graph.ainvoke(Command(resume=provided_params), config=config)
        else:
            # Rehydrate after process restart from durable store
            steps = (saved.get("execution_plan") or {}).get("steps") or []
            completed = set(saved.get("completed_steps") or [])
            for s in steps:
                sid = str(s.get("step_id") or f"step-{s.get('step_number', 1)}")
                if sid not in completed:
                    s["parameters"] = {**dict(s.get("parameters") or {}), **provided_params}
                    break
            saved["task_status"] = OrchestratorTaskStatus.RUNNING.value
            raw = await self._graph.ainvoke(saved, config=config)
        return await self._finalize(task_id, user_context.user_id, raw, config)

    async def resume_with_approval(
        self,
        task_id: str,
        user_context: AuthenticatedUserContext,
        decision: ApprovalDecision,
    ) -> TaskExecutionResult:
        saved = await self._verify_owner(task_id, user_context.user_id)
        if decision.user_id != user_context.user_id or decision.task_id != task_id:
            raise UnauthorizedContextError("Approval decision does not match authenticated user or task.")
        config = {"configurable": {"thread_id": task_id}}
        graph_state = await self._graph.aget_state(config)
        if graph_state.values:
            raw = await self._graph.ainvoke(Command(resume=decision.model_dump(mode="json")), config=config)
        else:
            saved["approval_result"] = decision.model_dump(mode="json")
            if not decision.approved:
                saved["task_status"] = OrchestratorTaskStatus.CANCELLED.value
                saved["final_response"] = "Action cancelled by user."
                await self._store.save_checkpoint(task_id, user_context.user_id, saved)
                return self._to_result(saved, None)
            saved["task_status"] = OrchestratorTaskStatus.RUNNING.value
            raw = await self._graph.ainvoke(saved, config=config)
        return await self._finalize(task_id, user_context.user_id, raw, config)

    async def cancel_task(
        self,
        task_id: str,
        user_context: AuthenticatedUserContext,
    ) -> TaskExecutionResult:
        saved = await self._verify_owner(task_id, user_context.user_id)
        current_status = OrchestratorTaskStatus(saved.get("task_status", OrchestratorTaskStatus.RUNNING.value))
        validate_task_transition(current_status, OrchestratorTaskStatus.CANCELLED)
        saved["task_status"] = OrchestratorTaskStatus.CANCELLED.value
        saved["final_response"] = "Task cancelled."
        await self._store.save_checkpoint(task_id, user_context.user_id, saved)
        return self._to_result(saved, None)

    async def _verify_owner(self, task_id: str, user_id: str) -> dict[str, Any]:
        saved = await self._store.load_checkpoint(task_id, user_id)
        if saved is None or saved.get("user_id") != user_id:
            raise UnauthorizedContextError("Task not found or access denied.")
        return saved

    async def _finalize(
        self,
        task_id: str,
        user_id: str,
        raw: dict[str, Any],
        config: dict[str, Any],
    ) -> TaskExecutionResult:
        interrupts = raw.get("__interrupt__") or []
        approval_req: ApprovalRequest | None = None
        missing_info: list[str] = []

        if interrupts:
            payload = interrupts[0].value if hasattr(interrupts[0], "value") else interrupts[0]
            if isinstance(payload, dict) and payload.get("type") == "missing_information":
                raw["task_status"] = OrchestratorTaskStatus.AWAITING_INFORMATION.value
                missing_info = list(payload.get("missing") or [])
                raw["missing_information"] = missing_info
                raw["final_response"] = f"Please provide: {', '.join(missing_info)}."
            elif isinstance(payload, dict) and "capability_id" in payload:
                raw["task_status"] = OrchestratorTaskStatus.AWAITING_APPROVAL.value
                approval_req = ApprovalRequest.model_validate(payload)
                raw["approval_request"] = approval_req.model_dump(mode="json")
                raw["final_response"] = f"Approval required for {approval_req.capability_id}: {approval_req.description}"

        serializable_state = {k: v for k, v in raw.items() if k != "__interrupt__"}
        await self._store.save_checkpoint(task_id, user_id, serializable_state)
        return self._to_result(raw, approval_req, missing_info)

    @staticmethod
    def _to_result(
        raw: dict[str, Any],
        approval_req: ApprovalRequest | None,
        missing_info: list[str] | None = None,
    ) -> TaskExecutionResult:
        step_results = {
            k: CapabilityExecutionResult.model_validate(v)
            for k, v in (raw.get("step_results") or {}).items()
        }
        events = [ProgressEvent.model_validate(e) for e in (raw.get("progress_events") or [])]
        return TaskExecutionResult(
            task_id=raw["task_id"],
            request_id=raw["request_id"],
            task_status=OrchestratorTaskStatus(raw["task_status"]),
            completed_steps=list(raw.get("completed_steps") or []),
            failed_steps=list(raw.get("failed_steps") or []),
            step_results=step_results,
            missing_information=missing_info if missing_info is not None else list(raw.get("missing_information") or []),
            approval_request=approval_req,
            progress_events=events,
            errors=list(raw.get("errors") or []),
            final_response=raw.get("final_response") or "",
        )
