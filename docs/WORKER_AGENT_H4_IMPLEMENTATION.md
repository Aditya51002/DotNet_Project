# MindCare Universal Worker Agent — Phase H4: ASP.NET Action Executor

**Date:** 2026-12-01  
**Status:** Completed (H5–H6 not started)

---

## 1. Execution Architecture

```text
Python Worker Orchestrator (HttpCapabilityExecutor)
        |  POST /api/worker/actions/execute
        v
WorkerActionsController
        |  Cookie + Antiforgery OR X-MindCare-Service-Token + active VoiceSession
        v
WorkerActionCoordinator
        |-> CapabilityRegistry + Handler existence check
        |-> CapabilityAuthorizationService (role, buddy mode, parent-child ownership)
        |-> CapabilityParameterValidator (strict schema, unknown-field rejection)
        |-> Durable Idempotency (WorkerActionExecutions: unique UserId + IdempotencyKey)
        |-> Server-Authoritative Confirmation (WorkerActionConfirmations: one-time token)
        v
ActionExecutor -> Explicit ICapabilityHandler -> Existing MindCare Services -> SQLite
```

---

## 2. Implemented Capability Handlers

All 22 enabled H3 capabilities map to explicit `ICapabilityHandler` implementations (`CoreCapabilityHandlers.cs` + `ExtendedCapabilityHandlers.cs`):
- **Navigation (approved internal routes only)**: `navigation.open_page`, `navigation.open_journal`, `navigation.open_mood`, `navigation.open_insights`, `navigation.open_parent_dashboard`.
- **Wellbeing Exercises & Suggestions**: `breathing.start`, `game.start`, `activity.recommend` (`IActionPlanSuggestionService`).
- **Journal**: `journal.draft` (non-persisting), `journal.submit` (`IJournalService.SubmitAsync`, requires confirmation, never echoes private text), `journal.get_entries` (`IJournalService.GetHistoryAsync`, Child-only).
- **Mood**: `mood.record` (`IMoodService.CheckInAsync`), `mood.get_today` (`IMoodService.GetTodayEntriesAsync`).
- **Assessment**: `assessment.start` (`/Assessment/Index`), `assessment.get_history` (`IAssessmentService.GetHistoryAsync`).
- **Insights & Reports**: `insights.get_child_summary` (`IWellbeingReportDataService` + `ChildWellbeingInsightsBuilder`), `insights.get_weekly` (`IWeeklyInsightService`), `insights.get_daily_summary` (`IDailyWellbeingAnalysisService`), `reports.get_latest` (`IWellbeingReportDataService`).
- **Parent & Profile**: `parent.get_linked_children`, `parent.get_child_summary` (`IParentActivityService`), `profile.get_current` (`ApplicationDbContext`).

Startup logs a warning if any enabled capability lacks a registered handler (`ActionExecutor.FindUnimplementedEnabledCapabilities()`).

---

## 3. Idempotency & Persistence

- Entity `WorkerActionExecution` (`Models/WorkerActionModels.cs`, migration `AddWorkerActionExecutionAndConfirmation`) enforces a unique composite index on `(UserId, IdempotencyKey)` in SQLite.
- Reusing a key with a different `CapabilityId` or `InputHash` returns `409 Conflict` (`IDEMPOTENCY_CONFLICT`).
- Completed requests return cached results with `Status = AlreadyExecuted`, `Executed = false`, `AlreadyExecuted = true` across restarts (24h retention).
- Concurrent duplicate requests hit either `InProgress` or the unique constraint (`409 DUPLICATE_EXECUTION`).
- Failed executions can be retried with the same key via atomic status transition (`Failed -> InProgress`).
- **Known Limitation**: External non-DB side effects (e.g., AI text generation inside `IActionPlanSuggestionService`) are not two-phase transactional with SQLite; `InProgress` claiming prevents concurrent duplicate triggers, and DB-backed mutations (`MoodEntry`, `JournalEntry`) persist atomically before `WorkerActionExecution` is marked `Succeeded`.

---

## 4. Python Integration & Remaining Work

- `voice-agent/apps/agent/worker/capability_executor.py` (`HttpCapabilityExecutor`) calls `POST /api/worker/actions/execute` and maps `Succeeded`, `AlreadyExecuted`, `AwaitingConfirmation`, `Rejected`, and `Failed` into `CapabilityExecutionResult` and `ErrorCategory`.
- **Remaining**: Phase H5 (frontend confirmation UI & context wiring) and Phase H6 (full end-to-end reliability & security validation).
