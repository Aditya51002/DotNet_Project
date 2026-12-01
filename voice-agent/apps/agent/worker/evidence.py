"""Typed evidence-grounded response generation for MindCare Worker Agent (H8.1)."""

import json
import logging
import re
from collections.abc import Awaitable, Callable
from typing import Any

from langchain_core.prompts import ChatPromptTemplate
from langchain_google_genai import ChatGoogleGenerativeAI

from apps.agent import safety
from apps.agent.worker.orchestrator_schemas import CapabilityExecutionResult, ErrorCategory
from apps.agent.worker.schemas import EvidenceRecord, LastReportContext
from packages.core.config import get_settings

logger = logging.getLogger("mindcare-evidence")

_GROUNDED_RESPONSE_PROMPT = ChatPromptTemplate.from_messages(
    [
        (
            "system",
            "You are MindCare's Nidhi Buddy assistant explaining verified MindCare application results.\n"
            "STRICT EVIDENCE & SAFETY RULES:\n"
            "1. Answer the user's question warmly and naturally in 2 to 4 concise sentences.\n"
            "2. Use ONLY numbers, dates, mood names, counts, observations, findings, recommendations, and facts explicitly inside <evidence>.\n"
            "3. NEVER invent missing statistics, dates, moods, or findings. If <evidence> does not contain the needed detail, say clearly what information is not present in the report.\n"
            "4. Never diagnose, prescribe, or claim medical certainty. Never quote or invent raw child journal text.\n"
            "5. If the evidence state is NoData or NotGenerated, clearly say that no relevant records or generated report were found.\n",
        ),
        (
            "human",
            "Role: {user_role}\n"
            "Active child: {child_name}\n"
            "Recent conversation: {recent_history}\n"
            "<evidence>{evidence_json}</evidence>\n"
            "Question: {question}",
        ),
    ]
)

_FAILURE_RESULT_STATES: frozenset[str] = frozenset({
    "InvalidChild",
    "Unauthorized",
    "BackendUnavailable",
    "ExecutionFailed",
})

_REPORT_CAPABILITIES: frozenset[str] = frozenset({
    "insights.get_weekly",
    "insights.get_daily_summary",
    "reports.get_latest",
    "assessment.get_history",
    "mood.get_trends",
    "insights.get_child_summary",
    "parent.get_child_summary",
    "parent.get_linked_children",
})

# Safe allowlist of structured fields copied into bounded evidence JSON
_ALLOWED_STRUCTURED_KEYS: tuple[str, ...] = (
    "contractVersion",
    "resultState",
    "childProfileId",
    "childName",
    "resourceType",
    "reportId",
    "periodStart",
    "periodEnd",
    "weekStartDate",
    "weekEndDate",
    "reportDate",
    "hasData",
    "hasSufficientData",
    "isPartialWeek",
    "totalMoodCheckIns",
    "totalCheckIns",
    "moodCheckIns",
    "totalJournalEntries",
    "journalEntriesCount",
    "totalRelaxationSessions",
    "relaxationSessions",
    "assessmentsCount",
    "totalCount",
    "mostCommonMood",
    "moodCounts",
    "journalSentimentCounts",
    "summary",
    "observations",
    "areasForSupport",
    "recommendations",
    "findings",
    "dataLimitations",
    "previousWeekComparison",
    "assessmentOverallPattern",
    "strengths",
    "areasOfConcern",
    "suggestions",
    "items",
    "smallWins",
    "routeKey",
    "children",
    "childCount",
)


def _extract_date_range(data: dict[str, Any]) -> str | None:
    p_start = data.get("periodStart") or data.get("weekStartDate") or data.get("reportDate")
    p_end = data.get("periodEnd") or data.get("weekEndDate") or data.get("reportDate")
    if p_start and p_end and p_start != p_end:
        return f"{p_start} to {p_end}"
    if p_start:
        return str(p_start)
    if data.get("windowDays"):
        return f"Last {data['windowDays']} days"
    return None


def _map_failure_state(res: CapabilityExecutionResult) -> str:
    code = (res.error_code or "").upper()
    if code == "UNAUTHORIZED" or res.error_category == ErrorCategory.AUTHORIZATION_FAILURE:
        return "Unauthorized"
    if code == "CHILD_PROFILE_NOT_FOUND":
        return "InvalidChild"
    if res.error_category in (
        ErrorCategory.CAPABILITY_UNAVAILABLE,
        ErrorCategory.NETWORK_FAILURE,
        ErrorCategory.TIMEOUT,
    ):
        return "BackendUnavailable"
    return "ExecutionFailed"


def build_evidence_records(
    conversation_id: str,
    step_results: dict[str, CapabilityExecutionResult],
    default_child_id: int | None = None,
    default_child_name: str | None = None,
) -> list[EvidenceRecord]:
    """Build typed EvidenceRecord objects from actual capability execution results."""
    records: list[EvidenceRecord] = []
    for step_res in step_results.values():
        data = step_res.result_data if isinstance(step_res.result_data, dict) else {}
        result_state = str(data.get("resultState") or ("Success" if step_res.success else _map_failure_state(step_res)))
        child_id = data.get("childProfileId")
        if not isinstance(child_id, int):
            child_id = default_child_id
        child_name = str(data.get("childName") or default_child_name or "")
        report_id = data.get("reportId") if isinstance(data.get("reportId"), int) else None

        bounded_data = {
            k: data[k]
            for k in _ALLOWED_STRUCTURED_KEYS
            if k in data and data[k] is not None
        }
        records.append(
            EvidenceRecord(
                conversation_id=conversation_id,
                child_profile_id=child_id,
                child_name=child_name,
                capability_id=step_res.capability_id,
                report_id=report_id,
                report_type=str(data.get("resourceType") or step_res.capability_id),
                date_range=_extract_date_range(data),
                retrieved_at_utc=str(data.get("retrievedAtUtc") or "") or None,
                result_state=result_state,
                structured_data=bounded_data,
                human_summary=step_res.summary or str(data.get("summary") or step_res.error_message or ""),
                source_provenance=str(data.get("source") or "MindCareBackend"),
            )
        )
    return records


def build_evidence_from_last_report(
    conversation_id: str,
    report: LastReportContext,
    active_child_name: str | None = None,
) -> EvidenceRecord:
    data = dict(report.data or {})
    bounded_data = {
        k: data[k]
        for k in _ALLOWED_STRUCTURED_KEYS
        if k in data and data[k] is not None
    }
    p_range = None
    if report.period_start and report.period_end and report.period_start != report.period_end:
        p_range = f"{report.period_start} to {report.period_end}"
    elif report.period_start:
        p_range = report.period_start

    return EvidenceRecord(
        conversation_id=conversation_id,
        child_profile_id=report.child_profile_id,
        child_name=report.child_name or active_child_name or "",
        capability_id=report.resource_type,
        report_id=report.report_id,
        report_type=str(data.get("resourceType") or report.resource_type),
        date_range=p_range or _extract_date_range(data),
        retrieved_at_utc=report.retrieved_at_utc,
        result_state=str(data.get("resultState") or report.result_state or "Success"),
        structured_data=bounded_data,
        human_summary=report.summary or str(data.get("summary") or ""),
        source_provenance=str(report.source or data.get("source") or "LastReportContext"),
    )


def _extract_numbers_in_evidence(records: list[EvidenceRecord]) -> set[str]:
    blob = json.dumps([r.model_dump(mode="json") for r in records], default=str)
    return set(re.findall(r"\b\d+(?:\.\d+)?\b", blob))


def validate_grounded_response(
    candidate: str,
    records: list[EvidenceRecord],
    user_role: str = "Parent",
) -> tuple[bool, str]:
    """Validate response against MindCare safety rules and numeric evidence grounding."""
    clean = (candidate or "").strip()
    if not clean:
        return False, "Empty response."

    mode = "parent_buddy" if user_role == "Parent" else "child_buddy"
    safe = safety.validate_output(clean, mode)
    if safe != clean:
        clean = safe

    allowed_nums = _extract_numbers_in_evidence(records)
    # Also permit small conversational ordinals/counts like "1", "2", "7" only if referenced safely;
    # flag any specific statistic number in the response that does not appear anywhere in evidence.
    found_nums = re.findall(r"\b\d+(?:\.\d+)?\b", clean)
    for num in found_nums:
        if num not in allowed_nums:
            return False, f"Response contained ungrounded number '{num}' not found in evidence."

    return True, clean


def deterministic_evidence_response(
    question: str,
    records: list[EvidenceRecord],
    fallback_text: str = "",
) -> str:
    """Deterministic fallback grounded strictly in structured EvidenceRecord fields."""
    if not records:
        return fallback_text or "I don't have retrieved MindCare data to answer that yet."

    primary = records[-1]
    child = primary.child_name or "your child"
    data = primary.structured_data or {}
    state = primary.result_state

    if state in _FAILURE_RESULT_STATES:
        if state == "Unauthorized":
            return "You are not authorized to access that child's MindCare records."
        if state == "InvalidChild":
            return primary.human_summary or "I couldn't find that child profile under your account."
        if state == "BackendUnavailable":
            return "I couldn't reach the MindCare data service right now, so I can't show that report yet."
        return primary.human_summary or "I wasn't able to retrieve that MindCare data right now."

    lower = (question or "").lower()

    if state == "NotGenerated":
        if any(k in lower for k in ("common mood", "most mood", "mood")):
            return f"There is no mood check-in data because a {primary.report_type.replace('_', ' ')} report has not been generated for {child} yet."
        if primary.human_summary:
            return primary.human_summary
        period = f" ({primary.date_range})" if primary.date_range else ""
        return f"A {primary.report_type.replace('_', ' ')} report has not been generated for {child}{period} yet."

    if state == "NoData":
        if any(k in lower for k in ("common mood", "most mood", "mood")):
            return f"There is no mood check-in data recorded in {child}'s retrieved report yet."
        if primary.human_summary:
            return primary.human_summary
        period = f" ({primary.date_range})" if primary.date_range else ""
        return f"No relevant wellbeing data was recorded for {child}{period} yet, so those statistics aren't available."

    # Check-in count query
    if any(k in lower for k in ("how many mood", "mood check-in", "mood checkin", "check-ins", "checkins", "how many check")):
        count = data.get("totalMoodCheckIns")
        if count is None:
            count = data.get("totalCheckIns")
        if count is None:
            count = data.get("moodCheckIns")
        if count is None:
            return f"The retrieved {primary.report_type.replace('_', ' ')} doesn't include mood check-in counts for {child}."
        most_common = data.get("mostCommonMood")
        counts = data.get("moodCounts")
        detail = ""
        if isinstance(counts, dict) and counts:
            parts = ", ".join(f"{k}: {v}" for k, v in counts.items())
            detail = f" ({parts})"
        extra = f" The most common mood was {most_common}." if most_common else ""
        return f"{child} completed {count} mood check-in(s){detail}.{extra}".strip()

    # Most common mood query
    if any(k in lower for k in ("common mood", "most mood", "predominant mood", "top mood", "most frequent mood", "mood")):
        if primary.capability_id != "navigation.open_page":
            most_common = data.get("mostCommonMood")
            counts = data.get("moodCounts")
            if most_common:
                count_str = ""
                if isinstance(counts, dict) and most_common in counts:
                    count_str = f" ({counts[most_common]} check-in(s))"
                total = data.get("totalMoodCheckIns") or data.get("totalCheckIns") or data.get("moodCheckIns")
                total_str = f" out of {total} total check-in(s)" if total is not None else ""
                return f"Based on {child}'s retrieved report, the most common mood was {most_common}{count_str}{total_str}."
            if "moodCounts" in data and not counts:
                return f"No mood check-ins were recorded for {child} in that period."

    # Previous week comparison query
    if any(k in lower for k in ("changed", "previous week", "last week", "compared", "week over week", "trend")):
        comp = data.get("previousWeekComparison")
        if not isinstance(comp, dict) or not comp:
            return f"Previous-week comparison data isn't included in the current {primary.report_type.replace('_', ' ')} for {child}."
        prev_total = comp.get("previousTotalMoodCheckIns", 0)
        delta = comp.get("moodCheckInDelta", 0)
        prev_mood = comp.get("previousMostCommonMood")
        cur_mood = data.get("mostCommonMood")
        if prev_total == 0 and (comp.get("previousTotalJournalEntries", 0) == 0):
            return (
                f"Compared to the previous week ({comp.get('previousWeekStart')} to {comp.get('previousWeekEnd')}), "
                f"there were no recorded mood check-ins or journal entries previously, whereas this period has {data.get('totalMoodCheckIns', 0)} mood check-in(s)."
            )
        direction = f"increased by {delta}" if isinstance(delta, int) and delta > 0 else (
            f"decreased by {abs(delta)}" if isinstance(delta, int) and delta < 0 else "stayed the same"
        )
        mood_shift = ""
        if prev_mood and cur_mood:
            mood_shift = (
                f" Most common mood shifted from {prev_mood} to {cur_mood}."
                if prev_mood != cur_mood
                else f" Most common mood remained {cur_mood}."
            )
        return (
            f"Compared to the previous week ({comp.get('previousWeekStart')} to {comp.get('previousWeekEnd')}), "
            f"{child}'s mood check-ins {direction} (previous: {prev_total}, current: {data.get('totalMoodCheckIns', 0)}).{mood_shift}"
        )

    # Important findings / observations query
    if any(k in lower for k in ("important finding", "findings", "key observation", "observations", "what did it find", "highlights", "concerns")):
        findings = data.get("findings") or []
        observations = data.get("observations") or []
        concern = data.get("areasOfConcern")
        parts: list[str] = []
        if isinstance(findings, list) and findings:
            top_f = [
                str(f.get("observation") or f.get("title") or "")
                for f in findings[:3]
                if isinstance(f, dict)
            ]
            top_f = [x for x in top_f if x]
            if top_f:
                parts.append("Key findings: " + " ".join(top_f))
        if not parts and isinstance(observations, list) and observations:
            parts.append("Observations: " + " ".join(str(o) for o in observations[:3]))
        if concern:
            parts.append(f"Areas to watch: {concern}")
        if parts:
            return " ".join(parts)
        return primary.human_summary or f"The retrieved report did not list separate itemized findings for {child}."

    # Parenting discussion / recommendations query
    if any(k in lower for k in ("discuss", "talk to him", "talk to her", "talk with", "what should i do", "recommend", "suggestion", "support")):
        support = data.get("areasForSupport") or []
        recs = data.get("recommendations") or []
        suggestions = data.get("suggestions")
        parts: list[str] = []
        if isinstance(support, list) and support:
            parts.append("Helpful topics to check in on: " + " ".join(str(s) for s in support[:2]))
        if isinstance(recs, list) and recs:
            rec_strs = [
                f"{r.get('activity')} ({r.get('reason')})" if isinstance(r, dict) else str(r)
                for r in recs[:2]
            ]
            parts.append("Suggested activities: " + "; ".join(rec_strs) + ".")
        if suggestions:
            parts.append(str(suggestions))
        if parts:
            return " ".join(parts)
        return f"No specific parent discussion prompts were generated in this {primary.report_type.replace('_', ' ')}."

    # Assessment history details
    if primary.capability_id == "assessment.get_history":
        total = data.get("totalCount", 0)
        items = data.get("items") or []
        if total == 0:
            return f"No completed wellbeing assessments were found for {child} yet."
        dates = [str(it.get("assessmentDate")) for it in items[:3] if isinstance(it, dict) and it.get("assessmentDate")]
        date_str = f" Recent dates: {', '.join(dates)}." if dates else ""
        return f"{child} has {total} completed wellbeing assessment(s).{date_str}"

    # "Tell me more about his report" or general report summary
    if any(k in lower for k in ("tell me more", "about his report", "about her report", "about the report", "weekly insights", "weekly report", "in the report", "summary")):
        summary = str(data.get("summary") or primary.human_summary or "")
        period = f" ({primary.date_range})" if primary.date_range else ""
        details: list[str] = []
        if data.get("totalMoodCheckIns") is not None:
            mc = f"{data['totalMoodCheckIns']} mood check-in(s)"
            if data.get("mostCommonMood"):
                mc += f" (most common: {data['mostCommonMood']})"
            details.append(mc)
        if data.get("totalJournalEntries") is not None:
            details.append(f"{data['totalJournalEntries']} journal entry(ies)")
        obs = data.get("observations") or []
        obs_str = f" Key observation: {obs[0]}" if isinstance(obs, list) and obs else ""
        metrics_str = f" Recorded activity: {', '.join(details)}." if details else ""
        return f"{child}'s {primary.report_type.replace('_', ' ')}{period}: {summary}{metrics_str}{obs_str}".strip()

    return primary.human_summary or fallback_text


def _extract_llm_text(content: Any) -> str:
    """Normalize plain strings or LangChain multimodal/thinking block lists into clean text."""
    if isinstance(content, str):
        return content.strip()
    if isinstance(content, list):
        parts: list[str] = []
        for item in content:
            if isinstance(item, str):
                parts.append(item)
            elif isinstance(item, dict) and item.get("type") == "text" and item.get("text"):
                parts.append(str(item["text"]))
        return " ".join(p.strip() for p in parts if p.strip()).strip()
    return str(content or "").strip()


class EvidenceResponseGenerator:
    """Produces natural language responses strictly grounded in retrieved MindCare evidence."""

    def __init__(self, llm_fn: Callable[[dict[str, Any]], Awaitable[str] | str] | None = None) -> None:
        self._llm_fn = llm_fn

    async def generate(
        self,
        question: str,
        records: list[EvidenceRecord],
        user_role: str = "Parent",
        recent_history: list[dict[str, str]] | None = None,
        fallback_text: str = "",
    ) -> tuple[str, bool]:
        """Return (grounded_text, used_llm)."""
        if not records:
            return deterministic_evidence_response(question, records, fallback_text), False

        # Never invoke Gemini to paraphrase failures, unauthorized errors, or missing/empty reports
        primary_state = records[-1].result_state
        if primary_state != "Success":
            return deterministic_evidence_response(question, records, fallback_text), False

        # For pure navigation results without analytical data, deterministic summary is safest
        if all(r.capability_id == "navigation.open_page" for r in records):
            return deterministic_evidence_response(question, records, fallback_text), False

        evidence_payload = [r.model_dump(mode="json") for r in records]
        evidence_json = json.dumps(evidence_payload, default=str)[:6000]
        hist_str = "; ".join(
            f"{m.get('sender', 'user')}: {safety.sanitize_untrusted_passage(str(m.get('message', '')), 120)}"
            for m in (recent_history or [])[-4:]
        ) or "none"
        child_name = records[-1].child_name or "your child"

        prompt_inputs = {
            "user_role": user_role,
            "child_name": child_name,
            "recent_history": hist_str,
            "evidence_json": evidence_json,
            "question": safety.sanitize_untrusted_passage(question, 400),
        }

        candidate: str | None = None
        if self._llm_fn is not None:
            res = self._llm_fn(prompt_inputs)
            if isinstance(res, str):
                candidate = res
            else:
                candidate = await res
        else:
            settings = get_settings()
            if settings.gemini_api_key and not settings.gemini_api_key.startswith("YOUR_"):
                try:
                    llm = ChatGoogleGenerativeAI(
                        model=settings.gemini_model or settings.llm_model,
                        google_api_key=settings.gemini_api_key,
                        temperature=0.0,
                    )
                    chain = _GROUNDED_RESPONSE_PROMPT | llm
                    msg = await chain.ainvoke(prompt_inputs)
                    candidate = _extract_llm_text(getattr(msg, "content", msg))
                except Exception as exc:
                    logger.warning("EvidenceResponseGenerator Gemini call failed (%s); using deterministic grounding", type(exc).__name__)
                    candidate = None

        if candidate:
            ok, validated_or_reason = validate_grounded_response(candidate, records, user_role)
            if ok:
                return validated_or_reason, True
            logger.warning("EvidenceResponseGenerator rejected ungrounded response: %s", validated_or_reason)

        return deterministic_evidence_response(question, records, fallback_text), False
