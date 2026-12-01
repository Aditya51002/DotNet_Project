using System.Text.Json.Serialization;

namespace DotNet_Project.DTOs;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CapabilityCategory
{
    WellbeingExercise,
    MoodAndJournal,
    Assessment,
    ActivityRecommendation,
    SupportAndCommunication,
    Memory,
    Navigation,
    InsightsAndReports,
    ParentManagement,
    Profile
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CapabilityRiskLevel
{
    ReadOnly,
    Low,
    Medium,
    High
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CapabilityParameterType
{
    String,
    Integer,
    Boolean,
    Enum
}

public sealed class CapabilityParameterDefinition
{
    public required string Name { get; init; }
    public required CapabilityParameterType Type { get; init; }
    public bool Required { get; init; }
    public string? Description { get; init; }
    public int? MaxLength { get; init; }
    public int? MinValue { get; init; }
    public int? MaxValue { get; init; }
    public IReadOnlyCollection<string> AllowedValues { get; init; } = [];
}

public sealed class CapabilityOutputSchema
{
    public string Type { get; init; } = "object";
    public string? Description { get; init; }
    public IReadOnlyCollection<string> Fields { get; init; } = [];
}

public sealed class CapabilityDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required CapabilityCategory Category { get; init; }
    public required CapabilityRiskLevel RiskLevel { get; init; }
    public IReadOnlyCollection<string> AllowedRoles { get; init; } = [];
    public IReadOnlyCollection<string> AllowedBuddyModes { get; init; } = [];
    public bool RequiresConfirmation { get; init; }
    public bool RequiresChildOwnership { get; init; }
    public bool IsEnabled { get; init; } = true;
    public string Version { get; init; } = "1.0";
    public IReadOnlyCollection<string> Tags { get; init; } = [];
    public IReadOnlyCollection<string> RequiredContext { get; init; } = [];
    public CapabilityOutputSchema OutputSchema { get; init; } = new();
    public IReadOnlyCollection<CapabilityParameterDefinition> Parameters { get; init; } = [];
}

public sealed class CapabilityExecutionContext
{
    public required string UserId { get; init; }
    public required string Role { get; init; }
    public required string BuddyMode { get; init; }
    public int? ChildProfileId { get; init; }
    public string? SessionId { get; init; }
    public string? CorrelationId { get; init; }
    public bool ConfirmedByUser { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CapabilityExecutionStatus
{
    Completed,
    NeedsConfirmation,
    Rejected,
    ValidationFailed,
    Failed
}

public sealed class CapabilityExecutionError
{
    public required string Code { get; init; }
    public required string Message { get; init; }
}

public sealed class CapabilityExecutionRequest
{
    public string CapabilityId { get; set; } = string.Empty;
    public System.Text.Json.JsonElement Parameters { get; set; }
    public string? SessionId { get; set; }
    public string? CorrelationId { get; set; }
    public bool ConfirmedByUser { get; set; }
    public int? ChildProfileId { get; set; }
}

public sealed class CapabilityExecutionResult
{
    public required string CapabilityId { get; init; }
    public string CorrelationId { get; init; } = string.Empty;
    public required CapabilityExecutionStatus Status { get; init; }
    public string SpokenSummary { get; init; } = string.Empty;
    public Dictionary<string, object?> Data { get; init; } = new();
    public CapabilityExecutionError? Error { get; init; }
}

public sealed class CapabilityAuthorizationResult
{
    public bool IsAuthorized { get; init; }
    public string? ErrorCode { get; init; }
    public string? Reason { get; init; }

    public static CapabilityAuthorizationResult Allow() => new() { IsAuthorized = true };
    public static CapabilityAuthorizationResult Deny(string errorCode, string reason) =>
        new() { IsAuthorized = false, ErrorCode = errorCode, Reason = reason };
}

public sealed class CapabilityValidationResult
{
    public bool IsValid => Errors.Count == 0;
    public IReadOnlyList<string> Errors { get; init; } = [];

    public static CapabilityValidationResult Success() => new();
    public static CapabilityValidationResult Failure(params string[] errors) => new() { Errors = errors };
    public static CapabilityValidationResult Failure(IReadOnlyList<string> errors) => new() { Errors = errors };
}
