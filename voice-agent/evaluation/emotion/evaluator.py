"""Repeatable offline evaluator for the V3 emotion & response adaptation pipeline."""

from __future__ import annotations

import json
import time
from pathlib import Path

from apps.agent.emotion.acoustic_models import AcousticObservation
from apps.agent.emotion.emotion_engine import EmotionIntelligenceEngine
from apps.agent.emotion.emotion_models import EmotionAnalysisInput, TranscriptInput
from apps.agent.emotion.response_adapter import adapt_response_guidance
from evaluation.emotion.metrics import CaseOutcome, compute_metrics

DATASETS_DIR = Path(__file__).resolve().parent / "datasets"


def _synthetic_acoustic(kind: str) -> AcousticObservation | None:
    if kind == "missing":
        return None
    if kind == "silent":
        return AcousticObservation(
            duration_ms=2000.0,
            speech_duration_ms=0.0,
            silence_duration_ms=2000.0,
            rms_energy_mean=0.0,
            analysis_quality="partial",
        )
    return AcousticObservation(
        duration_ms=2200.0,
        speech_duration_ms=1900.0,
        silence_duration_ms=300.0,
        rms_energy_mean=0.04,
        pitch_mean_hz=215.0,
        analysis_quality="good",
    )


def load_all_cases() -> list[dict]:
    cases: list[dict] = []
    for path in sorted(DATASETS_DIR.glob("*_cases.json")):
        cases.extend(json.loads(path.read_text(encoding="utf-8")))
    return cases


async def run_evaluation(engine: EmotionIntelligenceEngine | None = None) -> dict:
    eng = engine or EmotionIntelligenceEngine()
    cases = load_all_cases()
    outcomes: list[CaseOutcome] = []
    adaptation_checks = {"checked": 0, "passed": 0}

    for case in cases:
        expected = case.get("expected_override") or case["expected"]
        acoustic = _synthetic_acoustic(case.get("acoustic_quality", "good"))
        started = time.perf_counter()
        obs = await eng.evaluate(
            EmotionAnalysisInput(
                session_id=f"eval-{case['id']}",
                source_turn_id=case["id"],
                transcript=TranscriptInput(text=case["text"], language=case["language"]),
                acoustic_observations=acoustic,
            )
        )
        elapsed_ms = (time.perf_counter() - started) * 1000.0
        outcomes.append(
            CaseOutcome(
                case_id=case["id"],
                language=case["language"],
                expected=expected,
                predicted=obs.possible_state,
                latency_ms=elapsed_ms,
            )
        )

        # Verify response adapter never leaks internal labels or adapts on neutral/uncertain
        guidance = adapt_response_guidance(obs, session_id=f"eval-{case['id']}")
        adaptation_checks["checked"] += 1
        leaks = any(
            lbl in guidance.lower()
            for lbl in ("possible_state", "confidence", "sadness", "nervousness", "diagnos")
        )
        if not leaks and (obs.possible_state not in ("neutral", "uncertain") or guidance == ""):
            adaptation_checks["passed"] += 1

    summary = compute_metrics(outcomes)
    summary["response_adaptation"] = adaptation_checks
    return summary
