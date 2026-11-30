# MindCare — Phase C: Voice Integration with AI Context, Memory & Conversation History

**Status:** Implemented  
**Scope:** Unified context pipeline connecting ASP.NET Core (`IAIContextService`, `IAIMemoryService`, `ChatMessages`, `ParentChatMessages`, `VoiceSafetyService`) with the Python LiveKit voice agent (`MindCareApiClient`, `MindCareAssistant`, `MindCareVoiceIntelligence`).

---

## 1. AI Architecture Mapping

| Existing Component | Current Responsibility | Voice Integration |
|---|---|---|
| `IAIContextService` / `IAIContextFormatter` | Builds role-specific `ChildContextDto` / `ParentContextDto` | Reused in `VoiceContextService` for `GET /api/voice/context` |
| `IAIMemoryService` (`AIMemoryItem`) | Stores validated, expiring user memories | Retrieved via `GET /api/voice/memory` and updated via `POST /api/voice/memory/candidates` & `POST /api/voice/messages` |
| `ChatMessages` / `ParentChatMessages` | Persists Child & Parent Buddy conversations | Reused via `ConversationId` (cross-session continuity) & `ClientMessageId` idempotency |
| `BuddySafetyEvaluator` / `ParentBuddySafetyEvaluator` | Evaluates risky disclosures & outputs | Wrapped in `VoiceSafetyService` + Python `safety.py` pre-LLM gate |
| `GeminiAiService` / Python `providers.build_llm` | Generates empathetic/supportive responses | Preserved with unified role-separated context & safety priority |

---

## 2. Sequence Diagrams

### 2.1 Child Voice Interaction & Conversation Continuity
```mermaid
sequenceDiagram
    participant Child as Child Browser (LiveKit)
    participant API as ASP.NET Core VoiceController
    participant Agent as Python MindCareAssistant
    participant Gemini as Gemini LLM + Sarvam TTS

    Child->>API: POST /api/voice/session (ChildBuddy, ConversationId?)
    API-->>Child: SessionId, RoomName, LiveKit HS256 JWT
    Agent->>API: GET /api/voice/context?sessionId=... (X-MindCare-Service-Token)
    API-->>Agent: ChildContextDto + AIMemoryItems + RecentConversation
    Child->>Agent: Spoken utterance -> Sarvam STT
    Agent->>Agent: safety.classify_utterance + is_uncertain_transcript
    Agent->>Gemini: Bounded Context + History + Untrusted Utterance
    Gemini-->>Agent: Reply -> Sarvam TTS -> LiveKit Audio
    Agent->>API: POST /api/voice/messages (ClientMessageId for idempotency)
    API->>API: VoiceSafetyService + Save ChatMessage + Extract AIMemoryItem
```

### 2.2 Parent Voice Interaction (Privacy-Isolated)
```mermaid
sequenceDiagram
    participant Parent as Parent Browser
    participant API as ASP.NET Core VoiceController
    participant Agent as Python MindCareAssistant (parent_buddy)

    Parent->>API: POST /api/voice/session (ParentBuddy, optional ChildProfileId)
    API->>API: Verify Parent role & ChildProfile.ParentUserId ownership
    Agent->>API: GET /api/voice/context?sessionId=...
    API-->>Agent: ParentSafeWellbeingEvidence + ParentMemories (NO raw journals, NO child chats)
    Agent->>API: POST /api/voice/messages -> Saved to ParentChatMessages
```

---

## 3. Phase C API Enhancements

- `GET /api/voice/context?sessionId=...` — Returns `VoiceContextResponse` including `ConversationId`, `FormattedContext`, `Memories`, `ActiveActivities`, and `RecentConversation` (with cross-session fallback to most recent messages).
- `GET /api/voice/conversations/{conversationId}/history?sessionId=...&take=12` — Bounded conversation history scoped to session owner.
- `GET /api/voice/memory?sessionId=...` — Role-scoped `AIMemoryItemDto[]`.
- `POST /api/voice/memory/candidates` — Validates and stores `Inferred` memory candidates via `IAIMemoryService` (rejects clinical/contact/crisis text).
- `POST /api/voice/messages` — Supports `ClientMessageId` idempotency to prevent duplicate persistence on retries.

---

## 4. Data Retention & Error Handling

- **Retention:** No raw audio stored (`MINDCARE_STORE_RAW_AUDIO=false`). `AIMemoryItem`s expire automatically (`ExpiresAt`); `VoiceSession` records `StartedAt`, `EndedAt`, `DurationSeconds`, and `TurnCount`.
- **Error Handling:** Python `MindCareApiClient` degrades gracefully on API/timeout failures without fabricating personal history; `MindCareAssistant` falls back to `safety.gemini_fallback_response` on Gemini timeouts and `say_or_fallback` (`text_fallback` event) on TTS failures.
