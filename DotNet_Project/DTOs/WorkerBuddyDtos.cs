using System.Text.Json;

namespace DotNet_Project.DTOs;

public static class WorkerRoutingCategories
{
    public const string ApplicationSpecific = "application_specific";
    public const string OrdinaryConversation = "ordinary_conversation";
    public const string SafetyCritical = "safety_critical";
    public const string Unsupported = "unsupported";
}

public static class WorkerRoutingStatuses
{
    public const string Executed = "executed";
    public const string ClarificationRequired = "clarification_required";
    public const string ApprovalRequired = "approval_required";
    public const string ExecutionFailed = "execution_failed";
    public const string WorkerUnavailable = "worker_unavailable";
    public const string Unsupported = "unsupported";
    public const string OrdinaryChat = "ordinary_chat";
    public const string SafetyBlocked = "safety_blocked";
}

public sealed class WorkerBuddyTurnRequest
{
    public string Message { get; set; } = string.Empty;
    public string? ConversationId { get; set; }
    public string? ClientMessageId { get; set; }
    public int? ChildProfileId { get; set; }
    public WorkerPageContextDto? PageContext { get; set; }
}

public sealed class WorkerPageContextDto
{
    public string? RouteKey { get; set; }
    public string? PageTitle { get; set; }
    public string? Feature { get; set; }
    public List<string> AvailableActions { get; set; } = new();
    public List<WorkerPageFieldDto> Fields { get; set; } = new();
    public string? SelectedRecordId { get; set; }
    public Dictionary<string, string?> UnsavedValues { get; set; } = new();
}

public sealed class WorkerPageFieldDto
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "text";
    public string Label { get; set; } = string.Empty;
}

public sealed class WorkerBuddyResumeInfoRequest
{
    public string TaskId { get; set; } = string.Empty;
    public string? ConversationId { get; set; }
    public Dictionary<string, object?> ProvidedParams { get; set; } = new();
}

public sealed class WorkerBuddyResumeApprovalRequest
{
    public string TaskId { get; set; } = string.Empty;
    public string? ConversationId { get; set; }
    public bool Approved { get; set; }
    public string? ConfirmationToken { get; set; }
    public string? Reason { get; set; }
}

public sealed class WorkerBuddyCancelRequest
{
    public string TaskId { get; set; } = string.Empty;
}

public sealed class WorkerEndConversationRequest
{
    public string? ConversationId { get; set; }
    public string? SessionId { get; set; }
}

public sealed class WorkerNavigationConfirmRequest
{
    public string? ConversationId { get; set; }
    public string Route { get; set; } = string.Empty;
    public string? RouteKey { get; set; }
    public string? TaskId { get; set; }
    public string? CorrelationId { get; set; }
    public string? SessionId { get; set; }
    public string? InputSource { get; set; }
}

public sealed class WorkerNavigationMetadataDto
{
    public string Route { get; set; } = string.Empty;
    public string? RouteKey { get; set; }
    public int? ChildProfileId { get; set; }
    public bool RequiresFrontendConfirmation { get; set; } = true;
}

public sealed class WorkerEvidenceSummaryDto
{
    public string CapabilityId { get; set; } = string.Empty;
    public string? ResourceType { get; set; }
    public int? ReportId { get; set; }
    public int? ChildProfileId { get; set; }
    public string? ChildName { get; set; }
    public string ResultState { get; set; } = string.Empty;
    public string? Source { get; set; }
    public string? PeriodStart { get; set; }
    public string? PeriodEnd { get; set; }
    public string? RetrievedAtUtc { get; set; }
}

public sealed class WorkerBuddyTurnResponse
{
    public string ConversationId { get; set; } = string.Empty;
    public string TaskId { get; set; } = string.Empty;
    public string TaskStatus { get; set; } = "completed";
    public string RoutingCategory { get; set; } = WorkerRoutingCategories.OrdinaryConversation;
    public string RoutingStatus { get; set; } = WorkerRoutingStatuses.OrdinaryChat;
    public string? CorrelationId { get; set; }
    public bool HandledByWorker { get; set; }
    public bool RequiresInformation { get; set; }
    public List<string> MissingInformation { get; set; } = new();
    public string? ClarificationQuestion { get; set; }
    public bool RequiresApproval { get; set; }
    public WorkerApprovalRequestDto? ApprovalRequest { get; set; }
    public List<WorkerProgressEventDto> ProgressEvents { get; set; } = new();
    public string? NavigationRoute { get; set; }
    public WorkerNavigationMetadataDto? NavigationMetadata { get; set; }
    public string Reply { get; set; } = string.Empty;
    public List<string> Errors { get; set; } = new();
    public List<WorkerEvidenceSummaryDto> EvidenceUsed { get; set; } = new();
    public ConversationContextDto? UpdatedContext { get; set; }
}

public sealed class WorkerApprovalRequestDto
{
    public string TaskId { get; set; } = string.Empty;
    public string StepId { get; set; } = string.Empty;
    public string CapabilityId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? ConfirmationToken { get; set; }
}

public sealed class WorkerProgressEventDto
{
    public string EventType { get; set; } = string.Empty;
    public string TaskStatus { get; set; } = string.Empty;
    public string UserFacingMessage { get; set; } = string.Empty;
}
