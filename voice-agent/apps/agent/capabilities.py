"""Structured capability request/result contracts for MindCare Main AI -> Worker Orchestrator."""

import re
import uuid
from datetime import datetime, timezone
from enum import Enum
from typing import Any, Literal

from pydantic import BaseModel, Field, model_validator

from apps.agent.language import Language
from apps.agent.mindcare_client import AgentMode

CapabilityName = Literal[
    # Child-only capabilities (H1/H2 + H3/H4)
    "log_mood_checkin",
    "start_relaxation_exercise",
    "complete_action_item",
    "create_support_request",
    "breathing.start",
    "game.start",
    "journal.draft",
    "journal.submit",
    "mood.record",
    # Parent-only capabilities
    "get_child_wellbeing_summary",
    "request_action_plan_suggestions",
    "approve_action_plan_suggestion",
    "acknowledge_support_request",
    # Shared capabilities (strictly owner-scoped)
    "save_memory_preference",
]

CHILD_CAPABILITIES: frozenset[str] = frozenset(
    {
        "log_mood_checkin",
        "start_relaxation_exercise",
        "complete_action_item",
        "create_support_request",
        "breathing.start",
        "game.start",
        "journal.draft",
        "journal.submit",
        "mood.record",
        "save_memory_preference",
    }
)

PARENT_CAPABILITIES: frozenset[str] = frozenset(
    {
        "get_child_wellbeing_summary",
        "request_action_plan_suggestions",
        "approve_action_plan_suggestion",
        "acknowledge_support_request",
        "save_memory_preference",
    }
)

CONFIRMATION_REQUIRED_CAPABILITIES: frozenset[str] = frozenset(
    {
        "create_support_request",
        "approve_action_plan_suggestion",
        "journal.submit",
    }
)


class CapabilityStatus(str, Enum):
    COMPLETED = "completed"
    NEEDS_CLARIFICATION = "needs_clarification"
    NEEDS_CONFIRMATION = "needs_confirmation"
    REJECTED = "rejected"
    UNAVAILABLE = "unavailable"
    FAILED = "failed"
    CANCELLED = "cancelled"


class ExecutionLifecycleState(str, Enum):
    RECEIVED = "RECEIVED"
    VALIDATING = "VALIDATING"
    WAITING_FOR_CONFIRMATION = "WAITING_FOR_CONFIRMATION"
    QUEUED = "QUEUED"
    RUNNING = "RUNNING"
    COMPLETED = "COMPLETED"
    FAILED = "FAILED"
    REJECTED = "REJECTED"
    CANCELLED = "CANCELLED"


class CapabilityErrorCode(str, Enum):
    UNKNOWN_CAPABILITY = "UNKNOWN_CAPABILITY"
    INVALID_REQUEST = "INVALID_REQUEST"
    INVALID_PARAMETERS = "INVALID_PARAMETERS"
    UNAUTHORIZED = "UNAUTHORIZED"
    CONFIRMATION_REQUIRED = "CONFIRMATION_REQUIRED"
    CONFIRMATION_EXPIRED = "CONFIRMATION_EXPIRED"
    EXECUTION_FAILED = "EXECUTION_FAILED"
    HANDLER_UNAVAILABLE = "HANDLER_UNAVAILABLE"
    TIMEOUT = "TIMEOUT"
    INTERNAL_ERROR = "INTERNAL_ERROR"


class TrustedExecutionContext(BaseModel):
    user_id: str = Field(min_length=1, max_length=120)
    mode: AgentMode
    child_profile_id: int | None = None
    session_id: str = Field(min_length=1, max_length=120)
    request_id: str = Field(min_length=8, max_length=64)
    correlation_id: str = Field(min_length=8, max_length=64)
    language: Language = Language.ENGLISH
    requested_at: datetime = Field(default_factory=lambda: datetime.now(timezone.utc))
    confirmed_by_user: bool = False


class CapabilityRequest(BaseModel):
    request_id: str = Field(default_factory=lambda: uuid.uuid4().hex, min_length=8, max_length=64)
    correlation_id: str = Field(default_factory=lambda: uuid.uuid4().hex, min_length=8, max_length=64)
    session_id: str = Field(min_length=1, max_length=120)
    mode: AgentMode
    user_id: str = Field(min_length=1, max_length=120)
    child_profile_id: int | None = None
    capability: CapabilityName
    parameters: dict[str, Any] = Field(default_factory=dict)
    language: Language = Language.ENGLISH
    requires_confirmation: bool = False
    confirmed_by_user: bool = False
    rationale: str = Field(default="", max_length=240)

    @model_validator(mode="after")
    def validate_role_capability_and_params(self) -> "CapabilityRequest":
        allowed = CHILD_CAPABILITIES if self.mode == "child_buddy" else PARENT_CAPABILITIES
        if self.capability not in allowed:
            raise ValueError(
                f"Capability '{self.capability}' is not permitted for mode '{self.mode}'."
            )
        if len(self.parameters) > 12:
            raise ValueError("Capability parameters exceed maximum allowed keys (12).")
        if self.capability in CONFIRMATION_REQUIRED_CAPABILITIES:
            self.requires_confirmation = True
        return self


class CapabilityResult(BaseModel):
    request_id: str
    correlation_id: str = ""
    capability: CapabilityName
    status: CapabilityStatus
    lifecycle_state: ExecutionLifecycleState = ExecutionLifecycleState.COMPLETED
    error_code: CapabilityErrorCode | None = None
    spoken_summary: str = Field(default="", max_length=500)
    clarification_question: str | None = Field(default=None, max_length=300)
    confirmation_prompt: str | None = Field(default=None, max_length=300)
    missing_parameters: list[str] = Field(default_factory=list)
    data: dict[str, Any] = Field(default_factory=dict)


class MainAIDecision(BaseModel):
    requires_capability: bool
    capability_request: CapabilityRequest | None = None
    conversational_reply: str | None = None


_MOOD_KEYWORDS = {
    "happy": "Happy",
    "good": "Happy",
    "great": "Happy",
    "khush": "Happy",
    "खुश": "Happy",
    "calm": "Calm",
    "okay": "Calm",
    "sad": "Sad",
    "down": "Sad",
    "udaas": "Sad",
    "उदास": "Sad",
    "stressed": "Stressed",
    "anxious": "Stressed",
    "worried": "Stressed",
    "tanaav": "Stressed",
    "तनाव": "Stressed",
    "angry": "Angry",
    "frustrated": "Angry",
    "tired": "Tired",
}


_ASPNET_MOOD_KEYWORDS = {
    "great": "Great",
    "good": "Good",
    "happy": "Great",
    "khush": "Great",
    "okay": "Okay",
    "fine": "Okay",
    "calm": "Okay",
    "low": "Low",
    "sad": "Low",
    "down": "Low",
    "udaas": "Low",
    "worried": "Worried",
    "stressed": "Worried",
    "anxious": "Worried",
    "nervous": "Worried",
}


def detect_capability_intent(
    text: str,
    mode: AgentMode,
    session_id: str,
    user_id: str,
    child_profile_id: int | None,
    language: Language,
) -> CapabilityRequest | None:
    """Identify clear actionable capability requests without hijacking normal conversation."""
    cleaned = (text or "").strip()
    lower = cleaned.lower()
    if not cleaned:
        return None

    if mode == "child_buddy":
        if any(p in lower for p in ("log my mood", "check in my mood", "mood log", "मेरा मूड")):
            detected_mood = next((v for k, v in _MOOD_KEYWORDS.items() if k in lower), None)
            params = {"mood": detected_mood} if detected_mood else {}
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="log_mood_checkin",
                parameters=params,
                language=language,
                rationale="Child asked to log a mood check-in.",
            )

        if any(p in lower for p in ("record how i feel", "record my mood", "save my mood", "mood check-in", "mood checkin")):
            detected_mood = next((v for k, v in _ASPNET_MOOD_KEYWORDS.items() if k in lower), None)
            params = {"mood": detected_mood} if detected_mood else {}
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="mood.record",
                parameters=params,
                language=language,
                rationale="Child asked to record their mood check-in.",
            )

        if any(p in lower for p in ("breathing exercise", "start breathing", "grounding exercise", "relaxation exercise", "सांस लेने")):
            ex_type = "Grounding" if "grounding" in lower else "Breathing"
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="start_relaxation_exercise",
                parameters={"exercise_type": ex_type},
                language=language,
                rationale="Child asked to start a relaxation activity.",
            )

        if any(p in lower for p in ("calm down", "i want to relax", "help me relax", "box breathing", "gentle breathing")):
            style = "Box" if "box" in lower else "Gentle"
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="breathing.start",
                parameters={"style": style, "durationMinutes": 3},
                language=language,
                rationale="Child asked for a calming breathing exercise.",
            )

        if any(p in lower for p in ("play a game", "memory game", "i am bored", "i'm bored", "fun challenge", "grounding game", "affirmations")):
            game_type = "Affirmations" if "affirmation" in lower else "Grounding"
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="game.start",
                parameters={"gameType": game_type},
                language=language,
                rationale="Child asked to start a calming game or activity.",
            )

        if any(p in lower for p in ("save this in my journal", "submit my journal", "save my journal")):
            confirmed = bool(re.search(r"\b(yes|confirm|please save|go ahead|haan)\b", lower))
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="journal.submit",
                parameters={},
                language=language,
                requires_confirmation=True,
                confirmed_by_user=confirmed,
                rationale="Child asked to save their journal entry.",
            )

        if any(p in lower for p in ("write about my day", "write in my journal", "journal draft", "help me journal", "express my feelings")):
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="journal.draft",
                parameters={"topic": "your day"},
                language=language,
                rationale="Child asked for help drafting a journal entry.",
            )

        if any(p in lower for p in ("send a support request", "ask my parent for help", "tell my parents i need help", "notify my parent")):
            confirmed = bool(re.search(r"\b(yes|confirm|please send|go ahead|haan)\b", lower))
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="create_support_request",
                parameters={"reason": "Requested via Voice Buddy"},
                language=language,
                requires_confirmation=True,
                confirmed_by_user=confirmed,
                rationale="Child asked to send a support request to their parent.",
            )

    if mode == "parent_buddy":
        if any(p in lower for p in ("wellbeing summary", "child summary", "how has my child been", "daily summary", "weekly insight")):
            params = {"child_profile_id": child_profile_id} if child_profile_id is not None else {}
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="get_child_wellbeing_summary",
                parameters=params,
                language=language,
                rationale="Parent asked for a parent-safe wellbeing summary.",
            )

        if any(p in lower for p in ("suggest an action plan", "suggest activities", "action plan suggestions")):
            params = {"child_profile_id": child_profile_id} if child_profile_id is not None else {}
            return CapabilityRequest(
                session_id=session_id,
                mode=mode,
                user_id=user_id,
                child_profile_id=child_profile_id,
                capability="request_action_plan_suggestions",
                parameters=params,
                language=language,
                rationale="Parent requested AI action plan suggestions.",
            )

    return None
