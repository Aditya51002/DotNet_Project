# MindCare R5 — Safety, Validation & Report Reliability

**Date:** 2026-12-01  
**Status:** Completed (Final phase of the MindCare AI Report Generation Roadmap R1–R5)

---

## 1. Final Reporting Architecture

1. **R1 Data Foundation**: `ReportingTimeZone` (`Asia/Kolkata`), `ReportingPeriod` (`[StartUtcInclusive, EndUtcExclusive)`), `ChildProfilePolicy` (age `5–18`, neutral pronouns, explicit adult/demo handling), and `WellbeingReportDataService` (single shared `.AsNoTracking()` aggregation engine).
2. **R2 Evidence-Grounded AI**: `ReportFinding` (4-layer model: Observation, Interpretation, Limitations, Recommendation) + `AIReportValidationService` (deterministic evidence-reference verification against `WellbeingReportData.EvidenceRecords`).
3. **R3 Parent Presentation**: `ReportDisplayHelper` + `_ReportFindingsPartial.cshtml` across `DailyWellbeingSummary.cshtml`, `WeeklyInsights.cshtml`, and `Report.cshtml`.
4. **R4 Child Insights**: `ChildWellbeingInsightsBuilder` + `ChildController.DailyInsights` + `Views/Child/DailyInsights.cshtml` with child-scoped data, optional activities, small wins, and honest privacy transparency.
5. **R5 Hardening & Reliability**: Non-destructive failed regeneration preservation, structured privacy-safe logging, XSS/rendering verification, and end-to-end reliability tests.

---

## 2. Evidence-Validation Strategy

`AIReportValidationService` enforces deterministic server-side checks:
- Rejects malformed/empty JSON, missing required fields, and invalid enums.
- Verifies every `EvidenceReference` (`SourceType`, `SourceId`, `Date`, `Value`) against `WellbeingReportData.EvidenceRecords` (which is strictly scoped to the requested `ChildProfileId` and `ReportingPeriod`).
- Rejects cross-child IDs, out-of-period IDs, duplicate references, contradictory counts, unsupported `EvidenceStrength` on insufficient data, missing limitations, and diagnostic/privacy-violating terms.

---

## 3. AI Failure, Regeneration & Persistence Behavior

- **Daily Wellbeing Summary (`DailyWellbeingAnalysisService`)**:
  - Per-`(childProfileId, reportDate)` `SemaphoreSlim` locks prevent concurrent duplicate generation.
  - Cooldown (`DailyWellbeing:RegenerationCooldownMinutes`) prevents excessive Gemini calls.
  - If `forceRegenerate = true` on an existing `Completed` report fails (`status == Fallback`), the existing valid report is **preserved** (`ErrorCode = "REGENERATION_FAILED_PRESERVED"`).
- **Weekly Insights (`WeeklyInsightService`)**:
  - Checks persisted `WeeklyInsights` before empty-week short-circuiting.
  - If `forceRegenerate = true` on an existing persisted `WeeklyInsight` fails (`aiResult is null`), the existing valid report is **preserved**.

---

## 4. Safeguarding Integration

- `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, and `VoiceSafetyService` run synchronously on user messages and never wait for Gemini report generation.
- Emergency resources (India **112** and Childline **1098**) remain authoritative and unaffected by report generation failures.

---

## 5. Privacy, Authorization & Rendering Security

- Parent endpoints verify `ChildProfile.ParentUserId == parentUserId`; child endpoints resolve `User.GetCurrentChildProfileAsync`.
- Raw `JournalEntry` text, `MoodEntry.Reason`, `ChatMessages`, `ParentChatMessages`, and `VoiceSession` transcripts are never exposed in parent reports or logs.
- Zero `@Html.Raw` usages exist across `DotNet_Project/Views/`; all AI strings are HTML-encoded by Razor. Activity URLs are allowlisted in `WeeklyInsightValidator.MapActivity` and `ChildWellbeingInsightsBuilder`.

---

## 6. Logging & Diagnostics

- `DailyWellbeingAnalysisService` and `WeeklyInsightService` emit structured `ILogger` events (`ReportReused`, `ReportPersisted`, `RegenerationPreservedExisting`) with `ChildProfileId`, `ReportDate`/`WeekStart`, `Status`/`UsedAi`, and `ElapsedMs`—never logging prompts, raw journal text, mood reasons, or API keys.

---

## 7. Automated Test Coverage

Added `DotNet_Project.Tests/ReportReliabilityR5Tests.cs` (4 test methods):
- `EvidenceIntegrity_RejectsCrossChildAndOutOfPeriodEvidence`
- `FailedRegeneration_DoesNotOverwriteValidCompletedDailyOrWeeklyReports_AndLogsSafely`
- `RenderingSecurity_HtmlAndScriptInjectionAreEncodedInRazorViews`
- `Safeguarding_RemainsIndependentOfReportGeneration`

---

## 8. Known Limitations

- Live Gemini API calls and Python `voice-agent` tests were not executed in this offline/sandboxed session (all .NET tests use deterministic mocked/stubbed AI responses).
- Visual browser screenshots were not captured in this headless CLI session.
