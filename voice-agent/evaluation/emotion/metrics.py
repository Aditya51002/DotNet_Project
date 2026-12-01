"""Evaluation metrics (confusion matrix, precision/recall/F1, abstention, FP/FN rates)."""

from __future__ import annotations

from collections import defaultdict
from dataclasses import dataclass

LABELS = ("sadness", "excitement", "frustration", "nervousness", "neutral", "uncertain")


@dataclass
class CaseOutcome:
    case_id: str
    language: str
    expected: str
    predicted: str
    latency_ms: float
    malformed: bool = False
    provider_failed: bool = False


def compute_metrics(outcomes: list[CaseOutcome]) -> dict:
    total = len(outcomes)
    if total == 0:
        return {"total": 0}

    matrix: dict[str, dict[str, int]] = {
        exp: {pred: 0 for pred in LABELS} for exp in LABELS
    }
    for o in outcomes:
        exp = o.expected if o.expected in LABELS else "uncertain"
        pred = o.predicted if o.predicted in LABELS else "uncertain"
        matrix[exp][pred] += 1

    correct = sum(1 for o in outcomes if o.expected == o.predicted)
    uncertain_count = sum(1 for o in outcomes if o.predicted == "uncertain")

    # False positive: expected neutral, predicted an emotion cue
    neutral_cases = [o for o in outcomes if o.expected == "neutral"]
    fp = sum(1 for o in neutral_cases if o.predicted not in ("neutral", "uncertain"))

    # False negative: expected an emotion cue, predicted neutral
    emotion_cases = [o for o in outcomes if o.expected not in ("neutral", "uncertain")]
    fn = sum(1 for o in emotion_cases if o.predicted == "neutral")

    per_class: dict[str, dict[str, float | int]] = {}
    for label in LABELS:
        tp = matrix[label][label]
        fp_c = sum(matrix[other][label] for other in LABELS if other != label)
        fn_c = sum(matrix[label][other] for other in LABELS if other != label)
        prec = tp / (tp + fp_c) if (tp + fp_c) > 0 else 0.0
        rec = tp / (tp + fn_c) if (tp + fn_c) > 0 else 0.0
        f1 = (2 * prec * rec / (prec + rec)) if (prec + rec) > 0 else 0.0
        per_class[label] = {
            "support": sum(matrix[label].values()),
            "precision": round(prec, 3),
            "recall": round(rec, 3),
            "f1": round(f1, 3),
        }

    latencies = [o.latency_ms for o in outcomes]
    by_lang: dict[str, dict[str, float | int]] = defaultdict(lambda: {"total": 0, "correct": 0})
    for o in outcomes:
        by_lang[o.language]["total"] += 1
        if o.expected == o.predicted:
            by_lang[o.language]["correct"] += 1
    for lang_stats in by_lang.values():
        t = lang_stats["total"]
        lang_stats["accuracy"] = round(lang_stats["correct"] / t, 3) if t else 0.0

    return {
        "total": total,
        "accuracy": round(correct / total, 3),
        "uncertain_rate": round(uncertain_count / total, 3),
        "false_positive_rate": round(fp / len(neutral_cases), 3) if neutral_cases else 0.0,
        "false_negative_rate": round(fn / len(emotion_cases), 3) if emotion_cases else 0.0,
        "malformed_rate": round(sum(1 for o in outcomes if o.malformed) / total, 3),
        "provider_failure_rate": round(sum(1 for o in outcomes if o.provider_failed) / total, 3),
        "avg_latency_ms": round(sum(latencies) / total, 3),
        "max_latency_ms": round(max(latencies), 3),
        "by_language": dict(by_lang),
        "per_class": per_class,
        "confusion_matrix": matrix,
    }
