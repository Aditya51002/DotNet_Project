# MindCare — Phase B: ASP.NET Core Voice APIs & LiveKit Session Management

**Status:** Implemented  
**Stack:** ASP.NET Core (.NET 10), EF Core 9 + SQLite, ASP.NET Core Identity, Standard HS256 LiveKit JWTs, xUnit + `WebApplicationFactory`

---

## 1. Repository Audit Findings

- **Identity & Ownership:** `ApplicationUser` + `IdentityRole` (`Parent` and `Child` only). `ChildProfile` links `ChildUserId` (1:1) and `ParentUserId` (1:N).
- **Existing AI & Safety Services Reused:** `IAIContextService`, `IAIContextFormatter`, `IAIMemoryService`, `IActionPlanService`, `IChatService`, `IParentBuddyService`, `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`.
- **Gap Identified & Filled:** No `VoiceSession`, `VoiceSessionEvent`, `LiveKitOptions`, or `/api/voice/*` endpoints existed; added cleanly without duplicating `ChatMessages` or `ParentChatMessages`.

---

## 2. Architecture & Data Flow

1. Authenticated `Parent` or `Child` calls `POST /api/voice/session` (cookie auth + antiforgery).
2. `VoiceSessionService` validates server-side role (`Child` → `ChildBuddy` only; `Parent` → `ParentBuddy` only) and `ChildProfile` ownership, persists `VoiceSession`, and generates a short-lived, room-scoped HS256 LiveKit JWT via `LiveKitTokenService` (`roomAdmin=false`, `roomCreate=false`, `canPublishSources=["microphone"]`).
3. Python voice agent receives `mode`, `session_id`, `user_id`, and `child_profile_id` from LiveKit dispatch metadata and authenticates to ASP.NET `/api/voice/*` using `X-MindCare-Service-Token`.
4. `VoiceContextService` returns role-isolated `VoiceContextResponse` (never exposing raw journals or private child chats to `ParentBuddy`).
5. `VoiceConversationService` classifies/validates messages via `VoiceSafetyService`, persists turns into `ChatMessages` or `ParentChatMessages` (`ConversationId = "voice-{sessionId}"`), and triggers `AIMemoryService` extraction.
6. `VoiceSessionService` records non-sensitive `VoiceSessionEvent`s and finalizes sessions (`Completed`, `Interrupted`, `Failed`) with `EndedAt` and `DurationSeconds`.

---

## 3. API Endpoint Reference

| Method | Path | Auth | Purpose |
|---|---|---|---|
| `POST` | `/api/voice/session` | Cookie (`Parent`/`Child`) + CSRF | Create `VoiceSession` and issue LiveKit JWT |
| `GET` | `/api/voice/context?sessionId=...` | Owner Cookie OR `X-MindCare-Service-Token` | Fetch role-isolated context, memories, active activities |
| `POST` | `/api/voice/messages` | Owner Cookie+CSRF OR `X-MindCare-Service-Token` | Persist user/assistant voice turn with safety check |
| `POST` | `/api/voice/events` | Owner Cookie+CSRF OR `X-MindCare-Service-Token` | Record non-sensitive lifecycle/safety events |
| `POST` | `/api/voice/end-session` | Owner Cookie+CSRF OR `X-MindCare-Service-Token` | End session (`Completed`/`Interrupted`/`Failed`) |

### Example `POST /api/voice/session` Request & Response
```json
// Request
{ "voiceMode": "ChildBuddy", "preferredLanguage": "Hinglish" }

// Response (200 OK)
{
  "sessionId": "a1b2c3d4...",
  "liveKitUrl": "ws://127.0.0.1:7880",
  "roomName": "mc-voice-a1b2c3d4...",
  "token": "eyJhbGciOiJIUzI1NiIs...",
  "expiresAt": "2026-11-30T17:25:00Z",
  "voiceMode": "ChildBuddy",
  "preferredLanguage": "Hinglish",
  "status": "Active"
}
```

---

## 4. Environment Variables

Configure via `.env`, User Secrets, or environment variables (never commit real secrets):
- `LiveKit__Url` / `LIVEKIT_URL`
- `LiveKit__ApiKey` / `LIVEKIT_API_KEY`
- `LiveKit__ApiSecret` / `LIVEKIT_API_SECRET`
- `LiveKit__ServiceToken` / `MINDCARE_SERVICE_TOKEN` (shared secret between Python agent and ASP.NET)
- `LiveKit__TokenTtlMinutes` (default `10`, clamped `1..30`)

---

## 5. Database Migration

- Migration: `AddVoiceSessions` (`DotNet_Project/Data/Migrations/*_AddVoiceSessions.cs`).
- Tables added: `VoiceSessions` (unique `SessionId`, indexed `(UserId, Status, StartedAt)`) and `VoiceSessionEvents` (`Cascade` from `VoiceSession`).
- LiveKit tokens, API secrets, and raw audio are **never** stored in SQLite.

---

## 6. Python Integration Contract

- **Header:** `X-MindCare-Service-Token: <shared-secret>`
- **Timeout / Retries:** `2.5s` timeout, `1` retry on transient 5xx/network errors.
- **Lifecycle:** `GET /api/voice/context` → `POST /api/voice/events` (`session_started`) → `POST /api/voice/messages` (per turn) → `POST /api/voice/end-session`.

---

## 7. Known Limitations

- Razor UI voice call button / LiveKit WebRTC client JS is not part of Phase B (planned for Phase C frontend integration).
- Python `MindCareApiClient` routes (`/api/voice/session-context`, `/api/voice/turns`) from Phase A can be pointed directly at `/api/voice/context`, `/api/voice/messages`, `/api/voice/events`, and `/api/voice/end-session` in Phase C.
