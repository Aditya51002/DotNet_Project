namespace DotNet_Project.Models;

public static class WorkflowStates
{
    public const string Created = "CREATED";
    public const string Planning = "PLANNING";
    public const string WaitingForInput = "WAITING_FOR_INPUT";
    public const string WaitingForConfirmation = "WAITING_FOR_CONFIRMATION";
    public const string Running = "RUNNING";
    public const string Paused = "PAUSED";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
    public const string Cancelled = "CANCELLED";
    public const string Expired = "EXPIRED";

    public static readonly HashSet<string> ActiveStates = new(StringComparer.OrdinalIgnoreCase)
    {
        Created, Planning, WaitingForInput, WaitingForConfirmation, Running, Paused
    };

    public static readonly HashSet<string> PendingStates = new(StringComparer.OrdinalIgnoreCase)
    {
        WaitingForInput, WaitingForConfirmation, Paused
    };
}

public class WorkflowInstance
{
    public int Id { get; set; }
    public string WorkflowId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string BuddyMode { get; set; } = string.Empty;
    public int? ChildProfileId { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public string WorkflowType { get; set; } = string.Empty;
    public string State { get; set; } = WorkflowStates.Created;
    public int CurrentStepIndex { get; set; }
    public string StepsJson { get; set; } = "[]";
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddMinutes(30);
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
