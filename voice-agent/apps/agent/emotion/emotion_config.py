"""Configuration and conservative confidence policies for V3.2 Emotion Intelligence Engine."""

from dataclasses import dataclass


@dataclass(frozen=True)
class EmotionConfig:
    """Centralized thresholds, limits, and confidence bounds."""

    max_recent_turns: int = 4
    max_evidence_items: int = 4
    provider_timeout_s: float = 2.5

    # Conservative confidence bounds (heuristic only, never calibrated probabilities)
    max_confidence: float = 0.85
    uncertain_threshold: float = 0.40
    moderate_strength_threshold: float = 0.55
    strong_strength_threshold: float = 0.72

    # Acoustic baseline comparison tolerances (relative to session's own baseline)
    speech_rate_delta_ratio: float = 0.25
    energy_delta_ratio: float = 0.40
    long_pause_ms: float = 600.0
