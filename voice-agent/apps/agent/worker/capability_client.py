"""Abstract capability discovery client for the MindCare Main AI Agent."""

from abc import ABC, abstractmethod
from typing import Any

import httpx

from apps.agent.worker.errors import CapabilityRegistryUnavailableError
from apps.agent.worker.schemas import AuthenticatedUserContext, CapabilitySpec, IntentResult


class CapabilityClient(ABC):
    """Abstract interface to discover authorized capabilities from ASP.NET."""

    @abstractmethod
    async def discover_capabilities(
        self,
        user_context: AuthenticatedUserContext,
        intent: IntentResult,
        page_context: dict[str, Any] | None = None,
    ) -> list[CapabilitySpec]:
        """Return capabilities permitted for the authenticated user and intent."""


class UnavailableCapabilityClient(CapabilityClient):
    """Explicitly reports registry unavailability without fabricating capabilities."""

    async def discover_capabilities(
        self,
        user_context: AuthenticatedUserContext,
        intent: IntentResult,
        page_context: dict[str, Any] | None = None,
    ) -> list[CapabilitySpec]:
        raise CapabilityRegistryUnavailableError(
            "ASP.NET capability registry is not configured or unavailable."
        )


class HttpCapabilityClient(CapabilityClient):
    """HTTP client that queries the ASP.NET Capability Registry endpoint."""

    def __init__(self, base_url: str, service_token: str = "", timeout: float = 2.5) -> None:
        self._base_url = base_url.rstrip("/")
        self._service_token = service_token
        self._timeout = timeout

    async def discover_capabilities(
        self,
        user_context: AuthenticatedUserContext,
        intent: IntentResult,
        page_context: dict[str, Any] | None = None,
        session_id: str | None = None,
    ) -> list[CapabilitySpec]:
        headers = {}
        if self._service_token:
            headers["X-MindCare-Service-Token"] = self._service_token
        if getattr(user_context, "execution_token", None):
            headers["X-MindCare-Execution-Token"] = user_context.execution_token

        params: dict[str, str] = {}
        if session_id:
            params["sessionId"] = session_id

        try:
            async with httpx.AsyncClient(timeout=self._timeout) as client:
                res = await client.get(
                    f"{self._base_url}/api/worker/capabilities",
                    headers=headers,
                    params=params,
                )
                res.raise_for_status()
                raw_items = res.json()
        except Exception as exc:
            raise CapabilityRegistryUnavailableError(f"Capability discovery failed: {exc}") from exc

        return self.parse_registry_payload(raw_items, user_context.user_role)

    @staticmethod
    def parse_registry_payload(raw_items: Any, user_role: str) -> list[CapabilitySpec]:
        if not isinstance(raw_items, list):
            raise CapabilityRegistryUnavailableError("Invalid capability registry response format.")

        specs: list[CapabilitySpec] = []
        for item in raw_items:
            if not isinstance(item, dict) or not item.get("id"):
                raise CapabilityRegistryUnavailableError("Malformed capability item in registry response.")
            allowed = item.get("allowedRoles") or []
            if user_role not in allowed:
                continue
            if not item.get("isEnabled", True):
                continue
            req_params = [
                p["name"]
                for p in (item.get("parameters") or [])
                if isinstance(p, dict) and p.get("required") and p.get("name")
            ]
            allowed_params = [
                p["name"]
                for p in (item.get("parameters") or [])
                if isinstance(p, dict) and p.get("name")
            ]
            specs.append(
                CapabilitySpec(
                    capability_id=item["id"],
                    name=item.get("name", item["id"]),
                    description=item.get("description") or "",
                    allowed_roles=list(allowed),
                    required_parameters=req_params,
                    allowed_parameters=allowed_params,
                    requires_confirmation=bool(item.get("requiresConfirmation", False)),
                    is_enabled=True,
                    risk_level=str(item.get("riskLevel") or "Low"),
                    version=str(item.get("version") or "1.0"),
                    tags=list(item.get("tags") or []),
                )
            )
        return specs
