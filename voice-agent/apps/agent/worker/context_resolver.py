"""Role-isolated context resolution for MindCare Main AI Agent."""

import re
from typing import Any

from apps.agent.worker.errors import UnauthorizedContextError
from apps.agent.worker.schemas import AuthenticatedUserContext

_ORDINAL_FIELDS = {
    "first": 0,
    "1st": 0,
    "second": 1,
    "2nd": 1,
    "third": 2,
    "3rd": 2,
    "fourth": 3,
    "4th": 3,
}


def resolve_context(
    user_context: AuthenticatedUserContext,
    input_text: str,
    conversation_id: str | None = None,
    current_route: str | None = None,
    page_context: dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Build role-scoped context without leaking cross-role or unauthorized child data."""
    if user_context.user_role == "Parent" and user_context.child_profile_id is not None:
        if user_context.child_profile_id not in user_context.authorized_child_ids:
            raise UnauthorizedContextError(
                "Parent is not authorized to access the requested child profile."
            )

    if user_context.user_role == "Child" and user_context.authorized_child_ids:
        if (
            user_context.child_profile_id is not None
            and user_context.child_profile_id not in user_context.authorized_child_ids
        ):
            raise UnauthorizedContextError("Child cannot access another child's context.")

    sanitized_page: dict[str, Any] | None = None
    resolved_field: dict[str, Any] | None = None

    if isinstance(page_context, dict):
        fields = page_context.get("fields") or []
        sanitized_fields = [
            {
                "id": str(f.get("id", "")),
                "label": str(f.get("label", "")),
                "type": str(f.get("type", "text")),
                "required": bool(f.get("required", False)),
            }
            for f in fields
            if isinstance(f, dict) and f.get("id")
        ]
        sanitized_page = {
            "route": str(page_context.get("route") or current_route or ""),
            "feature": str(page_context.get("feature") or ""),
            "fields": sanitized_fields,
        }

        lower = (input_text or "").lower()
        for word, idx in _ORDINAL_FIELDS.items():
            if re.search(rf"\b{word}\s+field\b", lower) and idx < len(sanitized_fields):
                resolved_field = sanitized_fields[idx]
                break

    return {
        "user_id": user_context.user_id,
        "user_role": user_context.user_role,
        "child_profile_id": user_context.child_profile_id,
        "conversation_id": conversation_id,
        "current_route": current_route,
        "page_context": sanitized_page,
        "resolved_target_field": resolved_field,
        "privacy_scope": "parent_safe_only" if user_context.user_role == "Parent" else "child_self_only",
    }
