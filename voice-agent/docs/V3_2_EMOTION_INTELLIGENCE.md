# MindCare Voice Buddy — V3.2: Emotion Intelligence Engine

> **Scope & Safety Notice:** V3.2 is a **tentative conversational cue engine**, NOT a clinically validated emotion-recognition system, diagnostic tool, or psychological profiler. Its output is internal to the active `child_buddy` voice session and is never used to diagnose or notify parents.

---

## 1. V3.1 Dependency and Verification

V3.1 (`apps/agent/emotion/acoustic_*.py`) was verified prior to V3.2 implementation:
- `MindCareAssistant.stt_node` taps incoming `rtc.AudioFrame` bytes into a bounded `BoundedAudioBuffer` (`max 30 s`) without altering frames sent to Sarvam STT.
- `AsyncAcousticProcessor` runs pure-NumPy feature extraction in a thread executor (`max_queue_size=8`, `0.5 s` timeout, `turn_id` deduplication) and updates `MindCareVoiceIntelligence.latest_acoustic_observation`.
- V3.1 baseline suite passed (`121 passed` in `9.27 s`).

---

## 2. Architecture and Integration Point

```text
VoiceTurn + latest_acoustic_observation (V3.1) + bounded recent_turns (max 4)
        │
        ▼ (inside MindCareVoiceIntelligence._process, child_buddy only)
EmotionIntelligenceEngine
  ├─ prepare_context()        -> session-isolated recent turns
  ├─ evaluate_verbal()        -> negation, past-tense, questions, corrections, multilingual cues
  ├─ evaluate_acoustic()      -> supporting observations + baseline-relative deltas
  ├─ _call_provider()         -> optional structured Gemini call (2.5 s timeout, local fallback)
  └─ fuse_evidence()          -> conservative fusion -> EmotionCueObservation (transient only)
```

- **Integration Point**: `MindCareVoiceIntelligence._process` (`apps/agent/mindcare_intelligence.py`) invokes `EmotionIntelligenceEngine.evaluate` asynchronously after turn finalization, exclusively when `mode == "child_buddy"`.
- **Non-blocking**: Never runs in `stt_node` or `llm_node`; never blocks Gemini response generation or TTS.

---

## 3. Input and Output Contracts

- **Input (`EmotionAnalysisInput`, `schema_version="1.0"`)**: `session_id`, `TranscriptInput(text, language, is_final)`, optional `AcousticObservation`, and bounded `recent_turns`.
- **Output (`EmotionCueObservation`, `schema_version="1.0"`, `analysis_type="emotion_cue_observation"`)**:
  - `possible_state`: `"sadness" | "excitement" | "frustration" | "nervousness" | "neutral" | "uncertain"`
  - `confidence`: `float` in `[0.0, 0.85]` (heuristic estimate only, never a calibrated probability; `NaN`/`Inf` rejected)
  - `evidence_strength`: `"none" | "weak" | "moderate" | "strong"`
  - `evidence`: `EvidenceBundle(verbal, acoustic, contextual)`
  - `conflicting_evidence`: `list[str]`
  - `uncertainty`: `"low" | "moderate" | "high"`
  - `requires_clarification`: `bool`
  - `analysis_quality`: `"usable" | "limited" | "insufficient"`
  - `language`, `analysis_timestamp`

---

## 4. Verbal Evidence Analysis

`evaluate_verbal` (`emotion_evidence.py`) checks:
1. **Explicit child corrections** (e.g., `"No, I'm not frustrated, actually I'm fine"`, `"नहीं मैं ठीक हूँ"`) -> immediately returns `neutral` with `requires_clarification=False`.
2. **Refusal to talk** (e.g., `"I don't want to talk"`) -> returns `uncertain` with `requires_clarification=False`.
3. **Questions about emotions** & **past-tense distancing** without present anchors -> prevents false positives from stories or curiosity.
4. **Negation** (English, Hindi, Hinglish) -> prevents `"I'm not sad"` from triggering `sadness`.
5. **Tentative cues** across English, Hindi (Devanagari), and Hinglish.

---

## 5. Acoustic Evidence Analysis

`evaluate_acoustic` consumes V3.1 `AcousticObservation` as **supporting evidence only**:
- Never applies universal pitch or volume thresholds to infer emotions.
- Rejects `insufficient` or missing observations gracefully.
- Compares `rms_energy_mean` and `speaking_rate_wpm` only against the **session's own earlier baseline** (`energy_delta_ratio=0.40`, `speech_rate_delta_ratio=0.25`).
- Flags silent audio (`speech_duration_ms == 0`) when paired with high-arousal verbal cues as conflicting evidence.

---

## 6. Context Handling

`prepare_context` (`emotion_context.py`) retains at most `4` recent turns (`max_recent_turns=4`), strips empty text, truncates to 240 chars, and drops any turn whose `session_id` does not match the active session.

---

## 7. Evidence Fusion Approach

`fuse_evidence` combines deterministic linguistic guards, optional structured Gemini output (`GeminiEmotionInterpretation`, `extra="forbid"`), acoustic observations, and session context:
- Child corrections take precedence over all other signals.
- Negation/past-tense guards override conflicting model labels and downgrade to `uncertain`.
- Model/heuristic disagreement or silent-audio conflicts populate `conflicting_evidence`, cap confidence, set `uncertainty="high"`, and return `uncertain`.

---

## 8. Uncertainty Rules

- Confidence is capped at `max_confidence = 0.85` (and `0.68` when acoustic data is missing).
- Any non-neutral cue with `confidence < 0.40` is downgraded to `possible_state="uncertain"`, `uncertainty="high"`, `requires_clarification=True`.

---

## 9. Multilingual Limitations

- Supports English, Hindi (Devanagari), and Hinglish (code-switched).
- Deterministic rules are explicitly scoped to each script/vocabulary; unknown or unrecognized speech (`"..."`) falls back to `uncertain`.
- Nuanced sarcasm or idiomatic Hinglish relies on the optional Gemini structured analyzer (`providers.build_emotion_analyzer`).

---

## 10. Privacy and Safety Boundaries

- **Authoritative safety**: `safety.py` runs independently in `MindCareAssistant.llm_node` and `evaluate_capability`; emotion cues never suppress or alter `IMMEDIATE_DANGER` or `CONCERNING` handling.
- **No raw audio to Gemini**: Only text, bounded recent turns, and numeric acoustic summary fields are sent.
- **Transient-only**: `latest_emotion_cue` is never persisted to the ASP.NET database, never added to `guidance()`, and never exposed to `parent_buddy` (`emotion_engine=None` in `parent_buddy`).
- **Session cleanup**: `EmotionIntelligenceEngine.clear_session(session_id)` clears session baselines on close.

---

## 11. Performance Measurements

- **Local fallback latency** (50 runs, synthetic `AcousticObservation`): `avg = 0.076 ms`, `max = 0.653 ms`.
- **Provider timeout**: `2.5 s` bounded `asyncio.wait_for`, falling back to local analysis on timeout, rate limit, or invalid JSON.
- **Memory**: Bounded to 1 baseline `AcousticObservation` per active session and `deque(maxlen=4)` recent turns.

---

## 12. Test Results

`voice-agent/tests/test_emotion_intelligence.py` (18 new tests) + existing V3.1 and MindCare regression tests (`139 passed` total):
- Verbal cues (sadness, excitement, frustration, nervousness, neutral), negation, past-tense, emotion questions, child corrections, sarcasm.
- Missing/poor/silent/conflicting acoustic observations, baseline-relative deltas, missing pitch.
- English, Hindi, Hinglish, and ambiguous inputs.
- Provider invalid schema, timeout, rate limit, NaN confidence, session isolation, concurrent sessions, cancellation, safety & `parent_buddy` isolation.

---

## 13. Known Limitations

- `confidence` is an internal heuristic / model score, **not** a calibrated probability.
- Without live Gemini access (e.g., offline fallback), subtle sarcasm or novel Hinglish idioms default to `neutral` or `uncertain`.
- V3.2 does not alter Gemini's conversational replies or TTS prosody (reserved for V3.3).

---

## 14. How V3.3 Will Consume the Output

V3.3 can read `MindCareVoiceIntelligence.latest_emotion_cue` inside `MindCareAssistant.prepare_turn` / `mindcare_prompts.turn_context` to gently adapt conversational tone (using tentative, child-safe phrasing when `requires_clarification` is true), while keeping `safety.py` authoritative.
