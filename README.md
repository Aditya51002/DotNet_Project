# MindCare

**MindCare** is an AI-assisted child wellbeing platform built with **ASP.NET Core MVC (.NET 10)**, **Entity Framework Core 9**, **SQLite**, **ASP.NET Core Identity**, **Razor Views**, **Bootstrap 5**, and **Google Gemini AI**, accompanied by an adapted **Python / LiveKit** multilingual voice-agent service (`voice-agent/`).

> **Disclaimer:** MindCare is a supportive wellbeing and communication tool. It does not provide clinical diagnoses, medical treatment, or real-time emergency monitoring.

---

## Tech Stack

- **Web & API Backend:** ASP.NET Core MVC (.NET 10), C#
- **Database:** SQLite (`mindcare.db`) via Entity Framework Core 9
- **Authentication & Authorization:** ASP.NET Core Identity (`Parent` and `Child` roles only, cookie auth `MindCare.Auth`, antiforgery CSRF protection)
- **AI Integration:** Google Gemini API (`GeminiAiService`) with deterministic fallbacks, strict output validation, and role-separated context (`AIContextService` / `AIContextFormatter`)
- **Frontend:** Razor Views, Bootstrap 5, Bootstrap Icons, custom CSS (`site.css`, `dashboard.css`, `activities.css`, `assessment.css`, `buddy.css`, `relaxation.css`), vanilla JavaScript
- **Voice Agent Service (Phase A):** Python, LiveKit Agents, Silero VAD, Sarvam STT (`saaras:v4`), Sarvam TTS (`bulbul:v4-flash`), Google Gemini, FastAPI, and `intfloat/multilingual-e5-large` + SQLite FTS5 hybrid retrieval (`voice-agent/`)
- **Testing:** xUnit + `WebApplicationFactory<Program>` + SQLite (`DotNet_Project.Tests`) and `pytest` (`voice-agent/tests/`)

---

## Implemented Features

### 1. Parent-Managed Child Accounts
- Parents register at `/Account/Register` and manage linked children from `/Parent/Index`.
- Parents create child accounts at `/Parent/AddChild` with auto-generated collision-safe Child IDs (`MC-YYYY-XXXXX`) and one-time temporary passwords (or custom credentials).
- **First-Login Password Enforcement:** `ApplicationUser.MustChangePassword` + `MustChangePasswordFilter` require children to set a new password at `/Account/ChangePassword` before accessing Child dashboards or APIs.
- Parents can view child details (`/Parent/ChildDetails/{id}`) and reset a child's password (`/Parent/ResetChildPassword/{id}`).

### 2. Child Wellbeing Tools
- **Daily Mood Check-In** (`/Child/MoodCheckIn`, `/api/mood/checkin`, `/api/mood/today`)
- **Wellbeing Assessment** (`/Assessment/Index`, `/api/assessment/questions`, `/api/assessment/submit`, `/api/assessment/history`) — 10-question check-in across 5 domains with AI-generated parent reports.
- **Daily Journal** (`/Child/Journal`, `/Child/JournalHistory`, `/api/journal/submit`, `/api/journal/history`) — one reflection entry per day (`Asia/Kolkata` / IST) with optional emotion selection.
- **Relaxation Corner** (`/Child/Relaxation`): Box/Gentle Breathing (`/Child/Breathing`), 5-4-3-2-1 Grounding (`/Child/Grounding`), Positive Affirmations (`/Child/Affirmations`), and optional session tracking (`/api/relaxation/complete`, `/api/relaxation/recent`).

### 3. AI Context Engine, Reports & Insights (Strictly Child-Scoped)
- **Centralized AI Context Engine (Phase 1):** `AIContextService` and `AIContextFormatter` build role-separated, length-bounded `ChildContextDto` and `ParentContextDto` (reusing `WellbeingEvidenceService` and `ParentSafeWellbeingEvidenceDto`).
- **3-Stage Daily Wellbeing Analysis** (`/Child/DailyInsights`, `/Parent/DailyWellbeingSummary`, `/api/daily-report/*`, `DailyWellbeingBackgroundService`) — shared evidence analysis, child-facing reflection, and parent-safe summary with `WellbeingReportValidator` and deterministic fallback.
- **Journal Sentiment Analysis:** Extracts non-clinical sentiment (`Positive`, `Neutral`, `Negative`, `Mixed`) and emotion indicators without exposing raw journal text to Parent AI prompts.
- **Weekly Emotional Insights** (`/Parent/WeeklyInsights?childId={id}`) — Monday–Sunday IST aggregation enforcing minimum data-sufficiency rules (`< 3` records).
- **Daily Activity, History & Transcripts:** `/Parent/DailyActivity`, `/Parent/History`, `/Parent/QuestionnaireDetails`, `/Parent/JournalDetails`, and `/Parent/ChatHistory` (ownership-verified per parent).

### 4. Personalized Wellbeing Action Plan Engine (Phase 2)
- **Parent Action Plans** (`/Parent/ActionPlans`, `/Parent/ActionPlans/Create`, `/Parent/ActionPlans/Details/{id}`): Create plans with multiple activities, filter by child/status, pause/complete/archive plans, monitor C#-calculated progress (excluding `Postponed` from the active denominator), and review child feedback/ratings.
- **AI Activity Suggestions:** `ActionPlanSuggestionService` uses `ParentContextDto` + child activity feedback signals to generate optional suggestions (`PendingReview`) that require explicit parent approval before becoming active plans.
- **Child Action Plans** (`/Child/ActionPlans`, `/Child/ActionPlans/CompleteItem`): View active plans, complete/skip/postpone activities with non-shaming messaging, and submit optional feedback and 1–5 helpfulness ratings (preventing duplicate non-recurring completions while tracking recurring dates independently).

### 5. MindCare Buddy, Parent Buddy & Long-Term AI Memory (Phase 3)
- **Child MindCare Buddy** (`/Child/Buddy`, `/Chat/SendMessage`, `/api/chat/*`): Persistent SQLite chat history (`ChatMessages`), `BuddySafetyEvaluator` tiered safety handling (India **112** / **1098**), cross-conversation context via `ChildContextDto`, and child-scoped `AIMemoryItem`s.
- **Parent Buddy** (`/Parent/Buddy`, `/Parent/Buddy/SendMessage`, `/api/parent-buddy/*`): Separate parenting assistant (`ParentChatMessages`) with optional owned-child selector, `ParentContextDto`, parent-scoped `AIMemoryItem`s, and strict exclusion of raw journals, private child chats, and child memories.
- **Structured AI Memory & Summarization:** `AIMemoryService` extracts safe user-stated preferences/goals (`Inferred` vs `Confirmed`), generates bounded 30-day `ConversationSummary` entries for 6+ message threads, and exposes user-managed GET/PUT/DELETE memory endpoints (`/api/chat/memories`, `/api/parent-buddy/memories`).
- **Role-Aware Floating Buddy Drawer:** `_FloatingBuddy.cshtml` + `floating-buddy.js`.

### 6. Support Requests & Safety
- **Child Support Requests:** `POST /Child/CreateSupportRequest` with rapid-duplicate guard.
- **Parent Support Management:** `/Parent/SupportRequests?childId={id}` and `/Parent/SupportHistory`.

### 7. Voice Agent Backend Adaptation (Phase A — `voice-agent/`)
- Adapted Python LiveKit voice-agent backend (`MindCareAssistant`, `MindCareVoiceIntelligence`, `MindCareApiClient`, `safety.py`, `mindcare_prompts.py`, and secured `/mindcare/*` FastAPI routes) supporting `child_buddy` and `parent_buddy` modes in English, Hindi, and Hinglish. See [MINDCARE_VOICE_AGENT_PHASE_A.md](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/docs/MINDCARE_VOICE_AGENT_PHASE_A.md).

---

## Project Structure

```text
DotNet_Project.slnx
├── DotNet_Project/
│   ├── Controllers/          # MVC & API controllers (Account, Parent, Child, Chat, ParentBuddy, ParentActionPlans, ChildActionPlans, DailyReportApi, MoodApi, JournalApi, AssessmentApi, ParentApi, ReportApi, RelaxationApi)
│   ├── Data/
│   │   ├── ApplicationDbContext.cs
│   │   ├── DbSeeder.cs
│   │   └── Migrations/       # 9 SQLite EF Core migrations
│   ├── DTOs/                 # Request/response, AI context, Action Plan, and AI Memory DTOs
│   ├── Filters/              # MustChangePasswordFilter
│   ├── Models/               # Identity, wellbeing, action plan, and AI memory entities
│   ├── Services/             # Domain services, AIContextService, ActionPlanService, AIMemoryService, GeminiAiService, validators & safety evaluators
│   ├── ViewModels/           # MVC form/display view models
│   ├── Views/                # Razor views & shared layout/partials
│   └── wwwroot/              # Custom CSS & JS
├── DotNet_Project.Tests/     # xUnit + WebApplicationFactory automated test suite
├── docs/                     # Phase 0–3 & Voice Phase A architecture and implementation docs
└── voice-agent/              # Adapted Python LiveKit + Sarvam + Gemini + FastAPI voice backend
```

---

## Database & Migrations (SQLite)

All .NET data is stored in `DotNet_Project/mindcare.db`. On startup, `Program.cs` runs `await db.Database.MigrateAsync();` when using SQLite.

Current SQLite migrations in `DotNet_Project/Data/Migrations/`:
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

## Running Locally

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- Optional: Google Gemini API key (`GEMINI_API_KEY` in `.env` or `Gemini__ApiKey` in environment/user secrets). Without a key, the app uses built-in deterministic fallbacks.

### Environment Variables (`.env` or User Secrets)
```env
DATABASE_PROVIDER=Sqlite
DEFAULT_CONNECTION=Data Source=mindcare.db
GEMINI_API_KEY=your_gemini_api_key_here
GEMINI_MODEL=gemini-flash-lite-latest
```

### Run the Application
```bash
cd DotNet_Project
dotnet restore
dotnet run
```

### Seeded Demo Accounts (Development)
Defined in `DotNet_Project/Data/DbSeeder.cs`:
- **Parent:** `parent@mindcare.com` / `ParentPass1!`
- **Child:** `alex@mindcare.com` / `ChildPass1!`

> **Note:** Disable or guard `DbSeeder` and restrict `AllowedHosts` in `appsettings.json` before deploying to production.

---

## Running Tests

```bash
dotnet restore DotNet_Project.slnx
dotnet build DotNet_Project.slnx --no-restore
dotnet test DotNet_Project.slnx --no-build
```

The .NET test suite (`DotNet_Project.Tests`) includes **77** automated unit, integration, security, and cross-child/cross-parent isolation tests using SQLite and mocked Gemini responses (no live API key required).

For the Python voice agent (`voice-agent/`):
```bash
cd voice-agent
pip install -r requirements.txt
python -m pytest
```
