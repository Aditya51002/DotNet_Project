"""Pydantic schemas and state-transition rules for Phase H2: Worker Orchestrator."""

from datetime import datetime, timezone
from enum import Enum
from typing import Any

from pydantic import BaseModel, Field


class OrchestratorTaskStatus(str, Enum):
    QUEUED = "queued"
    PLANNING = "planning"
    RUNNING = "running"
    AWAITING_INFORMATION = "awaiting_information"
    AWAITING_APPROVAL = "awaiting_approval"
    PAUSED = "paused"
    COMPLETED = "completed"
    FAILED = "failed"
    CANCELLED = "cancelled"


class StepStatus(str, Enum):
    PENDING = "pending"
    READY = "ready"
    RUNNING = "running"
    AWAITING_INFORMATION = "awaiting_information"
    AWAITING_APPROVAL = "awaiting_approval"
    COMPLETED = "completed"
    FAILED = "failed"
    SKIPPED = "skipped"
    CANCELLED = "cancelled"


class ErrorCategory(str, Enum):
    VALIDATION_ERROR = "validation_error"
    MISSING_INFORMATION = "missing_information"
    APPROVAL_REQUIRED = "approval_required"
    CAPABILITY_UNAVAILABLE = "capability_unavailable"
    AUTHENTICATION_FAILURE = "authentication_failure"
    AUTHORIZATION_FAILURE = "authorization_failure"
    NETWORK_FAILURE = "network_failure"
    TIMEOUT = "timeout"
    RATE_LIMIT = "rate_limit"
    PROVIDER_FAILURE = "provider_failure"
    CAPABILITY_EXECUTION_FAILURE = "capability_execution_failure"
    DUPLICATE_EXECUTION = "duplicate_execution"
    PERSISTENCE_FAILURE = "persistence_failure"
    INTERNAL_ERROR = "internal_error"


VALID_TASK_TRANSITIONS: dict[OrchestratorTaskStatus, set[OrchestratorTaskStatus]] = {
    OrchestratorTaskStatus.QUEUED: {
        OrchestratorTaskStatus.PLANNING,
        OrchestratorTaskStatus.RUNNING,
        OrchestratorTaskStatus.FAILED,
        OrchestratorTaskStatus.CANCELLED,
    },
    OrchestratorTaskStatus.PLANNING: {
        OrchestratorTaskStatus.RUNNING,
        OrchestratorTaskStatus.AWAITING_INFORMATION,
        OrchestratorTaskStatus.FAILED,
        OrchestratorTaskStatus.CANCELLED,
    },
    OrchestratorTaskStatus.RUNNING: {
        OrchestratorTaskStatus.AWAITING_INFORMATION,
        OrchestratorTaskStatus.AWAITING_APPROVAL,
        OrchestratorTaskStatus.PAUSED,
        OrchestratorTaskStatus.COMPLETED,
        OrchestratorTaskStatus.FAILED,
        OrchestratorTaskStatus.CANCELLED,
    },
    OrchestratorTaskStatus.AWAITING_INFORMATION: {
        OrchestratorTaskStatus.RUNNING,
        OrchestratorTaskStatus.FAILED,
        OrchestratorTaskStatus.CANCELLED,
    },
    OrchestratorTaskStatus.AWAITING_APPROVAL: {
        OrchestratorTaskStatus.RUNNING,
        OrchestratorTaskStatus.FAILED,
        OrchestratorTaskStatus.CANCELLED,
    },
    OrchestratorTaskStatus.PAUSED: {
        OrchestratorTaskStatus.RUNNING,
        OrchestratorTaskStatus.CANCELLED,
    },
    OrchestratorTaskStatus.COMPLETED: set(),
    OrchestratorTaskStatus.FAILED: set(),
    OrchestratorTaskStatus.CANCELLED: set(),
}


def validate_task_transition(
    from_status: OrchestratorTaskStatus,
    to_status: OrchestratorTaskStatus,
) -> None:
    if from_status == to_status:
        return
    if to_status not in VALID_TASK_TRANSITIONS.get(from_status, set()):
        raise ValueError(f"Invalid task transition: {from_status.value} -> {to_status.value}")


class CapabilityExecutionResult(BaseModel):
    execution_id: str
    capability_id: str
    success: bool
    result_data: dict[str, Any] = Field(default_factory=dict)
    summary: str | None = None
    error_code: str | None = None
    error_message: str | None = None
    error_category: ErrorCategory | None = None
    retryable: bool = False
    already_executed: bool = False
    is_mock: bool = False


class ApprovalRequest(BaseModel):
    task_id: str
    step_id: str
    capability_id: str
    user_id: str
    description: str
    confirmation_token: str | None = None


class ApprovalDecision(BaseModel):
    task_id: str
    user_id: str
    approved: bool
    approval_token: str | None = None
    reason: str | None = None


class ProgressEvent(BaseModel):
    task_id: str
    event_id: str
    event_type: str
    task_status: OrchestratorTaskStatus
    current_step: str | None = None
    progress_summary: str
    user_facing_message: str
    timestamp: str = Field(default_factory=lambda: datetime.now(timezone.utc).isoformat())
    requires_user_input: bool = False


class TaskExecutionResult(BaseModel):
    task_id: str
    request_id: str
    task_status: OrchestratorTaskStatus
    completed_steps: list[str] = Field(default_factory=list)
    failed_steps: list[str] = Field(default_factory=list)
    step_results: dict[str, CapabilityExecutionResult] = Field(default_factory=dict)
    missing_information: list[str] = Field(default_factory=list)
    approval_request: ApprovalRequest | None = None
    progress_events: list[ProgressEvent] = Field(default_factory=list)
    errors: list[str] = Field(default_factory=list)
    final_response: str = ""
