"""FastAPI HTTP server exposing WorkerRuntimeService to ASP.NET (H5)."""

import hmac
import os
from typing import Any

from fastapi import Depends, FastAPI, Header, HTTPException
from pydantic import BaseModel

from apps.agent.worker.errors import UnauthorizedContextError
from apps.agent.worker.workflow_persistence import PersistenceUnavailableError
from apps.agent.worker.orchestrator_schemas import ApprovalDecision
from apps.agent.worker.runtime import WorkerRuntimeService, WorkerTurnResponse
from apps.agent.worker.schemas import AuthenticatedUserContext, MainAgentRequest


class ResumeInfoRequest(BaseModel):
    task_id: str
    user_context: AuthenticatedUserContext
    provided_params: dict[str, Any]


class ResumeApprovalRequest(BaseModel):
    task_id: str
    user_context: AuthenticatedUserContext
    decision: ApprovalDecision


class CancelTaskRequest(BaseModel):
    task_id: str
    user_context: AuthenticatedUserContext


def _verify_service_token(x_mindcare_service_token: str | None = Header(default=None)) -> None:
    expected = os.getenv("MINDCARE_SERVICE_TOKEN", "")
    if not expected or not x_mindcare_service_token or not hmac.compare_digest(x_mindcare_service_token, expected):
        raise HTTPException(status_code=401, detail="Invalid service token.")


def create_worker_app(runtime: WorkerRuntimeService | None = None) -> FastAPI:
    app = FastAPI(title="MindCare Worker Agent Runtime", version="1.0.0")
    svc = runtime or WorkerRuntimeService()

    @app.middleware("http")
    async def correlation_middleware(request, call_next):
        corr_id = request.headers.get("X-Correlation-ID") or ""
        response = await call_next(request)
        if corr_id:
            response.headers["X-Correlation-ID"] = corr_id
        return response

    @app.get("/health")
    async def health() -> dict[str, str]:
        return {"status": "ok"}

    @app.post("/worker/turn", response_model=WorkerTurnResponse, dependencies=[Depends(_verify_service_token)])
    async def worker_turn(req: MainAgentRequest) -> WorkerTurnResponse:
        try:
            return await svc.handle_turn(req)
        except PersistenceUnavailableError as exc:
            raise HTTPException(status_code=503, detail=str(exc)) from exc

    @app.post("/worker/resume-info", response_model=WorkerTurnResponse, dependencies=[Depends(_verify_service_token)])
    async def resume_info(req: ResumeInfoRequest) -> WorkerTurnResponse:
        try:
            return await svc.resume_information(req.task_id, req.user_context, req.provided_params)
        except UnauthorizedContextError as exc:
            raise HTTPException(status_code=403, detail=str(exc)) from exc
        except PersistenceUnavailableError as exc:
            raise HTTPException(status_code=503, detail=str(exc)) from exc

    @app.post("/worker/resume-approval", response_model=WorkerTurnResponse, dependencies=[Depends(_verify_service_token)])
    async def resume_approval(req: ResumeApprovalRequest) -> WorkerTurnResponse:
        try:
            return await svc.resume_approval(req.task_id, req.user_context, req.decision)
        except UnauthorizedContextError as exc:
            raise HTTPException(status_code=403, detail=str(exc)) from exc
        except PersistenceUnavailableError as exc:
            raise HTTPException(status_code=503, detail=str(exc)) from exc

    @app.post("/worker/cancel", response_model=WorkerTurnResponse, dependencies=[Depends(_verify_service_token)])
    async def cancel_task(req: CancelTaskRequest) -> WorkerTurnResponse:
        try:
            return await svc.cancel_task(req.task_id, req.user_context)
        except UnauthorizedContextError as exc:
            raise HTTPException(status_code=403, detail=str(exc)) from exc
        except PersistenceUnavailableError as exc:
            raise HTTPException(status_code=503, detail=str(exc)) from exc

    return app
