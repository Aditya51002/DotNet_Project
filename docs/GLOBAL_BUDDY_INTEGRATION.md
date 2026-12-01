# MindCare — Global Floating Buddy: Unified Chat AI + Voice Agent Integration

**Date:** 2026-12-01  
**Status:** Completed

---

## 1. Global Component Architecture

- **Layout**: `Views/Shared/_Layout.cshtml` renders `<partial name="_FloatingBuddy" />` and loads `wwwroot/js/floating-buddy.js` globally.
- **Visibility**:
  - Rendered only for authenticated `Child` or `Parent` users.
  - Hidden for guests, on `Account/*`, and on full-page Buddy/Voice routes (`Child/Buddy`, `Child/VoiceBuddy`, `ParentBuddy/*`, `Parent/VoiceBuddy`) to prevent duplicate controls.
- **UI**: `Views/Shared/_FloatingBuddy.cshtml` provides a single compact dialog with **Chat | Voice** mode tabs (`#floatingModeChatBtn`, `#floatingModeVoiceBtn`).

---

## 2. Chat & Voice Mode Switching

- Last-used mode is stored in `sessionStorage` (`mindcare-buddy-mode` / `mindcare-parent-buddy-mode`), defaulting to `chat`.
- **No auto-mic / auto-voice**: Opening the panel or switching to Voice mode never requests microphone permission or starts a LiveKit session automatically; the user must explicitly click **Start Voice**.
- Switching from Voice -> Chat while a session is active disconnects LiveKit, stops microphone tracks, calls `POST /api/voice/end-session`, and reloads chat history so persisted voice transcripts appear in Chat.

---

## 3. Voice Session Lifecycle & States

`wwwroot/js/floating-buddy.js` lazy-loads `livekit-client@2.11.4` on demand and surfaces explicit text/badge states:
1. `Idle — Ready to start`
2. `Requesting microphone permission...`
3. `Connecting...`
4. `Listening (mic active)`
5. `Thinking...`
6. `Speaking...`
7. `Reconnecting...`
8. `Disconnected`
9. `Voice unavailable` (Error, with retry or switch-to-Chat guidance)

`beforeunload` stops microphone tracks and sends `keepalive` `POST /api/voice/end-session` (`Status = "Interrupted"`).

---

## 4. Conversation Identity, Persistence & Memory Continuity

- `getConversationId()` resolves the active `conversationId` from `sessionStorage` or `GET /api/chat/conversations` / `/api/parent-buddy/conversations`.
- Both `POST /Chat/SendMessage` (or `/Parent/Buddy/SendMessage`) and `POST /api/voice/session` receive the **same `conversationId`**.
- `VoiceConversationService.PersistMessageAsync` persists voice turns into `ChatMessages` (for `ChildBuddy`) or `ParentChatMessages` (for `ParentBuddy`) with `ClientMessageId` idempotency.
- Both modes share the user's existing `AIMemoryItem` and `AIContextService` / `VoiceContextService` context boundaries.

---

## 5. Role-Specific Behavior, Safety & Privacy

- **Child**: `ChildBuddy` voice mode, `/Chat/SendMessage`, `BuddySafetyEvaluator`, child-only `ChatMessages` and `ChildContextDto`.
- **Parent**: `ParentBuddy` voice mode, `/Parent/Buddy/SendMessage`, `ParentBuddySafetyEvaluator`, parent-only `ParentChatMessages` and `ParentContextDto` (never exposing raw child journals or child chats).
- **Duplicate Session Prevention**: `VoiceSessionService.CreateSessionAsync` rejects a second concurrent `Active` `VoiceSession` for the same user with `VoiceSessionConflictException` (`409 Conflict` in `VoiceController.CreateSession`).

---

## 6. Files Created & Modified

### Created
- `DotNet_Project.Tests/GlobalBuddyIntegrationTests.cs`
- `docs/GLOBAL_BUDDY_INTEGRATION_AUDIT.md`
- `docs/GLOBAL_BUDDY_INTEGRATION.md`

### Modified
- `DotNet_Project/Services/Voice/VoiceSessionService.cs` (`VoiceSessionConflictException` on concurrent active session)
- `DotNet_Project/Controllers/VoiceController.cs` (returns `409 Conflict` on `VoiceSessionConflictException`)
- `DotNet_Project/Views/Shared/_FloatingBuddy.cshtml` (added Chat/Voice tabs, Voice controls, states, and transcript view)
- `DotNet_Project/wwwroot/js/floating-buddy.js` (unified Chat + LiveKit Voice lifecycle, mode switching, cleanup)
- `DotNet_Project/wwwroot/css/site.css` (mode tabs, voice transcript, and mobile safe-area spacing)

---

## 7. Tests Executed

- `DotNet_Project.Tests/GlobalBuddyIntegrationTests.cs` (2 test methods covering global FAB visibility/role isolation, duplicate 409 session prevention, and Chat<->Voice persistence continuity).

---

## 8. Known Limitations

- Live LiveKit/Sarvam audio streaming requires configured `LiveKit:*` credentials and the Python `voice-agent` worker running; automated tests verify session creation, 409 conflict, message persistence, and history continuity using mocked LiveKit configuration.
