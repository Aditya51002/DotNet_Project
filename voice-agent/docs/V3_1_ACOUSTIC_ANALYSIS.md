# MindCare Voice Buddy — V3.1: Acoustic Analysis Foundation

> **Scope Notice:** Acoustic features produced by V3.1 are **objective signal observations only**, not validated emotional classifications, clinical assessments, or psychological inferences.

---

## 1. Existing Integration Point

In `voice-agent/apps/agent/main.py` (`mindcare_entrypoint`), LiveKit `AgentSession` delivers incoming WebRTC `rtc.AudioFrame` streams to `MindCareAssistant.stt_node(audio, model_settings)` and finalizes user turns via `conversation_item_added` (`item.role == "user"`).

- **Audio Tap (`MindCareAssistant.stt_node`)**: Copies incoming PCM bytes into a bounded per-turn `BoundedAudioBuffer` inside a `try/except` block and yields every `rtc.AudioFrame` unmodified to `Agent.default.stt_node(...)`. Sarvam STT, Silero VAD, and interruption handling are completely unchanged.
- **Turn Finalization (`main.py` -> `MindCareAssistant.finalize_turn_audio`)**: When `conversation_item_added` fires for a user message, the accumulated turn buffer is drained and submitted via non-blocking `put_nowait` to `AsyncAcousticProcessor`.
- **Child-Only Isolation**: `AsyncAcousticProcessor` is instantiated only when `mode == "child_buddy"`. `parent_buddy` sessions pass `acoustic_processor=None` and never run or receive acoustic observations.

---

## 2. Architecture Overview

```text
rtc.AudioFrame stream
  │
  ▼ (non-blocking tap, yields frame unchanged)
MindCareAssistant.stt_node ──► BoundedAudioBuffer (max 30s)
  │                                  │
  ▼                                  ▼ (on user conversation_item_added)
Agent.default.stt_node       AsyncAcousticProcessor (bounded queue, max 8)
  (Sarvam STT + VAD)                 │
                                     ▼ (thread executor + 0.5s timeout)
                             AcousticAnalyzer (pure NumPy)
                                     │
                                     ▼ (transient session state only)
                             MindCareVoiceIntelligence.latest_acoustic_observation
```

---

## 3. Audio Input Format

- **LiveKit Input**: `int16` PCM (`rtc.AudioFrame.data`), 1 or more channels, at any supported sample rate (`8000`, `16000`, `24000`, `32000`, `44100`, `48000` Hz).
- **Direct Analyzer Input**: `bytes | bytearray | memoryview | np.ndarray` (int16 or float32).
- **Internal Normalization**: Multi-channel audio is averaged to mono float32 in `[-1.0, 1.0]`. If `sample_rate != 16000`, audio is resampled to `16000` Hz (exact integer box-decimation for integer ratios such as `48000 -> 16000`, linear interpolation otherwise) without mutating caller buffers.

---

## 4. Feature Definitions

All fields are defined in `AcousticObservation` (`schema_version = "1.0"`, `analysis_type = "acoustic_observation"`):

| Field | Unit / Type | Description |
|---|---|---|
| `duration_ms` | `float` | Total buffer duration in milliseconds. |
| `speech_duration_ms` | `float` | Duration of frames with RMS >= `silence_rms_threshold`. |
| `silence_duration_ms` | `float` | `duration_ms - speech_duration_ms`. |
| `speaking_rate_wpm` | `float \| null` | Utterance-level `word_count / (speech_duration_ms / 60000)` when transcript word count is available; `null` otherwise. |
| `rms_energy_mean` | `float \| null` | Mean frame-level RMS energy. |
| `rms_energy_variance` | `float \| null` | Variance of frame-level RMS energy. |
| `pitch_mean_hz` | `float \| null` | Mean F0 across voiced frames (Hz). |
| `pitch_median_hz` | `float \| null` | Median F0 across voiced frames (Hz). |
| `pitch_std_hz` | `float \| null` | Standard deviation of F0 across voiced frames (Hz). |
| `pitch_range_hz` | `float \| null` | `max(F0) - min(F0)` across voiced frames (Hz). |
| `voiced_frame_ratio` | `float \| null` | `voiced_frames / total_frames`. |
| `pause_count` | `int` | Count of silent runs >= `min_pause_duration_ms` bounded by speech. |
| `average_pause_duration_ms` | `float \| null` | Mean duration of detected pauses. |
| `longest_pause_duration_ms` | `float \| null` | Maximum duration of detected pauses. |
| `analysis_quality` | `"good" \| "partial" \| "insufficient"` | `"good"` when energy + pitch succeed; `"partial"` when unvoiced/silent; `"insufficient"` when too short/invalid/unsupported. |
| `sample_rate` | `int` | Input sample rate. |
| `analysis_timestamp` | `str` | UTC ISO-8601 timestamp. |

---

## 5. Algorithms and Thresholds

Centralized in `AcousticConfig` (`apps/agent/emotion/acoustic_config.py`):

- **Framing**: `25 ms` Hann-windowed frames, `10 ms` hop (`400` / `160` samples at `16 kHz`).
- **Energy & Silence**: Frame RMS `sqrt(mean(x^2))`; active speech if `RMS >= 0.01`.
- **Pause Detection**: Contiguous inactive runs between the first and last active speech frame with duration `>= 150 ms`.
- **Pitch Estimation**: FFT-accelerated normalized autocorrelation with cumulative energy normalization, searching lags down to `1200 Hz` and selecting the first local peak `>= max(0.45, 0.9 * max_corr)` with parabolic interpolation, then filtering to `[75.0, 550.0] Hz`. At least 2 voiced frames are required to report pitch statistics.
- **Bounds & Timeouts**: `min_audio_duration_ms = 200.0`, `max_buffer_duration_ms = 30000.0`, `max_queue_size = 8`, `analysis_timeout_s = 0.5`.

---

## 6. Dependencies and Licensing Considerations

- **NumPy** (`numpy==2.5.5`, BSD-3-Clause): Already present in `voice-agent/requirements.txt`.
- **No new dependencies added**: Avoided `librosa`, `scipy`, `openSMILE`, and external AI/ML models to keep container size, startup time, and licensing surface minimal.

---

## 7. Performance Measurements

Measured in `.venv` (`Python 3.12`, `numpy 2.5.5`, 10 iterations per condition) on synthetic mono PCM audio:

| Sample Rate | Audio Duration | Avg Extraction | Max Extraction | Overhead vs Audio |
|---|---|---|---|---|
| 16,000 Hz | 1.0 s | 19.40 ms | 36.99 ms | 1.94% |
| 16,000 Hz | 4.0 s | 69.13 ms | 70.80 ms | 1.73% |
| 48,000 Hz | 4.0 s | 71.04 ms | 73.72 ms | 1.78% |

- **Bounded Buffer Memory**: `30 s` at `48 kHz` mono `int16` = `2,880,000` bytes (~2.75 MB); at `16 kHz` = `960,000` bytes (~0.92 MB).
- **Concurrency & Timeouts**: `AsyncAcousticProcessor` runs analysis in a thread executor with `0.5 s` timeout, bounded queue (`maxsize=8`), and `turn_id` deduplication (`deque(maxlen=128)`). In tests, concurrent sessions (4 simultaneous processors) completed with 0 errors and 0 timeouts; forced timeout tests cleanly incremented `timeout_count` without affecting the caller.

---

## 8. Privacy Behavior

- Raw audio is **never** written to disk, logged, or sent to any external service.
- `AcousticObservation` contains **no** transcript text, user/child IDs, or emotion labels.
- Observations remain strictly in transient session memory (`MindCareVoiceIntelligence.latest_acoustic_observation`) and are **not** persisted to the ASP.NET database, **not** injected into Gemini prompts, and **not** exposed to `parent_buddy`.
- Diagnostic logs emit only `turn_id`, `analysis_quality`, `duration_ms`, and `proc_ms`.

---

## 9. Test Coverage

`voice-agent/tests/test_acoustic_analysis.py` (29 test cases) plus the existing 92-test regression suite (`121 passed` total):

- **Audio validation**: 8/16/24/44.1/48 kHz mono, stereo downmix, unsupported sample rates, empty/None buffers, odd-byte & NaN/Inf buffers, `< 200 ms` short audio.
- **Silence & noise**: Complete silence, very quiet audio, unvoiced white noise, mixed speech with multiple pauses.
- **Feature extraction**: RMS mean/variance, pitch extraction, outlier rejection (`40 Hz`, `800 Hz`), speaking rate availability, JSON serializability & schema contract.
- **Reliability & privacy**: Exception safety, timeout handling, queue bounding, buffer capping, `turn_id` deduplication, concurrent sessions, cancellation/close, transient-only storage in `MindCareVoiceIntelligence`.

---

## 10. Known Limitations

- **Utterance-level speaking rate**: Sarvam STT (`saaras:v4`, `with_timestamps=False`) does not provide word-level timestamps in the current integration; `speaking_rate_wpm` is an utterance-level estimate (`word_count / speech_duration_ms`) when `word_count` is supplied, and `null` otherwise.
- **Noisy / multi-speaker environments**: Single-channel autocorrelation cannot separate overlapping speakers and may return `analysis_quality="partial"` in heavy background noise.
- **Resampling**: Non-integer sample rate ratios (e.g. `44100 -> 16000`) use linear interpolation rather than polyphase sinc filtering, which is sufficient for `< 550 Hz` F0 and RMS energy but not intended for high-frequency spectral analysis.

---

## 11. Consuming V3.1 Output in Future V3.2

V3.2 can subscribe to `AsyncAcousticProcessor`'s `on_observation(turn_id, AcousticObservation)` callback or read `MindCareVoiceIntelligence.latest_acoustic_observation` to combine objective acoustic trends (e.g., baseline-relative changes in `pitch_median_hz`, `rms_energy_mean`, `pause_count`, `speaking_rate_wpm`) with conversational context, while preserving all child-safety and privacy guardrails.
