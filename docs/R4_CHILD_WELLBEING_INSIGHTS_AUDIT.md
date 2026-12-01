# MindCare R4 — Child-Facing Wellbeing Insights Audit

**Date:** 2026-12-01  
**Prerequisites Verified:** R1 (`WellbeingReportDataService`, `ReportingPeriod`, `ChildProfilePolicy`), R2 (`ReportFinding`, `AIReportValidationService`), and R3 (`ReportDisplayHelper`, `_ReportFindingsPartial`, parent report views) are complete with 107/107 tests passing.

---

## 1. Existing Child-Facing Experience

- **Entry point**: `Views/Child/Index.cshtml` links to `ChildController.DailyInsights` (`/Child/DailyInsights`).
- **Controller**: `ChildController.DailyInsights(string? date = null)` (`[Authorize(Roles = "Child")]`) resolves `ChildProfile` via `User.GetCurrentChildProfileAsync(db, userManager)` and calls `IDailyWellbeingAnalysisService.GetOrGenerateDailyReportAsync(profile.Id, parsedDate)` and `GetChildHistoryAsync(profile.Id)`.
- **ViewModel**: `ChildDailyInsightsViewModel` (`ViewModels/DailyWellbeingViewModels.cs`) contains `ChildName`, `ReportDate`, `GenerationStatus`, `GeneratedAt`, `Report` (`ChildDailyReportDto`), `EmotionThemes`, `History`, `StatusMessage`.
- **View**: `Views/Child/DailyInsights.cshtml` renders the daily AI reflection (`Greeting`, `ReflectionSummary`, `StrengthsHighlighted`, `SuggestedNextSteps`, `EncouragingClosing`), `EmotionThemes` badges, and `Recent Daily Reflections` history.

---

## 2. Existing Services & Models Reused

- `IWellbeingReportDataService` (`WellbeingReportDataService`) for R1 reporting-period aggregation (`ReportingPeriod.ForRollingSevenDays`).
- `IAIReportValidationService` (`AIReportValidationService`) for validated R2 evidence-grounded `ReportFinding`s.
- `ChildProfilePolicy` for exact age calculation, supported age range (`5–18`), adult/demo profile classification, and neutral pronoun handling.
- `ReportDisplayHelper` for semantic mood badges, icons, and word-boundary truncation.
- `IDailyWellbeingAnalysisService` for existing child daily reflection & history persistence.

---

## 3. Actual Privacy, Sharing, and Safeguarding Policy in Code

Inspection of `ParentController`, `WellbeingEvidenceService`, and `BuddySafetyEvaluator` confirms:
1. **What powers child insights**: Mood check-ins, journal reflection records, submitted wellbeing questionnaires, and completed relaxation sessions.
2. **What parents/guardians can access**:
   - Parents have access to parent-safe daily/weekly summaries, aggregated mood/activity counts, and any Support Requests the child chooses to send (`ParentController.DailyWellbeingSummary`, `WeeklyInsights`, `SupportRequests`), as well as linked child activity views (`DailyActivity`, `History`, `ChatHistory`).
   - Parent-only AI summaries (`ParentDailySummaryDto`) are **never** exposed to child endpoints (`DailyReportApiController` child routes and `ChildController.DailyInsights` only return `ChildReport`).
3. **Safeguarding (`BuddySafetyEvaluator`, `VoiceSafetyService`)**:
   - Immediate danger signals (e.g., self-harm, unsafe at home) trigger `BuddySafetyEvaluator.ImmediateDangerResponse` immediately—never delayed until report generation—and direct the child to a trusted adult or emergency services (India **112** / Childline **1098**).
   - Therefore, the child-facing privacy explanation must be honest: it must **not** promise total secrecy and must explain that safety concerns may require connecting with a trusted adult.

---

## 4. Authorization & Ownership Enforcement

- `ChildController` is decorated with `[Authorize(Roles = "Child")]`.
- Every child action resolves the profile exclusively from the authenticated `User` claims via `User.GetCurrentChildProfileAsync(db, userManager)`—ignoring any client-supplied `childProfileId`.
- `DailyWellbeingReportResult.ParentSummary` is never passed to `ChildDailyInsightsViewModel`.

---

## 5. Identified Gaps for R4

1. **No "My Wellbeing This Week" section**: `DailyInsights.cshtml` lacks the explicit R1 7-day rolling period summary, activity counts, and neutral missing-data framing.
2. **No "My Mood Journey" section**: `DailyInsights.cshtml` only shows flat `EmotionThemes` pills without a child-friendly mood breakdown/timeline or normalization message ("All feelings are normal and worth understanding").
3. **No evidence-linked "What Helps Me" section**: Suggestions are not linked to existing optional MindCare activities (`/Child/Breathing`, `/Child/Grounding`, `/Child/Affirmations`, `/Child/Journal`, `/Child/Buddy`, `/Child/Relaxation`).
4. **No "Small Wins and Personal Progress" section**: Effort-based, non-competitive recognition is missing.
5. **No child-facing Privacy Transparency section**: Children are not told what data powers insights, what parents can see, or how safety escalation works.
6. **Profile age handling**: `ChildDailyInsightsViewModel` does not yet carry `ChildProfileReportSummary` for age-appropriate / adult-demo profile framing.
