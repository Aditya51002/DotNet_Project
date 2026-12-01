# Phase H8.1 — Runtime Integration Repair Implementation

**Date:** 2026-12-01

## 1. Unified Conversation Identity (Issue A)
- **`MindCareContextService` (`ResolveActiveConversationIdAsync`, `ResolveContextAsync`, `ClearConversationContextAsync`)**: Added authoritative server-side active conversation lookup ignoring `"default"`, excluding `WorkflowStates.Completed` tombstones, persisting `Completed` tombstones even when ending conversations before worker context exists, and expiring only temporary `PendingClarification` state (2h) while keeping active logical conversations intact.
- **`LiveKitTokenService` & `VoiceSessionService`**: Included authoritative `conversation_id` inside LiveKit dispatch metadata JWTs and resolved/reused the parent/child's active logical `ConversationId` when starting voice sessions, seeding initial durable context.
- **`VoiceContextService`**: Strictly scoped `GetConversationHistoryAsync` to the active `conversationId` without leaking messages from previous ended conversations.
- **`WorkerRuntimeService`, `mindcare_assistant.py`, `main.py`**: Added `parse_mindcare_dispatch_metadata` extracting `conversation_id`, synced authoritative `conversation_id` across `MindCareAssistant`, and replaced `"default"` fallback with user/session-scoped non-`"default"` IDs.

## 2. Signed Text-Chat Worker Callback Auth & Parameter/Persistence Fixes
- **`WorkerExecutionTokenService`**: Added HMAC-SHA256 signed `WorkerExecutionGrant` tokens (`X-MindCare-Execution-Token`) issued by `WorkerBuddyController.Turn` for text turns.
- **`WorkerCapabilitiesController`, `WorkerActionsController`, `CapabilitiesController`, `WorkerBuddyController`**: Accepted validated `X-MindCare-Execution-Token` alongside `X-MindCare-Service-Token` for text turns while re-verifying user existence, ASP.NET Identity roles, and child ownership, and preserving existing H4/H6 voice session rejection rules.
- **Python Clients**: Forwarded `X-MindCare-Execution-Token` and `correlation_id` in `HttpCapabilityClient`, `HttpCapabilityExecutor`, and `HttpWorkflowStateStore`; fixed `stepsJson` serialization and `?sessionId=` lookup; escaped `{routeKey}` / `{childName}` braces in `IntentClassifier`; filtered step parameters against discovered `allowed_parameters` in `planner.py`.

## 3. Explicit Request Routing (Issue B)
- Added `WorkerRoutingCategories`, `WorkerRoutingStatuses`, and `WorkerRequestRouter` (`DTOs/WorkerBuddyDtos.cs`, `Services/Capabilities/WorkerRequestRouter.cs`).
- Updated `WorkerBuddyController.Turn`, `WorkerRuntimeService.handle_turn`, and `MindCareAssistant.evaluate_capability` so application-specific requests never silently fall back to `ParentBuddyService`/`ChatService` or legacy planner — returning explicit `503 ServiceUnavailable` / `ExecutionFailed` responses when worker or capabilities fail, while keeping ordinary supportive conversation on `ParentBuddyService`/`ChatService` and immediate danger on safeguarding.

## 4. Standardized Report Contracts (Issue D)
- Updated `ExtendedCapabilityHandlers.cs` (`InsightsGetWeeklyHandler`, `InsightsGetDailySummaryHandler`, `MoodGetTrendsHandler`, `ReportsGetLatestHandler`, `AssessmentGetHistoryHandler`) with `StandardizedReportHelpers.VerifyAuthorizedChildAsync` (separating `InvalidChild`, `Unauthorized`, `NotGenerated`, `NoData`, and `Success`) and standardized contract fields (`contractVersion="2.0"`, `resultState`, `childProfileId`, `childName`, `resourceType`, `reportId`, `periodStart`, `periodEnd`, `retrievedAtUtc`, `source`, `summary`, `metrics`, `routeKey`).
- Enriched `insights.get_weekly` with `reportId` (via `WeeklyInsightViewModel.ReportId`), `observations`, `areasForSupport`, `recommendations`, `findings`, `dataLimitations`, and real `previousWeekComparison` computed via `IWeeklyInsightService.AggregateWeekAsync`, and enriched `reports.get_latest` with latest `AIReport` highlights.

## 5. Voice & Text Navigation Delivery (Issue E)
- Added `[HttpGet("/Child/Mood")]` and `[HttpGet("/Child/Insights")]` route aliases on `ChildController` so all role-allowlisted routes resolve cleanly.
- Implemented `POST /api/worker/buddy/confirm-navigation` on `WorkerBuddyController` to re-validate role allowlist + `?childId=` ownership and persist confirmed navigation state (`LastNavigatedRoute`, `NavigationConfirmedAtUtc`).
- Updated `_FloatingBuddy.cshtml`, `Parent/Buddy.cshtml`, `Parent/VoiceBuddy.cshtml`, `Child/VoiceBuddy.cshtml`, `floating-buddy.js`, `voice-buddy.js`, and `buddy.js` with role-separated allowlists, `topic === 'navigation'` handling in `voice-buddy.js`, intentional navigation unload guards, and cross-reload `mindcare-pending-nav-confirm` backend confirmation.
