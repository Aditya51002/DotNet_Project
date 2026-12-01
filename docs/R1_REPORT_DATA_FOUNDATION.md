# MindCare R1 — Data Consistency & Report Generation Foundation

**Date:** 2026-12-01  
**Status:** Completed (awaiting approval before R2)

---

## 1. Original Architecture and Confirmed Problems

See [R1_REPORT_DATA_AUDIT.md](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/docs/R1_REPORT_DATA_AUDIT.md) for the full pre-implementation audit. Confirmed problems addressed in R1:

1. **Write/read timezone mismatch**: `JournalService` and `AssessmentService` recorded `DateOnly.FromDateTime(DateTime.UtcNow)` while `WeeklyInsightService` and `WellbeingEvidenceService` queried in `Asia/Kolkata`, causing records created between `18:30 UTC` and `23:59 UTC` (`00:00–05:29 IST`) to land on different calendar days.
2. **Duplicated aggregation logic**: `WeeklyInsightService` and `WellbeingEvidenceService` independently queried `MoodEntries`, `JournalEntries`, `Assessments`, and `ExerciseSessions`.
3. **Closed `TimeOnly.MaxValue` intervals**: `MoodService` and `ParentActivityService` used `<= TimeOnly.MaxValue` instead of half-open `[StartUtcInclusive, EndUtcExclusive)`.
4. **Weekly insight history bug**: `WeeklyInsightService.GetOrGenerateWeeklyInsightAsync` returned `BuildEmptyViewModel` when `TotalEmotionalRecords == 0` before checking `db.WeeklyInsights`, ignoring persisted historical/seeded insights.
5. **Unsupported wellbeing percentage scores**: `Report.cshtml` displayed `"Wellbeing score"`, `"Coping score"`, `"Connection score"`, and `"Lifestyle score"` percentages generated arbitrarily by Gemini or by a 2-question linear average.
6. **Missing child age validation & duplicated `CalculateAge`**: `ParentController.AddChild` allowed any DOB up to 100 years ago (e.g., age 22), and `CalculateAge` was duplicated across 5 files using `DateTime.UtcNow` with `Math.Max(1, age)` clamping.

---

## 2. Files Inspected

- **Services**: `DailyWellbeingAnalysisService.cs`, `WeeklyInsightService.cs`, `WellbeingEvidenceService.cs`, `JournalSentimentService.cs`, `AIContextService.cs`, `AIReportService.cs`, `ParentActivityService.cs`, `GeminiAiService.cs`, `MoodService.cs`, `JournalService.cs`, `AssessmentService.cs`, `WellbeingReportValidator.cs`, `WeeklyInsightValidator.cs`, `Voice/VoiceContextService.cs`.
- **Controllers**: `ParentController.cs`, `ChildController.cs`, `DailyReportApiController.cs`, `ReportApiController.cs`, `ParentApiController.cs`.
- **Models & Data**: `ChildProfile.cs`, `MoodEntry.cs`, `JournalEntry.cs`, `Assessment.cs`, `ExerciseSession.cs`, `DailyWellbeingReport.cs`, `WeeklyInsight.cs`, `AIReport.cs`, `ApplicationDbContext.cs`, `DbSeeder.cs`.
- **Views & ViewModels**: `Views/Parent/WeeklyInsights.cshtml`, `Views/Parent/DailyWellbeingSummary.cshtml`, `Views/Parent/Report.cshtml`, `Views/Parent/ChildDetails.cshtml`, `ViewModels/ChildCreateViewModel.cs`.
- **Tests**: `WeeklyInsightTests.cs`, `WellbeingEvidenceServiceTests.cs`, `AIReportServiceTests.cs`, `GeminiAiServiceTests.cs`, `Phase7ReleaseAuditTests.cs`.

---

## 3. Files Modified and Created

### Created
- `DotNet_Project/Services/ReportingTimeZone.cs`
- `DotNet_Project/DTOs/WellbeingReportDtos.cs`
- `DotNet_Project/Services/ChildProfilePolicy.cs`
- `DotNet_Project/Services/WellbeingReportDataService.cs`
- `DotNet_Project.Tests/ReportDataFoundationR1Tests.cs`
- `docs/R1_REPORT_DATA_AUDIT.md`
- `docs/R1_REPORT_DATA_FOUNDATION.md`

### Modified
- `DotNet_Project/Program.cs` (registered `IWellbeingReportDataService`)
- `DotNet_Project/Services/WellbeingEvidenceService.cs` (delegates aggregation to `WellbeingReportDataService`; stops surfacing `LatestAssessmentDomainSummary`)
- `DotNet_Project/Services/WeeklyInsightService.cs` (delegates `AggregateWeekAsync` to `WellbeingReportDataService`; checks persisted `WeeklyInsights` before `TotalEmotionalRecords == 0`)
- `DotNet_Project/Services/JournalService.cs`, `AssessmentService.cs`, `MoodService.cs`, `ParentActivityService.cs` (unified `ReportingTimeZone` + half-open intervals)
- `DotNet_Project/Services/DailyWellbeingAnalysisService.cs`, `AIReportService.cs`, `AIContextService.cs`, `GeminiAiService.cs`, `Voice/VoiceContextService.cs` (unified `ChildProfilePolicy.CalculateAge`; removed arbitrary `CategoryScoresJson` generation)
- `DotNet_Project/Controllers/ParentController.cs`, `ChildController.cs` (age validation in `AddChild`, `ReportingTimeZone` fallback dates, `WellbeingReportData` & `ChildProfileReportSummary` passed to `Report.cshtml`)
- `DotNet_Project/Views/Parent/Report.cshtml` (removed unsupported percentage score bars; added qualitative domain cards, 7-day data coverage, and age classification display)
- `DotNet_Project.Tests/AIReportServiceTests.cs`, `GeminiAiServiceTests.cs`, `WellbeingEvidenceServiceTests.cs` (updated score assertions to verify unsupported percentages are not generated/surfaced)

---

## 4. Reporting-Period Implementation

`ReportingPeriod` (`DotNet_Project/DTOs/WellbeingReportDtos.cs`) provides:
- `StartDate` (inclusive local `DateOnly`) and `EndDate` (inclusive local `DateOnly`)
- `EndExclusiveDate => EndDate.AddDays(1)`
- `TimeZoneId` (`"Asia/Kolkata"`), `PeriodKind` (`"SingleDay"`, `"RollingSevenDays"`, `"CalendarWeek"`, `"Custom"`), and stable `PeriodId`
- `StartUtcInclusive` and `EndUtcExclusive` computed via `ReportingTimeZone.LocalStartToUtc(...)`
- Factory helpers: `ForSingleDay`, `ForRollingSevenDays`, `ForCalendarWeek`, `ForRange`

---

## 5. Timezone and Boundary Rules

- `ReportingTimeZone` (`DotNet_Project/Services/ReportingTimeZone.cs`) standardizes on `Asia/Kolkata` (IST, UTC+05:30) with cross-platform fallback (`"Asia/Kolkata"` -> `"India Standard Time"` -> custom `+05:30`).
- All timestamp queries (`MoodEntries.CreatedAt`, `ExerciseSessions.CompletedAt`) use half-open UTC intervals: `ts >= period.StartUtcInclusive && ts < period.EndUtcExclusive`.
- All `DateOnly` queries (`JournalEntries.EntryDate`, `Assessments.AssessmentDate`) use `d >= period.StartDate && d < period.EndExclusiveDate`.
- Write-side date recording (`JournalService.SubmitAsync`, `AssessmentService.SubmitAsync`) now uses `ReportingTimeZone.GetToday()` so `EntryDate` and `AssessmentDate` match `Asia/Kolkata` local dates.

---

## 6. Shared Aggregation Architecture

`WellbeingReportDataService` (`IWellbeingReportDataService`) is the single shared aggregation service:
- Queries `ChildProfiles`, `MoodEntries`, `JournalEntries` (+ `JournalSentimentAnalyses` without raw text), `Assessments` (`Status == "Submitted"`), and `ExerciseSessions` (`WasCompleted == true`) with `.AsNoTracking()` and minimal projections.
- Both `WellbeingEvidenceService` (Daily Wellbeing Summary) and `WeeklyInsightService` (Weekly Insights) delegate their data aggregation to `WellbeingReportDataService`.
- `ParentController.Report` fetches 7-day context coverage from `WellbeingReportDataService` alongside the assessment `AIReport`.
- Missing records produce `0` counts, `HasMissingData = true`, and non-negative limitation notes (never treated as negative wellbeing).

---

## 7. Score Changes and Justification

- **Removed**: `"Wellbeing score"`, `"Coping score"`, `"Connection score"`, and `"Lifestyle score"` percentage bars from `Views/Parent/Report.cshtml`, `CategoryScoresJson` generation in `GeminiAiService.GenerateReportAsync` / `GenerateFallbackReport`, and `LatestAssessmentDomainSummary` in `WellbeingEvidenceService`.
- **Justification**: None of those 0–100 percentages had a documented or clinically defensible rubric (live Gemini invented integers; fallback averaged 2 Likert items with missing answers defaulting to 50).
- **Preserved**: Qualitative `OverallPattern` (`"Positive"`, `"Steady"`, `"Needs Attention"`), qualitative domain descriptions, strengths, gentle attention areas, and practical suggestions. Historical `AIReport.CategoryScoresJson` and `AIReportResponse.CategoryScores` remain schema-compatible for existing records without rendering unsupported percentages.

---

## 8. Profile Validation Behavior

`ChildProfilePolicy` (`DotNet_Project/Services/ChildProfilePolicy.cs`):
- Enforces supported child/teen age range **5 to 18 years (inclusive)** on `ParentController.AddChild`.
- Calculates exact age from `DateOfBirth` in `Asia/Kolkata` without `Math.Max(1, age)` clamping.
- Existing out-of-range/adult profiles (e.g., age 22) are **not** silently modified or clamped; `ChildProfilePolicy.BuildSummary` classifies them as `AdultOrOutOfRange` and formats them explicitly as `Adult / Out-of-Range Profile (Age 22)`.
- Uses neutral pronouns (`"they/them"`) when no validated pronoun preference exists; never infers pronouns from names.

---

## 9. Report Data Contract

`WellbeingReportData` (`ContractVersion = "1.0"`) exposes:
- `ChildProfile` (`ChildProfileReportSummary`)
- `ReportingPeriod` (`ReportingPeriod`)
- `DataCoverage` (`WellbeingDataCoverage`)
- `Mood` (`MoodStatistics`: totals, category counts, daily distribution, dates, trend summary)
- `Journal` (`JournalStatistics`: totals, dates, self-reported emotions, AI sentiment counts with non-clinical disclaimer)
- `Assessment` (`AssessmentStatistics`: completed count, dates, types, latest pattern)
- `Activity` (`ActivityStatistics`: completed relaxation sessions, categories, dates)
- `Limitations` (`List<string>`)

---

## 10. Authorization and Privacy Checks

- `WellbeingReportDataService.GetParentReportDataAsync` verifies `ChildProfile.ParentUserId == parentUserId` before returning data.
- Projections never load raw `JournalEntry` text (`BestPart`, `DifficultPart`, `DayDescription`, `HelpRequired`), `MoodEntry.Reason`, or `ChatMessages`.
- Existing parent/child authorization on `ParentController`, `DailyReportApiController`, and `ReportApiController` is preserved.

---

## 11. Database Migrations

No database migrations were required. All existing SQLite tables and columns (`ChildProfiles`, `AIReports.CategoryScoresJson`, `WeeklyInsights`, `DailyWellbeingReports`) remain compatible with historical data.

---

## 12. Tests Added and Results

Added `DotNet_Project.Tests/ReportDataFoundationR1Tests.cs` (6 test methods):
- `DateWindow_HalfOpenBoundaries_MonthAndYearTransitions_AreExact`
- `DateWindow_MonthTransition_AndRollingSevenDays_ConsistentAcrossServices`
- `Aggregation_WeeklyAndReportDataService_MatchOnIdenticalCalendarWeek`
- `Aggregation_EmptyData_AndCrossParentIsolation`
- `ChildProfilePolicy_AgeCalculation_BirthdayBoundary_AndAdultHandling`
- `AddChild_RejectsAdultAge22_AndReportDoesNotShowUnsupportedPercentageScores`

---

## 13. Build and Test Results

- `dotnet test DotNet_Project.Tests/DotNet_Project.Tests.csproj --no-restore`: **100 passed, 0 failed, 0 skipped (100 total)**.

---

## 14. Known Limitations

- Legacy `AIReport` rows already persisted in SQLite still retain `CategoryScoresJson` in the database for backwards compatibility, though `Report.cshtml` no longer renders percentage bars from them.
- `ReportingTimeZone` currently defaults to `Asia/Kolkata` across the application; per-user timezone preferences are not yet stored.

---

## 15. Remaining Work for R2

- Enhance AI report intelligence and prompt grounding using `WellbeingReportData` (e.g., citing exact verified counts, temporal patterns, and limitations from `WellbeingReportData` rather than raw or ad-hoc summaries).
- Add structured evidence-citation validation in `WellbeingReportValidator` and `WeeklyInsightValidator` against `WellbeingReportData`.
