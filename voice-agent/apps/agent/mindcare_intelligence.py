"""Background turn analysis for MindCare voice calls (non-clinical, evidence-grounded)."""

import asyncio
import json
import logging
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from typing import Literal

from pydantic import BaseModel, Field

from apps.agent.mindcare_client import AgentMode, MindCareApiClient, VoiceSessionMetadata

logger = logging.getLogger("mindcare-voice-agent")

MAX_RETRY_TURNS = 10


class MindCareObservation(BaseModel):
    observation: str = Field(max_length=200)
    evidence: str = Field(max_length=200)


class MindCareTurnAnalysis(BaseModel):
    intent_category: Literal[
        "emotional_check_in",
        "activity_guidance",
        "parenting_question",
        "action_plan_help",
        "support_request",
        "general_chat",
    ] = "general_chat"
    detected_language: Literal["english", "hindi", "hinglish"] = "english"
    conversational_signals: list[str] = Field(default_factory=list, max_length=5)
    explicit_support_request: bool = False
    needs_follow_up: bool = False
    observations: list[MindCareObservation] = Field(default_factory=list, max_length=4)


VoiceAnalyzer = Callable[[str], Awaitable[MindCareTurnAnalysis]]


@dataclass(frozen=True)
class VoiceTurn:
    id: str
    text: str
    agent_said: str


def verify_observations(
    observations: list[MindCareObservation], transcript: str
) -> list[MindCareObservation]:
    """Keep only observations whose evidence appears verbatim in the transcript."""
    lowered = (transcript or "").lower()
    verified: list[MindCareObservation] = []
    for obs in observations:
        ev = obs.evidence.strip()
        if ev and ev.lower() in lowered:
            verified.append(obs)
    return verified


class MindCareVoiceIntelligence:
    """Queues and processes caller turns asynchronously without delaying TTS/LLM."""

    def __init__(
        self,
        analyze: VoiceAnalyzer | None,
        api_client: MindCareApiClient | None,
        session_id: str,
        mode: AgentMode,
        on_update: Callable[[dict], None] | None = None,
    ) -> None:
        self._analyze = analyze
        self._api = api_client
        self._session_id = session_id
        self._mode = mode
        self._on_update = on_update
        self._queue: asyncio.Queue[VoiceTurn] = asyncio.Queue()
        self._worker: asyncio.Task | None = None
        self._retry: list[VoiceTurn] = []
        self.latest_signals: list[str] = []
        self.explicit_support_request = False
        self.needs_follow_up = False

    async def start(self) -> None:
        self._worker = asyncio.create_task(self._run())

    async def record(self, turn_id: str, speaker: str, text: str, language: str) -> None:
        if self._api is None:
            return
        try:
            await self._api.persist_turn(
                self._session_id, self._mode, speaker, text, language, client_message_id=turn_id
            )
        except Exception as error:
            logger.warning("persist_turn failed: %s", type(error).__name__)

    def submit(self, turn: VoiceTurn) -> None:
        self._queue.put_nowait(turn)

    def guidance(self) -> str:
        notes: list[str] = []
        if self.explicit_support_request:
            notes.append(
                "The caller explicitly asked for support; acknowledge warmly and encourage connecting with a trusted adult or parent."
                if self._mode == "child_buddy"
                else "The parent asked for support; offer calm, practical next steps."
            )
        elif self.latest_signals:
            notes.append(f"Recent conversational signals: {', '.join(self.latest_signals[:3])}.")
        return "\n".join(notes)

    def snapshot(self) -> dict:
        return {
            "mode": self._mode,
            "signals": self.latest_signals[-5:],
            "explicit_support_request": self.explicit_support_request,
            "needs_follow_up": self.needs_follow_up,
        }

    async def close(self, timeout: float = 5.0, metadata: VoiceSessionMetadata | None = None) -> None:
        if self._worker is not None:
            try:
                await asyncio.wait_for(self._drain(), timeout)
            except (asyncio.TimeoutError, Exception) as error:
                logger.warning("voice intelligence drain skipped: %s", type(error).__name__)
            self._worker.cancel()
        if self._api is not None:
            await self._api.close_session(self._session_id, metadata=metadata)

    async def _drain(self) -> None:
        await self._queue.join()
        if self._retry:
            turns, self._retry = self._retry, []
            await self._process(turns)

    async def _run(self) -> None:
        while True:
            batch = [await self._queue.get()]
            while not self._queue.empty():
                batch.append(self._queue.get_nowait())
            turns, self._retry = self._retry + batch, []
            try:
                await self._process(turns)
            except Exception as error:
                logger.warning("voice turn analysis failed: %s", type(error).__name__)
                self._retry = turns[-MAX_RETRY_TURNS:]
            finally:
                for _ in batch:
                    self._queue.task_done()

    async def _process(self, batch: list[VoiceTurn]) -> None:
        if self._analyze is None:
            return
        caller_text = "\n".join(turn.text for turn in batch)
        payload = json.dumps(
            {
                "mode": self._mode,
                "agent_said_before": batch[0].agent_said,
                "caller_new_message": caller_text,
            },
            ensure_ascii=False,
        )
        result = await self._analyze(payload)
        verified = verify_observations(result.observations, caller_text)

        self.latest_signals = list(result.conversational_signals[:5])
        self.explicit_support_request = result.explicit_support_request
        self.needs_follow_up = result.needs_follow_up

        if self._api is not None:
            await self._api.send_turn_analysis(
                self._session_id,
                {
                    "mode": self._mode,
                    "intentCategory": result.intent_category,
                    "detectedLanguage": result.detected_language,
                    "conversationalSignals": self.latest_signals,
                    "explicitSupportRequest": result.explicit_support_request,
                    "needsFollowUp": result.needs_follow_up,
                    "observations": [o.model_dump() for o in verified],
                },
            )
        if self._on_update:
            self._on_update(self.snapshot())
