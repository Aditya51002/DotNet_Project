# MindCare R5 — Report Reliability, Safety & Validation Audit

**Date:** 2026-12-01  
**Prerequisites Verified:** R1–R4 implemented in code and verified with 110/110 passing tests.

---

## 1. End-to-End Reporting Lifecycle

1. **Request & Auth**: `ParentController` (`[Authorize(Roles = "Parent")]`), `DailyReportApiController`, `ReportApiController`, and `ChildController` (`[Authorize(Roles = "Child")]`) enforce role authorization and ownership (`ParentUserId == parentId` or `User.GetCurrentChildProfileAsync`).
2. **Reporting Period**: `ReportingPeriod` (`Asia/Kolkata`) defines `[StartUtcInclusive, EndUtcExclusive)`.
3. **Aggregation**: `WellbeingReportDataService` executes `.AsNoTracking()` projections without N+1 queries or raw private text.
4. **Evidence & Context**: `WellbeingEvidenceService` and `WeeklyInsightService` build parent-safe `EvidenceRecords` and `WellbeingReportData`.
5. **Gemini & Validation**: `GeminiAiService` calls Gemini with 10s–15s timeouts; `WellbeingReportValidator`, `WeeklyInsightValidator`, and `AIReportValidationService` validate output deterministically.
6. **Persistence & Caching**: `DailyWellbeingReports` (`(ChildProfileId, ReportDate)` unique), `WeeklyInsights` (`(ChildProfileId, WeekStartDate)` unique), and `AIReports` (`AssessmentId` unique).
7. **Rendering**: Razor views (`DailyWellbeingSummary.cshtml`, `WeeklyInsights.cshtml`, `Report.cshtml`, `_ReportFindingsPartial.cshtml`, `Child/DailyInsights.cshtml`) HTML-encode all text with `@` (zero `@Html.Raw` across all views).

---

## 2. Confirmed Gaps & Risks

1. **Failed Regeneration Overwrites Valid Completed Daily Report (`DailyWellbeingAnalysisService.GetOrGenerateDailyReportAsync`)**:
   - When `existing.GenerationStatus == DailyReportStatuses.Completed` and `forceRegenerate = true`, if Gemini fails or times out (`status == Fallback`), the current code overwrites `existing.ChildReportJson`, `existing.ParentSummaryJson`, and `existing.GenerationStatus = Fallback`—destroying a previously valid report.
2. **Failed Regeneration Overwrites Valid Weekly Insight (`WeeklyInsightService.GetOrGenerateWeeklyInsightAsync`)**:
   - When `existing` is already persisted and `forceRegenerate = true`, if `geminiAiService.GenerateWeeklyInsightAsync` returns `null`, the current code overwrites `existing.Summary` with `BuildDeterministicSummary`.
3. **Structured Observability**:
   - Services log warnings on errors, but lack structured lifecycle timing/outcome logs (`ReportType`, `ChildProfileId`, `PeriodId`, `GenerationStatus`, `ElapsedMs`, `UsedFallback`) for normal operations without PII.

---

## 3. Existing Safeguards Confirmed Intact

- **Safeguarding**: `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, and `VoiceSafetyService` run synchronously on chat/voice inputs and never wait for Gemini report generation.
- **Rendering**: Zero `@Html.Raw` in `Views/`; activity URLs are allowlisted in `WeeklyInsightValidator.MapActivity` and `ChildWellbeingInsightsBuilder`.
- **Concurrency**: `DailyWellbeingAnalysisService` uses per-`(childProfileId, reportDate)` `SemaphoreSlim` locks + DB unique index fallback.

---

## 4. Proposed R5 Fixes (Minimal & Focused)

1. Preserve existing `Completed` `DailyWellbeingReport` when `forceRegenerate` fails (`status == Fallback`), returning the preserved report without overwriting DB state.
2. Preserve existing `WeeklyInsight` when `forceRegenerate` fails (`aiResult is null`), returning the preserved report without overwriting DB state.
3. Add privacy-safe structured logging (`ReportType`, `ChildProfileId`, `PeriodId`, `Status`, `ElapsedMs`) in `DailyWellbeingAnalysisService` and `WeeklyInsightService` (never logging prompts, raw journal text, mood reasons, chat transcripts, or API keys).
4. Add comprehensive R5 tests (`ReportReliabilityR5Tests.cs`) covering cross-child/out-of-period evidence rejection, failed regeneration preservation, concurrent generation, XSS/HTML encoding, safeguarding independence, and privacy-safe logging.
