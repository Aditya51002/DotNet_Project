"""Configuration for V3.1 acoustic feature extraction."""

from dataclasses import dataclass


@dataclass(frozen=True)
class AcousticConfig:
    """Centralized thresholds and bounds for acoustic analysis."""

    supported_sample_rates: tuple[int, ...] = (8000, 16000, 24000, 32000, 44100, 48000)
    analysis_sample_rate: int = 16000

    min_audio_duration_ms: float = 200.0
    max_buffer_duration_ms: float = 30000.0

    # 25 ms frame, 10 ms hop at 16 kHz -> 400 / 160 samples
    frame_length_ms: float = 25.0
    frame_hop_ms: float = 10.0

    # Child/adolescent + general human vocal pitch bounds (Hz)
    min_pitch_hz: float = 75.0
    max_pitch_hz: float = 550.0
    pitch_voicing_threshold: float = 0.45

    # Silence / pause detection
    silence_rms_threshold: float = 0.01
    min_pause_duration_ms: float = 150.0

    # Execution & bounded concurrency
    analysis_timeout_s: float = 0.5
    max_queue_size: int = 8
