"""CLI entrypoint to run the V3 emotion evaluation and print JSON/Markdown report."""

from __future__ import annotations

import asyncio
import json

from evaluation.emotion.evaluator import run_evaluation


def format_markdown(summary: dict) -> str:
    lines = [
        "# V3 Emotion Evaluation Report",
        "",
        f"- **Total cases**: {summary['total']}",
        f"- **Accuracy**: {summary['accuracy']}",
        f"- **Uncertain (abstention) rate**: {summary['uncertain_rate']}",
        f"- **False-positive rate**: {summary['false_positive_rate']}",
        f"- **False-negative rate**: {summary['false_negative_rate']}",
        f"- **Avg / Max latency**: {summary['avg_latency_ms']} ms / {summary['max_latency_ms']} ms",
        f"- **Response adaptation checks**: {summary['response_adaptation']['passed']}/{summary['response_adaptation']['checked']}",
        "",
        "## By Language",
    ]
    for lang, stats in summary.get("by_language", {}).items():
        lines.append(f"- `{lang}`: {stats['correct']}/{stats['total']} (accuracy={stats['accuracy']})")
    return "\n".join(lines)


if __name__ == "__main__":
    res = asyncio.run(run_evaluation())
    print(format_markdown(res))
    print("\n" + json.dumps(res, indent=2))
