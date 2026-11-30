"""Private service-to-service MindCare FastAPI routes (auth, rate limit, scoped RAG, token dispatch)."""

import hmac
import json
import time
import uuid
from collections import defaultdict, deque
from datetime import timedelta
from pathlib import PurePath
from typing import Annotated, Literal

from fastapi import APIRouter, Depends, Header, HTTPException, Request, UploadFile
from livekit import api
from pydantic import BaseModel, Field

from apps.api.knowledge import MAX_UPLOAD_BYTES, Knowledge
from packages.core.config import MINDCARE_DISPATCH_NAME, Settings, get_settings
from packages.core.knowledge.parsing import DocumentError

APPROVED_GLOBAL_SCOPE = "approved_global"

_rate_buckets: dict[str, deque[float]] = defaultdict(deque)


def require_service_auth(
    request: Request,
    settings: Annotated[Settings, Depends(get_settings)],
    x_mindcare_service_token: Annotated[str | None, Header()] = None,
) -> None:
    if not settings.mindcare_service_token:
        raise HTTPException(503, "MindCare service authentication is not configured.")
    if not x_mindcare_service_token or not hmac.compare_digest(
        x_mindcare_service_token, settings.mindcare_service_token
    ):
        raise HTTPException(401, "Invalid or missing service authentication token.")

    client_key = request.client.host if request.client else "service"
    now = time.monotonic()
    bucket = _rate_buckets[client_key]
    while bucket and now - bucket[0] > 60.0:
        bucket.popleft()
    if len(bucket) >= settings.rate_limit_per_minute:
        raise HTTPException(429, "Rate limit exceeded.")
    bucket.append(now)


router = APIRouter(prefix="/mindcare", tags=["mindcare"], dependencies=[Depends(require_service_auth)])


class MindCareCallRequest(BaseModel):
    consent: bool = False
    mode: Literal["child_buddy", "parent_buddy"]
    user_id: str = Field(min_length=1, max_length=120)
    child_profile_id: int | None = None


class MindCareCallResponse(BaseModel):
    url: str
    room: str
    token: str
    session_id: str
    mode: str


class MindCareSearchRequest(BaseModel):
    query: str = Field(min_length=1, max_length=1000)
    scope: Literal["approved_global", "private"] = "approved_global"
    owner_id: str | None = Field(default=None, max_length=120)
    call_id: str | None = Field(default=None, max_length=120)


def _resolve_tenant(scope: str, owner_id: str | None) -> str:
    if scope == "approved_global":
        return APPROVED_GLOBAL_SCOPE
    if not owner_id:
        raise HTTPException(400, "owner_id is required for private knowledge scope.")
    return f"private_{owner_id}"


@router.get("/health")
def mindcare_health() -> dict[str, str]:
    return {"status": "ok", "service": "mindcare-voice-api"}


@router.post("/calls", response_model=MindCareCallResponse)
def create_mindcare_call(
    request: MindCareCallRequest, settings: Annotated[Settings, Depends(get_settings)]
) -> MindCareCallResponse:
    if not request.consent:
        raise HTTPException(400, "Consent is required for a voice session.")
    if not (settings.livekit_url and settings.livekit_api_key and settings.livekit_api_secret):
        raise HTTPException(503, "LiveKit is not configured.")

    allowed = {m.strip() for m in settings.mindcare_allowed_agent_modes.split(",") if m.strip()}
    if request.mode not in allowed:
        raise HTTPException(403, f"Agent mode '{request.mode}' is not enabled.")

    session_id = uuid.uuid4().hex
    room = f"mindcare-{session_id[:16]}"
    identity = f"{request.mode}-{uuid.uuid4().hex[:8]}"
    metadata = json.dumps(
        {
            "mode": request.mode,
            "session_id": session_id,
            "user_id": request.user_id,
            "child_profile_id": request.child_profile_id,
        }
    )

    token = (
        api.AccessToken(settings.livekit_api_key, settings.livekit_api_secret)
        .with_identity(identity)
        .with_ttl(timedelta(minutes=10))
        .with_grants(
            api.VideoGrants(
                room_join=True,
                room=room,
                can_publish=True,
                can_subscribe=True,
                can_publish_sources=["microphone"],
            )
        )
        .with_room_config(
            api.RoomConfiguration(
                agents=[
                    api.RoomAgentDispatch(agent_name=MINDCARE_DISPATCH_NAME, metadata=metadata)
                ]
            )
        )
        .to_jwt()
    )
    return MindCareCallResponse(
        url=settings.livekit_url,
        room=room,
        token=token,
        session_id=session_id,
        mode=request.mode,
    )


@router.post("/knowledge/documents", status_code=201)
def upload_mindcare_document(
    file: UploadFile,
    knowledge: Knowledge,
    scope: Literal["approved_global", "private"] = "approved_global",
    owner_id: str | None = None,
) -> dict:
    tenant = _resolve_tenant(scope, owner_id)
    data = file.file.read(MAX_UPLOAD_BYTES + 1)
    if len(data) > MAX_UPLOAD_BYTES:
        raise HTTPException(413, "The file is larger than 5 MB.")
    name = PurePath(file.filename or "resource.txt").name
    try:
        return knowledge.ingest(name, data, tenant=tenant)
    except DocumentError as error:
        raise HTTPException(400, str(error)) from error


@router.post("/knowledge/search")
def search_mindcare_knowledge(request: MindCareSearchRequest, knowledge: Knowledge) -> dict:
    tenant = _resolve_tenant(request.scope, request.owner_id)
    passages = knowledge.search(request.query, tenant=tenant, call_id=request.call_id)
    return {"passages": [p.as_dict() for p in passages]}
