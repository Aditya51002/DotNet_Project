# MindCare — AI Context Engine Phase 0 Architecture Audit & Preparation

**Status:** Audit & Blueprint Only (No application code or migrations modified in Phase 0)  
**Target Stack:** ASP.NET Core MVC (.NET 10), EF Core + SQLite, ASP.NET Core Identity, Razor Views + Bootstrap 5, Google Gemini API, xUnit + `WebApplicationFactory`

---

## 1. Current Architecture & Service Responsibilities

| Component | File | Current Responsibility |
|---|---|---|
| `IGeminiAiService` / `GeminiAiService` | `Services/GeminiAiService.cs` | Single gateway to Google Gemini HTTP API (`gemini-flash-lite-latest` default). Handles assessment questions, assessment `AIReport`, Child Buddy (`BuddySafetyEvaluator`), Parent Buddy (`ParentBuddySafetyEvaluator`), journal sentiment (`10s` timeout), weekly insights, and 3-stage daily wellbeing analysis. |
| `IWellbeingEvidenceService` / `WellbeingEvidenceService` | `Services/WellbeingEvidenceService.cs` | Aggregates daily (`Asia/Kolkata` today) and 7-day context (`today - 6` to `today`) from `MoodEntries`, `JournalEntries` + `JournalSentimentAnalyses`, submitted `Assessments` + `AIReport`, and completed `ExerciseSessions`. Enforces `MinimumRecordsForPatterns = 3` and builds `ParentSafeWellbeingEvidenceDto` via explicit allowlist. |
| `IDailyWellbeingAnalysisService` / `DailyWellbeingAnalysisService` | `Services/DailyWellbeingAnalysisService.cs` | Orchestrates 3-stage daily report generation (shared analysis → child report → parent summary), validation, 1-retry fallback, `Stale` marking, cooldown (`DailyWellbeing:RegenerationCooldownMinutes`), and idempotent upserts on `(ChildProfileId, ReportDate)`. |
| `IWellbeingReportValidator` / `WellbeingReportValidator` | `Services/WellbeingReportValidator.cs` | Validates JSON, required fields, string/list lengths, allowed enums, diagnostic terms, unsubstantiated claims (`<3` records), prohibited private content/quotes in parent output, and age-inappropriate items. |
| `DailyWellbeingBackgroundService` | `Services/DailyWellbeingBackgroundService.cs` | Hosted `BackgroundService` that runs at `DailyWellbeing:ExecutionTimeIst` (`20:00` IST default) for eligible children lacking a `Completed` report for today. |
| `IWeeklyInsightService` / `WeeklyInsightService` | `Services/WeeklyInsightService.cs` | Aggregates Monday–Sunday IST weeks and generates/persists `WeeklyInsight` records for parents with `WeeklyInsightValidator`. |
| `IChatService` / `ChatService` | `Services/ChatService.cs` | Persists `ChatMessages` (`child`/`buddy`) scoped by `(ChildProfileId, ConversationId)` and passes the last 6 messages of that single conversation to `GeminiAiService.GenerateBuddyReplyAsync`. |
| `IParentBuddyService` / `ParentBuddyService` | `Services/ParentBuddyService.cs` | Persists `ParentChatMessages` (`parent`/`buddy`) scoped by `(ParentUserId, ConversationId)` and passes the last 6 messages of that single conversation to `GeminiAiService.GenerateParentBuddyReplyAsync`. |
| `IAIReportService` / `AIReportService` | `Services/AIReportService.cs` | Generates and formats per-assessment `AIReport` records. |
| `IJournalSentimentService` / `JournalSentimentService` | `Services/JournalSentimentService.cs` | Extracts non-clinical sentiment/emotions (`JournalSentimentAnalysis`) from journal text on submission and serves parent-safe `JournalInsightDto` lists. |

---

## 2. Existing Data & Context Flow

```text
Child Check-ins (MoodEntry, JournalEntry, Assessment, ExerciseSession)
   ├──► WellbeingEvidenceService (IST today + 7-day window, >=3 pattern rule)
   │       ├──► WellbeingEvidenceSnapshot ──► DailyWellbeingAnalysisService ──► ChildDailyReportDto
   │       └──► ParentSafeWellbeingEvidenceDto (allowlisted) ────────────────► ParentDailySummaryDto
   └──► WeeklyInsightService (Mon–Sun IST) ───────────────────────────────────► WeeklyInsight

Child Buddy (ChatController -> ChatService)
   └──► Last 6 ChatMessages (current ConversationId only) + ChildProfile ────► GeminiAiService.GenerateBuddyReplyAsync

Parent Buddy (ParentBuddyController -> ParentBuddyService)
   └──► Last 6 ParentChatMessages (current ConversationId only) + FullName ───► GeminiAiService.GenerateParentBuddyReplyAsync
```

### Key Observations
1. **Chat features have zero wellbeing context:** `ChatService` only passes `ChildProfile` metadata + last 6 messages of the active `ConversationId`. `ParentBuddyService` only passes `ApplicationUser.FullName` + last 6 messages of the active `ConversationId` and has no child-scoped context at all.
2. **No cross-conversation continuity:** Starting a new Buddy conversation loses awareness of prior wellbeing trends or recent daily/weekly summaries.
3. **Duplicate aggregation logic:** `WeeklyInsightService.AggregateWeekAsync` and `WellbeingEvidenceService.BuildEvidenceSnapshotAsync` both independently query `MoodEntries`, `JournalEntries` + `JournalSentimentAnalyses`, `Assessments` + `AIReport`, and `ExerciseSessions` with `GetKolkataTimeZone()` and `MinimumRecordsForPatterns = 3`.
4. **Existing fallback & validation are strong:** `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, `WeeklyInsightValidator`, and `WellbeingReportValidator` already enforce non-clinical, age-appropriate, and privacy boundaries.

---

## 3. Existing Database Entities Relevant to AI Context

All stored in SQLite via `ApplicationDbContext`:
- `ApplicationUser` (`FullName`, `MustChangePassword`)
- `ChildProfile` (`ChildUserId` unique, `ParentUserId` indexed, `ChildName`, `DateOfBirth`, `Gender`, `GradeOrAgeGroup`)
- `MoodEntry` (`ChildProfileId`, `Mood`, `Reason` [private], `CreatedAt`)
- `JournalEntry` (`ChildProfileId`, `EntryDate` unique per child, `BestPart`/`DifficultPart`/`DayDescription`/`HelpRequired` [private], `Emotion`)
- `JournalSentimentAnalysis` (`JournalEntryId` unique, `Sentiment`, `EmotionIndicators`, `AIInsight` [parent-safe])
- `Assessment` + `AssessmentAnswer` + `AIReport` (`AssessmentId` unique, `CategoryScoresJson`, `OverallPattern`, `Summary`)
- `ExerciseSession` (`ChildProfileId`, `ExerciseType`, `WasCompleted`, `CompletedAt`)
- `WeeklyInsight` (`(ChildProfileId, WeekStartDate)` unique, `Summary`, `ObservationsJson`, `AreasForSupportJson`, `RecommendationsJson`, `DataLimitationsJson`)
- `DailyWellbeingReport` (`(ChildProfileId, ReportDate)` unique, `ChildReportJson`, `ParentSummaryJson`, `EvidenceSnapshotJson`, `DataCoverageJson`, `GenerationStatus`, `GeneratedAt`, `LastAttemptedAt`)
- `ChatMessage` (`(ChildProfileId, ConversationId, CreatedAt)`, `Sender`, `Message` [child-private])
- `ParentChatMessage` (`(ParentUserId, ConversationId, CreatedAt)`, `Sender`, `Message` [parent-private])

---

## 4. Security, Privacy & Isolation Boundaries

1. **Identity & Ownership Enforcement:**
   - Child endpoints (`ChatController`, `DailyReportApiController` child routes, `ChildController`) resolve `ChildProfile` via `User.GetCurrentChildProfileAsync(db, userManager)` and ignore any client-supplied `childProfileId`.
   - Parent endpoints (`ParentController`, `DailyReportApiController` parent routes, `WellbeingEvidenceService.BuildParentSafeEvidenceAsync`, `DailyWellbeingAnalysisService.GetParentDailyReportAsync`) verify `ChildProfile.ParentUserId == parentUserId`.
2. **Parent-Safe Allowlist:**
   - `ParentSafeWellbeingEvidenceDto` excludes `MoodEntry.Reason`, `JournalEntry` raw text fields (`BestPart`, `DifficultPart`, `DayDescription`, `HelpRequired`), `ChatMessages`, `ParentChatMessages`, and `SupportRequest` private notes.
   - `WellbeingReportValidator.ValidateParentSummary` rejects prohibited privacy terms and verbatim quotations (`>25` chars).
3. **Identified Risks to Guard Against in Phase 1:**
   - **Cross-child bleed in Parent Buddy:** If Parent Buddy gains optional `childId` context in Phase 1, `ParentUserId` ownership MUST be verified on every `SendMessage` call, and context from Child A must never bleed into a conversation about Child B.
   - **Prompt injection / untrusted text:** User-provided chat messages and evidence must remain clearly separated in formatted prompts.
   - **Over-sized prompts:** Unbounded history concatenation could exceed token budgets or dilute safety rules; strict item and character caps are required.

---

## 5. Proposed Phase 1 Architecture

### A. `IAIContextService` / `AIContextService`
Central read-only context builder reusing `IWellbeingEvidenceService` and persisted `DailyWellbeingReport` / `WeeklyInsight` records:
```csharp
public interface IAIContextService
{
    Task<ChildContextDto?> BuildChildContextAsync(
        int childProfileId,
        CancellationToken cancellationToken = default);

    Task<ParentContextDto?> BuildParentContextAsync(
        string parentUserId,
        int childProfileId,
        CancellationToken cancellationToken = default);
}
```
- **Child context:** Calls `BuildEvidenceSnapshotAsync(childProfileId)` + loads latest `DailyWellbeingReport.ChildReportJson` (last 1–3 days) + recent `ChatConversationSummaryDto` titles/dates (bounded, no raw journal text unless explicitly permitted).
- **Parent context:** Verifies `ChildProfile.ParentUserId == parentUserId`, calls `BuildParentSafeEvidenceAsync(parentUserId, childProfileId)` + loads latest `DailyWellbeingReport.ParentSummaryJson` and `WeeklyInsight.Summary` (bounded). Never loads `ChatMessages`, `ParentChatMessages`, or raw `JournalEntry` text.

### B. `ChildContextDto` & `ParentContextDto`
- `ChildContextDto`: `ChildProfileId`, `ChildFirstName`, `Age`, `GradeOrAgeGroup`, `ReportingDate`, `IsSufficientForPatterns`, `RecentMoodCounts`, `ActivityCompletionCounts`, `RecentObservations`, `LatestChildDailyReflectionSummary`, `MissingSources`.
- `ParentContextDto`: `ChildProfileId`, `ChildName`, `Age`, `ReportingDate`, `ParentSafeEvidence` (`ParentSafeWellbeingEvidenceDto` reused directly), `LatestParentDailySummary`, `LatestWeeklyInsightSummary`, `DataLimitations`.

### C. `IAIContextFormatter` / `AIContextFormatter`
Converts `ChildContextDto` or `ParentContextDto` into a bounded, deterministic prompt block (e.g., `<= 1500` chars):
- Explicit IST date and 7-day window.
- Clear section headers (`[WELLBEING EVIDENCE - AGGREGATED]`, `[DATA LIMITATIONS]`, `[PRIOR AI SUMMARY - NON-CLINICAL]`) separate from `[USER MESSAGE]`.
- Explicit `"Insufficient data (<3 records)"` marker when `!IsSufficientForPatterns`.
- No raw journal quotes, no internal IDs/emails.

### D. `AIContextSummaryService` Evaluation (No New Entity Needed)
- **Decision:** **Do not add a new database entity or EF Core migration in Phase 1.**
- **Rationale:** `DailyWellbeingReport` (daily child & parent summaries + coverage) and `WeeklyInsight` (weekly parent summary + observations) already persist audience-separated, validated historical summaries in SQLite with unique constraints. Reusing these tables avoids schema bloat, duplicate storage, and extra retention/privacy surfaces.

---

## 6. Files to Create or Modify in Phase 1

- **Create:**
  - `DTOs/AIContextDtos.cs` (`ChildContextDto`, `ParentContextDto`)
  - `Services/AIContextService.cs` (`IAIContextService`, `AIContextService`)
  - `Services/AIContextFormatter.cs` (`IAIContextFormatter`, `AIContextFormatter`)
  - `DotNet_Project.Tests/AIContextServiceTests.cs`
- **Modify (Minimal, Opt-in Integration):**
  - `Program.cs` (register `IAIContextService` and `IAIContextFormatter`)
  - `Services/ChatService.cs` & `Services/GeminiAiService.cs` (optionally enrich Child Buddy prompt via `IAIContextService` + `IAIContextFormatter`, preserving `BuddySafetyEvaluator` and fallback behavior if context/Gemini fails)
  - `Services/ParentBuddyService.cs` & `Controllers/ParentBuddyController.cs` (optional `childId` parameter with strict `ParentUserId` verification, passing parent-safe formatted context only)

---

## 7. Existing Test Audit & Phase 1 Test Plan

### Existing Coverage Verified
- `CrossChildIsolationTests.cs`, `Phase7ReleaseAuditTests.cs`: Parent-child ownership and cross-child isolation across MVC & API.
- `ChatAndParentBuddyTests.cs`, `ChatServiceTests.cs`, `Phase6SupportAndSafetyTests.cs`: Child Buddy safety tiers, Parent Buddy safety evaluator, and conversation persistence.
- `JournalSentimentTests.cs`, `WeeklyInsightTests.cs`: Journal privacy, sentiment fallback, and weekly insight aggregation/validation.
- `WellbeingEvidenceServiceTests.cs`, `DailyWellbeingAnalysisTests.cs`, `DailyWellbeingIntegrationTests.cs`: IST boundaries, `<3` threshold, parent-safe allowlist, validator rejections, fallback, concurrency, and route auth.

### Required Phase 1 Tests
1. Parent A cannot retrieve Child B's `ParentContextDto` (`null` / `404`).
2. Child A cannot retrieve Child B's `ChildContextDto` (`null` / `403`).
3. `ParentContextDto` and formatted parent prompt never include raw journal text (`BestPart`, `DifficultPart`, `DayDescription`, `HelpRequired`), mood `Reason`, or `ChatMessages`.
4. `ChildContextDto` is strictly scoped to authenticated `ChildProfileId`.
5. Historical summaries (`DailyWellbeingReport`, `WeeklyInsight`) never mix separate children's records.
6. `AIContextService` / Gemini failure never breaks existing `ChatService` or `ParentBuddyService` replies.
7. Insufficient data (`<3` records) is explicitly labeled in formatted context.
8. Formatted context output is strictly length-bounded.
