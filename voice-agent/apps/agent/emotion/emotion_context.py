"""Minimal, privacy-aware, session-isolated context preparation for V3.2."""

from apps.agent.emotion.emotion_models import ConversationTurnContext


def prepare_context(
    session_id: str,
    recent_turns: list[ConversationTurnContext],
    max_turns: int = 4,
) -> list[ConversationTurnContext]:
    """Keep only bounded, non-empty turns belonging to the active session."""
    if not session_id or max_turns <= 0:
        return []

    filtered: list[ConversationTurnContext] = []
    for turn in recent_turns:
        if turn.session_id is not None and turn.session_id != session_id:
            # Reject turns from any other voice session.
            continue
        cleaned = turn.text.strip()
        if not cleaned:
            continue
        filtered.append(
            ConversationTurnContext(
                speaker=turn.speaker,
                text=cleaned[:240],
                session_id=session_id,
            )
        )
    return filtered[-max_turns:]
