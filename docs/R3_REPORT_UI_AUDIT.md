# MindCare R3 — Parent Report UI & Presentation Audit

**Date:** 2026-12-01  
**Prerequisites Verified:** R1 (`WellbeingReportDataService`, `ReportingPeriod`, `ChildProfilePolicy`) and R2 (`ReportFinding`, `AIReportValidationService`) are complete with 105/105 tests passing.

---

## 1. Existing Page Layouts & Contracts

| Experience | View | ViewModel / DTO | Controller Action |
|---|---|---|---|
| **Weekly Insights** | `Views/Parent/WeeklyInsights.cshtml` | `WeeklyInsightViewModel` | `ParentController.WeeklyInsights` |
| **Daily Wellbeing Summary** | `Views/Parent/DailyWellbeingSummary.cshtml` | `ParentDailySummaryViewModel` | `ParentController.DailyWellbeingSummary` |
| **Detailed Report** | `Views/Parent/Report.cshtml` | `AIReportResponse` | `ParentController.Report` |

All three pages use Bootstrap 5 + `wwwroot/css/dashboard.css` (`dashboard-wrap` / `report-wrap`, `dashboard-card`, `card-kicker`, `disclaimer`).

---

## 2. Confirmed Presentation & UX Issues

1. **Misleading "Positive Indicators" (`DailyWellbeingSummary.cshtml` + `ParentController.cs`)**:
   - `ParentController.DailyWellbeingSummary` puts *all* mood entries (including `Low` and `Worried`) into `Model.PositiveIndicators`, and `DailyWellbeingSummary.cshtml` renders them under `Positive Indicators` with green `bg-success-subtle text-success-emphasis` badges.
2. **Raw Database Table Names (`DailyWellbeingSummary.cshtml`)**:
   - Line 155 renders `@cov.SourceName` directly (`MoodEntries`, `JournalEntries`, `Assessments`, `ExerciseSessions`) instead of human-friendly labels (`Mood check-ins`, `Journal entries`, `Assessments completed`, `Relaxation sessions`).
3. **Unclear Reporting Periods**:
   - `DailyWellbeingSummary.cshtml` shows only `ReportDate` and `(7d)` without the explicit rolling 7-day date range (`StartDate – EndDate`).
   - `WeeklyInsights.cshtml` shows `WeekStartDate – WeekEndDate (Asia/Kolkata)` without explicitly labeling it as a `Calendar week`.
4. **R2 4-Layer `Findings` Not Displayed**:
   - `WeeklyInsightViewModel.Findings`, `ParentDailySummaryDto.Findings`, and `AIReportResponse.Findings` are populated by R2 but not yet rendered in any of the three views.
   - Views must present Recorded Observation, Possible Interpretation, Evidence Strength, Data Limitations, and Suggested Support separately—and **never** expose internal `SourceId` values or private journal/voice content.
5. **Mood Breakdown Missing in `WeeklyInsights.cshtml`**:
   - `Model.MoodCounts` is available on `WeeklyInsightViewModel` but not displayed with semantic category styling and icons/labels (ensuring color is not the only differentiator).
6. **Unsupported Scores**:
   - Already removed from `Report.cshtml` in R1; verified none remain in `WeeklyInsights.cshtml` or `DailyWellbeingSummary.cshtml`.
7. **Small Formatting & Responsive Issues**:
   - `DailyWellbeingSummary.cshtml` truncates history summaries at 100 chars mid-word (`s[..100] + "..."`).
   - `Report.cshtml` `.overall-score` circle (`115px x 115px`) needs `text-align: center; padding: .5rem;` and smaller font for `"Needs Attention"` so it doesn't overflow on mobile (`100px x 100px`).
   - All AI-generated text is rendered via Razor `@` encoding (HTML-safe, never `@Html.Raw`).

---

## 3. Accessibility & Responsive Checklist

- Semantic headings (`h1` -> `h2` -> `h3`), adequate contrast, non-color indicators (icons + text labels alongside semantic badge colors for moods), keyboard-accessible buttons/links, and mobile-friendly wrapping (`flex-wrap`, `text-break`).
