using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotNet_Project.DTOs;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WorkerActionStatus
{
    Succeeded,
    Rejected,
    AwaitingConfirmation,
    Failed,
    AlreadyExecuted
}

public sealed class WorkerActionExecuteRequest
{
    public string TaskId { get; set; } = string.Empty;
    public string StepId { get; set; } = string.Empty;
    public string CapabilityId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public JsonElement? Input { get; set; }
    public string? ConversationId { get; set; }
    public string? SessionId { get; set; }
    public int? ChildProfileId { get; set; }
    public string? ConfirmationToken { get; set; }
    public string? CorrelationId { get; set; }
}

public sealed class WorkerActionExecutionResponse
{
    public string ExecutionId { get; init; } = string.Empty;
    public string TaskId { get; init; } = string.Empty;
    public string StepId { get; init; } = string.Empty;
    public string CapabilityId { get; init; } = string.Empty;
    public WorkerActionStatus Status { get; init; }
    public bool Executed { get; init; }
    public bool AlreadyExecuted { get; init; }
    public Dictionary<string, object?> Data { get; init; } = new();
    public string Summary { get; init; } = string.Empty;
    public string? ErrorCode { get; init; }
    public string? ErrorCategory { get; init; }
    public string? ConfirmationToken { get; init; }
    public DateTime? ConfirmationExpiresAt { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
}

public sealed class WorkerActionConfirmRequest
{
    public string ConfirmationToken { get; set; } = string.Empty;
    public bool Approved { get; set; } = true;
}

public sealed class WorkerActionConfirmResponse
{
    public string ConfirmationToken { get; init; } = string.Empty;
    public string CapabilityId { get; init; } = string.Empty;
    public string TaskId { get; init; } = string.Empty;
    public string StepId { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public bool Approved { get; init; }
    public DateTime? ExpiresAt { get; init; }
}
