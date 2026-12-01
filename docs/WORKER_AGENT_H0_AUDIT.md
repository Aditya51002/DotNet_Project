# MindCare Universal Worker Agent — Phase H0: Repository & Architecture Audit

**Date:** 2026-12-01  
**Mode:** Read-only Audit (No code or dependency changes)

---

## 1. Executive Summary

MindCare is a dual-service platform combining an **ASP.NET Core 10 / EF Core 9 / SQLite** web application (`DotNet_Project/`) with a **Python 3.12 / LiveKit / FastAPI** voice-agent service (`voice-agent/`).

Key audit findings:
1. **Global Floating Buddy IS Implemented**: `_FloatingBuddy.cshtml` + `floating-buddy.js` + `site.css` provide a unified Chat + Voice FAB across authenticated Child and Parent pages, sharing `conversationId` and `ChatMessages`/`ParentChatMessages` persistence with `VoiceSessionService` (409 conflict on duplicate active sessions).
2. **Existing Custom Capability & Orchestration Layer Exists (Without LangChain/LangGraph)**:
   - ASP.NET already has `CapabilitiesController` (`/api/capabilities`), `CapabilityRegistry` (5 Child capabilities: `breathing.start`, `game.start`, `journal.draft`, `journal.submit`, `mood.record`), `ActionExecutor`, `CapabilityAuthorizationService`, `CapabilityParameterValidator`, and `WorkflowPersistenceService`.
   - Python `voice-agent/apps/agent/` already has custom `orchestrator.py`, `planner.py`, `capabilities.py`, and `workflows.py`, **but does NOT use LangChain or LangGraph**, and `langchain` / `langgraph` are not in `voice-agent/requirements.txt`.
3. **Text Chat Does Not Use the Python Worker**: `ChatController` and `ParentBuddyController` call `GeminiAiService` directly (plus `ChildCapabilityIntentDetector` for limited child actions), rather than routing through a unified LangGraph Worker Agent.
4. **Parent Capabilities & Frontend Page Context Are Missing**: `CapabilityRegistry` has zero Parent capabilities, zero navigation/history/assessment/insights capabilities, and no structured frontend page-context contract (`route`, `fields`, `values`, `actions`).

---

## 2. Baseline Build & Test Results

- **.NET Suite** (`dotnet test DotNet_Project.Tests/DotNet_Project.Tests.csproj --no-restore`): **116 passed, 0 failed, 0 skipped (116 total)**.
- **Python Voice Agent Suite** (`cd voice-agent && ./.venv/bin/pytest -q`): **146 passed, 1 warning in 6.38s** (Python `3.12.16`).

---

## 3. Existing Feature Inventory

| Feature | Route / Page | Controller | Service | Entities | Role & Ownership | Candidate Capabilities |
|---|---|---|---|---|---|---|
| **Child Dashboard** | `/Child/Index` | `ChildController` | `MoodService`, `JournalService` | `ChildProfile`, `MoodEntry`, `JournalEntry` | `Child` (own) | `navigation.open_page` |
| **Mood Check-In** | `/Child/MoodCheckIn`, `/api/mood/*` | `ChildController`, `MoodApiController` | `MoodService` | `MoodEntry` | `Child` (own) | `mood.record` (exists), `mood.get_today`, `mood.get_history` |
| **Daily Journal** | `/Child/Journal`, `/Child/JournalHistory`, `/api/journal/*` | `ChildController`, `JournalApiController` | `JournalService`, `JournalSentimentService` | `JournalEntry`, `JournalSentimentAnalysis` | `Child` (own) | `journal.draft` (exists), `journal.submit` (exists), `journal.get_history` |
| **Assessments** | `/Child/Assessment`, `/api/assessment/*` | `ChildController`, `AssessmentApiController` | `AssessmentService`, `AIReportService` | `Assessment`, `AssessmentAnswer`, `AIReport` | `Child` (own) | `assessment.start`, `assessment.submit`, `assessment.get_history` |
| **Child Insights** | `/Child/DailyInsights` | `ChildController` | `DailyWellbeingAnalysisService`, `WellbeingReportDataService` | `DailyWellbeingReport` | `Child` (own) | `insights.get_child_summary` |
| **Relaxation Corner** | `/Child/Relaxation`, `/Breathing`, `/Grounding`, `/Affirmations`, `/api/relaxation/*` | `ChildController`, `RelaxationApiController` | — | `ExerciseSession` | `Child` (own) | `breathing.start` (exists), `game.start` (exists), `activities.list` |
| **Child Buddy & Memory** | `/Child/Buddy`, `/Chat/SendMessage`, `/api/chat/*` | `ChildController`, `ChatController` | `ChatService`, `AIMemoryService`, `BuddySafetyEvaluator` | `ChatMessage`, `AIMemoryItem` | `Child` (own) | `memory.list`, `memory.manage` |
| **Parent Dashboard & Child Mgmt** | `/Parent/Index`, `/Parent/AddChild`, `/Parent/ChildDetails/{id}` | `ParentController` | `ParentActivityService`, `ChildProfilePolicy` | `ChildProfile` | `Parent` (`ParentUserId`) | `parent.list_children`, `parent.get_child_summary` |
| **Parent Reports** | `/Parent/WeeklyInsights`, `/Parent/DailyWellbeingSummary`, `/Parent/Report` | `ParentController`, `DailyReportApiController`, `ReportApiController` | `WeeklyInsightService`, `DailyWellbeingAnalysisService`, `AIReportService` | `WeeklyInsight`, `DailyWellbeingReport`, `AIReport` | `Parent` (`ParentUserId`) | `insights.get_weekly`, `insights.get_daily`, `report.get_latest` |
| **Parent Buddy & Action Plans** | `/ParentBuddy`, `/Parent/ActionPlans`, `/api/parent-buddy/*` | `ParentBuddyController`, `ParentActionPlansController` | `ParentBuddyService`, `ActionPlanService`, `ParentBuddySafetyEvaluator` | `ParentChatMessage`, `WellbeingActionPlan` | `Parent` (`ParentUserId`) | `action_plan.list`, `action_plan.create` |
| **Voice Buddy** | `/Child/VoiceBuddy`, `/Parent/VoiceBuddy`, `/api/voice/*` | `VoiceController` | `VoiceSessionService`, `VoiceContextService`, `VoiceConversationService`, `VoiceSafetyService` | `VoiceSession`, `VoiceSessionEvent` | `Child` / `Parent` | Unified via Global Buddy |

---

## 4. Global Buddy Integration Status

Verified as **implemented**:
- `_FloatingBuddy.cshtml` is included in `_Layout.cshtml` for authenticated `Child` and `Parent` users (hidden on guests, `Account/*`, and full Buddy/Voice pages).
- Supports Chat and Voice mode switching (`floating-buddy.js`), lazy-loads `livekit-client@2.11.4`, passes `conversationId` to `POST /api/voice/session`, enforces 409 Conflict on duplicate active sessions, and persists both modes to `ChatMessages` / `ParentChatMessages`.

---

## 5. Persistence, Authorization, and Safety Findings

- **Database**: SQLite (`ApplicationDbContext`) accessed solely by ASP.NET Core / EF Core. Python `voice-agent/data/knowledge.db` is strictly isolated for RAG/knowledge retrieval.
- **Conversation Persistence**: `VoiceConversationService` uses `ConversationId` and `ClientMessageId` idempotency to store voice transcripts alongside text chat in `ChatMessages` / `ParentChatMessages`. `WorkflowInstances` table already persists `WorkflowId`, `State`, `SessionId`, `CorrelationId`.
- **Authorization**: `CapabilitiesController` authenticates via either ASP.NET Identity cookie + CSRF or `X-MindCare-Service-Token` + `SessionId`. `ActionExecutor` enforces role, ownership, parameter validation, and confirmation before calling handlers.
- **Safety**: `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, `VoiceSafetyService`, and Python `safety.py` run synchronously and must never be bypassed or delayed by LangGraph planning.

---

## 6. Dependency & Risk Audit

- **Python Dependencies (`voice-agent/requirements.txt`)**: Currently `livekit-agents==1.8.13`, `fastapi==0.165.0`, `pydantic-settings==2.16.3`, `fastembed==0.9.1`. `langchain`, `langchain-google-genai`, and `langgraph` are **not yet installed** and must be pinned carefully in H1 to avoid `pydantic` / `google-genai` version conflicts with `livekit-agents[google]==1.8.13`.
- **Key Risks**:
  1. **Duplicate Orchestration**: Replacing custom `orchestrator.py` / `planner.py` incrementally without breaking the 146 existing Python tests.
  2. **Prompt Injection via Frontend Context**: Page field labels/values from the browser are untrusted and must be sanitized in prompts and re-validated by ASP.NET `ActionExecutor`.
  3. **Idempotency & Resumption**: LangGraph checkpoints must key on `(WorkflowId, CorrelationId)` and pass `IdempotencyKey` to `ActionExecutor` so retries never double-submit journals or moods.
