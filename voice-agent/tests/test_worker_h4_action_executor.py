"""H4 contract tests for HttpCapabilityExecutor -> ASP.NET /api/worker/actions/execute."""

import httpx
import pytest

from apps.agent.worker.capability_executor import HttpCapabilityExecutor
from apps.agent.worker.orchestrator_schemas import ErrorCategory


@pytest.mark.asyncio
async def test_http_capability_executor_maps_succeeded_and_already_executed(monkeypatch: pytest.MonkeyPatch) -> None:
    calls: list[dict] = []

    class FakeAsyncClient:
        def __init__(self, *args, **kwargs) -> None:
            pass

        async def __aenter__(self):
            return self

        async def __aexit__(self, exc_type, exc, tb) -> None:
            return None

        async def post(self, url: str, headers: dict, json: dict) -> httpx.Response:
            calls.append({"url": url, "headers": headers, "json": json})
            return httpx.Response(
                200,
                json={
                    "executionId": "exec-abc123",
                    "taskId": "t1",
                    "stepId": "s1",
                    "capabilityId": "mood.record",
                    "status": "AlreadyExecuted",
                    "executed": False,
                    "alreadyExecuted": True,
                    "data": {"id": 42, "mood": "Happy"},
                    "summary": "I've recorded your mood check-in as Happy.",
                },
            )

    monkeypatch.setattr(httpx, "AsyncClient", FakeAsyncClient)

    executor = HttpCapabilityExecutor("http://localhost:5000", service_token="secret-tok")
    result = await executor.execute(
        "mood.record",
        {"mood": "Happy"},
        {
            "task_id": "t1",
            "step_id": "s1",
            "voice_session_id": "sess-1",
            "idempotency_key": "t1:s1",
        },
    )

    assert result.success is True
    assert result.already_executed is True
    assert result.execution_id == "exec-abc123"
    assert result.result_data["mood"] == "Happy"
    assert calls[0]["url"] == "http://localhost:5000/api/worker/actions/execute"
    assert calls[0]["json"]["idempotencyKey"] == "t1:s1"


@pytest.mark.asyncio
async def test_http_capability_executor_maps_awaiting_confirmation_and_auth_failures(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    responses = [
        httpx.Response(
            200,
            json={
                "executionId": "exec-1",
                "capabilityId": "journal.submit",
                "status": "AwaitingConfirmation",
                "executed": False,
                "alreadyExecuted": False,
                "summary": "Please confirm.",
                "errorCode": "CONFIRMATION_REQUIRED",
                "errorCategory": "approval_required",
                "confirmationToken": "tok-xyz",
                "data": {"requiresConfirmation": True, "confirmationToken": "tok-xyz"},
            },
        ),
        httpx.Response(
            403,
            json={
                "executionId": "exec-2",
                "capabilityId": "reports.get_latest",
                "status": "Rejected",
                "summary": "Denied.",
                "errorCode": "ROLE_DENIED",
                "errorCategory": "authorization_failure",
            },
        ),
    ]

    class FakeAsyncClient:
        def __init__(self, *args, **kwargs) -> None:
            pass

        async def __aenter__(self):
            return self

        async def __aexit__(self, exc_type, exc, tb) -> None:
            return None

        async def post(self, url: str, headers: dict, json: dict) -> httpx.Response:
            return responses.pop(0)

    monkeypatch.setattr(httpx, "AsyncClient", FakeAsyncClient)
    executor = HttpCapabilityExecutor("http://localhost:5000", service_token="secret-tok")

    pending = await executor.execute("journal.submit", {"bestPart": "Fun"}, {"task_id": "t1", "step_id": "s1"})
    assert pending.success is False
    assert pending.error_category == ErrorCategory.APPROVAL_REQUIRED
    assert pending.result_data["confirmationToken"] == "tok-xyz"

    denied = await executor.execute("reports.get_latest", {}, {"task_id": "t2", "step_id": "s1"})
    assert denied.success is False
    assert denied.error_category == ErrorCategory.AUTHORIZATION_FAILURE
