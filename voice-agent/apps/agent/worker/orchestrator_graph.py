"""LangGraph StateGraph for Phase H2: Worker Orchestrator."""

import uuid
from typing import Any

from langgraph.checkpoint.memory import MemorySaver
from langgraph.graph import END, START, StateGraph
from langgraph.types import interrupt

from apps.agent.worker.approval_policy import evaluate_approval
from apps.agent.worker.capability_executor import CapabilityExecutor, UnavailableCapabilityExecutor
from apps.agent.worker.orchestrator_schemas import (
    ApprovalDecision,
    ApprovalRequest,
    CapabilityExecutionResult,
    ErrorCategory,
    OrchestratorTaskStatus,
    ProgressEvent,
    validate_task_transition,
)
from apps.agent.worker.orchestrator_state import WorkerTaskState
from apps.agent.worker.schemas import CapabilitySpec, ExecutionPlan


def _step_id(step: dict[str, Any]) -> str:
    return str(step.get("step_id") or f"step-{step['step']}")


def _validate_dependencies(steps: list[dict[str, Any]]) -> list[str]:
    """Validate step dependency IDs exist and contain no cycles."""
    ids = {_step_id(s) for s in steps}
    adj: dict[str, list[str]] = {}
    for s in steps:
        sid = _step_id(s)
        deps = [str(d if isinstance(d, str) else f"step-{d}") for d in (s.get("depends_on") or [])]
        for d in deps:
            if d not in ids:
                return [f"Step '{sid}' depends on unknown step '{d}'."]
        adj[sid] = deps

    # Cycle detection via DFS
    visiting: set[str] = set()
    visited: set[str] = set()

    def has_cycle(node: str) -> bool:
        if node in visiting:
            return True
        if node in visited:
            return False
        visiting.add(node)
        for dep in adj.get(node, []):
            if has_cycle(dep):
                return True
        visiting.remove(node)
        visited.add(node)
        return False

    for sid in ids:
        if has_cycle(sid):
            return [f"Circular dependency detected involving '{sid}'."]
    return []


def _emit_event(
    state: WorkerTaskState,
    event_type: str,
    status: OrchestratorTaskStatus,
    message: str,
    current_step: str | None = None,
    requires_input: bool = False,
) -> list[dict[str, Any]]:
    events = list(state.get("progress_events") or [])
    events.append(
        ProgressEvent(
            task_id=state["task_id"],
            event_id=f"evt-{uuid.uuid4().hex[:8]}",
            event_type=event_type,
            task_status=status,
            current_step=current_step,
            progress_summary=f"{len(state.get('completed_steps') or [])} completed",
            user_facing_message=message,
            requires_user_input=requires_input,
        ).model_dump(mode="json")
    )
    return events


def build_worker_orchestrator_graph(
    executor: CapabilityExecutor | None = None,
    capabilities: list[CapabilitySpec] | None = None,
    max_retries: int = 2,
    checkpointer: MemorySaver | None = None,
):
    """Compile the LangGraph Worker Orchestrator StateGraph."""
    cap_executor = executor or UnavailableCapabilityExecutor()
    cap_specs = capabilities or []
    cap_map = {c.capability_id: c for c in cap_specs}

    def validate_task(state: WorkerTaskState) -> dict[str, Any]:
        plan = state.get("execution_plan") or {}
        steps = plan.get("steps") or []
        if not steps:
            return {
                "task_status": OrchestratorTaskStatus.FAILED.value,
                "errors": list(state.get("errors") or []) + ["Execution plan has no steps."],
            }
        dep_errors = _validate_dependencies(steps)
        if dep_errors:
            return {
                "task_status": OrchestratorTaskStatus.FAILED.value,
                "errors": list(state.get("errors") or []) + dep_errors,
            }
        return {}

    def route_after_validate(state: WorkerTaskState) -> str:
        if state.get("task_status") == OrchestratorTaskStatus.FAILED.value:
            return "verify_completion"
        return "initialize_execution"

    def initialize_execution(state: WorkerTaskState) -> dict[str, Any]:
        current = OrchestratorTaskStatus(state["task_status"])
        validate_task_transition(current, OrchestratorTaskStatus.RUNNING)
        steps = (state.get("execution_plan") or {}).get("steps") or []
        completed = set(state.get("completed_steps") or [])
        pending = [_step_id(s) for s in steps if _step_id(s) not in completed]
        return {
            "task_status": OrchestratorTaskStatus.RUNNING.value,
            "pending_steps": pending,
            "progress_events": _emit_event(
                state,
                "task_started",
                OrchestratorTaskStatus.RUNNING,
                "Starting your request.",
            ),
        }

    def select_next_step(state: WorkerTaskState) -> dict[str, Any]:
        if state.get("failed_steps"):
            return {"current_step_id": None}
        steps = (state.get("execution_plan") or {}).get("steps") or []
        completed = set(state.get("completed_steps") or [])
        for s in steps:
            sid = _step_id(s)
            if sid in completed:
                continue
            deps = [str(d if isinstance(d, str) else f"step-{d}") for d in (s.get("depends_on") or [])]
            if all(d in completed for d in deps):
                return {"current_step_id": sid}
        return {"current_step_id": None}

    def route_after_select(state: WorkerTaskState) -> str:
        if not state.get("current_step_id"):
            return "verify_completion"
        return "check_required_info"

    def check_required_info(state: WorkerTaskState) -> dict[str, Any]:
        sid = state["current_step_id"]
        steps = (state.get("execution_plan") or {}).get("steps") or []
        step = next(s for s in steps if _step_id(s) == sid)
        action = step["action"]
        params = dict(step.get("parameters") or {})
        spec = cap_map.get(action)
        missing = [p for p in (spec.required_parameters if spec else []) if p not in params or params[p] in (None, "")]

        if missing:
            events = _emit_event(
                state,
                "awaiting_information",
                OrchestratorTaskStatus.AWAITING_INFORMATION,
                f"I need one more detail before continuing: {', '.join(missing)}.",
                current_step=sid,
                requires_input=True,
            )
            provided = interrupt(
                {
                    "type": "missing_information",
                    "task_id": state["task_id"],
                    "step_id": sid,
                    "missing": missing,
                }
            )
            if not isinstance(provided, dict) or not all(k in provided and provided[k] not in (None, "") for k in missing):
                return {
                    "task_status": OrchestratorTaskStatus.FAILED.value,
                    "failed_steps": list(state.get("failed_steps") or []) + [sid],
                    "errors": list(state.get("errors") or []) + ["Invalid or incomplete information provided on resume."],
                    "progress_events": events,
                }
            params.update(provided)
            step["parameters"] = params

        return {"missing_information": []}

    def route_after_info(state: WorkerTaskState) -> str:
        if state.get("task_status") == OrchestratorTaskStatus.FAILED.value:
            return "verify_completion"
        return "check_approval"

    def check_approval(state: WorkerTaskState) -> dict[str, Any]:
        sid = state["current_step_id"]
        steps = (state.get("execution_plan") or {}).get("steps") or []
        step = next(s for s in steps if _step_id(s) == sid)
        plan_obj = ExecutionPlan.model_validate(state["execution_plan"])
        req_approval, reason = evaluate_approval(plan_obj, cap_specs)

        # Only check approval if this step itself needs confirmation
        spec = cap_map.get(step["action"])
        step_needs_approval = bool(spec and spec.requires_confirmation) or (
            req_approval and step["action"] in {"journal.submit", "assessment.submit", "action_plan.create", "memory.delete"}
        )

        if step_needs_approval:
            existing_decision = state.get("approval_result")
            already_approved = (
                isinstance(existing_decision, dict)
                and existing_decision.get("approved") is True
                and existing_decision.get("task_id") == state["task_id"]
                and existing_decision.get("user_id") == state["user_id"]
            )
            if not already_approved:
                req = ApprovalRequest(
                    task_id=state["task_id"],
                    step_id=sid,
                    capability_id=step["action"],
                    user_id=state["user_id"],
                    description=reason or f"Confirm {step['action']}",
                )
                decision_raw = interrupt(req.model_dump(mode="json"))
                try:
                    decision = ApprovalDecision.model_validate(decision_raw)
                except Exception:
                    return {
                        "task_status": OrchestratorTaskStatus.FAILED.value,
                        "failed_steps": list(state.get("failed_steps") or []) + [sid],
                        "errors": list(state.get("errors") or []) + ["Invalid approval payload."],
                    }

                if decision.task_id != state["task_id"] or decision.user_id != state["user_id"]:
                    return {
                        "task_status": OrchestratorTaskStatus.FAILED.value,
                        "failed_steps": list(state.get("failed_steps") or []) + [sid],
                        "errors": list(state.get("errors") or []) + ["Unauthorized or mismatched approval decision."],
                    }

                if not decision.approved:
                    return {
                        "task_status": OrchestratorTaskStatus.CANCELLED.value,
                        "approval_result": decision.model_dump(mode="json"),
                        "errors": list(state.get("errors") or []) + ["Action cancelled by user."],
                    }

                return {"approval_result": decision.model_dump(mode="json")}

        return {}

    def route_after_approval(state: WorkerTaskState) -> str:
        if state.get("task_status") in (
            OrchestratorTaskStatus.FAILED.value,
            OrchestratorTaskStatus.CANCELLED.value,
        ):
            return "verify_completion"
        return "execute_capability"

    async def execute_capability(state: WorkerTaskState) -> dict[str, Any]:
        sid = state["current_step_id"]
        if sid in (state.get("completed_steps") or []):
            return {}

        steps = (state.get("execution_plan") or {}).get("steps") or []
        step = next(s for s in steps if _step_id(s) == sid)
        action = step["action"]
        params = dict(step.get("parameters") or {})
        retries = dict(state.get("retry_counts") or {})
        attempt = retries.get(sid, 0)

        # Role guard at execution boundary
        spec = cap_map.get(action)
        if spec and state["user_role"] not in spec.allowed_roles:
            res = CapabilityExecutionResult(
                execution_id=f"exec-{uuid.uuid4().hex[:10]}",
                capability_id=action,
                success=False,
                error_code="AUTHORIZATION_FAILURE",
                error_message=f"Role '{state['user_role']}' is not permitted for '{action}'.",
                error_category=ErrorCategory.AUTHORIZATION_FAILURE,
                retryable=False,
            )
        else:
            exec_ctx = {
                "task_id": state["task_id"],
                "step_id": sid,
                "user_id": state["user_id"],
                "user_role": state["user_role"],
                "child_profile_id": state.get("child_profile_id"),
                "conversation_id": state.get("conversation_id"),
                "voice_session_id": state.get("voice_session_id"),
                "correlation_id": state["request_id"],
                "execution_token": state.get("execution_token"),
                "idempotency_key": f"{state['task_id']}:{sid}",
                "confirmed_by_user": bool((state.get("approval_result") or {}).get("approved", False)),
                "confirmation_token": (state.get("approval_result") or {}).get("approval_token"),
            }
            res = await cap_executor.execute(action, params, exec_ctx)

            while not res.success and res.retryable and attempt < max_retries:
                attempt += 1
                res = await cap_executor.execute(action, params, exec_ctx)

        retries[sid] = attempt
        step_results = dict(state.get("step_results") or {})
        step_results[sid] = res.model_dump(mode="json")

        if not res.success and res.error_category == ErrorCategory.APPROVAL_REQUIRED:
            req = ApprovalRequest(
                task_id=state["task_id"],
                step_id=sid,
                capability_id=action,
                user_id=state["user_id"],
                description=res.error_message or f"Confirm {action}",
                confirmation_token=res.result_data.get("confirmationToken"),
            )
            decision_raw = interrupt(req.model_dump(mode="json"))
            decision = ApprovalDecision.model_validate(decision_raw)
            if not decision.approved:
                return {
                    "task_status": OrchestratorTaskStatus.CANCELLED.value,
                    "approval_result": decision.model_dump(mode="json"),
                    "errors": list(state.get("errors") or []) + ["Action cancelled by user."],
                }
            exec_ctx["confirmed_by_user"] = True
            exec_ctx["confirmation_token"] = decision.approval_token or req.confirmation_token
            res = await cap_executor.execute(action, params, exec_ctx)
            step_results[sid] = res.model_dump(mode="json")

        if res.success:
            completed = list(state.get("completed_steps") or []) + [sid]
            pending = [p for p in (state.get("pending_steps") or []) if p != sid]
            msg = (
                f"Prepared {action} (simulated)."
                if res.is_mock
                else f"Completed {action}."
            )
            return {
                "completed_steps": completed,
                "pending_steps": pending,
                "step_results": step_results,
                "retry_counts": retries,
                "progress_events": _emit_event(state, "step_completed", OrchestratorTaskStatus.RUNNING, msg, current_step=sid),
            }

        failed = list(state.get("failed_steps") or []) + [sid]
        errors = list(state.get("errors") or []) + [res.error_message or f"Step '{sid}' failed."]
        return {
            "failed_steps": failed,
            "step_results": step_results,
            "retry_counts": retries,
            "task_status": OrchestratorTaskStatus.FAILED.value,
            "errors": errors,
            "progress_events": _emit_event(
                state,
                "step_failed",
                OrchestratorTaskStatus.FAILED,
                res.error_message or "Step execution failed.",
                current_step=sid,
            ),
        }

    def route_after_execute(state: WorkerTaskState) -> str:
        if state.get("task_status") == OrchestratorTaskStatus.FAILED.value:
            return "verify_completion"
        return "select_next_step"

    def verify_completion(state: WorkerTaskState) -> dict[str, Any]:
        status = state.get("task_status")
        if status in (OrchestratorTaskStatus.FAILED.value, OrchestratorTaskStatus.CANCELLED.value):
            msg = (state.get("errors") or ["Task could not be completed."])[-1]
            return {"final_response": msg}

        steps = (state.get("execution_plan") or {}).get("steps") or []
        completed = set(state.get("completed_steps") or [])
        if len(completed) == len(steps):
            return {
                "task_status": OrchestratorTaskStatus.COMPLETED.value,
                "final_response": f"Completed {len(completed)} step(s) successfully.",
                "progress_events": _emit_event(
                    state,
                    "task_completed",
                    OrchestratorTaskStatus.COMPLETED,
                    "All steps completed.",
                ),
            }

        return {
            "task_status": OrchestratorTaskStatus.FAILED.value,
            "final_response": "Not all required steps completed.",
        }

    graph = StateGraph(WorkerTaskState)
    graph.add_node("validate_task", validate_task)
    graph.add_node("initialize_execution", initialize_execution)
    graph.add_node("select_next_step", select_next_step)
    graph.add_node("check_required_info", check_required_info)
    graph.add_node("check_approval", check_approval)
    graph.add_node("execute_capability", execute_capability)
    graph.add_node("verify_completion", verify_completion)

    graph.add_edge(START, "validate_task")
    graph.add_conditional_edges("validate_task", route_after_validate)
    graph.add_edge("initialize_execution", "select_next_step")
    graph.add_conditional_edges("select_next_step", route_after_select)
    graph.add_conditional_edges("check_required_info", route_after_info)
    graph.add_conditional_edges("check_approval", route_after_approval)
    graph.add_conditional_edges("execute_capability", route_after_execute)
    graph.add_edge("verify_completion", END)

    return graph.compile(checkpointer=checkpointer or MemorySaver())
