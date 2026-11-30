# H5 — MindCare End-to-End Child-Facing AI Workflows

## 1. H5 Architecture

H5 connects the Child Buddy chat (`ChatService`), LiveKit voice (`MindCareAssistant` + `WorkerOrchestrator`), and ASP.NET Core Action Executor (`ActionExecutor` + `CoreCapabilityHandlers`) into four end-to-end child workflows without duplicating business logic or bypassing safety gates.

```mermaid
flowchart TD
    Child[Child User] --> ChatUI[Child Buddy Chat / Voice UI]
    ChatUI --> MainAI[Main AI: ChatService / MindCareAssistant]
    MainAI --> Safety[Safety Evaluation: BuddySafetyEvaluator / safety.py]
    Safety -->|Immediate Danger| Crisis[Crisis Guidance Only]
    Safety -->|Ordinary| Intent[Capability Intent & Continuity]
    Intent -->|Normal Chat| Gemini[Gemini Empathetic Reply]
    Intent -->|Action Request| Orchestrator[WorkerOrchestrator / IActionExecutor]
    Orchestrator --> Registry[ASP.NET CapabilityRegistry + Validator + AuthZ]
    Registry --> Handler[CoreCapabilityHandlers]
    Handler --> Services[Existing MoodService / JournalService / Relaxation]
    Services --> Result[CapabilityExecutionResult]
    Result --> MainAI
    MainAI --> ChatUI
```

## 2. Implemented Workflows

1. **Interactive Breathing Exercise (`breathing.start`)** — animated breathing circle (`Inhale` / `Hold` / `Exhale`), countdown, remaining timer, Pause/Resume, End Early (never falsely marked complete), and optional completion tracking (`/api/relaxation/complete`).
2. **Interactive Games (`game.start`)** — ASP.NET-approved `Grounding` and `Affirmations` activities plus static, non-AI-generated `Memory Match`, `Word Challenge`, and `Quick Quiz` mini-games in `child-capabilities.js`.
3. **Journal Drafting & Submission (`journal.draft`, `journal.submit`)** — non-persisted editable draft card, explicit confirmation button (`confirmedByUser: true`), single-entry-per-day enforcement via `IJournalService`, and privacy protection (never echoed in summaries/logs or exposed to Parent Buddy).
4. **Mood Check-In (`mood.record`)** — distinguishes casual emotion sharing from explicit mood recording, asks for clarification when ambiguous, and persists via `IMoodService`.

## 3. Main AI Decision Flow

- `DotNet_Project/Services/Capabilities/ChildCapabilityIntentDetector.cs` (chat) and `voice-agent/apps/agent/capabilities.py` + `mindcare_assistant.py` (voice) classify safety first, check conversation continuity (`_pending_offer` / prior `"breathing exercise"` offer), detect explicit capability requests, and leave normal conversation on Gemini.

## 4. Worker Execution Flow

- Python voice sessions use `build_child_orchestrator(api_client)` (`voice-agent/apps/agent/orchestrator.py`) with `AspNetCapabilityHandler`, forwarding validated requests to `POST /api/capabilities/execute` via `MindCareApiClient.execute_capability`.

## 5. Backend Integration

- `ChatService.SendMessageAsync` (`DotNet_Project/Services/ChatService.cs`) injects optional `IActionExecutor` and attaches `CapabilityResult` to `ChatSendMessageResponse` (`DotNet_Project/DTOs/ApiModels.cs`).

## 6. Frontend Integration

- `DotNet_Project/wwwroot/js/child-capabilities.js` and `child-capabilities.css` render accessible interactive cards inside both `Child/Buddy.cshtml` (`buddy.js`) and `Child/VoiceBuddy.cshtml` (`voice-buddy.js`).

## 7. Voice Integration

- `voice-agent/apps/agent/main.py` publishes `capability_result` JSON over LiveKit's data channel (`publish("capability_result", ...)`), and `voice-buddy.js` renders the matching UI card in `#voiceCapabilityHost` without blocking TTS audio.

## 8. Confirmation Behavior

- `journal.submit` requires `confirmedByUser: true` in both Python `WorkerOrchestrator` and ASP.NET `ActionExecutor`. Unconfirmed requests return `NeedsConfirmation` and never write to `JournalEntries`.

## 9. Safety and Privacy Boundaries

- `BuddySafetyEvaluator` and `safety.classify_utterance` always run before capability detection.
- Child ownership and role checks remain server-side in `CapabilityAuthorizationService`.
- Journal text is never echoed in `SpokenSummary` or `Data` and never exposed to Parent Buddy.

## 10. Error and Recovery Behavior

- Submit buttons disable during in-flight requests to prevent duplicate saves.
- Network/backend errors keep drafts intact and display honest retry messages without fabricating success.

## 11. Workflow Diagrams

### Breathing Exercise Execution
```mermaid
sequenceDiagram
    Child->>MainAI: "I feel stressed"
    MainAI-->>Child: "Would you like to try a short breathing exercise?"
    Child->>MainAI: "Yes"
    MainAI->>ActionExecutor: Execute breathing.start
    ActionExecutor-->>ChildUI: Box/Gentle config (started=true, completed=false)
    ChildUI->>Child: Animated circle + Pause/End Early
```

### Game Execution
```mermaid
sequenceDiagram
    Child->>MainAI: "I am bored, play a game"
    MainAI->>ActionExecutor: Execute game.start (Grounding)
    ActionExecutor-->>ChildUI: Approved Grounding prompts
    ChildUI->>Child: Grounding / Memory Match / Word Challenge / Quick Quiz
```

### Journal Drafting and Submission
```mermaid
sequenceDiagram
    Child->>MainAI: "Help me write about my day"
    MainAI->>ActionExecutor: Execute journal.draft (persisted=false)
    ActionExecutor-->>ChildUI: Editable draft prompts
    Child->>ChildUI: Edits draft & clicks Confirm & Save
    ChildUI->>CapabilitiesController: POST /api/capabilities/execute (journal.submit, confirmedByUser=true)
    CapabilitiesController->>JournalService: SubmitAsync
    JournalService-->>ChildUI: Saved confirmation (no private text echoed)
```

### Mood Recording
```mermaid
sequenceDiagram
    Child->>MainAI: "I am feeling happy today"
    MainAI-->>Child: Empathetic reply (no DB write)
    Child->>MainAI: "Record my mood as Great"
    MainAI->>ActionExecutor: Execute mood.record (Great)
    ActionExecutor->>MoodService: CheckInAsync
    MoodService-->>ChildUI: Completed badge (Great)
```

## 12. Testing Instructions

```bash
# Python tests
cd voice-agent && .venv/bin/pytest

# .NET tests
dotnet test --no-restore
```

## 13. Known Limitations & H6 Recommendations

- **Known Limitation:** ASP.NET `CapabilityRegistry` (`game.start`) currently validates `gameType` against `Grounding` and `Affirmations` (per H3/H4); `Memory Match`, `Word Challenge`, and `Quick Quiz` run as static approved mini-games in `child-capabilities.js` rather than separate server-side game-session endpoints.
- **H6 Recommendation:** Implement Parent Buddy end-to-end workflows (`activity.recommend`, parent-safe daily/weekly insight cards, and action-plan suggestion approval) with strict parent-child isolation.
