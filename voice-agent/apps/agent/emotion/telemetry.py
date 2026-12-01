"""Privacy-preserving operational telemetry for the V3 emotion pipeline."""

from __future__ import annotations

import logging
from dataclasses import dataclass, field

logger = logging.getLogger("mindcare-telemetry")


@dataclass
class EmotionTelemetry:
    """Tracks non-sensitive operational counters and latencies per session."""

    session_id: str
    acoustic_processed: int = 0
    acoustic_dropped: int = 0
    acoustic_timeouts: int = 0
    emotion_processed: int = 0
    emotion_fallbacks: int = 0
    provider_timeouts: int = 0
    invalid_outputs: int = 0
    cancellations: int = 0
    expired_cues: int = 0
    _latencies_ms: dict[str, list[float]] = field(default_factory=dict)

    def record_stage(
        self,
        stage: str,
        status: str,
        duration_ms: float = 0.0,
        error_category: str = "",
    ) -> None:
        if duration_ms > 0.0:
            bucket = self._latencies_ms.setdefault(stage, [])
            if len(bucket) < 100:
                bucket.append(round(duration_ms, 2))
        logger.info(
            "v3_telemetry",
            extra={
                "session_id": self.session_id,
                "stage": stage,
                "status": status,
                "duration_ms": round(duration_ms, 2),
                "error_category": error_category,
            },
        )

    def snapshot(self) -> dict:
        latency_summary = {
            stage: {
                "avg_ms": round(sum(vals) / len(vals), 2),
                "max_ms": round(max(vals), 2),
            }
            for stage, vals in self._latencies_ms.items()
            if vals
        }
        return {
            "session_id": self.session_id,
            "acoustic_processed": self.acoustic_processed,
            "acoustic_dropped": self.acoustic_dropped,
            "acoustic_timeouts": self.acoustic_timeouts,
            "emotion_processed": self.emotion_processed,
            "emotion_fallbacks": self.emotion_fallbacks,
            "provider_timeouts": self.provider_timeouts,
            "invalid_outputs": self.invalid_outputs,
            "cancellations": self.cancellations,
            "expired_cues": self.expired_cues,
            "latencies": latency_summary,
        }
