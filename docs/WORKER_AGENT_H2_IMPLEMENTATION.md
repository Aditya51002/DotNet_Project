# MindCare Universal Worker Agent — Phase H2: LangGraph Worker Orchestrator

**Date:** 2026-12-01  
**Status:** Completed (H3–H6 not started)

---

## 1. Worker Orchestrator Architecture

Phase H2 builds the **LangGraph Worker Orchestrator** (`voice-agent/apps/agent/worker/orchestrator.py`, `orchestrator_graph.py`) on top of H1's `ExecutionPlan` and `AuthenticatedUserContext`, without modifying ASP.NET `CapabilityRegistry` (H3) or `ActionExecutor` (H4).

### Modules Created
- `apps/agent/worker/orchestrator_schemas.py`: `OrchestratorTaskStatus`, `StepStatus`, `ErrorCategory`, `VALID_TASK_TRANSITIONS`, `validate_task_transition`, `CapabilityExecutionResult`, `ApprovalRequest`, `ApprovalDecision`, `ProgressEvent`, `TaskExecutionResult`.
- `apps/agent/worker/orchestrator_state.py`: `WorkerTaskState(TypedDict)`.
- `apps/agent/worker/capability_executor.py`: Abstract `CapabilityExecutor`, `UnavailableCapabilityExecutor`, and `HttpCapabilityExecutor` (`POST /api/capabilities/execute`).
- `apps/agent/worker/workflow_persistence.py`: Abstract `WorkflowStateStore`, `UnavailableWorkflowStateStore` (fail-closed default), `InMemoryWorkflowStateStore` (test-only), and `HttpWorkflowStateStore` (`/api/capabilities/workflows`).
- `apps/agent/worker/orchestrator_graph.py`: Compiled LangGraph `StateGraph(WorkerTaskState)` with `MemorySaver` and `langgraph.types.interrupt`.
- `apps/agent/worker/orchestrator.py`: `WorkerOrchestrator` (`start_task`, `resume_with_information`, `resume_with_approval`, `cancel_task`).

---

## 2. LangGraph Graph & Nodes

```text
START -> validate_task -> initialize_execution -> select_next_step
  -> check_required_info (interrupt if missing)
  -> check_approval (interrupt if confirmation required)
  -> execute_capability (bounded retry on retryable errors)
  -> select_next_step (loop) -> verify_completion -> END
```

---

## 3. Dependency Management, Interrupt/Resume & Idempotency

- **Dependencies**: `_validate_dependencies` detects missing dependency IDs and circular dependencies via DFS before execution. `select_next_step` runs steps sequentially only when all `depends_on` steps are in `completed_steps`; failed prerequisites halt dependent steps.
- **Interrupt/Resume**: Uses LangGraph `interrupt(...)` + `Command(resume=...)`. Missing info validates resumed payloads; approval validates `ApprovalDecision` (`task_id` and `user_id` must match authenticated context).
- **Idempotency**: Already-completed steps are skipped on resume; every capability call passes `idempotency_key = f"{task_id}:{step_id}"`. Authoritative server-side idempotency for mutations is deferred to H4 (`ActionExecutor`).
- **Persistence**: `WorkerOrchestrator` defaults to `UnavailableWorkflowStateStore` (`PersistenceUnavailableError`) so production never silently falls back to ephemeral memory.
