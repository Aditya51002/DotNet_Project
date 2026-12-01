# Phase H8.1 — Structured Evidence-Grounded Response Generation

**Date:** 2026-12-01

## 1. Typed Evidence Model (`worker/schemas.py` & `worker/evidence.py`)
Every executed capability result is converted by `build_evidence_records()` (or `build_evidence_from_last_report()` for valid conversational follow-ups) into a typed `EvidenceRecord` containing:
- `conversation_id`, `child_profile_id`, `child_name`
- `capability_id`, `report_id`, `report_type`
- `date_range`, `retrieved_at_utc`, `result_state`
- `structured_data` (strictly allowlisted parent-safe fields only)
- `human_summary`, `source_provenance`

`LastReportContext` now persists `report_id`, `result_state`, `source`, `period_start`, `period_end`, `route_key`, `summary`, and `data` across turns and channels via ASP.NET `BuddyConversationContext`.

## 2. Gemini Grounding & Validation Pipeline (`EvidenceResponseGenerator`)
When `result_state == "Success"` on analytical/report capabilities:
1. Build bounded sanitized evidence JSON from `EvidenceRecord` objects and bounded recent conversation history.
2. Call `ChatGoogleGenerativeAI` (`gemini_model` / `llm_model`, `temperature=0.0`) with strict grounding instructions forbidding fabricated numbers, dates, moods, diagnoses, or private journal exposure.
3. Extract plain text across multimodal/thinking content blocks (`_extract_llm_text()`), avoiding serialized `extras`/`signature` metadata leakage.
4. Validate candidate output via `validate_grounded_response()` (MindCare safety rules + numeric consistency check ensuring statistics appear in the retrieved evidence). If validation rejects an ungrounded claim or Gemini is unavailable, `deterministic_evidence_response()` synthesizes an accurate answer strictly from `EvidenceRecord`.

## 3. Non-Success & Natural Follow-Up Handling
- **No Gemini Fabrication on Failures:** `NoData`, `NotGenerated`, `InvalidChild`, `Unauthorized`, `BackendUnavailable`, and `ExecutionFailed` short-circuit before calling Gemini and report exact missing data, unavailability, or authorization status.
- **Supported Natural Queries:** Most common mood, mood check-in counts, week-over-week comparison (`previousWeekComparison`), key findings & observations, parenting discussion topics & recommendations, full report expansion, assessment history, and explicit reporting when requested comparison/metric data is absent.
