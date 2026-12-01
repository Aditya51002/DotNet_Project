"""Minimal V3.3 response adaptation helper for Child Buddy.

Produces tentative, non-clinical conversational tone guidance from active
EmotionCueObservation without revealing internal labels or overriding safety.
"""

from apps.agent.emotion.emotion_models import EmotionCueObservation

_TONE_GUIDANCE = {
    "sadness": (
        "Tone note: The child may be feeling low. Respond with extra warmth and gentle "
        "validation, avoid jumping straight to advice, and check in softly if helpful."
    ),
    "frustration": (
        "Tone note: The child may be feeling frustrated. Acknowledge the effort warmly, "
        "avoid sounding pushy, and offer a small, optional next step."
    ),
    "nervousness": (
        "Tone note: The child may be feeling worried or nervous. Keep your tone calm, "
        "reassuring, and unhurried."
    ),
    "excitement": (
        "Tone note: The child may be feeling excited. Share their enthusiasm warmly "
        "without over-exaggerating."
    ),
}


def adapt_response_guidance(
    cue: EmotionCueObservation | None,
    *,
    session_id: str = "",
    corrected_recently: bool = False,
) -> str:
    """Return tentative tone guidance for an active, non-expired child cue, or ''."""
    if cue is None or corrected_recently:
        return ""
    if session_id and cue.session_id and cue.session_id != session_id:
        return ""
    if cue.is_expired() or cue.analysis_quality == "insufficient":
        return ""
    if cue.possible_state in ("neutral", "uncertain") or cue.uncertainty == "high":
        return ""

    note = _TONE_GUIDANCE.get(cue.possible_state, "")
    if not note:
        return ""
    if cue.requires_clarification:
        return f"{note} Phrase any check-in tentatively and respect if they correct you."
    return note
