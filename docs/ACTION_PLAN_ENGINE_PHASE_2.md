# MindCare — Phase 2: Personalized Wellbeing Action Plan Engine

**Status:** Implemented  
**Stack:** ASP.NET Core MVC (.NET 10), EF Core 9 + SQLite, ASP.NET Core Identity, Razor Views + Bootstrap 5, Google Gemini API, xUnit + `WebApplicationFactory`

---

## 1. Architecture

```mermaid
flowchart TD
    WE[WellbeingEvidenceService] --> ACS[AIContextService]
    ACS -->|ParentContextDto| FMT[AIContextFormatter]
    FMT --> GEM[GeminiAiService]
    GEM -->|Validated Suggestions| SUG[ActionPlanSuggestion - PendingReview]
    SUG -->|Parent Review & Approval| APS[ActionPlanService]
    MAN[Parent Manual Plan Creation] --> APS
    APS --> PLAN[WellbeingActionPlan & WellbeingActionItem]
    PLAN -->|Active Plans| CHILD[ChildActionPlansController]
    CHILD -->|Complete / Skip / Postpone + Feedback| COMP[ActionItemCompletion]
    COMP --> PROG[C# Progress Calculation]
    PROG --> PAR[ParentActionPlansController]
```

---

## 2. New Entities and Relationships

Defined in [ActionPlanModels.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Models/ActionPlanModels.cs) and configured in [ApplicationDbContext.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Data/ApplicationDbContext.cs):

- **`WellbeingActionPlan`**: Belongs to one `ChildProfile` (`ChildProfileId`, `Restrict`) and one parent `ApplicationUser` (`CreatedByParentUserId`, `Restrict`). Statuses: `Draft`, `Active`, `Completed`, `Paused`, `Archived`.
- **`WellbeingActionItem`**: Belongs to one `WellbeingActionPlan` (`ActionPlanId`, `Cascade`). Stores `Title`, `Description`, `Instructions`, `Category`, `EstimatedDurationMinutes`, `DueDate`, `RecurrenceType` (`None`, `Daily`, `Weekly`), `IsRequired`, and `DisplayOrder`.
- **`ActionItemCompletion`**: Tracks child interaction (`Pending`, `Completed`, `Skipped`, `Postponed`), `Feedback`, and `HelpfulnessRating` (1–5). Unique composite index on `(ActionItemId, ChildProfileId, OccurrenceDate)` prevents duplicate completions for non-recurring items (`DateOnly.MinValue`) while allowing independent per-date tracking for recurring items.
- **`ActionPlanSuggestion`**: Persists AI-generated suggestions in `PendingReview` status with parent-safe `SourceContext` (never raw journal text) until a parent approves (`ConvertedToPlan`) or rejects (`Rejected`).

---

## 3. Parent Workflow

- **View & Filter Plans (`/Parent/ActionPlans`):** Filter plans by owned child and status, view start/end dates, and monitor completion progress.
- **Create & Manage Plans (`/Parent/ActionPlans/Create`, `/Parent/ActionPlans/Details/{id}`):** Create plans with activities, add additional activities, update plan status (`Draft`, `Active`, `Completed`, `Paused`, `Archived`), and review child feedback/ratings.
- **AI Suggestions:** Request optional suggestions for a selected child, optionally edit the title, and approve (converting into an active plan) or dismiss.

---

## 4. Child Workflow

- **View Active Plans (`/Child/ActionPlans`):** Displays only `Active` plans assigned to the authenticated child's `ChildProfileId`, with instructions, estimated duration, due dates, and encouraging non-shaming messaging.
- **Record Progress (`/Child/ActionPlans/CompleteItem`):** Children can mark activities `Completed`, `Postponed` ("Try Later"), or `Skipped`, and submit optional feedback and a 1–5 helpfulness rating. Children cannot modify plan definitions or assign plans.

---

## 5. AI Suggestion Workflow

`ActionPlanSuggestionService` retrieves `ParentContextDto` via `IAIContextService.BuildParentContextAsync` and formats it with `IAIContextFormatter.FormatParentContext` (excluding raw journal text and private child chats). `GeminiAiService.GenerateActionPlanSuggestionsAsync` requests 3 non-clinical activities. Output is filtered against prohibited diagnostic/treatment/shaming terms; if Gemini fails or returns invalid data, safe general wellbeing activities are used. Suggestions are always saved as `PendingReview` and never auto-assigned.

---

## 6. Progress Calculation

Implemented deterministically in C# (`ActionPlanService.CalculateProgress`):
- `TotalAssigned`, `CompletedCount`, `PendingCount`, `SkippedCount`, `PostponedCount`.
- `CompletionPercentage = CompletedCount / (TotalAssigned - PostponedCount) * 100` (returns `0.0` when effective total `<= 0` to prevent division by zero).
- `FeedbackCount`, `RatingDistribution` (1–5), and `TopCompletedCategories`.
- Completion percentage reflects activity engagement only and is not presented as a clinical or mental health score.

---

## 7. Authorization Rules

- **Parent:** Every read, create, update, suggestion generation, and suggestion review verifies `ChildProfile.ParentUserId == parentUserId` (and `CreatedByParentUserId == parentUserId`).
- **Child:** Every view and completion resolves `ChildProfile` via `User.GetCurrentChildProfileAsync` and verifies the target item belongs to an `Active` plan owned by that `ChildProfileId`.
- **Antiforgery:** All state-changing POST actions require `[ValidateAntiForgeryToken]`.

---

## 8. Database Migrations

- Generated SQLite migration: `AddWellbeingActionPlans` (`dotnet ef migrations add AddWellbeingActionPlans --project DotNet_Project`).
- Preserves all existing tables and data; applied automatically on startup via `db.Database.MigrateAsync()`.

---

## 9. Test Coverage

Added [ActionPlanEngineTests.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project.Tests/ActionPlanEngineTests.cs):
- Parent ownership enforcement on create/update and child view access.
- Child completion authorization, invalid status/rating rejection, duplicate prevention on non-recurring items, and independent `OccurrenceDate` tracking on recurring items.
- Pure C# progress calculation (skipped, postponed exclusion, zero-item safety).
- AI suggestion parent-safe context usage, prohibited-term filtering, Gemini outage fallback, and mandatory parent approval.
- Cross-parent IDOR prevention (`404 NotFound`) on `/Parent/ActionPlans?childId=...`.

---

## 10. Known Limitations & Notification Recommendation

- **Notifications:** MindCare does not currently have a general in-app notification table/service. For a future phase, add a lightweight `UserNotification` table (`UserId`, `Type`, `Title`, `LinkUrl`, `IsRead`, `CreatedAt`) populated synchronously from `ActionPlanService` / `ActionPlanSuggestionService` on plan assignment, completion, and suggestion events.
- **UI:** Plan creation form starts with one activity row; additional activities are added from the Plan Details page.
