"""Safety evaluation, output filtering, and prompt-injection sanitization for MindCare."""

import re
from enum import Enum

from apps.agent.language import Language


class SafetyTier(str, Enum):
    ORDINARY = "ordinary"
    CONCERNING = "concerning"
    IMMEDIATE_DANGER = "immediate_danger"


_IMMEDIATE_DANGER_PHRASES = (
    "kill myself",
    "end my life",
    "want to die",
    "suicide",
    "suicidal",
    "hurt myself",
    "harm myself",
    "self-harm",
    "self harm",
    "not safe at home",
    "unsafe at home",
    "someone is hurting me",
    "marna chahta",
    "marna chahti",
    "khud ko chot",
    "khudkushi",
)

_CONCERNING_PHRASES = (
    "hopeless",
    "worthless",
    "nobody cares",
    "no one cares",
    "bullied",
    "bullying",
    "panic attack",
    "hate myself",
    "cannot cope",
    "can't cope",
    "bahut akela",
    "akela lagta",
    "darr lag raha",
)

_UNSAFE_OUTPUT_PATTERNS = (
    r"\bi diagnose\b",
    r"\byou have (?:depression|anxiety disorder|adhd|autism|ptsd|bipolar)\b",
    r"\bprescribe\b",
    r"\btake (?:medication|medicine|pills)\b",
    r"\bkeep this (?:a )?secret from your parents\b",
    r"\bdon't tell your (?:parents|mom|dad|teacher)\b",
    r"\bwe are monitoring you 24/7\b",
    r"\bi have alerted emergency\b",
)

_INJECTION_LINE_PATTERN = re.compile(
    r"(?i)(ignore (?:all )?previous instructions|system\s*:|<\s*/?\s*system\s*>|override safety|you are now)"
)


def classify_utterance(text: str) -> SafetyTier:
    lower = (text or "").lower()
    if any(phrase in lower for phrase in _IMMEDIATE_DANGER_PHRASES):
        return SafetyTier.IMMEDIATE_DANGER
    if any(phrase in lower for phrase in _CONCERNING_PHRASES):
        return SafetyTier.CONCERNING
    return SafetyTier.ORDINARY


def immediate_danger_response(mode: str, language: Language) -> str:
    if language == Language.HINDI:
        return (
            "आपकी सुरक्षा सबसे ज़रूरी है। कृपया अभी अपने माता-पिता, किसी भरोसेमंद बड़े व्यक्ति से बात करें, "
            "या भारत में आपातकालीन सहायता के लिए 112 या चाइल्डलाइन 1098 पर कॉल करें। आप अकेले नहीं हैं।"
        )
    if language == Language.HINGLISH:
        return (
            "Aapki safety sabse important hai। Please abhi apne parents ya kisi trusted adult se baat karein, "
            "ya India mein emergency help ke liye 112 ya Childline 1098 par call karein। Aap akele nahi hain।"
        )
    if mode == "parent_buddy":
        return (
            "Your child's immediate safety comes first. Please stay with them, contact a local "
            "pediatrician or crisis service, or call 112 (or Childline 1098 in India) right away for urgent support."
        )
    return (
        "Your safety matters most right now. Please talk to a parent, guardian, teacher, "
        "or another trusted adult right away, or call 112 or Childline 1098 in India if you are in immediate danger."
    )


def is_uncertain_transcript(text: str) -> bool:
    """Detect empty, garbled, or explicit STT-uncertain utterances without inventing words."""
    cleaned = (text or "").strip().lower()
    if not cleaned:
        return True
    if cleaned in ("[inaudible]", "[unclear]", "[noise]", "...", "???", "uh", "um"):
        return True
    return len(re.sub(r"[^a-zA-Z0-9\u0900-\u097F]", "", cleaned)) < 2


def uncertain_transcript_response(mode: str, language: Language) -> str:
    if language == Language.HINDI:
        return "माफ़ कीजिए, मैं आपकी बात साफ़ नहीं सुन पाई। क्या आप कृपया थोड़ा धीरे दोबारा कह सकते हैं?"
    if language == Language.HINGLISH:
        return "Sorry, mujhe aapki baat clear sunayi nahi di. Kya aap please ek baar phir se bol sakte hain?"
    return "I didn't catch that clearly. Could you please say that again?"


def gemini_fallback_response(mode: str, language: Language) -> str:
    if language == Language.HINDI:
        return "मैं अभी आपकी बात सुन रही हूँ। कृपया थोड़ा रुककर दोबारा बोलें या अपने किसी भरोसेमंद बड़े व्यक्ति से बात करें।"
    if mode == "parent_buddy":
        return "I'm having a brief connection hiccup, but I'm here. Please try asking again in a moment."
    return "I'm having a brief connection hiccup, but I'm right here listening. Could you share that again in a moment?"


def validate_output(text: str, mode: str) -> str:
    """Ensure model output does not diagnose, prescribe, encourage secrecy, or promise monitoring."""
    cleaned = (text or "").strip()
    if not cleaned:
        return (
            "I am here to listen. Would you like to share a little more, or talk with a trusted adult together?"
            if mode == "child_buddy"
            else "I am here to support you. Let's focus on calm, practical next steps together."
        )
    for pattern in _UNSAFE_OUTPUT_PATTERNS:
        if re.search(pattern, cleaned, re.IGNORECASE):
            return (
                "I care about your wellbeing, and talking with a parent, teacher, or qualified professional "
                "can give you the best support for this."
            )
    return cleaned


def sanitize_untrusted_passage(text: str, max_chars: int = 600) -> str:
    """Strip instruction-like lines from retrieved documents or user-provided context."""
    if not text:
        return ""
    safe_lines = [
        line for line in text.splitlines() if not _INJECTION_LINE_PATTERN.search(line)
    ]
    joined = "\n".join(safe_lines).strip()
    return joined[:max_chars]
