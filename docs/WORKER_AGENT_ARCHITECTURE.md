# MindCare Universal Worker Agent — Target Hybrid Architecture

**Date:** 2026-12-01

---

## 1. Hybrid Architecture Overview

MindCare separates **natural-language reasoning & orchestration** (Python: LangChain + LangGraph) from **authoritative authorization, validation, business logic, and SQLite persistence** (ASP.NET Core).

```mermaid
flowchart LR
    UI["Razor / Global Buddy (Chat & Voice)"] -->|"Chat / Voice Request + PageContext"| API["ASP.NET Core (Chat / Voice / Capabilities)"]
    API -->|"Safety Pre-Check (BuddySafetyEvaluator / VoiceSafetyService)"| SAFE{"Immediate Danger?"}
    SAFE -->|"Yes"| ESC["Immediate Crisis Response (112 / 1098)"]
    SAFE -->|"No"| PY["Python Main AI Agent (LangChain + LangGraph)"]
    PY -->|"LangGraph Worker Orchestrator"| TOOLS["LangChain Tool Wrapper"]
    TOOLS -->|"POST /api/capabilities/execute (Service Token + Session/User + IdempotencyKey)"| EXEC["ASP.NET ActionExecutor"]
    EXEC -->|"Role + Ownership + Validation + Confirmation"| HAND["Capability Handlers -> EF Core -> SQLite"]
    HAND -->|"Structured Result"| PY
    PY -->|"Verified Response + Optional UI Action"| UI
```

---

## 2. Component Responsibilities

1. **Python Main AI Agent (LangChain)**:
   - Uses LangChain (`ChatGoogleGenerativeAI` / existing Gemini key) with structured output schemas (`Pydantic`) for intent classification, slot extraction, and response synthesis.
   - Binds ASP.NET `CapabilityDefinition` schemas dynamically as LangChain tools.
2. **Python Worker Orchestrator (LangGraph)**:
   - Manages typed `WorkerAgentState` across multi-step workflows, conditional routing, missing-information prompts, human-in-the-loop approval checkpoints (`interrupt`), and recovery.
   - Persists workflow checkpoints via `POST /api/capabilities/workflows` (`WorkflowPersistenceService` -> `WorkflowInstances` table in SQLite), never touching SQLite directly.
3. **ASP.NET Capability Registry & Action Executor**:
   - `ICapabilityRegistry` is the single source of truth for capability IDs, schemas, allowed roles, ownership requirements, and confirmation policies.
   - `IActionExecutor` revalidates authentication, role, child ownership, parameters, and confirmation on **every** invocation.

---

## 3. LangGraph Workflow & Lifecycle States

### Typed State (`WorkerAgentState`)
- `task_id`, `conversation_id`, `session_id`, `correlation_id`
- `user_role` (`Child` | `Parent`), `active_child_profile_id`
- `lifecycle_state`: `received` -> `understanding` -> `planning` -> `awaiting_information` -> `awaiting_approval` -> `executing` -> `verifying` -> `completed` | `failed` | `cancelled`
- `page_context` (sanitized untrusted UI state)
- `plan` (ordered capability steps), `pending_confirmation`, `execution_results`, `error`

```mermaid
flowchart TD
    R["1. Request Received"] --> U["2. Resolve User & Role Context"]
    U --> S["3. Synchronous Safety Pre-Check"]
    S -->|"ImmediateDanger"| CRISIS["Immediate Safeguarding Response"]
    S -->|"Safe"| IC["4. Intent Classification (LangChain)"]
    IC -->|"Chat Only"| RESP["12. Generate Buddy Reply"]
    IC -->|"Action Request"| CR["5. Context & Capability Discovery"]
    CR --> PL["6. Execution Planning"]
    PL --> MI{"7. Missing Required Info?"}
    MI -->|"Yes"| ASK["Ask User (awaiting_information)"]
    MI -->|"No"| AP{"8. Confirmation Required?"}
    AP -->|"Yes & Unconfirmed"| CONF["Request Approval (awaiting_approval)"]
    AP -->|"No or Confirmed"| EX["9. Invoke ASP.NET ActionExecutor"]
    EX --> VF["10. Verify Result & Handle Recovery"]
    VF --> RESP
```

---

## 4. Python-to-ASP.NET Communication Contract

### Request (`POST /api/capabilities/execute`)
```json
{
  "capabilityId": "journal.submit",
  "sessionId": "voice-or-chat-session-id",
  "taskId": "wf-12345",
  "conversationId": "conv-abc",
  "correlationId": "corr-999",
  "idempotencyKey": "wf-12345:step-2",
  "confirmedByUser": true,
  "approvalReference": "apr-token-or-turn-id",
  "childProfileId": null,
  "parameters": {
    "bestPart": "Played football with friends",
    "difficultPart": "Math homework",
    "dayDescription": "Felt happy overall",
    "emotion": "Happy"
  }
}
```
- **Auth**: `X-MindCare-Service-Token` (constant-time comparison) or authenticated ASP.NET Identity cookie + CSRF.
- **Timeouts & Retries**: `5s`–`10s` HTTP timeout; idempotent retries only on transient `5xx`/network errors using `idempotencyKey`.
- **Trust Boundary**: ASP.NET never trusts `user_role` or `childProfileId` from Python without verifying against `VoiceSession` / `ApplicationUser` / `ChildProfile.ParentUserId`.

---

## 5. Frontend Page Context Contract (Future H5)

```json
{
  "route": "/Child/Journal",
  "feature": "DailyJournal",
  "fields": [
    { "id": "bestPart", "label": "Best part of the day", "type": "textarea", "required": true, "maxLength": 4000, "hasValue": false }
  ],
  "availableActions": ["journal.draft", "journal.submit"]
}
```
Treated as **untrusted** input in prompts (`<untrusted_page_context>`) and never used for authorization.

---

## 6. Safety, Confirmation & Persistence Rules

- **Safety Precedence**: `BuddySafetyEvaluator` / `ParentBuddySafetyEvaluator` / `VoiceSafetyService` / Python `safety.py` run before LangGraph planning.
- **Confirmation Policy**: Navigation & read-only queries execute directly; form drafts execute when requested; `journal.submit`, `assessment.submit`, `action_plan.create`, and `memory.delete` require explicit `confirmedByUser = true`.
- **Conversation Continuity**: Both text chat and voice transcripts persist to `ChatMessages` / `ParentChatMessages` keyed by `ConversationId` with `ClientMessageId` idempotency.
