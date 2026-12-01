# MindCare — Global Floating Buddy Integration Audit

**Date:** 2026-12-01  
**Scope:** Unifying Chat AI and Python Voice Agent into the existing global `_FloatingBuddy` launcher.

---

## 1. Existing FAB Implementation

- **Layout Integration**: `Views/Shared/_Layout.cshtml` renders `<partial name="_FloatingBuddy" />` and loads `wwwroot/js/floating-buddy.js` on all pages.
- **Visibility Rules (`_FloatingBuddy.cshtml`)**:
  - Rendered only when `User.Identity?.IsAuthenticated == true` and `(isChild || isParent)`.
  - Hidden on `Account/*`, `Child/Buddy`, and `ParentBuddy/*` (and should also be hidden on `Child/VoiceBuddy` and `Parent/VoiceBuddy` full pages to avoid duplicate LiveKit voice controls).
- **Current Limitation**: `_FloatingBuddy.cshtml` and `floating-buddy.js` only support text chat.

---

## 2. Existing Chat & Voice Architectures

### Chat AI
- **Child**: `POST /Chat/SendMessage`, `GET /api/chat/conversations`, `GET /api/chat/history/{conversationId}` (`ChatService`, `ChatMessages` table, `BuddySafetyEvaluator`, `ChildContextDto`).
- **Parent**: `POST /Parent/Buddy/SendMessage`, `GET /api/parent-buddy/conversations`, `GET /api/parent-buddy/history/{conversationId}` (`ParentBuddyService`, `ParentChatMessages` table, `ParentBuddySafetyEvaluator`, `ParentContextDto`).

### Voice Agent
- **ASP.NET Core**: `VoiceController` (`/api/voice/session`, `/api/voice/context`, `/api/voice/messages`, `/api/voice/events`, `/api/voice/end-session`), `VoiceSessionService`, `LiveKitTokenService`, `VoiceContextService`, `VoiceConversationService`, `VoiceSafetyService`.
- **Python Voice Agent (`voice-agent/`)**: `main.py`, `mindcare_assistant.py`, `mindcare_intelligence.py`, `mindcare_client.py`, `mindcare_prompts.py`, `memory.py`, `providers.py` (Sarvam STT/TTS + Gemini), `safety.py`, `apps/api/mindcare.py`.
- **Frontend**: `wwwroot/js/voice-buddy.js` + `livekit-client@2.11.4` UMD bundle.

---

## 3. Existing Persistence & Conversation Identity Contracts

- `VoiceSessionRequest.ConversationId` already accepts an optional `conversationId`.
- `VoiceSessionService.CreateSessionAsync` persists `ConversationId` on `VoiceSession`.
- `VoiceConversationService.PersistMessageAsync` already writes voice turns into `ChatMessages` (for `ChildBuddy`) and `ParentChatMessages` (for `ParentBuddy`) using `session.ConversationId` and `ClientMessageId` idempotency.
- **Result**: Passing the floating chat's `conversationId` into `POST /api/voice/session` gives seamless text+voice persistence in the exact same logical conversation without creating any new database tables!

---

## 4. Role Restrictions & Safety

- `VoiceSessionService` enforces `ChildBuddy` -> `Child` role only, `ParentBuddy` -> `Parent` role only, and verifies `ParentUserId` ownership on optional `ChildProfileId`.
- `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, `VoiceSafetyService`, and Python `safety.py` remain authoritative and unchanged.

---

## 5. Confirmed Integration Gaps

1. **No Voice Mode in `_FloatingBuddy`**: `_FloatingBuddy.cshtml` and `floating-buddy.js` lack Chat/Voice mode switching and LiveKit voice controls.
2. **Duplicate Active Voice Sessions**: `VoiceSessionService.CreateSessionAsync` does not reject a second simultaneous `Active` `VoiceSession` for the same user (`409 Conflict`).
3. **Full Voice Pages**: `_FloatingBuddy.cshtml` should hide itself on `Child/VoiceBuddy` and `Parent/VoiceBuddy` just like it hides on `Child/Buddy` and `ParentBuddy/*`.
4. **History Refresh on Mode Switch**: Switching from Voice back to Chat must cleanly disconnect LiveKit/mic, end the voice session, and reload chat history so persisted voice transcripts appear in Chat.
