namespace DotNet_Project.Models;

public class WellbeingActionPlan
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public string CreatedByParentUserId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ChildProfile ChildProfile { get; set; } = null!;
    public ApplicationUser CreatedByParentUser { get; set; } = null!;
    public List<WellbeingActionItem> Items { get; set; } = new();
}

public class WellbeingActionItem
{
    public int Id { get; set; }
    public int ActionPlanId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Instructions { get; set; } = string.Empty;
    public string Category { get; set; } = "Healthy Routine";
    public int EstimatedDurationMinutes { get; set; } = 10;
    public DateOnly? DueDate { get; set; }
    public string RecurrenceType { get; set; } = "None";
    public bool IsRequired { get; set; } = true;
    public int DisplayOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public WellbeingActionPlan ActionPlan { get; set; } = null!;
    public List<ActionItemCompletion> Completions { get; set; } = new();
}

public class ActionItemCompletion
{
    public int Id { get; set; }
    public int ActionItemId { get; set; }
    public int ChildProfileId { get; set; }
    public DateOnly OccurrenceDate { get; set; } = DateOnly.MinValue;
    public string Status { get; set; } = "Pending";
    public DateTime? CompletedAt { get; set; }
    public string? Feedback { get; set; }
    public int? HelpfulnessRating { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public WellbeingActionItem ActionItem { get; set; } = null!;
    public ChildProfile ChildProfile { get; set; } = null!;
}

public class ActionPlanSuggestion
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public string SuggestedTitle { get; set; } = string.Empty;
    public string SuggestedDescription { get; set; } = string.Empty;
    public string SuggestedInstructions { get; set; } = string.Empty;
    public string Category { get; set; } = "Healthy Routine";
    public int DurationMinutes { get; set; } = 10;
    public string SuggestedFrequency { get; set; } = "None";
    public string Reasoning { get; set; } = string.Empty;
    public string SourceContext { get; set; } = string.Empty;
    public string Status { get; set; } = "PendingReview";
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewedByParentUserId { get; set; }
    public int? ConvertedActionPlanId { get; set; }

    public ChildProfile ChildProfile { get; set; } = null!;
}
