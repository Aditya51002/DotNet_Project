# MindCare R2 — AI Report Generation Audit

**Date:** 2026-12-01  
**Prerequisite Verification:** R1 (`WellbeingReportDataService`, `ReportingPeriod`, `ReportingTimeZone`, `ChildProfilePolicy`, `docs/R1_REPORT_DATA_AUDIT.md`, `docs/R1_REPORT_DATA_FOUNDATION.md`) verified and all 6 R1 tests + 94 existing tests passing (100/100).

---

## 1. Current AI Report-Generation Architecture

MindCare uses `IGeminiAiService` (`GeminiAiService`) as the single gateway to Google Gemini (`gemini-flash-lite-latest` default) across three parent report experiences:

1. **Daily Wellbeing Summary** (`DailyWellbeingAnalysisService`):
   - Builds `WellbeingEvidenceSnapshot` via `WellbeingEvidenceService` (backed by `WellbeingReportDataService`).
   - Runs a 3-stage Gemini pipeline:
     1. `GenerateSharedWellbeingAnalysisAsync(evidence, age, grade)` -> `SharedWellbeingAnalysisDto`
     2. `GenerateChildDailyReportAsync(sharedAnalysis, evidence, childName, age)` -> `ChildDailyReportDto`
     3. `GenerateParentDailySummaryAsync(sharedAnalysis, parentSafeEvidence, childName, age)` -> `ParentDailySummaryDto`
   - Validates each stage with `WellbeingReportValidator` (up to 2 attempts per stage) and falls back to deterministic summaries (`DailyReportStatuses.Fallback` / `PartialFallback` / `InsufficientData`) without overwriting valid completed reports.

2. **Weekly Insights** (`WeeklyInsightService`):
   - Aggregates a Monday–Sunday `Asia/Kolkata` calendar week via `WellbeingReportDataService` into `WeeklyAggregationResult`.
   - Enforces `MinimumRecordsForPatterns = 3` before calling `GeminiAiService.GenerateWeeklyInsightAsync(aggregation)`.
   - Parses output with `WeeklyInsightValidator.TryParseAndValidate`, appends system limitations (`AppendSystemLimitations`), and persists to `WeeklyInsights`.

3. **Detailed Assessment Report** (`AIReportService` + `ParentController.Report`):
   - Calls `GeminiAiService.GenerateReportAsync(assessment, childProfile, answers)` and persists `AIReport` (1:1 with `Assessment`).

---

## 2. How Source Records Reach Gemini

- **Weekly Insights**: Receives only `WeeklyAggregationResult` (aggregate counts, no source record IDs, no per-day mood sequence, no child age/classification).
- **Daily Wellbeing Summary**: Receives `WellbeingEvidenceSnapshot` / `ParentSafeWellbeingEvidenceDto` (aggregate counts + 4 generic observation strings, no individual record IDs or per-day breakdown).
- **Detailed Report**: Receives the 10 `AssessmentAnswer` items + child age/grade, without surrounding 7-day `WellbeingReportData` context.
- **Privacy**: Raw `JournalEntry` text (`BestPart`, `DifficultPart`, `DayDescription`, `HelpRequired`), `MoodEntry.Reason`, `ChatMessages`, `ParentChatMessages`, and `VoiceSession` transcripts are **never** sent to parent report prompts.

---

## 3. Confirmed Weaknesses

1. **No Traceable Evidence References**:
   - `WeeklyInsightAiResult`, `SharedWellbeingAnalysisDto`, and `ParentDailySummaryDto` return flat `List<string>` observations without `sourceType`, `sourceId`, `date`, `value`, or `evidenceStrength`.
2. **No Deterministic Evidence Verification**:
   - `WeeklyInsightValidator` only checks JSON syntax, non-empty `Summary`, and string caps.
   - `WellbeingReportValidator` checks field lengths, `OverallTone`/`ConfidenceLevel` enums, and keyword blacklists, but cannot detect fabricated record IDs, wrong dates, wrong values, or counts that contradict `WellbeingReportData`.
3. **No 4-Layer Finding Structure**:
   - Observed facts, cautious interpretations, limitations, and recommendations are not structurally linked per finding.
4. **Missing Child Age / Profile Context in Weekly Insights**:
   - `WeeklyAggregationResult` does not pass child age or `IsAdultOrOutOfRange` to Gemini.
5. **Detailed Report Unvalidated**:
   - `GeminiAiService.GenerateReportAsync` deserializes `GeminiReportPayload` directly without server-side validation for diagnostic/prohibited terms or evidence grounding.

---

## 4. Safety & Privacy Verification

- `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, and `VoiceSafetyService` handle immediate safeguarding independently of report generation and remain completely untouched.

---

## 5. Proposed R2 Changes (Minimal & Ponytail-Compliant)

1. **Evidence-Grounded Models (`DotNet_Project/DTOs/EvidenceGroundedReportDtos.cs`)**:
   - `EvidenceSourceType` (`MoodEntry`, `JournalEntry`, `Assessment`, `ExerciseSession`), `EvidenceStrength` (`Insufficient`, `Limited`, `Moderate`, `Strong`), `FindingCategory` (`Mood`, `Journal`, `Assessment`, `Activity`, `Coverage`).
   - `EvidenceReference` (`SourceType`, `SourceId`, `Date`, `Value`).
   - `ReportFinding` (`Id`, `Category`, `Title`, `Observation`, `Evidence`, `Interpretation`, `EvidenceStrength`, `Limitations`, `Recommendation`).
   - `EvidenceRecordCatalog` (parent-safe allowlisted source records with real DB IDs, dates, and non-sensitive values: mood category, journal date + self-reported emotion/AI sentiment, assessment date + pattern, exercise type).
2. **Deterministic Validation (`AIReportValidationService`)**:
   - Validates JSON, required fields, enums, evidence references against `EvidenceRecordCatalog` (rejecting unknown `SourceId`, wrong `Date`, wrong `Value`, duplicate refs, and empty evidence on pattern claims), enforces limitations when insufficient, and checks non-clinical/privacy boundaries.
3. **Prompt & Pipeline Integration**:
   - Pass `EvidenceRecordCatalog` + `WellbeingReportData` context to Gemini for Daily and Weekly reports, validate structured `List<ReportFinding>` via `AIReportValidationService`, and generate deterministic evidence-linked fallback findings when Gemini is unavailable or fails validation.
   - Attach validated `Findings` to `WeeklyInsightViewModel`, `ParentDailySummaryDto` / `DailyWellbeingReportResult`, and `AIReportResponse` (preserving backwards-compatible fields and existing Razor views).
