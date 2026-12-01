"""Acoustic & Emotion Intelligence foundation for MindCare Voice Buddy (V3.1 & V3.2)."""

from apps.agent.emotion.acoustic_analyzer import AcousticAnalyzer, AsyncAcousticProcessor
from apps.agent.emotion.acoustic_config import AcousticConfig
from apps.agent.emotion.acoustic_models import AcousticObservation
from apps.agent.emotion.emotion_config import EmotionConfig
from apps.agent.emotion.emotion_engine import EmotionAnalyzer, EmotionIntelligenceEngine
from apps.agent.emotion.emotion_models import (
    ConversationTurnContext,
    EmotionAnalysisInput,
    EmotionCueObservation,
    TranscriptInput,
)
from apps.agent.emotion.response_adapter import adapt_response_guidance
from apps.agent.emotion.telemetry import EmotionTelemetry

__all__ = [
    "AcousticAnalyzer",
    "AcousticConfig",
    "AcousticObservation",
    "AsyncAcousticProcessor",
    "ConversationTurnContext",
    "EmotionAnalysisInput",
    "EmotionAnalyzer",
    "EmotionConfig",
    "EmotionCueObservation",
    "EmotionIntelligenceEngine",
    "EmotionTelemetry",
    "TranscriptInput",
    "adapt_response_guidance",
]
