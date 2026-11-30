# MindCare

**MindCare** is an ASP.NET Core MVC web application for children's mental health and wellbeing monitoring, built with C#, Entity Framework Core, SQLite, ASP.NET Core Identity, Razor Views, Bootstrap 5, and Google Gemini AI integration.

> **Disclaimer:** MindCare is a supportive wellbeing and communication tool. It does not provide clinical diagnoses, medical treatment, or real-time emergency monitoring.

---

## Tech Stack

- **Framework:** ASP.NET Core MVC (.NET 10)
- **Database:** SQLite (`mindcare.db`) via Entity Framework Core 9
- **Authentication & Authorization:** ASP.NET Core Identity (`Parent` and `Child` roles, cookie auth `MindCare.Auth`, antiforgery CSRF protection)
- **AI Integration:** Google Gemini API (`GeminiAiService`) with deterministic fallbacks and strict output validation
- **Frontend:** Razor Views, Bootstrap 5, Bootstrap Icons, custom CSS (`site.css`, `dashboard.css`, `activities.css`, `assessment.css`, `buddy.css`, `relaxation.css`), vanilla JavaScript
- **Testing:** xUnit + `WebApplicationFactory<Program>` + in-memory/file-backed SQLite (`DotNet_Project.Tests`)

---

## Implemented Features

### 1. Parent-Managed Child Accounts
- Parents register at `/Account/Register` and manage linked children from `/Parent/Index`.
- Parents create child accounts at `/Parent/AddChild` with auto-generated collision-safe Child IDs (`MC-YYYY-XXXXX`) and one-time temporary passwords (or custom credentials).
- **First-Login Password Enforcement:** `ApplicationUser.MustChangePassword` + `MustChangePasswordFilter` require children to set a new password at `/Account/ChangePassword` before accessing Child dashboards or APIs.
- Parents can view child details (`/Parent/ChildDetails/{id}`) and reset a child's password (`/Parent/ResetChildPassword/{id}`), generating a new one-time temporary password.

### 2. Child Wellbeing Tools
- **Daily Mood Check-In** (`/Child/MoodCheckIn`, `/api/mood/checkin`, `/api/mood/today`)
- **Wellbeing Assessment** (`/Assessment/Index`, `/api/assessment/questions`, `/api/assessment/submit`, `/api/assessment/history`) — 10-question check-in across 5 domains with AI-generated parent reports.
- **Daily Journal** (`/Child/Journal`, `/Child/JournalHistory`, `/api/journal/submit`, `/api/journal/history`) — one reflection entry per day with optional emotion selection.
- **Relaxation Corner** (`/Child/Relaxation`):
  - **Breathing Exercises** (`/Child/Breathing`) — Box Breathing (`4-4-4-4`) and Gentle Breathing (no breath holds), configurable duration, `prefers-reduced-motion` support.
  - **5-4-3-2-1 Grounding** (`/Child/Grounding`) — step-by-step sensory guide with skip/navigation controls.
  - **Positive Affirmations** (`/Child/Affirmations`) — shuffleable deck with `localStorage` favourites.
  - Optional session tracking via `/api/relaxation/complete` and `/api/relaxation/recent`.

### 3. AI Insights & Parent Monitoring (Strictly Child-Scoped)
- **Journal Sentiment Analysis:** Automatically analyzes submitted journals via `GeminiAiService.AnalyzeJournalSentimentAsync` + `JournalSentimentValidator` (`Positive`, `Neutral`, `Negative`, `Mixed`, plus 10 approved emotion indicators) and persists `JournalSentimentAnalysis` without blocking journal submission if Gemini is unavailable. Parents can review insights and retry failed analyses on `/Parent/ChildDetails/{id}`.
- **AI Wellbeing Reports** (`/Parent/Report?childId={id}`, `/api/report/{assessmentId}`) — category progress bars, strengths, gentle areas of attention, and parent suggestions.
- **Weekly Emotional Insights** (`/Parent/WeeklyInsights?childId={id}`) — Monday–Sunday aggregation in `Asia/Kolkata` timezone across mood check-ins, journal sentiments, and relaxation visits, enforcing minimum data-sufficiency rules (empty state for 0 records, insufficient-data notice for `< 3` records) and caching one `WeeklyInsight` per child per week.
- **Daily Activity, History & Transcripts:** `/Parent/DailyActivity`, `/Parent/History`, `/Parent/QuestionnaireDetails`, `/Parent/JournalDetails`, and `/Parent/ChatHistory` (all ownership-verified per parent and scoped to the selected `childId`).

### 4. Support Requests & Safety
- **Child Support Requests:** Children can send a 1-click or reasoned support request from `/Child/Index` (`POST /Child/CreateSupportRequest`) with optional note and rapid-duplicate guard.
- **Parent Support Management:** Each child card on `/Parent/Index` has a dedicated **Support Requests** button showing that child's unresolved (`Pending` + `Acknowledged`) count and a subtle amber highlight when unresolved requests exist. Parents manage requests at `/Parent/SupportRequests?childId={id}` (Acknowledge / Resolve) and review past resolved requests at `/Parent/SupportHistory`.

### 5. MindCare Buddy & Parent Buddy
- **Child MindCare Buddy** (`/Child/Buddy`, `/Chat/SendMessage`, `/api/chat/conversations`, `/api/chat/history/{id}`):
  - Persistent SQLite conversation history (`ChatMessages`) restored across refreshes and logout/login, with a resizable chat workspace and `BuddySafetyEvaluator` tiered safety handling (referencing India's emergency number **112** and **1098** on immediate danger disclosures).
- **Parent Buddy** (`/Parent/Buddy`, `/Parent/Buddy/SendMessage`, `/api/parent-buddy/conversations`, `/api/parent-buddy/history/{id}`):
  - Separate AI parenting guidance assistant (`ParentChatMessages`) with suggested parenting topics and strict separation from Child Buddy and private child records.
- **Role-Aware Floating Buddy Drawer:** Docked non-overlapping right side-drawer on desktop and full-screen sheet on mobile (`_FloatingBuddy.cshtml`, `floating-buddy.js`), hidden on full-page Buddy and Account routes.

---

## Project Structure

```text
DotNet_Project.slnx
├── DotNet_Project/
│   ├── Controllers/          # MVC & API controllers (Account, Parent, Child, Chat, ParentBuddy, MoodApi, JournalApi, AssessmentApi, ParentApi, ReportApi, RelaxationApi)
│   ├── Data/
│   │   ├── ApplicationDbContext.cs
│   │   ├── DbSeeder.cs
│   │   └── Migrations/       # SQLite EF Core migrations
│   ├── DTOs/                 # Request/response models
│   ├── Filters/              # MustChangePasswordFilter
│   ├── Models/               # Identity & domain entities (ApplicationUser, ChildProfile, MoodEntry, Assessment, AssessmentAnswer, AIReport, JournalEntry, JournalSentimentAnalysis, ExerciseSession, WeeklyInsight, SupportRequest, ChatMessage, ParentChatMessage)
│   ├── Services/             # Domain services, GeminiAiService, validators & safety evaluators
│   ├── ViewModels/           # MVC form/display view models
│   ├── Views/                # Razor views & shared layout/partials
│   └── wwwroot/              # Custom CSS & JS
└── DotNet_Project.Tests/     # Automated unit, integration, isolation & security tests
```

---

## Database & Migrations (SQLite)

All data is stored in `DotNet_Project/mindcare.db`. On startup, `Program.cs` runs `await db.Database.MigrateAsync();` when using SQLite.

Current SQLite migrations in `DotNet_Project/Data/Migrations/`:
1. `20261126100838_InitialMindCareSchema`
2. `20261126110858_AddJournalSentimentAnalysis`
3. `20261126133816_AddExerciseSessions`
4. `20261126134934_AddWeeklyInsights`
5. `20261126135712_AddSupportRequests`
6. `20261126143538_AddParentBuddyMessages`

---

## Running Locally

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- Optional: a Google Gemini API key (`GEMINI_API_KEY` in `.env` or `Gemini__ApiKey` in environment/user secrets). Without a key, the app uses built-in deterministic fallbacks.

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
The app starts on the configured local URL (for example `http://localhost:5195`).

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

The test suite (`DotNet_Project.Tests`) includes **52** automated unit, integration, security, and cross-child/cross-parent isolation tests using SQLite and mocked Gemini responses (no live API key required).
