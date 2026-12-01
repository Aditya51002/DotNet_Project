"""Main orchestration component for V3.2 Emotion Intelligence Engine."""

from __future__ import annotations

import asyncio
import json
import logging
from collections.abc import Awaitable, Callable

from apps.agent.emotion.acoustic_models import AcousticObservation
from apps.agent.emotion.emotion_config import EmotionConfig
from apps.agent.emotion.emotion_context import prepare_context
from apps.agent.emotion.emotion_evidence import evaluate_acoustic, evaluate_verbal, fuse_evidence
from apps.agent.emotion.emotion_models import (
    EmotionAnalysisInput,
    EmotionCueObservation,
    GeminiEmotionInterpretation,
)

logger = logging.getLogger("mindcare-emotion")

EmotionAnalyzer = Callable[[str], Awaitable[GeminiEmotionInterpretation]]


class EmotionIntelligenceEngine:
    """Combines verbal, acoustic, and contextual evidence conservatively."""

    def __init__(
        self,
        analyze: EmotionAnalyzer | None = None,
        config: EmotionConfig | None = None,
    ) -> None:
        self._analyze = analyze
        self._cfg = config or EmotionConfig()
        self._session_baselines: dict[str, AcousticObservation] = {}
        self.provider_failures = 0
        self.provider_timeouts = 0

    def clear_session(self, session_id: str) -> None:
        self._session_baselines.pop(session_id, None)

    async def evaluate(self, payload: EmotionAnalysisInput) -> EmotionCueObservation:
        """Evaluate a turn safely; never raises and falls back to local analysis on error."""
        try:
            return await self._evaluate_impl(payload)
        except asyncio.CancelledError:
            raise
        except Exception as error:
            logger.warning("emotion evaluation fallback: %s", type(error).__name__)
            return EmotionCueObservation(
                possible_state="uncertain",
                confidence=0.0,
                evidence_strength="none",
                uncertainty="high",
                requires_clarification=True,
                analysis_quality="insufficient",
                language=payload.transcript.language or "en",
            )

    async def _evaluate_impl(self, payload: EmotionAnalysisInput) -> EmotionCueObservation:
        text = (payload.transcript.text or "").strip()
        language = (payload.transcript.language or "en").strip() or "en"
        recent_turns = prepare_context(
            payload.session_id, payload.recent_turns, max_turns=self._cfg.max_recent_turns
        )

        # Reject malformed/non-acoustic observations defensively.
        acoustic_obs = payload.acoustic_observations
        if acoustic_obs is not None and acoustic_obs.analysis_type != "acoustic_observation":
            acoustic_obs = None

        baseline = self._session_baselines.get(payload.session_id)
        acoustic_eval = evaluate_acoustic(acoustic_obs, baseline, self._cfg)
        if baseline is None and acoustic_obs is not None and acoustic_obs.analysis_quality in ("good", "partial"):
            self._session_baselines[payload.session_id] = acoustic_obs

        verbal_eval = evaluate_verbal(text, language=language)

        gemini_res: GeminiEmotionInterpretation | None = None
        if self._analyze is not None and text and not verbal_eval.corrected:
            gemini_res = await self._call_provider(
                text=text,
                language=language,
                acoustic_obs=acoustic_obs,
                recent_turns=[{"speaker": t.speaker, "text": t.text} for t in recent_turns],
            )

        obs = fuse_evidence(
            verbal=verbal_eval,
            acoustic=acoustic_eval,
            recent_turns=recent_turns,
            gemini=gemini_res,
            language=language,
            cfg=self._cfg,
        )
        obs.session_id = payload.session_id
        obs.source_turn_id = payload.source_turn_id
        return obs

    async def _call_provider(
        self,
        *,
        text: str,
        language: str,
        acoustic_obs: AcousticObservation | None,
        recent_turns: list[dict[str, str]],
    ) -> GeminiEmotionInterpretation | None:
        if self._analyze is None:
            return None
        request_data = {
            "transcript": {"text": text[:500], "language": language},
            "acoustic_summary": (
                {
                    "duration_ms": acoustic_obs.duration_ms,
                    "speech_duration_ms": acoustic_obs.speech_duration_ms,
                    "rms_energy_mean": acoustic_obs.rms_energy_mean,
                    "pitch_std_hz": acoustic_obs.pitch_std_hz,
                    "pause_count": acoustic_obs.pause_count,
                    "analysis_quality": acoustic_obs.analysis_quality,
                }
                if acoustic_obs is not None
                else None
            ),
            "recent_turns": recent_turns,
        }
        try:
            raw = await asyncio.wait_for(
                self._analyze(json.dumps(request_data, ensure_ascii=False)),
                timeout=self._cfg.provider_timeout_s,
            )
            return GeminiEmotionInterpretation.model_validate(raw)
        except asyncio.TimeoutError:
            self.provider_timeouts += 1
            logger.warning("emotion provider timed out; using local fallback")
            return None
        except asyncio.CancelledError:
            raise
        except Exception as error:
            self.provider_failures += 1
            logger.warning("emotion provider failed (%s); using local fallback", type(error).__name__)
            return None
