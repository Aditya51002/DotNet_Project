namespace DotNet_Project.DTOs;

public class WorkflowUpsertRequest
{
    public string WorkflowId { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string WorkflowType { get; set; } = string.Empty;
    public string State { get; set; } = "CREATED";
    public int CurrentStepIndex { get; set; }
    public string StepsJson { get; set; } = "[]";
    public string CorrelationId { get; set; } = string.Empty;
    public int? ChildProfileId { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

public class WorkflowStateDto
{
    public string WorkflowId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string BuddyMode { get; set; } = string.Empty;
    public int? ChildProfileId { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public string WorkflowType { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public int CurrentStepIndex { get; set; }
    public string StepsJson { get; set; } = "[]";
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class CapabilityObservabilitySnapshot
{
    public long WorkflowsCreated { get; set; }
    public long WorkflowsCompleted { get; set; }
    public long WorkflowsFailed { get; set; }
    public long WorkflowsCancelled { get; set; }
    public long CapabilityExecutions { get; set; }
    public long CapabilityFailures { get; set; }
    public long TotalExecutionDurationMs { get; set; }
}
