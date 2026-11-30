namespace DotNet_Project.Models;

public class AIMemoryItem
{
    public int Id { get; set; }
    public string OwnerType { get; set; } = "Child"; // "Child" or "Parent"
    public int? ChildProfileId { get; set; }
    public string? ParentUserId { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string SourceType { get; set; } = "UserStated"; // UserStated, ConversationSummary, FeedbackSignal
    public string Confidence { get; set; } = "Inferred"; // Confirmed, Inferred
    public string? SourceConversationId { get; set; }
    public double RelevanceScore { get; set; } = 1.0;
    public DateTime? ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ChildProfile? ChildProfile { get; set; }
    public ApplicationUser? ParentUser { get; set; }
}
