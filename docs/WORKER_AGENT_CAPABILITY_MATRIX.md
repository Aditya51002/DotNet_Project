# MindCare Universal Worker Agent — Capability Matrix

**Date:** 2026-12-01

This matrix inventories existing and proposed capabilities for the ASP.NET `ICapabilityRegistry` and `IActionExecutor`.

| Capability ID | Group | Purpose | Required Inputs | Output | Allowed Roles | Ownership Check | Confirmation | Status / Dependency |
|---|---|---|---|---|---|---|---|---|
| `navigation.open_page` | Navigation | Navigate user to an allowlisted MindCare route | `routeKey` (enum), optional `childId` | `{ url, label }` | `Child`, `Parent` | `childId` owned by `Parent` | No | **New** handler + allowlist |
| `ui.get_page_context` | Navigation | Read sanitized active page/form context | `route`, `fields[]` | Normalized context DTO | `Child`, `Parent` | Server validates route/IDs | No | **New** frontend context |
| `journal.draft` | Journaling | Prepare an editable journal draft | `topic?`, `emotion?` | `{ draftFields }` | `Child` | `ChildUserId` | No | **Exists** (`CoreCapabilityHandlers`) |
| `journal.submit` | Journaling | Persist daily journal entry | `bestPart`, `difficultPart`, `dayDescription`, `helpRequired?`, `emotion?` | `{ journalEntryId, entryDate }` | `Child` | `ChildUserId` | **Yes** | **Exists** (`CoreCapabilityHandlers`) |
| `journal.get_history` | Journaling | List child's recent journal dates/entries | `page?`, `size?` | `{ totalCount, entries[] }` | `Child` | `ChildUserId` | No | **New** (`JournalService`) |
| `mood.record` | Mood | Record a mood check-in | `mood` (enum), `reason?` | `{ moodEntryId, createdAt }` | `Child` | `ChildUserId` | No | **Exists** (`CoreCapabilityHandlers`) |
| `mood.get_today` | Mood | Get today's recorded mood check-ins | — | `{ date, entries[] }` | `Child` | `ChildUserId` | No | **New** (`MoodService`) |
| `assessment.start` | Assessments | Generate/load 10 assessment questions | — | `{ questions[] }` | `Child` | `ChildUserId` | No | **New** (`GeminiAiService`) |
| `assessment.submit` | Assessments | Submit 10 assessment answers | `answers[10]` | `{ assessmentId, status }` | `Child` | `ChildUserId` | **Yes** | **New** (`AssessmentService`) |
| `insights.get_child` | Insights | Retrieve child's 7-day wellbeing summary | `date?` | `ChildDailyInsightsDto` | `Child` | `ChildUserId` | No | **New** (`WellbeingReportDataService`) |
| `insights.get_weekly` | Insights | Retrieve parent-safe weekly insights | `childId`, `weekStart?` | `WeeklyInsightViewModel` | `Parent` | `ParentUserId` owns `childId` | No | **New** (`WeeklyInsightService`) |
| `insights.get_daily` | Insights | Retrieve parent-safe daily summary | `childId`, `date?` | `ParentDailySummaryDto` | `Parent` | `ParentUserId` owns `childId` | No | **New** (`DailyWellbeingAnalysisService`) |
| `breathing.start` | Activities | Launch breathing exercise | `style?`, `durationMinutes?` | `{ url, style, duration }` | `Child` | `ChildUserId` | No | **Exists** (`CoreCapabilityHandlers`) |
| `game.start` | Activities | Launch Grounding or Affirmations | `gameType` (enum) | `{ url, gameType }` | `Child` | `ChildUserId` | No | **Exists** (`CoreCapabilityHandlers`) |
| `memory.list` | Chat & Memory | List user's saved AI memories | — | `AIMemoryItemDto[]` | `Child`, `Parent` | Owner-scoped | No | **New** (`AIMemoryService`) |
| `memory.delete` | Chat & Memory | Delete a specific AI memory item | `memoryId` | `{ deleted }` | `Child`, `Parent` | Owner-scoped | **Yes** | **New** (`AIMemoryService`) |
| `parent.list_children` | Parent | List children linked to parent | — | `{ children[] }` | `Parent` | `ParentUserId` | No | **New** (`ParentActivityService`) |
| `action_plan.create` | Parent | Create a wellbeing action plan | `childId`, `title`, `items[]` | `{ planId }` | `Parent` | `ParentUserId` owns `childId` | **Yes** | **New** (`ActionPlanService`) |
| `profile.get_summary` | Profile | Read safe profile summary (age/group) | `childId?` | `ChildProfileReportSummary` | `Child`, `Parent` | Owner-scoped | No | **New** (`ChildProfilePolicy`) |
