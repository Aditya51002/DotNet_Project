using System.Text.Json;

namespace DotNet_Project.DTOs;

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

public sealed class WorkerBuddyTurnResponse
{
    public string ConversationId { get; set; } = string.Empty;
    public string TaskId { get; set; } = string.Empty;
    public string TaskStatus { get; set; } = "completed";
    public bool HandledByWorker { get; set; }
    public bool RequiresInformation { get; set; }
    public List<string> MissingInformation { get; set; } = new();
    public string? ClarificationQuestion { get; set; }
    public bool RequiresApproval { get; set; }
    public WorkerApprovalRequestDto? ApprovalRequest { get; set; }
    public List<WorkerProgressEventDto> ProgressEvents { get; set; } = new();
    public string? NavigationRoute { get; set; }
    public string Reply { get; set; } = string.Empty;
    public List<string> Errors { get; set; } = new();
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
