# MindCare — Comprehensive Project Report Blueprint (25+ Pages)

**Project:** MindCare — AI-Assisted Child Wellbeing Platform & Multilingual Voice Companion  
**Primary Stack:** ASP.NET Core MVC (.NET 10), EF Core 9, SQLite, ASP.NET Core Identity, Razor Views, Bootstrap 5, Google Gemini API, xUnit  
**Voice Companion Stack (Phase A):** Python, LiveKit Agents, Silero VAD, Sarvam STT (`saaras:v4`), Sarvam TTS (`bulbul:v4-flash`), Google Gemini, FastAPI, `intfloat/multilingual-e5-large` + SQLite FTS5  

> **Disclaimer:** MindCare is a supportive wellbeing and communication tool. It does not provide clinical diagnoses, medical treatment, or real-time emergency monitoring.

---

## Suggested 25+ Page Report Chapter Structure

| Chapter | Topic | Suggested Pages |
|---|---|---|
| 1 | Introduction, Problem Statement, Objectives & Non-Clinical Scope | 2–3 pages |
| 2 | Existing System Study, Gap Analysis & Feasibility | 2 pages |
| 3 | Technology Stack & System Architecture (Web + AI + Voice) | 3–4 pages |
| 4 | Database Design (ER Diagram, 19-Table Dictionary, Indexes, Migrations) | 4–5 pages |
| 5 | Module-Wise Implementation & File Structure (Phases 0–3 + Voice Phase A) | 5–6 pages |
| 6 | Data Flow Diagrams (DFD Level 0 & Level 1) & Process Flowcharts | 4–5 pages |
| 7 | Security, Privacy Boundaries, AI Safety & Cross-Child Isolation | 2–3 pages |
| 8 | Testing Strategy, Test Cases & Results (xUnit + Pytest) | 2–3 pages |
| 9 | Conclusion, Limitations & Future Scope (Voice Phase B) | 1–2 pages |

---

## 1. Introduction & Objectives (Expand for Chapter 1)

### 1.1 Problem Statement
Parents and guardians often lack structured, non-intrusive visibility into their children's day-to-day emotional wellbeing, while children need a safe, age-appropriate space to reflect on their moods, daily experiences, and coping habits. Existing general-purpose chatbots lack child-parent privacy boundaries, clinical-safety guardrails, and longitudinal wellbeing context.

### 1.2 Objectives
1. Provide **two strictly separated user roles** (`Parent` and `Child`) managed via parent-created child accounts and enforced first-login password changes.
2. Enable children to log daily moods, write private daily journals, complete periodic wellbeing assessments, practice guided relaxation exercises, request parent support, interact with **MindCare Buddy**, and complete assigned **Action Plan** activities.
3. Provide parents with **parent-safe** AI insights (daily summaries, weekly insights, journal sentiment trends without raw journal text), **Parent Buddy** guidance, and **AI-assisted Action Plan suggestions** that require explicit parent approval.
4. Build a centralized **AI Context Engine (Phase 1)**, **Personalized Action Plan Engine (Phase 2)**, **Long-Term AI Memory & Feedback Personalization (Phase 3)**, and a **Multilingual Voice Agent Backend (Phase A)**.

---

## 2. Technologies Used (Expand for Chapter 3)

### 2.1 Main Web Application (`DotNet_Project/`)
- **Runtime & Framework:** .NET 10, ASP.NET Core MVC & Web API
- **Language:** C# (nullable reference types, primary constructors, `async`/`await`)
- **ORM & Database:** Entity Framework Core 9, SQLite (`mindcare.db`) with 9 code-first migrations
- **Identity & Security:** ASP.NET Core Identity (`ApplicationUser`, `IdentityRole` for `Parent` and `Child`), cookie authentication (`MindCare.Auth`, `HttpOnly`, `SameSite=Lax`, 8-hour sliding expiration), `[ValidateAntiForgeryToken]` (`X-CSRF-TOKEN`), `MustChangePasswordFilter`
- **AI & Safety:** Google Gemini REST API (`GeminiAiService` via `IHttpClientFactory`, default `gemini-flash-lite-latest`), deterministic fallbacks, `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, `JournalSentimentValidator`, `WeeklyInsightValidator`, `WellbeingReportValidator`
- **Frontend:** Server-rendered Razor Views (`.cshtml`), Bootstrap 5, Bootstrap Icons, custom CSS (`site.css`, `dashboard.css`, `activities.css`, `assessment.css`, `buddy.css`, `relaxation.css`), vanilla JavaScript (`buddy.js`, `floating-buddy.js`, `assessment.js`, `activities.js`, `relaxation.js`)
- **Timezone Handling:** `Asia/Kolkata` (IST) normalization for daily and weekly boundaries (`WeeklyInsightService.GetKolkataTimeZone()`)
- **Testing:** xUnit, `WebApplicationFactory<Program>`, in-memory & file-backed SQLite, mocked `IGeminiAiService`

### 2.2 Voice Agent Microservice (`voice-agent/` — Phase A)
- **Framework & Runtime:** Python, FastAPI, Uvicorn, LiveKit Agents (`livekit-agents[google,sarvam,silero]`)
- **Speech & Audio:** Silero VAD (local voice activity & interruption detection), Sarvam STT (`saaras:v4`, `codemix` mode), Sarvam TTS (`bulbul:v4-flash`, dynamic `en-IN` / `hi-IN` switching)
- **LLM & Language:** Google Gemini (`gemini-3.5-flash-lite`), `LanguageTracker` (English, Hindi Devanagari, Hinglish)
- **Hybrid RAG:** `intfloat/multilingual-e5-large` (`fastembed`) + SQLite FTS5 keyword search + Reciprocal Rank Fusion (RRF)

---

## 3. Complete Project File Structure (Expand for Chapter 5)

```text
DotNet_Project.slnx
├── README.md
├── docs/
│   ├── AI_CONTEXT_ENGINE_PHASE_0_AUDIT.md
│   ├── AI_CONTEXT_ENGINE_PHASE_1_IMPLEMENTATION.md
│   ├── ACTION_PLAN_ENGINE_PHASE_2.md
│   ├── AI_PERSONALIZATION_PHASE_3.md
│   ├── MINDCARE_VOICE_AGENT_PHASE_A.md
│   └── PROJECT_REPORT_BLUEPRINT.md
├── DotNet_Project/
│   ├── Program.cs                              # DI, Identity, Antiforgery, SQLite auto-migration, DbSeeder
│   ├── Controllers/
│   │   ├── AccountController.cs                # Register (Parent), Login, Logout, ChangePassword
│   │   ├── ParentController.cs                 # Dashboard, AddChild, ResetChildPassword, History, Reports, Support
│   │   ├── ChildController.cs                  # Child Dashboard, MoodCheckIn, Journal, Relaxation, DailyInsights
│   │   ├── ChatController.cs                   # Child Buddy (/Chat/SendMessage, /api/chat/*, /api/chat/memories)
│   │   ├── ParentBuddyController.cs            # Parent Buddy (/Parent/Buddy/*, /api/parent-buddy/*, memories)
│   │   ├── ParentActionPlansController.cs      # /Parent/ActionPlans (CRUD, AI suggestions, review)
│   │   ├── ChildActionPlansController.cs       # /Child/ActionPlans (view active plans, complete/skip/postpone)
│   │   ├── DailyReportApiController.cs         # /api/daily-report/child/* and /parent/*
│   │   ├── MoodApiController.cs                # /api/mood/checkin, /api/mood/today
│   │   ├── JournalApiController.cs             # /api/journal/submit, /api/journal/history
│   │   ├── AssessmentApiController.cs          # /api/assessment/questions, /submit, /history
│   │   ├── ParentApiController.cs              # Parent JSON APIs
│   │   ├── ReportApiController.cs              # /api/report/{assessmentId}
│   │   └── RelaxationApiController.cs          # /api/relaxation/complete, /recent
│   ├── Data/
│   │   ├── ApplicationDbContext.cs             # EF Core DbSets, constraints, indexes, DeleteBehavior
│   │   ├── DbSeeder.cs                         # Roles & development seed accounts
│   │   └── Migrations/                         # 9 SQLite migrations
│   ├── DTOs/
│   │   ├── ApiModels.cs                        # Core API & Chat DTOs
│   │   ├── AIContextDtos.cs                    # ChildContextDto, ParentContextDto
│   │   ├── ActionPlanDtos.cs                   # Plan/Item/Completion/Progress/Suggestion DTOs
│   │   ├── AIMemoryDtos.cs                     # AIMemoryItemDto, ActionPlanFeedbackSummary
│   │   ├── DailyWellbeingDtos.cs               # Shared/Child/Parent daily report DTOs
│   │   ├── WellbeingEvidenceDtos.cs            # WellbeingEvidenceSnapshot, ParentSafeWellbeingEvidenceDto
│   │   ├── JournalSentimentDtos.cs
│   │   ├── WeeklyInsightDtos.cs
│   │   └── RelaxationDtos.cs
│   ├── Filters/MustChangePasswordFilter.cs     # Forces first-login password change for children
│   ├── Models/
│   │   ├── ApplicationUser.cs
│   │   ├── ChildProfile.cs
│   │   ├── MoodEntry.cs
│   │   ├── JournalEntry.cs & JournalSentimentAnalysis.cs
│   │   ├── Assessment.cs, AssessmentAnswer.cs & AIReport.cs
│   │   ├── ExerciseSession.cs
│   │   ├── WeeklyInsight.cs
│   │   ├── DailyWellbeingReport.cs
│   │   ├── SupportRequest.cs
│   │   ├── ChatMessage.cs & ParentChatMessage.cs
│   │   ├── ActionPlanModels.cs                 # WellbeingActionPlan, WellbeingActionItem, ActionItemCompletion, ActionPlanSuggestion
│   │   └── AIMemoryModels.cs                   # AIMemoryItem
│   ├── Services/                               # Domain, AI, safety, and validator services
│   ├── ViewModels/                             # MVC form/display view models
│   ├── Views/                                  # Parent/, Child/, Account/, Assessment/, Shared/
│   └── wwwroot/                                # css/ & js/
├── DotNet_Project.Tests/                       # xUnit + WebApplicationFactory test suite (77 tests)
└── voice-agent/                                # Python LiveKit + Sarvam + Gemini + FastAPI microservice
    ├── apps/agent/                             # main.py, mindcare_assistant.py, mindcare_client.py, mindcare_intelligence.py, mindcare_prompts.py, safety.py, language.py, memory.py, providers.py, retrieval.py
    ├── apps/api/                               # main.py, mindcare.py (service-token auth + rate limit), knowledge.py
    ├── packages/core/                          # config.py, knowledge/ (chunking, embeddings, parsing, service, store)
    └── tests/                                  # test_mindcare.py, test_agent.py, test_knowledge.py, test_language.py, test_leads.py
```

---

## 4. Database Structure (SQLite — `mindcare.db`) (Expand for Chapter 4)

### 4.1 Entity-Relationship Diagram

```mermaid
erDiagram
    ApplicationUser ||--o{ ChildProfile : "ParentUserId (1:N)"
    ApplicationUser ||--o| ChildProfile : "ChildUserId (1:1)"
    ApplicationUser ||--o{ ParentChatMessage : "ParentUserId"
    ApplicationUser ||--o{ WellbeingActionPlan : "CreatedByParentUserId"
    ApplicationUser ||--o{ AIMemoryItem : "ParentUserId (OwnerType=Parent)"

    ChildProfile ||--o{ MoodEntry : "ChildProfileId"
    ChildProfile ||--o{ JournalEntry : "ChildProfileId"
    JournalEntry ||--o| JournalSentimentAnalysis : "JournalEntryId (1:1)"
    ChildProfile ||--o{ Assessment : "ChildProfileId"
    Assessment ||--o{ AssessmentAnswer : "AssessmentId (1:10)"
    Assessment ||--o| AIReport : "AssessmentId (1:1)"
    ChildProfile ||--o{ ExerciseSession : "ChildProfileId"
    ChildProfile ||--o{ WeeklyInsight : "ChildProfileId"
    ChildProfile ||--o{ DailyWellbeingReport : "ChildProfileId"
    ChildProfile ||--o{ SupportRequest : "ChildProfileId"
    ChildProfile ||--o{ ChatMessage : "ChildProfileId"
    ChildProfile ||--o{ WellbeingActionPlan : "ChildProfileId"
    WellbeingActionPlan ||--o{ WellbeingActionItem : "ActionPlanId (Cascade)"
    WellbeingActionItem ||--o{ ActionItemCompletion : "ActionItemId (Cascade)"
    ChildProfile ||--o{ ActionItemCompletion : "ChildProfileId"
    ChildProfile ||--o{ ActionPlanSuggestion : "ChildProfileId"
    ChildProfile ||--o{ AIMemoryItem : "ChildProfileId (OwnerType=Child)"
```

### 4.2 Table Dictionary (19 Domain Entities + ASP.NET Identity Tables)

1. **`AspNetUsers` (`ApplicationUser`)**: Extends `IdentityUser` with `FullName` (max 200), `MustChangePassword` (bool).
2. **`ChildProfiles`**: `Id`, `ChildUserId` (unique FK), `ParentUserId` (indexed FK), `ChildName` (200), `DateOfBirth`, `Gender` (50), `GradeOrAgeGroup` (100), `CreatedAt`. Delete: `Restrict`.
3. **`MoodEntries`**: `Id`, `ChildProfileId` (FK), `Mood` (80), `Reason` (excluded from parent AI), `CreatedAt`. Index: `(ChildProfileId, CreatedAt)`.
4. **`JournalEntries`**: `Id`, `ChildProfileId` (FK), `EntryDate` (DateOnly), `BestPart` (4000), `DifficultPart` (4000), `DayDescription` (4000), `HelpRequired` (2000), `Emotion` (50), `CreatedAt`. Unique index: `(ChildProfileId, EntryDate)`.
5. **`JournalSentimentAnalyses`**: `Id`, `JournalEntryId` (unique FK, `Cascade`), `Sentiment` (20), `EmotionIndicators` (500 JSON), `AIInsight` (1000, parent-safe).
6. **`Assessments`**: `Id`, `ChildProfileId` (FK), `AssessmentDate`, `Status` (40), `CreatedAt`. Index: `(ChildProfileId, AssessmentDate)`.
7. **`AssessmentAnswers`**: `Id`, `AssessmentId` (FK), `QuestionId` (Check constraint `1..10`), `QuestionText` (1000), `Answer` (500). Unique index: `(AssessmentId, QuestionId)`.
8. **`AIReports`**: `Id`, `AssessmentId` (unique FK), `Summary`, `Strengths`, `AreasOfConcern`, `Suggestions`, `CategoryScoresJson` (2000), `OverallPattern` (50), `GeneratedAt`.
9. **`ExerciseSessions`**: `Id`, `ChildProfileId` (FK), `ExerciseType` (40), `WasCompleted`, `CompletedAt`. Index: `(ChildProfileId, CompletedAt)`.
10. **`WeeklyInsights`**: `Id`, `ChildProfileId` (FK), `WeekStartDate`, `WeekEndDate`, `Summary` (2000), `ObservationsJson` (4000), `AreasForSupportJson` (4000), `RecommendationsJson` (4000), `DataLimitationsJson` (2000), `GeneratedAt`. Unique index: `(ChildProfileId, WeekStartDate)`.
11. **`DailyWellbeingReports`**: `Id`, `ChildProfileId` (FK), `ReportDate`, `ChildReportJson`, `ParentSummaryJson`, `EvidenceSnapshotJson`, `DataCoverageJson`, `GenerationStatus` (40), `GeneratedAt`, `LastAttemptedAt`, `PromptVersion` (30), `ModelName` (100), `ErrorCode` (100). Unique index: `(ChildProfileId, ReportDate)`.
12. **`SupportRequests`**: `Id`, `ChildProfileId`, `ChildUserId`, `ParentUserId`, `Reason` (120), `Message` (500), `ParentResponse` (500), `Status`, `CreatedAt`. Indexes: `(ParentUserId, Status, CreatedAt)`, `(ChildUserId, CreatedAt)`.
13. **`ChatMessages`**: `Id`, `ChildProfileId` (FK), `ConversationId` (100), `Sender` (40), `Message` (4000, child-private), `CreatedAt`. Index: `(ChildProfileId, ConversationId, CreatedAt)`.
14. **`ParentChatMessages`**: `Id`, `ParentUserId` (FK), `ConversationId` (100), `Sender` (40), `Message` (2000), `CreatedAt`. Index: `(ParentUserId, ConversationId, CreatedAt)`.
15. **`WellbeingActionPlans`**: `Id`, `ChildProfileId` (FK), `CreatedByParentUserId` (FK), `Title` (200), `Description` (1000), `Goal` (500), `Status` (30: `Draft`/`Active`/`Completed`/`Paused`/`Archived`), `StartDate`, `EndDate`, `CreatedAt`, `UpdatedAt`. Indexes: `(ChildProfileId, Status)`, `(CreatedByParentUserId, Status)`.
16. **`WellbeingActionItems`**: `Id`, `ActionPlanId` (FK, `Cascade`), `Title` (200), `Description` (1000), `Instructions` (2000), `Category` (60), `EstimatedDurationMinutes`, `DueDate`, `RecurrenceType` (20: `None`/`Daily`/`Weekly`), `IsRequired`, `DisplayOrder`, `CreatedAt`. Index: `(ActionPlanId, DisplayOrder)`.
17. **`ActionItemCompletions`**: `Id`, `ActionItemId` (FK, `Cascade`), `ChildProfileId` (FK, `Restrict`), `OccurrenceDate`, `Status` (20: `Pending`/`Completed`/`Skipped`/`Postponed`), `CompletedAt`, `Feedback` (1000), `HelpfulnessRating` (1–5), `CreatedAt`, `UpdatedAt`. Unique index: `(ActionItemId, ChildProfileId, OccurrenceDate)`.
18. **`ActionPlanSuggestions`**: `Id`, `ChildProfileId` (FK), `SuggestedTitle` (200), `SuggestedDescription` (1000), `SuggestedInstructions` (1500), `Category` (60), `DurationMinutes`, `SuggestedFrequency` (20), `Reasoning` (500), `SourceContext` (1000, parent-safe), `Status` (30: `PendingReview`/`Approved`/`Rejected`/`ConvertedToPlan`), `GeneratedAt`, `ReviewedAt`, `ReviewedByParentUserId`, `ConvertedActionPlanId`. Index: `(ChildProfileId, Status, GeneratedAt)`.
19. **`AIMemoryItems`**: `Id`, `OwnerType` (`Child`/`Parent`), `ChildProfileId` (FK), `ParentUserId` (FK), `Category` (50), `Key` (100), `Value` (500), `SourceType` (40), `Confidence` (`Confirmed`/`Inferred`), `SourceConversationId` (100), `RelevanceScore`, `ExpiresAt`, `CreatedAt`, `UpdatedAt`. Indexes: `(OwnerType, ChildProfileId, Category)`, `(OwnerType, ParentUserId, Category)`, `(ExpiresAt)`.

### 4.3 Migration History (9 Migrations)
1. `20261126100838_InitialMindCareSchema`
2. `20261126110858_AddJournalSentimentAnalysis`
3. `20261126133816_AddExerciseSessions`
4. `20261126134934_AddWeeklyInsights`
5. `20261126135712_AddSupportRequests`
6. `20261126143538_AddParentBuddyMessages`
7. `20261130133447_AddDailyWellbeingReports`
8. `20261130143050_AddWellbeingActionPlans`
9. `20261130143704_AddAIMemoryItems`

---

## 5. Data Flow Diagrams (Expand for Chapter 6)

### 5.1 DFD Level 0 — System Context Diagram

```mermaid
flowchart LR
    Child((Child User)) -->|Check-ins, Journals, Buddy Chat, Action Completions| MC[MindCare ASP.NET Core Platform]
    Parent((Parent User)) -->|Manage Children, View Insights, Action Plans, Parent Buddy| MC
    MC -->|Wellbeing Reflections, Buddy Replies, Action Plans| Child
    MC -->|Parent-Safe Summaries, Progress, Suggestions| Parent
    MC <-->|Structured Prompts & Validated JSON/Text| GEM[Google Gemini API]
    MC <-->|Read/Write Entities| DB[(SQLite: mindcare.db)]
    MC -.->|Service-Token Auth Phase B| VA[Python Voice Agent: LiveKit + Sarvam + E5 RAG]
```

### 5.2 DFD Level 1 — AI Context, Privacy Isolation & Personalization Flow

```mermaid
flowchart TD
    Mood[(MoodEntries)] --> WES[WellbeingEvidenceService]
    Jour[(JournalEntries + Sentiment)] --> WES
    Asmt[(Assessments + AIReports)] --> WES
    Exer[(ExerciseSessions)] --> WES

    WES -->|Full Snapshot| ACS[AIContextService]
    WES -->|Allowlisted ParentSafeWellbeingEvidenceDto| ACS
    Daily[(DailyWellbeingReports)] --> ACS
    Weekly[(WeeklyInsights)] --> ACS

    ACS -->|ChildProfileId Scoped| CDTO[ChildContextDto]
    ACS -->|ParentUserId Verified| PDTO[ParentContextDto]

    Mem[(AIMemoryItems)] -->|OwnerType=Child| FMT[AIContextFormatter]
    Mem -->|OwnerType=Parent| FMT
    AP[(ActionItemCompletions)] -->|C# Feedback Summary| FMT
    CDTO --> FMT
    PDTO --> FMT

    FMT -->|Bounded Child Prompt| CB[ChatService -> GeminiAiService]
    FMT -->|Bounded Parent-Safe Prompt| PB[ParentBuddyService -> GeminiAiService]
    FMT -->|Bounded Parent-Safe Prompt| APS[ActionPlanSuggestionService -> GeminiAiService]
```

---

## 6. Operational Flowcharts (Expand for Chapter 6)

### 6.1 Authentication & Child Onboarding Flowchart

```mermaid
flowchart TD
    Start([User Visits MindCare]) --> Auth{Authenticated?}
    Auth -->|No| Login[/Account/Login or /Account/Register Parent/]
    Login --> Role{User Role?}
    Auth -->|Yes| Role
    Role -->|Parent| PDash[/Parent/Index Dashboard/]
    PDash --> AddChild[Create Child Account: MC-YYYY-XXXXX + Temp Password]
    Role -->|Child| MustPwd{MustChangePassword?}
    MustPwd -->|Yes| ForcePwd[/Account/ChangePassword via MustChangePasswordFilter/]
    ForcePwd --> CDash[/Child/Index Dashboard/]
    MustPwd -->|No| CDash
```

### 6.2 Child & Parent Buddy Conversation, Safety & Memory Flowchart

```mermaid
flowchart TD
    Msg([User Sends Message]) --> Safety{BuddySafetyEvaluator / ParentBuddySafetyEvaluator}
    Safety -->|Immediate Danger| Crisis[Return Immediate Deterministic Crisis Response: 112 / 1098]
    Safety -->|Ordinary / Concerning| Ctx[Build Role-Scoped Context + Memories + Feedback Summary]
    Ctx --> Format[AIContextFormatter: Sanitize & Cap <= 1500 chars]
    Format --> Gemini{Call GeminiAiService}
    Gemini -->|Success| Validate[Output Safety Evaluator]
    Gemini -->|Failure / No Key| Fallback[Deterministic Empathetic Fallback]
    Validate --> Persist[Save ChatMessage / ParentChatMessage to SQLite]
    Fallback --> Persist
    Persist --> Extract[AIMemoryService: Extract Safe Inferred Preferences & Summarize 6+ Msg Threads]
```

### 6.3 Action Plan & AI Suggestion Lifecycle Flowchart

```mermaid
flowchart TD
    Req([Parent Requests AI Suggestions]) --> PCtx[Build ParentContextDto + C# Feedback Summary]
    PCtx --> GemSug[Gemini Generates 3 Non-Clinical Suggestions]
    GemSug --> Filter{Filter Prohibited Terms & Duplicates}
    Filter -->|Valid| SaveSug[Save as PendingReview]
    Filter -->|Invalid / Outage| SafePool[Save Safe General Fallback Suggestions as PendingReview]
    SaveSug --> Review{Parent Reviews Suggestion}
    SafePool --> Review
    Review -->|Reject| Rej[Status = Rejected]
    Review -->|Approve + Optional Edit| Plan[Create Active WellbeingActionPlan & Items]
    Plan --> ChildAct[Child Views Active Plan & Submits Completed / Postponed / Skipped + Rating 1-5]
    ChildAct --> Prog[C# CalculateProgress: Exclude Postponed from Denominator]
```

### 6.4 Python Voice Pipeline Flowchart (`voice-agent/` Phase A)

```mermaid
flowchart LR
    Mic[User Speech] --> VAD[Silero VAD + Interruption Detection]
    VAD --> STT[Sarvam STT saaras:v4]
    STT --> Lang[LanguageTracker: EN / HI / Hinglish]
    Lang --> Gate{safety.classify_utterance}
    Gate -->|Immediate Danger| SafeOut[Deterministic 112 Response]
    Gate -->|Safe / Concerning| RAG[Scope-Filtered Knowledge Search + Sanitization]
    RAG --> LLM[Gemini LLM + MindCareAssistant Context]
    LLM --> TTS[Sarvam TTS bulbul:v4-flash en-IN / hi-IN]
    STT -.->|Async Queue| Intel[MindCareVoiceIntelligence: Verbatim Evidence Grounding]
```

---

## 7. Security, Privacy & Testing Summary (Expand for Chapters 7 & 8)

- **Strict Role & Child Isolation:** Every parent endpoint verifies `ChildProfile.ParentUserId == parentUserId`; every child endpoint resolves `ChildProfile` via `User.GetCurrentChildProfileAsync` and ignores client-supplied IDs.
- **Zero Private-Data Leakage to Parents:** `ParentSafeWellbeingEvidenceDto`, `ParentContextDto`, `ParentBuddyService`, and `ActionPlanSuggestionService` never load or include `JournalEntry` raw text, `MoodEntry.Reason`, `ChatMessages`, or child `AIMemoryItem`s.
- **Automated Verification:** 77 xUnit tests in `DotNet_Project.Tests` (covering Auth, Cross-Child/Cross-Parent Isolation, Journal Sentiment, Weekly Insights, Daily Wellbeing Reports, Phase 1 `AIContextServiceTests`, Phase 2 `ActionPlanEngineTests`, and Phase 3 `AIPersonalizationPhase3Tests`) plus offline Python tests in `voice-agent/tests/test_mindcare.py`.
