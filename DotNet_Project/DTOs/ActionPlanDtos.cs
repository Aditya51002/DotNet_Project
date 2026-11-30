using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DotNet_Project.DTOs;

public static class ActionPlanStatuses
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Completed = "Completed";
    public const string Paused = "Paused";
    public const string Archived = "Archived";

    public static readonly string[] All = [Draft, Active, Completed, Paused, Archived];
}

public static class ActionItemCategories
{
    public const string EmotionalAwareness = "Emotional Awareness";
    public const string Relaxation = "Relaxation";
    public const string PhysicalActivity = "Physical Activity";
    public const string Communication = "Communication";
    public const string FamilyBonding = "Family Bonding";
    public const string Journaling = "Journaling";
    public const string HealthyRoutine = "Healthy Routine";
    public const string SocialConnection = "Social Connection";

    public static readonly string[] All =
    [
        EmotionalAwareness,
        Relaxation,
        PhysicalActivity,
        Communication,
        FamilyBonding,
        Journaling,
        HealthyRoutine,
        SocialConnection
    ];
}

public static class RecurrenceTypes
{
    public const string None = "None";
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";

    public static readonly string[] All = [None, Daily, Weekly];
}

public static class ActionItemCompletionStatuses
{
    public const string Pending = "Pending";
    public const string Completed = "Completed";
    public const string Skipped = "Skipped";
    public const string Postponed = "Postponed";

    public static readonly string[] ChildSubmittable = [Completed, Skipped, Postponed];
}

public static class SuggestionStatuses
{
    public const string PendingReview = "PendingReview";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string ConvertedToPlan = "ConvertedToPlan";
}

public static class HelpfulnessRatingScale
{
    public static readonly IReadOnlyDictionary<int, string> Labels = new Dictionary<int, string>
    {
        [1] = "1 - Not helpful right now",
        [2] = "2 - A little helpful",
        [3] = "3 - Somewhat helpful",
        [4] = "4 - Helpful",
        [5] = "5 - Very helpful"
    };
}

public class CreateActionItemRequest
{
    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000)]
    public string Description { get; set; } = string.Empty;

    [StringLength(2000)]
    public string Instructions { get; set; } = string.Empty;

    [Required, StringLength(60)]
    public string Category { get; set; } = ActionItemCategories.HealthyRoutine;

    [Range(1, 180)]
    public int EstimatedDurationMinutes { get; set; } = 10;

    public DateOnly? DueDate { get; set; }

    [StringLength(20)]
    public string RecurrenceType { get; set; } = RecurrenceTypes.None;

    public bool IsRequired { get; set; } = true;
}

public class CreateActionPlanRequest
{
    [Required]
    public int ChildProfileId { get; set; }

    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000)]
    public string Description { get; set; } = string.Empty;

    [StringLength(500)]
    public string Goal { get; set; } = string.Empty;

    public string Status { get; set; } = ActionPlanStatuses.Active;

    public DateOnly StartDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public DateOnly? EndDate { get; set; }

    public List<CreateActionItemRequest> Items { get; set; } = new();
}

public class UpdateActionPlanRequest
{
    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000)]
    public string Description { get; set; } = string.Empty;

    [StringLength(500)]
    public string Goal { get; set; } = string.Empty;

    [Required]
    public string Status { get; set; } = ActionPlanStatuses.Active;

    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
}

public class SubmitCompletionRequest
{
    [Required]
    public string Status { get; set; } = ActionItemCompletionStatuses.Completed;

    public DateOnly? OccurrenceDate { get; set; }

    [StringLength(1000)]
    public string? Feedback { get; set; }

    [Range(1, 5)]
    public int? HelpfulnessRating { get; set; }
}

public class ActionItemCompletionDto
{
    public int Id { get; set; }
    public int ActionItemId { get; set; }
    public DateOnly OccurrenceDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime? CompletedAt { get; set; }
    public string? Feedback { get; set; }
    public int? HelpfulnessRating { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class ActionItemDetailDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Instructions { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int EstimatedDurationMinutes { get; set; }
    public DateOnly? DueDate { get; set; }
    public string RecurrenceType { get; set; } = RecurrenceTypes.None;
    public bool IsRequired { get; set; }
    public int DisplayOrder { get; set; }
    public string CurrentStatus { get; set; } = ActionItemCompletionStatuses.Pending;
    public ActionItemCompletionDto? LatestCompletion { get; set; }
    public List<ActionItemCompletionDto> Completions { get; set; } = new();
}

public class ActionPlanProgressDto
{
    public int TotalAssigned { get; set; }
    public int CompletedCount { get; set; }
    public int PendingCount { get; set; }
    public int SkippedCount { get; set; }
    public int PostponedCount { get; set; }
    public double CompletionPercentage { get; set; }
    public int FeedbackCount { get; set; }
    public Dictionary<int, int> RatingDistribution { get; set; } = new();
    public Dictionary<string, int> TopCompletedCategories { get; set; } = new();
}

public class ActionPlanSummaryDto
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public string ChildName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public ActionPlanProgressDto Progress { get; set; } = new();
}

public class ActionPlanDetailDto : ActionPlanSummaryDto
{
    public List<ActionItemDetailDto> Items { get; set; } = new();
}

public class ActionPlanSuggestionItem
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("instructions")]
    public string Instructions { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = ActionItemCategories.HealthyRoutine;

    [JsonPropertyName("durationMinutes")]
    public int DurationMinutes { get; set; } = 10;

    [JsonPropertyName("suggestedFrequency")]
    public string SuggestedFrequency { get; set; } = RecurrenceTypes.None;

    [JsonPropertyName("reasoning")]
    public string Reasoning { get; set; } = string.Empty;
}

public class ActionPlanSuggestionsAiResult
{
    [JsonPropertyName("suggestions")]
    public List<ActionPlanSuggestionItem> Suggestions { get; set; } = new();
}

public class ApproveSuggestionRequest
{
    [StringLength(200)]
    public string? Title { get; set; }

    [StringLength(1000)]
    public string? Description { get; set; }

    [StringLength(2000)]
    public string? Instructions { get; set; }

    [StringLength(60)]
    public string? Category { get; set; }

    [Range(1, 180)]
    public int? DurationMinutes { get; set; }

    [StringLength(20)]
    public string? RecurrenceType { get; set; }

    public int? TargetPlanId { get; set; }
}
