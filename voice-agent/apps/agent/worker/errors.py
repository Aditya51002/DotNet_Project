"""Typed errors for the MindCare Main AI Agent."""


class WorkerAgentError(Exception):
    """Base error for Main AI Agent failures."""


class UnauthorizedContextError(WorkerAgentError):
    """Raised when a user attempts to access context outside their role or ownership."""


class CapabilityRegistryUnavailableError(WorkerAgentError):
    """Raised when the ASP.NET capability registry cannot be reached."""


class ModelOutputValidationError(WorkerAgentError):
    """Raised when the LLM produces invalid or unparseable structured output."""
