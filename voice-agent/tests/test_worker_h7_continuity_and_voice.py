"""H7 regression tests for Voice report retrieval, follow-up navigation, and continuity."""

from typing import Any

import pytest

from apps.agent.mindcare_assistant import MindCareAssistant
from apps.agent.worker.agent import MainAIAgent
from apps.agent.worker.capability_client import CapabilityClient
from apps.agent.worker.capability_executor import CapabilityExecutor
from apps.agent.worker.intent_classifier import IntentClassifier
from apps.agent.worker.orchestrator_schemas import CapabilityExecutionResult
from apps.agent.worker.runtime import WorkerRuntimeService
from apps.agent.worker.schemas import (
    AuthenticatedUserContext,
    CapabilitySpec,
    IntentResult,
    IntentType,
)
from apps.agent.worker.workflow_persistence import InMemoryWorkflowStateStore
from packages.core.config import Settings


class _H7CapabilityClient(CapabilityClient):
    def __init__(self, specs: list[CapabilitySpec]) -> None:
        self._specs = specs

    async def discover_capabilities(
        self,
        user_context: AuthenticatedUserContext,
        intent: IntentResult,
        page_context: dict[str, Any] | None = None,
    ) -> list[CapabilitySpec]:
        return [s for s in self._specs if user_context.user_role in s.allowed_roles]


class _H7IntentClassifier(IntentClassifier):
    async def classify(
        self,
        input_text: str,
        user_role: str,
        current_route: str | None = None,
        page_context: dict[str, Any] | None = None,
    ) -> IntentResult:
        low = input_text.lower()
        if "weekly" in low:
            return IntentResult(
                intent_type=IntentType.INSIGHTS,
                operation="get_weekly",
                target="weekly_insights",
                parameters={"childName": "Shreyansh"},
                is_action_oriented=True,
            )
        if "navigate" in low or "take me" in low or "open" in low:
            return IntentResult(
                intent_type=IntentType.NAVIGATION,
                operation="open_page",
                target="navigation",
                parameters={"routeKey": "that_page"} if "that" in low else {"routeKey": "parent_dashboard"},
                is_action_oriented=True,
            )
        return IntentResult(intent_type=IntentType.CONVERSATION, is_action_oriented=False)


class _H7ActionExecutor(CapabilityExecutor):
    def __init__(self) -> None:
        self.calls: list[dict[str, Any]] = []

    async def execute(
        self,
        capability_id: str,
        parameters: dict[str, Any],
        execution_context: dict[str, Any],
    ) -> CapabilityExecutionResult:
        self.calls.append({"capability_id": capability_id, "parameters": parameters, "ctx": execution_context})
        if capability_id == "insights.get_weekly":
            return CapabilityExecutionResult(
                execution_id="exec-w1",
                capability_id=capability_id,
                success=True,
                summary="Weekly summary for Shreyansh (2026-11-25 to 2026-12-01): 4 mood check-ins recorded.",
                result_data={
                    "childName": "Shreyansh",
                    "totalMoodCheckIns": 4,
                    "summary": "4 mood check-ins recorded.",
                },
            )
        if capability_id == "navigation.open_page":
            rk = parameters.get("routeKey")
            route_map = {
                "parent_weekly_insights": "/Parent/WeeklyInsights",
                "parent_dashboard": "/Parent/Dashboard",
            }
            return CapabilityExecutionResult(
                execution_id="exec-n1",
                capability_id=capability_id,
                success=True,
                summary=f"Opening {rk}.",
                result_data={"route": route_map.get(rk, "/Parent/Dashboard"), "page": rk},
            )
        return CapabilityExecutionResult(execution_id="exec-x", capability_id=capability_id, success=False)


@pytest.mark.asyncio
async def test_voice_parent_report_retrieval_and_followup_navigation() -> None:
    specs = [
        CapabilitySpec(
            capability_id="insights.get_weekly",
            name="Weekly Insights",
            description="Get weekly insights",
            allowed_roles=["Parent"],
        ),
        CapabilitySpec(
            capability_id="navigation.open_page",
            name="Open Page",
            description="Navigate",
            allowed_roles=["Parent", "Child"],
            required_parameters=["routeKey"],
        ),
    ]
    cap_client = _H7CapabilityClient(specs)
    executor = _H7ActionExecutor()
    runtime = WorkerRuntimeService(
        capability_client=cap_client,
        executor=executor,
        state_store=InMemoryWorkflowStateStore(),
        main_agent=MainAIAgent(classifier=_H7IntentClassifier(), capability_client=cap_client),
    )

    navigated: list[str] = []
    assistant = MindCareAssistant(
        settings=Settings(),
        mode="parent_buddy",
        user_id="parent-1",
        session_id="vsess-1",
        child_profile_id=10,
        worker_runtime=runtime,
        on_navigation=navigated.append,
    )

    # 1. Parent asks for weekly insights -> returns real summary, never "next phase" placeholder
    rep = await assistant.evaluate_capability("Show weekly insights of Shreyansh.")
    assert rep.requires_capability is True
    assert "next phase" not in rep.conversational_reply.lower()
    assert "Shreyansh" in rep.conversational_reply
    assert "4 mood check-ins" in rep.conversational_reply

    # 2. Follow-up: "Take me to that page" -> resolves parent_weekly_insights and publishes navigation
    nav = await assistant.evaluate_capability("Take me to that page.")
    assert nav.requires_capability is True
    assert navigated == ["/Parent/WeeklyInsights"]
    assert executor.calls[-1]["parameters"]["routeKey"] == "parent_weekly_insights"
