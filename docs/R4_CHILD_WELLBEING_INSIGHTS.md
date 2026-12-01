# MindCare R4 — Child-Facing Wellbeing Insights

**Date:** 2026-12-01  
**Status:** Completed (awaiting approval before R5)

---

## 1. Implemented Features

Extended `/Child/DailyInsights` (`Views/Child/DailyInsights.cshtml`) into a supportive, non-judgmental child-facing wellbeing insights experience with:
- **My Wellbeing This Week**: Exact 7-day rolling period (`Asia/Kolkata`), activity counts (mood check-ins, journal reflections, relaxation sessions, questionnaires), neutral missing-data framing, and zero arbitrary scores or peer comparisons.
- **My Mood Journey**: Semantic mood badges (`ReportDisplayHelper.GetMoodPresentation`), check-in date timeline (without internal IDs), normalization ("All feelings are normal and worth understanding"), and graceful empty state.
- **What Helps Me**: Evidence-linked, optional activity suggestions (`ChildWellbeingInsightsBuilder.BuildHelpfulActivities`) connecting to `/Child/Breathing`, `/Child/Grounding`, `/Child/Affirmations`, `/Child/Journal`, and `/Child/Buddy`.
- **Small Wins & Personal Progress**: Effort-only recognition (`ChildWellbeingInsightsBuilder.BuildSmallWins`) with zero competitive gamification, streaks, or missed-day guilt.
- **Your Privacy & Safety**: Honest, age-appropriate explanation matching MindCare's actual sharing and safeguarding policy (including parent visibility and immediate safety guidance for 112 / Childline 1098).
- **Preserved Existing Features**: Daily reflection (`ChildDailyReportDto`), refresh button, and `Recent Daily Reflections` history remain intact.

---

## 2. Architecture & Data Flow

1. `ChildController.DailyInsights` (`[Authorize(Roles = "Child")]`) resolves the authenticated child via `User.GetCurrentChildProfileAsync(db, userManager)`.
2. Calls `IDailyWellbeingAnalysisService.GetOrGenerateDailyReportAsync` and `GetChildHistoryAsync` (child-only `ChildDailyReportDto`, never `ParentDailySummaryDto`).
3. Calls `IWellbeingReportDataService.GetReportDataAsync(profile.Id, ReportingPeriod.ForRollingSevenDays(reportDate))` for R1 stats and `IAIReportValidationService.BuildDeterministicFindings` for R2 evidence.
4. Calls `ChildProfilePolicy.BuildSummary`, `ChildWellbeingInsightsBuilder.BuildSmallWins`, and `ChildWellbeingInsightsBuilder.BuildHelpfulActivities`.
5. Renders `ChildDailyInsightsViewModel` in `Views/Child/DailyInsights.cshtml`.

---

## 3. Child-Facing Insights Contract (`ChildDailyInsightsViewModel`)

- `ChildName`, `ReportDate`, `ContextStartDate`, `ContextEndDate`, `ProfileSummary` (`ChildProfileReportSummary`)
- `GenerationStatus`, `GeneratedAt`, `Report` (`ChildDailyReportDto`)
- `DataCoverage` (`WellbeingDataCoverage`), `MoodCounts`, `MoodTimeline` (`List<EvidenceRecordItem>`)
- `Findings` (`List<ReportFinding>`), `SmallWins` (`List<string>`), `HelpfulActivities` (`List<ChildActivitySuggestion>`)
- `EmotionThemes`, `History` (`List<ChildDailyReportHistoryItem>`), `StatusMessage`

---

## 4. Privacy & Age-Appropriate Presentation

- Never exposes `ParentDailySummaryDto`, internal record IDs, or AI prompt internals to children.
- Privacy card accurately states what parents can view (activity counts, mood categories, wellbeing summaries, activity history, and Support Requests) without promising total secrecy.
- Uses `ChildProfilePolicy.BuildSummary` to handle out-of-range/demo profiles explicitly (`Demo / Out-of-Range Profile (Age N)`) and neutral pronouns (`"they/them"`).

---

## 5. Safety Integration

- `BuddySafetyEvaluator` and `VoiceSafetyService` remain untouched and immediate; urgent safety signals never wait for report generation.

---

## 6. Test Coverage

Added `DotNet_Project.Tests/ChildWellbeingInsightsR4Tests.cs` (3 test methods):
- `ChildWellbeingInsightsBuilder_BuildsEffortSmallWins_AndOptionalActivities`
- `ChildDailyInsights_EnforcesRoleAuth_ChildIsolation_PrivacyTransparency_AndNoParentLeak`
- `SafetyPathway_RemainsImmediateAndIndependent`

---

## 7. Known Limitations

- Visual browser screenshots were not captured in this headless CLI session.
- `MoodTimeline` displays up to the 10 most recent mood check-in dates in the 7-day window.

---

## 8. Files Created and Modified

### Created
- `DotNet_Project/Services/ChildWellbeingInsightsBuilder.cs`
- `DotNet_Project.Tests/ChildWellbeingInsightsR4Tests.cs`
- `docs/R4_CHILD_WELLBEING_INSIGHTS_AUDIT.md`
- `docs/R4_CHILD_WELLBEING_INSIGHTS.md`

### Modified
- `DotNet_Project/ViewModels/DailyWellbeingViewModels.cs`
- `DotNet_Project/Controllers/ChildController.cs`
- `DotNet_Project/Views/Child/DailyInsights.cshtml`
