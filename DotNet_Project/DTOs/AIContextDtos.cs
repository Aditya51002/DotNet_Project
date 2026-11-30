namespace DotNet_Project.DTOs;

/// <summary>
/// Child-facing wellbeing context. Strictly scoped to one child and excludes
/// parent-only summaries, raw DB entities, and other children's data.
/// </summary>
public class ChildContextDto
{
    public int ChildProfileId { get; set; }
    public string ChildFirstName { get; set; } = string.Empty;
    public int Age { get; set; }
    public string GradeOrAgeGroup { get; set; } = string.Empty;
    public DateOnly ReportingDate { get; set; }
    public DateOnly ContextStartDate { get; set; }
    public DateOnly ContextEndDate { get; set; }
    public int TotalContextRecords { get; set; }
    public bool IsSufficientForPatterns { get; set; }
    public Dictionary<string, int> RecentMoodCounts { get; set; } = new();
    public Dictionary<string, int> ActivityCompletionCounts { get; set; } = new();
    public List<string> RecentObservations { get; set; } = new();
    public string? LatestChildDailyReflectionSummary { get; set; }
    public DateOnly? LatestChildDailyReportDate { get; set; }
    public List<string> RecentStrengthsHighlighted { get; set; } = new();
    public List<string> MissingSources { get; set; } = new();
}

/// <summary>
/// Parent-facing wellbeing context. Strictly excludes raw journal entries,
/// mood reasons, and private child Buddy chat history.
/// </summary>
public class ParentContextDto
{
    public int ChildProfileId { get; set; }
    public string ChildName { get; set; } = string.Empty;
    public int Age { get; set; }
    public DateOnly ReportingDate { get; set; }
    public ParentSafeWellbeingEvidenceDto ParentSafeEvidence { get; set; } = new();
    public string? LatestParentDailySummary { get; set; }
    public DateOnly? LatestParentDailyReportDate { get; set; }
    public string? LatestWeeklyInsightSummary { get; set; }
    public DateOnly? LatestWeeklyInsightWeekStart { get; set; }
    public List<string> SuggestedEngagementAreas { get; set; } = new();
    public List<string> DataLimitations { get; set; } = new();
}
