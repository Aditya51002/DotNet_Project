"""Structured, versioned output models for V3.1 acoustic observations."""

from datetime import datetime, timezone
from typing import Literal

from pydantic import BaseModel, Field, field_validator


def _sanitize_finite(value: float | None) -> float | None:
    if value is None:
        return None
    # Reject NaN and +/-Infinity
    if value != value or value in (float("inf"), float("-inf")):
        return None
    return float(value)


class AcousticObservation(BaseModel):
    """Objective acoustic measurements for a single speech segment.

    Contains no transcript, personal identity, or emotion classification.
    """

    schema_version: str = "1.0"
    analysis_type: Literal["acoustic_observation"] = "acoustic_observation"

    duration_ms: float = 0.0
    speech_duration_ms: float = 0.0
    silence_duration_ms: float = 0.0
    speaking_rate_wpm: float | None = None

    rms_energy_mean: float | None = None
    rms_energy_variance: float | None = None

    pitch_mean_hz: float | None = None
    pitch_median_hz: float | None = None
    pitch_std_hz: float | None = None
    pitch_range_hz: float | None = None
    voiced_frame_ratio: float | None = None

    pause_count: int = 0
    average_pause_duration_ms: float | None = None
    longest_pause_duration_ms: float | None = None

    analysis_quality: Literal["good", "partial", "insufficient"] = "insufficient"
    sample_rate: int = 16000
    analysis_timestamp: str = Field(
        default_factory=lambda: datetime.now(timezone.utc).isoformat()
    )

    @field_validator(
        "duration_ms",
        "speech_duration_ms",
        "silence_duration_ms",
        mode="before",
    )
    @classmethod
    def _ensure_non_negative_duration(cls, v: float) -> float:
        clean = _sanitize_finite(v)
        return max(0.0, clean) if clean is not None else 0.0

    @field_validator(
        "speaking_rate_wpm",
        "rms_energy_mean",
        "rms_energy_variance",
        "pitch_mean_hz",
        "pitch_median_hz",
        "pitch_std_hz",
        "pitch_range_hz",
        "voiced_frame_ratio",
        "average_pause_duration_ms",
        "longest_pause_duration_ms",
        mode="before",
    )
    @classmethod
    def _ensure_finite_optional(cls, v: float | None) -> float | None:
        return _sanitize_finite(v)
