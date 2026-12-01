# MindCare Voice Buddy — V3 Emotionally Intelligent Interaction (Consolidated Architecture)

## Overview

The V3 initiative adds privacy-preserving, non-clinical conversational and acoustic awareness to **Child Buddy** without altering MindCare's live LiveKit + Sarvam STT/TTS + Gemini + ASP.NET SQLite architecture.

| Phase | Module(s) | Responsibility |
|---|---|---|
| **V3.1 Acoustic Analysis** | `apps/agent/emotion/acoustic_*.py`, `MindCareAssistant.stt_node` | Non-blocking pure-NumPy extraction of duration, RMS energy, pauses, and pitch into bounded transient observations. |
| **V3.2 Emotion Intelligence** | `apps/agent/emotion/emotion_*.py`, `providers.build_emotion_analyzer` | Hybrid verbal + acoustic + context fusion with negation/past-tense/correction guards, conservative confidence (`<= 0.85`), and `uncertain` abstention. |
| **V3.3 Adaptive Responses (Minimal)** | `apps/agent/emotion/response_adapter.py`, `MindCareVoiceIntelligence.guidance` | Tentative, non-clinical tone guidance for active `child_buddy` cues without revealing internal labels or overriding safety. |
| **V3.4 Hardening & Evaluation** | `telemetry.py`, cue TTL/expiry, idempotency, `evaluation/emotion/` | Session-scoped cue expiry, child correction invalidation, reconnection buffer reset, structured telemetry, and English/Hindi/Hinglish evaluation suite. |

## Key Invariants
1. **Safety first**: `safety.py` and ASP.NET `VoiceSafetyService` always take precedence.
2. **Privacy by design**: No raw audio persistence, no permanent emotion profiles, and strict `parent_buddy` isolation.
3. **Graceful degradation**: Every V3 component is optional and bounded; failures fall back to normal voice conversation.
