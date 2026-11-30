# MindCare — Phase 1: AI Context Engine Implementation

**Status:** Implemented  
**Stack:** ASP.NET Core MVC (.NET 10), EF Core 9 + SQLite, ASP.NET Core Identity, Razor Views + Bootstrap 5, Google Gemini API, xUnit + `WebApplicationFactory`

---

## 1. Implemented Architecture

The centralized AI Context Engine provides role-separated, privacy-safe, length-bounded historical wellbeing context to MindCare's AI features without duplicating evidence aggregation or adding new database tables.

```mermaid
flowchart LR
    DB[(SQLite: MoodEntry, JournalEntry, JournalSentimentAnalysis, Assessment, AIReport, ExerciseSession, DailyWellbeingReport, WeeklyInsight)]
    WE[WellbeingEvidenceService]
    ACS[AIContextService]
    CDTO[ChildContextDto]
    PDTO[ParentContextDto]
    FMT[AIContextFormatter]
    GEM[GeminiAiService]
    CB[ChatService / Child Buddy]
    PB[ParentBuddyService / Parent Buddy]

    DB --> WE
    DB --> ACS
    WE --> ACS
    ACS -->|Child-scoped| CDTO --> FMT
    ACS -->|Parent-authorized| PDTO --> FMT
    FMT --> GEM
    CB --> ACS
    CB --> GEM
    PB --> ACS
    PB --> GEM
```

---

## 2. New Interfaces, Services, and DTOs

| Component | File | Purpose |
|---|---|---|
| `ChildContextDto`, `ParentContextDto` | [AIContextDtos.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/DTOs/AIContextDtos.cs) | Separate role-specific context DTOs. `ChildContextDto` holds child-facing mood counts, activity counts, observations, and daily reflection summary. `ParentContextDto` wraps `ParentSafeWellbeingEvidenceDto` plus parent-safe daily/weekly summaries and data limitations. |
| `IAIContextService`, `AIContextService` | [AIContextService.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Services/AIContextService.cs) | Builds `ChildContextDto` (`BuildChildContextAsync`) and `ParentContextDto` (`BuildParentContextAsync`) using `AsNoTracking()` read-only queries and `IWellbeingEvidenceService`. |
| `IAIContextFormatter`, `AIContextFormatter` | [AIContextFormatter.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Services/AIContextFormatter.cs) | Formats context into deterministic, length-bounded (`<= 1500` chars default) prompt blocks with explicit `[WELLBEING EVIDENCE - AGGREGATED]`, `[DATA LIMITATIONS]`, and `[PRIOR AI SUMMARY - NON-CLINICAL]` sections. |

---

## 3. Existing Services Reused

- `IWellbeingEvidenceService` (`WellbeingEvidenceService`): Reused for IST 7-day window aggregation (`BuildEvidenceSnapshotAsync`) and parent-safe allowlist projection (`BuildParentSafeEvidenceAsync`), including the `MinimumRecordsForPatterns = 3` threshold.
- `DailyWellbeingReport` & `WeeklyInsight` persisted records: Reused for prior validated daily and weekly AI summaries.
- `BuddySafetyEvaluator` & `ParentBuddySafetyEvaluator`: Preserved for crisis detection and output safety enforcement.
- `DailyWellbeingAnalysisService` & `WeeklyInsightService`: Left intact with their existing validation and deterministic fallback behavior.

---

## 4. Child Context Generation Flow

1. `ChatController.SendMessage` resolves the authenticated child's `ChildProfile` via `User.GetCurrentChildProfileAsync` (ignoring any client-supplied ID).
2. `ChatService.SendMessageAsync` persists the child's message and loads the last 6 messages of the active `ConversationId`.
3. `ChatService` calls `IAIContextService.BuildChildContextAsync(childProfileId)` and `IAIContextFormatter.FormatChildContext(childContext)`.
4. `AIContextService` queries `ChildProfile`, calls `WellbeingEvidenceService.BuildEvidenceSnapshotAsync`, and reads the latest `DailyWellbeingReport.ChildReportJson` within the 7-day window.
5. `GeminiAiService.GenerateBuddyReplyAsync` injects the formatted context inside `<trusted_wellbeing_context>` tags, separate from `<untrusted_user_input>`.
6. If context retrieval fails, `ChatService` logs a warning (without sensitive text) and proceeds with the Buddy reply.

---

## 5. Parent Context Generation Flow

1. `ParentBuddyController.Index` populates owned `ChildProfile` options for the optional child selector in [Buddy.cshtml](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Views/Parent/Buddy.cshtml).
2. `ParentBuddyController.SendMessage` passes `request.ChildProfileId` (optional) to `ParentBuddyService.SendMessageAsync`.
3. When `childProfileId` is provided, `ParentBuddyService` verifies `ChildProfile.ParentUserId == parentUserId` (throwing `UnauthorizedAccessException` → `404 NotFound` if not owned).
4. `AIContextService.BuildParentContextAsync` re-verifies ownership, calls `WellbeingEvidenceService.BuildParentSafeEvidenceAsync`, and reads the latest `DailyWellbeingReport.ParentSummaryJson` and `WeeklyInsight` summary.
5. `AIContextFormatter.FormatParentContext` produces a bounded parent-safe block (`<trusted_parent_safe_context>`) for `GeminiAiService.GenerateParentBuddyReplyAsync`.

---

## 6. Gemini Integration Changes

- Added optional `formattedContext` overloads on `IGeminiAiService` (`GenerateBuddyReplyAsync`, `GenerateParentBuddyReplyAsync`) with default interface implementations so existing test stubs remain compatible.
- Separated system instructions, `<trusted_wellbeing_context>` / `<trusted_parent_safe_context>`, and `<untrusted_user_input>` in Gemini prompts.
- Added explicit instructions not to sound like continuous monitoring, not to invent events absent from context, and to acknowledge data limitations (`< 3` records).
- Preserved existing API key configuration, fallback responses, and safety evaluators.

---

## 7. Security and Privacy Safeguards

- **Child Isolation:** `ChildContextDto` queries are strictly filtered by `ChildProfileId` and exclude `ParentSummaryJson` and other children's records.
- **Parent Authorization (Anti-IDOR):** `AIContextService.BuildParentContextAsync` and `ParentBuddyService.SendMessageAsync` verify `ChildProfile.ParentUserId == parentUserId` on every request.
- **Data Separation:** `ParentContextDto` and `FormatParentContext` never load or include `JournalEntry` raw text (`BestPart`, `DifficultPart`, `DayDescription`, `HelpRequired`), `MoodEntry.Reason`, `ChatMessages`, or `ParentChatMessages`.
- **Prompt Injection & Size Bounds:** `AIContextFormatter` strips newlines/brackets from dynamic strings and enforces a strict character cap (`1500` chars default).

---

## 8. Database Changes

None. Per the Phase 0 audit decision, existing `DailyWellbeingReport` and `WeeklyInsight` tables satisfy historical summary persistence requirements without adding schema bloat or migrations.

---

## 9. Test Coverage

Added [AIContextServiceTests.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project.Tests/AIContextServiceTests.cs) covering:
- Child context scoping and cross-child isolation.
- Parent context privacy (exclusion of raw journal text, mood reasons, and private child chats) and cross-parent authorization.
- Insufficient data (`< 3` records) labeling and formatter length bounds.
- `ChatService` and `ParentBuddyService` context injection and graceful fallback on context failure.
- `ParentBuddyController` IDOR prevention (`404 NotFound` when passing another parent's `childProfileId`).

---

## 10. Known Limitations and Future Improvements

- `AIContextFormatter` uses character-based truncation (`1500` chars) rather than model-specific token counting.
- `ChatService` and `ParentBuddyService` only pass the last 6 messages of the active conversation alongside the 7-day context; cross-conversation topic memory is not yet persisted separately.
- `WeeklyInsightService.AggregateWeekAsync` still has its own weekly query logic (left untouched to preserve existing weekly report behavior and tests).
