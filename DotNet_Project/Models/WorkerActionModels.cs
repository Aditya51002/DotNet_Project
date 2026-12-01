namespace DotNet_Project.Models;

public class WorkerActionExecution
{
    public int Id { get; set; }
    public string ExecutionId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string TaskId { get; set; } = string.Empty;
    public string StepId { get; set; } = string.Empty;
    public string CapabilityId { get; set; } = string.Empty;
    public string InputHash { get; set; } = string.Empty;
    public string Status { get; set; } = "InProgress"; // InProgress, Succeeded, Failed, Rejected
    public string? ResultJson { get; set; }
    public string? ErrorCategory { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddHours(24);
}

public class WorkerActionConfirmation
{
    public int Id { get; set; }
    public string ConfirmationToken { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string CapabilityId { get; set; } = string.Empty;
    public string TaskId { get; set; } = string.Empty;
    public string StepId { get; set; } = string.Empty;
    public string InputHash { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending"; // Pending, Approved, Consumed, Rejected, Expired
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddMinutes(10);
    public DateTime? ApprovedAt { get; set; }
    public DateTime? ConsumedAt { get; set; }
}
