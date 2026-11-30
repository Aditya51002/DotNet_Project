# H6 — MindCare Advanced AI Agent Workflows, Memory & Production Reliability

## 1. H6 Architecture

H6 extends H1–H5 with a deterministic multi-step `WorkflowEngine`, role-scoped `ContextAwarePlanner`, durable EF Core/SQLite workflow state (`WorkflowInstances`), privacy-enforced memory lifecycle updates, and structured observability.

```mermaid
flowchart TD
    User[Child / Parent] --> MainAI[Main AI: MindCareAssistant / ChatService]
    MainAI --> Safety[Safety Evaluation: safety.py / BuddySafetyEvaluator]
    Safety -->|Immediate Danger| Crisis[Cancel Active Workflow & Show Crisis Guidance]
    Safety -->|Ordinary| Context[Context & Memory Retrieval]
    Context --> Planner[ContextAwarePlanner]
    Planner --> Engine[WorkflowEngine]
    Engine <-->|Checkpoint / Recover| API[ASP.NET /api/capabilities/workflows]
    API <--> DB[(SQLite: WorkflowInstances & AIMemoryItems)]
    Engine --> Exec[WorkerOrchestrator -> ASP.NET ActionExecutor]
    Exec --> Metrics[CapabilityObservabilityMetrics & Structured Logs]
```

## 2. Workflow Engine Design & State Model

- **States (`WorkflowState` / `WorkflowStates`):** `CREATED`, `PLANNING`, `WAITING_FOR_INPUT`, `WAITING_FOR_CONFIRMATION`, `RUNNING`, `PAUSED`, `COMPLETED`, `FAILED`, `CANCELLED`, `EXPIRED`.
- **Bounded Limits (`WorkflowLimits`):** max 6 steps, 300s duration, 2 retries, 3 concurrent active workflows per user, 2 pending workflows per session, 300s confirmation TTL.

## 3. Multi-Step Execution

Approved deterministic templates in `voice-agent/apps/agent/workflows.py`:
- `calm_relax_routine`: `breathing.start` (required) → `mood.record` (optional) → `journal.draft` (optional).
- `daily_wellbeing_routine`: `mood.record` (optional) → `game.start` (optional) → `journal.draft` (optional).
- `journal_guided_routine`: `journal.draft` (required) → `journal.submit` (optional, explicit confirmation required).

```mermaid
sequenceDiagram
    Child->>MainAI: "I'm stressed and want to feel better"
    MainAI->>WorkflowEngine: start_workflow(calm_relax_routine)
    WorkflowEngine->>ActionExecutor: Execute breathing.start
    ActionExecutor-->>WorkflowEngine: Completed
    WorkflowEngine-->>Child: Breathing started + ask optional mood step
    Child->>WorkflowEngine: "skip"
    WorkflowEngine-->>Child: Offer optional journal.draft
```

## 4. Persistent Memory Architecture

`AIMemoryService` (`DotNet_Project/Services/AIMemoryService.cs`) enforces:
- Strict `OwnerType` (`Child` vs `Parent`) isolation.
- Prohibited clinical/sensitive terms & email/phone filtering.
- Explicit `"don't remember"` / `"forget that"` directive blocking (`ContainsDoNotRememberDirective`).
- Safe extraction for `ActivityPreference`, `CommunicationPreference` (`language_preference`, `reply_length`), `Interest`, and `Goal`.

```mermaid
flowchart LR
    Turn[User Turn] --> DNR{Do-not-remember?}
    DNR -->|Yes| Skip[Do Not Store]
    DNR -->|No| Safety{IsSafeMemoryCandidate?}
    Safety -->|No| Skip
    Safety -->|Yes| Upsert[Upsert AIMemoryItem with Expiry]
    Upsert --> Retrieve[Role-Scoped Context Retrieval]
```

## 5. Context-Aware Planning

- `ContextAwarePlanner` (`voice-agent/apps/agent/planner.py`) produces safe `PlanExplanation` metadata (`selected_type`, `selected_name`, `reason_code`, `context_signals_used`) without exposing chain-of-thought or allowing memories to override authorization.

## 6. Confirmation Lifecycle & Failure Recovery

- Individual steps requiring confirmation enter `WAITING_FOR_CONFIRMATION` with a 300s TTL; approvals are single-use and cancelled if the workflow is cancelled.
- Transient `UNAVAILABLE`/`TIMEOUT` errors use bounded exponential backoff + jitter for idempotent steps only; `journal.submit`, `UNAUTHORIZED`, and `INVALID_PARAMETERS` are never retried blindly.
- `pause_session` + `recover_session` checkpoint and restore workflows via `POST /api/capabilities/workflows` and `GET /api/capabilities/workflows/session/{sessionId}`.

```mermaid
flowchart TD
    Active[RUNNING / WAITING] -->|Disconnect| Paused[PAUSED in SQLite]
    Paused -->|Reconnect| Recover[GET /api/capabilities/workflows/session/id]
    Recover --> Resume[Hydrate WorkflowEngine & Resume]
```

## 7. Safety Orchestration

- Safety is evaluated before starting any workflow and on every incoming turn; `IMMEDIATE_DANGER` cancels active ordinary workflows immediately and yields to verified emergency guidance (`112` / `1098`).

```mermaid
flowchart TD
    Turn[Incoming Message] --> Check{classify_utterance}
    Check -->|IMMEDIATE_DANGER| Cancel[Cancel Active Workflow]
    Cancel --> Crisis[Immediate Danger Response]
    Check -->|ORDINARY| Continue[Advance Workflow / Planner]
```

## 8. Voice Integration

- LiveKit voice sessions recover paused workflows on `load_backend_context()`, support voice `"skip"` / `"cancel"` / `"yes"`, and never block audio loops during backend calls.

## 9. Monitoring & Performance

- `CapabilityObservabilityMetrics` (`GET /api/capabilities/metrics`) and `WorkflowMetrics` track workflow lifecycle counts, step executions, duration, retries, timeouts, and failures without logging raw journals, conversations, tokens, or PII.
- Async/await is used end-to-end with bounded concurrency and in-process SQLite persistence (no Redis/Celery/Kafka needed at current scale).

## 10. Database Changes

- Added `WorkflowInstances` table via EF Core migration `AddWorkflowInstances` (`DotNet_Project/Data/Migrations/`).

## 11. Testing Instructions & Deployment Considerations

```bash
cd voice-agent && .venv/bin/pytest
dotnet test --no-restore
```

- Ensure `dotnet ef database update` (or startup `db.Database.MigrateAsync()`) runs on deployment so `WorkflowInstances` exists in SQLite.

## 12. Known Limitations & Future Scaling

- In-memory `CapabilityObservabilityMetrics` resets on process restart (use OpenTelemetry/Prometheus exporter in multi-instance deployments).
- Multi-instance horizontal scaling of the Python voice worker would benefit from distributed locking or a durable queue (Redis/RabbitMQ) in a future phase.
