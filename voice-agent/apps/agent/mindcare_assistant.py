"""MindCare conversational voice agent supporting Child Buddy and Parent Buddy modes."""

import logging
from collections.abc import AsyncIterator, Callable

from livekit.agents import Agent, ModelSettings, llm

from apps.agent import mindcare_prompts, safety
from apps.agent.language import Language, LanguageTracker
from apps.agent.memory import ConversationMemory
from apps.agent.mindcare_client import (
    AgentMode,
    MindCareApiClient,
    MindCareMemoryItem,
    MindCareSessionContext,
)
from apps.agent.mindcare_intelligence import MindCareVoiceIntelligence
from apps.agent.retrieval import Passages, Retriever, is_small_talk
from packages.core.config import Settings

logger = logging.getLogger("mindcare-voice-agent")


def validate_agent_mode(mode: str, settings: Settings) -> AgentMode:
    allowed = {m.strip() for m in settings.mindcare_allowed_agent_modes.split(",") if m.strip()}
    if mode not in allowed or mode not in ("child_buddy", "parent_buddy"):
        raise ValueError(f"Unsupported or disallowed MindCare agent mode: {mode}")
    return mode  # type: ignore[return-value]


class MindCareAssistant(Agent):
    def __init__(
        self,
        settings: Settings,
        mode: AgentMode = "child_buddy",
        user_id: str = "",
        session_id: str = "",
        child_profile_id: int | None = None,
        api_client: MindCareApiClient | None = None,
        retrieve: Retriever | None = None,
        on_sources: Callable[[Passages], None] | None = None,
        intelligence: MindCareVoiceIntelligence | None = None,
        memory: ConversationMemory | None = None,
        on_text_fallback: Callable[[str], None] | None = None,
    ) -> None:
        validated_mode = validate_agent_mode(mode, settings)
        super().__init__(instructions=mindcare_prompts.instructions(validated_mode, settings))
        self._settings = settings
        self._mode: AgentMode = validated_mode
        self._user_id = user_id
        self._session_id = session_id
        self._child_profile_id = child_profile_id
        self._api = api_client
        self._retrieve = retrieve
        self._on_sources = on_sources
        self._intelligence = intelligence
        self._memory = memory
        self._on_text_fallback = on_text_fallback
        self._last_search: tuple[str, Passages | None] | None = None
        self._language = LanguageTracker()
        self._stt_language: str | None = None
        self._session_context: MindCareSessionContext | None = None
        self._long_term_memories: list[MindCareMemoryItem] = []

    @property
    def mode(self) -> AgentMode:
        return self._mode

    @property
    def language(self) -> Language:
        return self._language.current

    def note_stt_language(self, code: str | None) -> None:
        self._stt_language = code

    async def load_backend_context(self) -> None:
        """Fetch authorized session context and role-scoped memory from MindCare ASP.NET API."""
        if self._api is None or not self._user_id or not self._session_id:
            return
        ctx = await self._api.get_session_context(
            self._session_id, self._mode, self._user_id, self._child_profile_id
        )
        if ctx is not None:
            self._session_context = ctx
            self._long_term_memories = ctx.memories[: self._settings.mindcare_memory_limit]
            return

        # Fallback: try fetching memories independently if context endpoint returned None
        self._long_term_memories = (
            await self._api.get_memories(
                self._mode, self._user_id, self._child_profile_id, session_id=self._session_id
            )
        )[: self._settings.mindcare_memory_limit]

    async def say_or_fallback(self, text: str) -> None:
        """Speak via TTS, falling back to a text event if voice output fails."""
        try:
            self.session.say(text)
        except Exception as error:
            logger.warning("tts output failed (%s); using text fallback", type(error).__name__)
            if self._on_text_fallback is not None:
                self._on_text_fallback(text)

    async def on_enter(self) -> None:
        await self.load_backend_context()
        await self.say_or_fallback(mindcare_prompts.greeting(self._mode, self._settings))

    async def on_user_turn_completed(
        self, turn_ctx: llm.ChatContext, new_message: llm.ChatMessage
    ) -> None:
        previous = self._language.current
        current = self._language.update(new_message.text_content or "", self._stt_language)
        if current.tts_code != previous.tts_code:
            try:
                self.session.tts.update_options(target_language_code=current.tts_code)
            except Exception as error:
                logger.warning("tts language switch failed: %s", type(error).__name__)
        if current != previous:
            logger.info("language changed", extra={"from": previous.value, "to": current.value})

    async def llm_node(
        self, chat_ctx: llm.ChatContext, tools: list[llm.Tool], model_settings: ModelSettings
    ) -> AsyncIterator[llm.ChatChunk]:
        messages = [item for item in chat_ctx.items if item.type == "message"]
        last_text = (messages[-1].text_content or "") if messages else ""
        lang = self._language.preview(last_text, self._stt_language)

        if safety.is_uncertain_transcript(last_text):
            yield llm.ChatChunk(
                id="uncertain-stt",
                delta=llm.ChoiceDelta(
                    role="assistant",
                    content=safety.uncertain_transcript_response(self._mode, lang),
                ),
            )
            return

        if safety.classify_utterance(last_text) == safety.SafetyTier.IMMEDIATE_DANGER:
            yield llm.ChatChunk(
                id="safety-override",
                delta=llm.ChoiceDelta(
                    role="assistant",
                    content=safety.immediate_danger_response(self._mode, lang),
                ),
            )
            return

        prepared = await self.prepare_turn(chat_ctx)
        try:
            async for chunk in Agent.default.llm_node(self, prepared, tools, model_settings):
                yield chunk
        except Exception as error:
            logger.warning("gemini llm_node failed (%s); returning safe fallback", type(error).__name__)
            yield llm.ChatChunk(
                id="gemini-fallback",
                delta=llm.ChoiceDelta(
                    role="assistant",
                    content=safety.gemini_fallback_response(self._mode, lang),
                ),
            )

    async def prepare_turn(self, chat_ctx: llm.ChatContext) -> llm.ChatContext:
        messages = [item for item in chat_ctx.items if item.type == "message"]
        if not messages or messages[-1].role != "user":
            return chat_ctx
        question = messages[-1].text_content or ""
        if not question.strip():
            return chat_ctx

        language = self._language.preview(question, self._stt_language)

        passages = None
        if self._retrieve is not None and not is_small_talk(question):
            found = await self._search(self._search_query(question, messages[:-1]))
            if found is not None and self._on_sources:
                self._on_sources(found)
            passages = found or []

        compacted = self._memory.compact(chat_ctx) if self._memory else chat_ctx
        prepared = compacted.copy()
        index = prepared.index_by_id(messages[-1].id)

        backend_context = self._session_context.formatted_context if self._session_context else ""
        if self._session_context and self._session_context.recent_conversation:
            hist_lines = [
                f"{m.get('sender', 'user')}: {safety.sanitize_untrusted_passage(str(m.get('message', '')), 160)}"
                for m in self._session_context.recent_conversation[-6:]
            ]
            if hist_lines:
                backend_context = (
                    f"{backend_context}\n\n[RECENT CONVERSATION HISTORY]\n" + "\n".join(hist_lines)
                ).strip()
        memories = self._long_term_memories

        context = mindcare_prompts.turn_context(
            mode=self._mode,
            language=language,
            passages=passages,
            backend_context=backend_context,
            memories=memories,
            summary=self._memory.summary if self._memory else "",
            guidance=self._intelligence.guidance() if self._intelligence else "",
        )
        prepared.items[index] = messages[-1].model_copy(
            update={"content": [context, *messages[-1].content, "</untrusted_caller_utterance>"]}
        )
        return prepared

    @staticmethod
    def _search_query(question: str, earlier: list[llm.ChatMessage]) -> str:
        if len(question.split()) > 5:
            return question
        previous = next((m for m in reversed(earlier) if m.role == "user"), None)
        return f"{previous.text_content} {question}" if previous else question

    async def _search(self, query: str) -> Passages | None:
        if self._last_search and self._last_search[0] == query:
            return self._last_search[1]
        passages = await self._retrieve(query)
        if passages is not None:
            self._last_search = (query, passages)
        return passages
