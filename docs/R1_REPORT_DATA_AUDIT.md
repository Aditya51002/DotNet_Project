# MindCare R1 — Report Data Consistency Audit

**Date:** 2026-12-01  
**Scope:** Parent Weekly Insights, Parent Daily Wellbeing Summary, Parent Detailed Report, and their shared backend services, models, controllers, and Razor views.

---

## 1. Existing Reporting Architecture

MindCare currently has three separate parent-facing report experiences, each backed by its own service and persistence model:

1. **Parent Weekly Insights** (`/Parent/WeeklyInsights`)
   - Controller: `ParentController.WeeklyInsights` / `ParentController.GenerateWeeklyInsight`
   - Service: `WeeklyInsightService` (`IWeeklyInsightService`) + `WeeklyInsightValidator`
   - Persistence: `WeeklyInsights` table (`WeeklyInsight` entity, unique on `(ChildProfileId, WeekStartDate)`)
   - AI Integration: `IGeminiAiService.GenerateWeeklyInsightAsync(WeeklyAggregationResult)`
   - View: `Views/Parent/WeeklyInsights.cshtml` (`WeeklyInsightViewModel`)

2. **Parent Daily Wellbeing Summary** (`/Parent/DailyWellbeingSummary`, `/api/daily-report/parent/*`)
   - Controller: `ParentController.DailyWellbeingSummary` / `DailyReportApiController`
   - Services: `DailyWellbeingAnalysisService` (`IDailyWellbeingAnalysisService`) + `WellbeingEvidenceService` (`IWellbeingEvidenceService`) + `WellbeingReportValidator` + `DailyWellbeingBackgroundService`
   - Persistence: `DailyWellbeingReports` table (`DailyWellbeingReport` entity, unique on `(ChildProfileId, ReportDate)`)
   - AI Integration: 3-stage pipeline via `IGeminiAiService` (`GenerateSharedWellbeingAnalysisAsync`, `GenerateChildDailyReportAsync`, `GenerateParentDailySummaryAsync`)
   - View: `Views/Parent/DailyWellbeingSummary.cshtml` (`ParentDailySummaryViewModel`)

3. **Parent Detailed Report (Assessment Report)** (`/Parent/Report`, `/api/report/{assessmentId}`)
   - Controller: `ParentController.Report` / `ReportApiController.GetReport`
   - Service: `AIReportService` (`IAIReportService`)
   - Persistence: `AIReports` table (`AIReport` entity, 1:1 with `Assessment`)
   - AI Integration: `IGeminiAiService.GenerateReportAsync(Assessment, ChildProfile, List<AssessmentAnswer>)`
   - View: `Views/Parent/Report.cshtml` (`AIReportResponse`)

---

## 2. Data Flow from SQLite to Report UI

- **MoodEntries** (`CreatedAt` UTC `DateTime`):
  - Written by `MoodService.CheckInAsync` using `DateTime.UtcNow`.
  - Read by `WeeklyInsightService.AggregateWeekAsync` (calendar week in `Asia/Kolkata`), `WellbeingEvidenceService.BuildEvidenceSnapshotAsync` (daily + rolling 7-day in `Asia/Kolkata`), and `ParentActivityService.GetDailyActivityAsync` (single UTC day).
- **JournalEntries + JournalSentimentAnalyses** (`EntryDate` `DateOnly`, `CreatedAt` UTC `DateTime`):
  - Written by `JournalService.SubmitAsync` using `DateOnly.FromDateTime(DateTime.UtcNow)` (UTC date!).
  - Read by `WeeklyInsightService` (`EntryDate >= monday && EntryDate <= sunday`), `WellbeingEvidenceService` (`EntryDate >= contextStart && EntryDate <= todayIst`), and `ParentActivityService` (`EntryDate == targetDate`).
- **Assessments + AssessmentAnswers + AIReports** (`AssessmentDate` `DateOnly`, `Status`, `CreatedAt` UTC `DateTime`):
  - Written by `AssessmentService.SubmitAsync` using `DateOnly.FromDateTime(DateTime.UtcNow)` (UTC date!).
  - Read by `WellbeingEvidenceService` (`Status == "Submitted"`, `AssessmentDate >= contextStart && AssessmentDate <= todayIst`), `AIReportService`, and `ParentController.Report`.
  - **Not read** by `WeeklyInsightService.AggregateWeekAsync`.
- **ExerciseSessions** (`CompletedAt` UTC `DateTime`, `WasCompleted` `bool`, `ExerciseType`):
  - Read by `WeeklyInsightService` (`WasCompleted && CompletedAt >= startUtc && CompletedAt < endExclusiveUtc`) and `WellbeingEvidenceService` (`WasCompleted && CompletedAt >= contextStartUtc && CompletedAt < endExclusiveUtc`).

---

## 3. Services Independently Calculating Similar Metrics

| Metric / Logic | `WeeklyInsightService` | `WellbeingEvidenceService` | `ParentActivityService` / `MoodService` | `AIReportService` / `GeminiAiService` / `AIContextService` |
|---|---|---|---|---|
| **Mood counts** | `AggregateWeekAsync` | `BuildEvidenceSnapshotAsync` | `GetDailyActivityAsync` / `GetTodayEntriesAsync` | — |
| **Journal counts & sentiment** | `AggregateWeekAsync` | `BuildEvidenceSnapshotAsync` | `GetDailyActivityAsync` | — |
| **Relaxation counts** | `AggregateWeekAsync` | `BuildEvidenceSnapshotAsync` | — | — |
| **Assessment counts** | *Omitted* | `BuildEvidenceSnapshotAsync` | `GetDailyActivityAsync` | `Report` |
| **Sufficiency threshold (`>= 3`)** | `TotalMoodCheckIns + TotalJournalEntries` | `moods + journals + assessments` | — | — |
| **Age calculation (`CalculateAge`)** | — | — | — | Duplicated in `DailyWellbeingAnalysisService`, `AIReportService`, `GeminiAiService`, `AIContextService`, `VoiceContextService` |

---

## 4. Date-Window Definitions for Each Screen

1. **Weekly Insights (`WeeklyInsightService`)**:
   - **Calendar week (Monday–Sunday)** in `Asia/Kolkata`.
   - `monday = weekStartDate` snapped back to `DayOfWeek.Monday`; `sunday = monday.AddDays(6)`.
   - UTC query interval for timestamps: `[monday 00:00 IST -> UTC, (sunday + 1) 00:00 IST -> UTC)` (half-open).
   - `DateOnly` query interval for journals: `EntryDate >= monday && EntryDate <= sunday`.
2. **Daily Wellbeing Summary (`WellbeingEvidenceService` / `DailyWellbeingAnalysisService`)**:
   - **Target day + Rolling 7-day context window** in `Asia/Kolkata`.
   - `todayIst` (or `reportDate`), `contextStart = todayIst.AddDays(-6)`.
   - Daily UTC interval: `[todayIst 00:00 IST -> UTC, todayIst.AddDays(1) 00:00 IST -> UTC)`.
   - 7-day UTC interval: `[contextStart 00:00 IST -> UTC, todayIst.AddDays(1) 00:00 IST -> UTC)`.
   - `DateOnly` interval: `>= contextStart && <= todayIst`.
3. **Detailed Report (`ParentController.Report` / `AIReportService`)**:
   - **Single assessment** (by `id` or latest assessment for `activeChild`). No 7-day window.
4. **Daily Activity (`ParentActivityService.GetDailyActivityAsync`)**:
   - **Single UTC day**: `DateOnly.FromDateTime(DateTime.UtcNow)`, `[MinValue, MaxValue]` inclusive.

---

## 5. Timezone Assumptions

- `WeeklyInsightService.GetKolkataTimeZone()` resolves `"Asia/Kolkata"` (falling back to `"India Standard Time"` or custom +05:30).
- **Confirmed mismatch:**
  - Read-side reporting (`WeeklyInsightService`, `WellbeingEvidenceService`, `DailyWellbeingAnalysisService`, `DailyWellbeingBackgroundService`, `ActionPlanService`) uses `Asia/Kolkata`.
  - Write-side services (`JournalService.SubmitAsync`, `AssessmentService.SubmitAsync`) and daily-activity endpoints (`MoodService.GetTodayEntriesAsync`, `ParentActivityService.GetDailyActivityAsync`, `ChildController.Index`, `ParentController.DailyWellbeingSummary` fallback date) use `DateOnly.FromDateTime(DateTime.UtcNow)`!
  - Between `18:30 UTC` and `23:59 UTC` (i.e. `00:00 IST` to `05:29 IST`), `DateTime.UtcNow` is the **previous calendar day** compared to `Asia/Kolkata`. A mood check-in at `01:00 IST` has `CreatedAt` counted on day `D` in IST, while a journal submitted at `01:00 IST` gets `EntryDate = D - 1` (UTC)!

---

## 6. Existing Score Calculations and Actual Formulas

1. **`GeminiAiService.GenerateReportAsync` (Live Gemini path, lines 126–132)**:
   - Prompts Gemini to invent 5 integer percentages (`0–100`) for `emotionalWellbeing`, `academicStress`, `socialRelationships`, `sleepAndLifestyle`, `selfConfidence`.
   - **No documented rubric or reproducible formula**; LLM-invented numbers.
2. **`GeminiAiService.GenerateFallbackReport` (Fallback path, lines 907–935)**:
   - Maps 5-point Likert answers (`Never=0, Rarely=25, Sometimes=50, Often=75, Always=100`, with Q3 inverted) across 2 questions per domain and averages them into `0–100` integers (`(Score(a) + Score(b)) / 2`).
   - Missing answers default silently to `"Sometimes"` (`50`)!
3. **`Views/Parent/Report.cshtml` (lines 58–61, 109–169)**:
   - Displays these unsupported percentages as progress bars labeled:
     - `"Wellbeing score"` (`@emotionalScore%`)
     - `"Coping score"` (`@academicScore%`)
     - `"Connection score"` (`@socialScore%`)
     - `"Lifestyle score"` (`@lifestyleScore%`)
   - Note: `SelfConfidence` is computed/stored in `CategoryScoresDto` but not even displayed in `Report.cshtml`.
4. **`WellbeingEvidenceService`**:
   - Copies `AIReport.CategoryScoresJson` into `WellbeingEvidenceSnapshot.LatestAssessmentDomainSummary` and `ParentSafeWellbeingEvidenceDto.LatestAssessmentDomainSummary`.

---

## 7. Potential Duplicate-Counting Problems

- `JournalEntries` has a unique index on `(ChildProfileId, EntryDate)`, preventing duplicate daily journals.
- `WeeklyInsights` has a unique index on `(ChildProfileId, WeekStartDate)`.
- `DailyWellbeingReports` has a unique index on `(ChildProfileId, ReportDate)`.
- `Assessments` allows multiple submissions per day; `ParentController.Report` takes the latest by `(AssessmentDate, CreatedAt)`.
- `MoodEntries` and `ExerciseSessions` allow multiple entries per day (expected).
- **Half-open vs closed interval risk**: `ParentActivityService` and `MoodService` use `CreatedAt >= startUtc && CreatedAt <= endUtc` with `TimeOnly.MaxValue` instead of `< endExclusiveUtc`. Using `[StartInclusive, EndExclusive)` everywhere eliminates boundary overlap/double-counting at midnight.

---

## 8. Child Profile Validation Behavior

- `ChildProfile` stores `DateOfBirth` (`DateOnly`), `Gender` (`string?`, optional, no pronoun field), `GradeOrAgeGroup` (`string?`). There is no separate stored `Age` column.
- **Confirmed Bug (`ParentController.AddChild`, lines 145–149)**:
  - Only validates `DateOfBirth > today` and `DateOfBirth < today.AddYears(-100)`.
  - Allows creating child profiles for adults (e.g., age 22, 50, 99) or infants/toddlers (age 0–4).
- **Confirmed Bug (`CalculateAge` duplication & clamping)**:
  - `DailyWellbeingAnalysisService`, `AIReportService`, and `GeminiAiService` clamp `Math.Max(1, age)` (hiding age 0 or negative ages) and use `DateTime.UtcNow` instead of `Asia/Kolkata` date.
  - `AIContextService` and `VoiceContextService` clamp `Math.Max(0, age)`.
- **Pronoun handling**:
  - `ChildProfile.Gender` is optional free text; no preferred pronoun field exists.
  - Views (`Report.cshtml`, `WeeklyInsights.cshtml`, `DailyWellbeingSummary.cshtml`) use neutral phrasing (`their`, `they`, `your child`).

---

## 9. Existing Tests and Uncovered Cases

- **Baseline test run (`2026-12-01`)**: `93 passed, 1 failed` (94 total).
  - **Existing failing test**: `Phase7ReleaseAuditTests.FullCrossChildAndCrossParentIsolation_AcrossAll8Domains` failed at line 195 (`Assert.Contains("AlphaUniqueWeeklySummary", weeklyA)`), because the test seeded `WeeklyInsight` for `2026-11-23` while the check-ins were created at `DateTime.UtcNow` (`2026-12-01`), and `WeeklyInsightService.GetOrGenerateWeeklyInsightAsync` returns `BuildEmptyViewModel` when `TotalEmotionalRecords == 0` **before** checking if a persisted `WeeklyInsight` already exists!
- **Uncovered cases**:
  - Half-open boundary tests at exact `StartInclusive` and `EndExclusive` across `MoodEntries`, `JournalEntries`, `Assessments`, `ExerciseSessions`.
  - Month and year transitions (e.g., Dec 28 – Jan 3).
  - Write-side vs read-side timezone alignment (`Asia/Kolkata` midnight between 18:30–23:59 UTC).
  - Child age range validation (`5–18`), birthday boundary age calculation, and adult/out-of-range profile handling.
  - Verification that unsupported percentage scores (`Wellbeing score`, `Coping score`, `Connection score`, `Lifestyle score`) are not presented.
  - Consistency of aggregate counts across `WellbeingReportDataService`, `WeeklyInsightService`, and `WellbeingEvidenceService` for identical windows.

---

## 10. Summary: Confirmed Bugs vs Possible Issues

### Confirmed Bugs
1. **Write/Read Timezone Mismatch**: `JournalService` and `AssessmentService` record `DateOnly.FromDateTime(DateTime.UtcNow)` while `WeeklyInsightService` and `WellbeingEvidenceService` query in `Asia/Kolkata`, causing late-night/early-morning IST records (18:30–23:59 UTC) to land on different dates.
2. **Weekly Insight History Ignored When Window Has 0 Records**: `WeeklyInsightService.GetOrGenerateWeeklyInsightAsync` checks `TotalEmotionalRecords == 0` before checking `db.WeeklyInsights`, ignoring persisted historical/seeded insights.
3. **Unsupported Percentage Scores Presented to Parents**: `Report.cshtml` displays `"Wellbeing score"`, `"Coping score"`, `"Connection score"`, and `"Lifestyle score"` percentages generated either arbitrarily by Gemini or by an undocumented 2-question linear average where missing answers default to 50.
4. **Missing Child Age Range Validation**: `ParentController.AddChild` accepts any DOB up to 100 years ago (allowing age 22+ or 0-year-old "child" profiles).
5. **Duplicated `CalculateAge` with `Math.Max(1, age)` Clamping**: 5 separate implementations using `DateTime.UtcNow` instead of `Asia/Kolkata`, silently clamping invalid ages to `1`.
6. **Duplicated Aggregation Logic**: `WeeklyInsightService` and `WellbeingEvidenceService` independently query and aggregate the same tables with different sufficiency rules (`Assessments` included in daily 7d, excluded in weekly).
7. **Inconsistent `TimeOnly.MaxValue` Boundary**: `ParentActivityService` and `MoodService` use `<= TimeOnly.MaxValue` instead of half-open `[StartInclusive, EndExclusive)`.

### Possible / Architectural Issues (Non-Blocking or Design Choices)
1. **Calendar Week vs Rolling 7-Day Window**: Weekly Insights uses Monday–Sunday calendar weeks, whereas Daily Wellbeing Summary uses a rolling 7-day context window (`[today - 6, today]`). Both are valid if explicitly labeled, but must share the same underlying aggregation service and timezone.
2. **Legacy `AIReport.CategoryScoresJson` Column**: Existing rows in SQLite contain `CategoryScoresJson`. We must preserve schema compatibility so historical `AIReport` rows remain readable without breaking deserialization.
