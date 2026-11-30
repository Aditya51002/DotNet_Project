# H2 — MindCare Worker Orchestrator Implementation

**Status:** Implemented (In-Process Async Orchestrator, Registry, Confirmation Store & Handler Contract)

---

## 1. Architecture

```text
Main AI (MindCareAssistant)
  │  CapabilityRequest (Pydantic-validated)
  ▼
WorkerOrchestrator
  ├── 1. Deduplication / Idempotency Check (request_id)
  ├── 2. Safety Gate (safety.classify_utterance -> block IMMEDIATE_DANGER)
  ├── 3. TrustedExecutionContext & Role Authorization (child_buddy vs parent_buddy)
  ├── 4. CapabilityRegistry Lookup & Parameter Validation
  ├── 5. PendingConfirmationStore (TTL=300s, user_id + session_id bound)
  └── 6. Async Handler Execution (asyncio.wait_for timeout + error normalization)
```

> **Note:** H2 uses lightweight in-process async orchestration (`asyncio.Task` + `asyncio.wait_for`). It is not a distributed durable job queue (no Celery/Redis/RabbitMQ).

---

## 2. Core Components

- **Contracts ([capabilities.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/capabilities.py)):**
  - `ExecutionLifecycleState`: `RECEIVED`, `VALIDATING`, `WAITING_FOR_CONFIRMATION`, `QUEUED`, `RUNNING`, `COMPLETED`, `FAILED`, `REJECTED`, `CANCELLED`.
  - `CapabilityErrorCode`: `UNKNOWN_CAPABILITY`, `INVALID_REQUEST`, `INVALID_PARAMETERS`, `UNAUTHORIZED`, `CONFIRMATION_REQUIRED`, `CONFIRMATION_EXPIRED`, `EXECUTION_FAILED`, `HANDLER_UNAVAILABLE`, `TIMEOUT`, `INTERNAL_ERROR`.
  - `TrustedExecutionContext`: Server/session-derived identity (`user_id`, `mode`, `child_profile_id`, `session_id`, `request_id`, `correlation_id`, `language`, `requested_at`, `confirmed_by_user`).
- **Orchestrator & Handlers ([orchestrator.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/orchestrator.py)):**
  - `CapabilityHandler` (ABC): `capability_name`, `requires_confirmation`, `timeout_seconds`, `validate_parameters`, `execute`.
  - `CapabilityRegistry`: Explicit allowlist registration (rejects duplicate registrations; no dynamic imports or LLM-generated handler names).
  - `PendingConfirmationStore`: In-memory TTL store enforcing `request_id` + `user_id` + `session_id` ownership and expiration (`CONFIRMATION_EXPIRED`).
  - `WorkerOrchestrator`: Coordinates lifecycle, `confirm_and_dispatch`, `cancel`, and user-safe error normalization without leaking stack traces.

---

## 3. Main AI Integration

- `MindCareAssistant.evaluate_capability` tracks pending confirmations per session and resolves explicit confirmations (`"yes"`, `"confirm"`, `"haan"`, `"go ahead"`) via `WorkerOrchestrator.confirm_and_dispatch`.
- `StubWorkerOrchestrator` remains as a thin alias over `WorkerOrchestrator` with an empty registry for H1 backward compatibility.
