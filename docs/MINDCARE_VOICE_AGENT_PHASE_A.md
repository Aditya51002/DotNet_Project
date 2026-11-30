# MindCare Voice Integration — Phase A: Python AI Pipeline Adaptation

**Status:** Implemented (Python Backend Adapted; ASP.NET Voice Endpoints Documented as Proposed Contract)  
**Repositories:**
- MindCare (.NET 10 / EF Core 9 / SQLite): main repository
- Voice Agent (Python / LiveKit Agents / Sarvam STT & TTS / Gemini / FastAPI): `voice-agent/`

---

## 1. Existing Python Architecture Inspected

Inspected `voice-agent/apps/agent/` (`main.py`, `assistant.py`, `intelligence.py`, `language.py`, `memory.py`, `prompts.py`, `providers.py`, `retrieval.py`), `voice-agent/apps/api/` (`main.py`, `knowledge.py`), `voice-agent/packages/core/` (`config.py`, `leads/`, `knowledge/`), and `voice-agent/tests/`.

### Component Mapping Table

| Component | Status | Action Taken |
|---|---|---|
| `apps/agent/main.py` (`build_session`, Silero VAD, latency) | Reused + Adapted | Preserved `build_session`; added `mindcare_entrypoint` on `MINDCARE_DISPATCH_NAME` |
| `apps/agent/language.py` (`LanguageTracker`, EN/HI/Hinglish) | Reused | Unchanged; powers dynamic `en-IN` / `hi-IN` TTS switching |
| `apps/agent/memory.py` (`ConversationMemory`) | Reused | Unchanged; handles bounded window + async call summarization |
| `apps/agent/providers.py` (Sarvam STT/TTS, Gemini LLM) | Reused + Extended | Added `build_mindcare_analyzer` and `build_mindcare_summarizer` |
| `apps/agent/assistant.py` (`SalesAssistant`) | Isolated | Replaced in MindCare runtime by `MindCareAssistant` |
| `apps/agent/intelligence.py` (`LiveIntelligence`) | Isolated | Replaced in MindCare runtime by `MindCareVoiceIntelligence` |
| `apps/agent/prompts.py` & `packages/core/leads/*` | Isolated | Excluded from MindCare runtime (zero sales/lead logic) |
| `apps/agent/safety.py` | Created | Deterministic safety tiers, `112`/`1098`, uncertain STT, output & RAG sanitization |
| `apps/agent/mindcare_client.py` | Created | `MindCareBackendProtocol`, `MindCareApiClient`, `MockMindCareBackendAdapter`, `VoiceSessionMetadata` |
| `apps/api/mindcare.py` | Created | Service-token authenticated, rate-limited `/mindcare/*` FastAPI routes |

### Sales-Specific Components Removed / Isolated from MindCare Runtime
- `SalesAssistant`, `LiveIntelligence`, `LeadStore`, `score_lead` (Hot/Warm/Cold, budget, timeline, authority, company, objections), and `prompts.py` (Acme Cloud sales persona) are **not** used in `mindcare_entrypoint` (`MINDCARE_DISPATCH_NAME = "mindcare-voice-agent"`). They remain isolated in the reference modules so existing reference tests continue passing.

---

## 2. MindCareAssistant & Child/Parent Buddy Separation

Implemented in [mindcare_assistant.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/mindcare_assistant.py) and [mindcare_prompts.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/mindcare_prompts.py):
- **`child_buddy` mode:** Warm, age-appropriate speech in English, Hindi, and Hinglish; supports emotional learning and approved activities; uses child-scoped context and memories.
- **`parent_buddy` mode:** Practical parenting guidance, explains parent-safe insights and action plans; explicitly forbidden from accessing private child chats, raw journals, or child memories.
- Mode and identity come exclusively from trusted LiveKit dispatch metadata (`parse_mindcare_metadata`) validated against `MINDCARE_ALLOWED_AGENT_MODES`.

---

## 3. MindCare Voice Intelligence

Implemented in [mindcare_intelligence.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/mindcare_intelligence.py):
- Background `asyncio.Queue` worker (`MindCareVoiceIntelligence`) extracts non-clinical `intent_category`, `detected_language`, `conversational_signals`, `explicit_support_request`, `needs_follow_up`, and evidence-grounded `observations` (`verify_observations` ensures every evidence quote exists verbatim in the transcript).
- Never computes mental health scores or diagnoses; never delays speech generation.

---

## 4. Memory & Retrieval Architecture

- **Memory:** Preserves in-call `ConversationMemory` and fetches/updates long-term permitted memory via `MindCareApiClient` (no second persistent memory database in Python). Child memories are never shared with Parent Buddy.
- **Knowledge Retrieval:** Reuses `KnowledgeService` via `/mindcare/knowledge/*` with strict tenant separation between `approved_global` (approved wellbeing resources) and `private_{owner_id}`. Retrieved passages are sanitized with `safety.sanitize_untrusted_passage` to strip prompt-injection lines.
- **SQLite Operational Role:** `knowledge.db` in Python temporarily stores chunked embeddings for approved educational/wellbeing documents; MindCare's `mindcare.db` remains the sole authoritative store for users, profiles, journals, chats, action plans, and AI memories.

---

## 5. Proposed ASP.NET Core API Contract (For Phase B)

Implemented in [mindcare_client.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/mindcare_client.py) using `X-MindCare-Service-Token`:
- `POST /api/voice/session-context` → returns `MindCareSessionContext` (`session_id`, `role`, `user_id`, `child_profile_id`, `formatted_context`, `memories`, `active_activities`).
- `GET /api/voice/memories?role=...&userId=...&childProfileId=...` → returns permitted `MindCareMemoryItem[]`.
- `POST /api/voice/memories` / `DELETE /api/voice/memories/{id}` → updates/deletes memory in .NET.
- `POST /api/voice/knowledge/search` → searches approved wellbeing resources.
- `POST /api/voice/turns` → persists completed voice turns.
- `POST /api/voice/turn-analysis` → records non-clinical background turn analysis.
- `POST /api/voice/sessions/close` → finalizes voice session.

---

## 6. Security & Safety Design

- **FastAPI Security ([apps/api/mindcare.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/api/mindcare.py)):** All `/mindcare/*` endpoints require `X-MindCare-Service-Token` (`hmac.compare_digest`), enforce per-client sliding-window rate limiting (`RATE_LIMIT_PER_MINUTE`), and validate upload/request sizes (`5 MB` max file, `1000` char query).
- **Safety ([apps/agent/safety.py](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/voice-agent/apps/agent/safety.py)):** Checks `classify_utterance` before LLM generation (immediate deterministic response with `112` India helpline on `IMMEDIATE_DANGER`), filters unsafe diagnostic/prescription/secrecy outputs (`validate_output`), and sanitizes retrieved documents (`sanitize_untrusted_passage`).

---

## 7. Known Limitations

- ASP.NET `/api/voice/*` endpoints are not yet implemented in `DotNet_Project` (planned for Phase B); `MindCareApiClient` degrades gracefully when unreachable.
- Automated `pytest` execution in this environment depends on Python dependencies (`pytest`, `livekit-agents`, `fastapi`, etc.) being installed.
