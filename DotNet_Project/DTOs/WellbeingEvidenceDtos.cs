namespace DotNet_Project.DTOs;

public class DailyDataCoverage
{
    public string SourceName { get; set; } = string.Empty;
    public int DailyCount { get; set; }
    public int ContextWindowCount { get; set; }
    public DateOnly WindowStartDate { get; set; }
    public DateOnly WindowEndDate { get; set; }
    public DateTime? LatestRecordUtc { get; set; }
    public bool HasMissingData { get; set; }
}

public class WellbeingObservation
{
    public string Source { get; set; } = string.Empty;
    public string Fact { get; set; } = string.Empty;
    public int RecordCount { get; set; }
    public bool IsPatternEligible { get; set; }
}

public class WellbeingEvidenceSnapshot
{
    public int ChildProfileId { get; set; }
    public DateOnly ReportingDate { get; set; }
    public DateOnly ContextStartDate { get; set; }
    public DateOnly ContextEndDate { get; set; }
    public int TotalDailyRecords { get; set; }
    public int TotalContextRecords { get; set; }
    public bool IsSufficientForPatterns { get; set; }
    public List<DailyDataCoverage> Coverage { get; set; } = new();
    public Dictionary<string, int> MoodDistribution { get; set; } = new();
    public Dictionary<string, int> JournalSentimentDistribution { get; set; } = new();
    public Dictionary<string, int> EmotionIndicatorCounts { get; set; } = new();
    public CategoryScoresDto? LatestAssessmentDomainSummary { get; set; }
    public string? LatestAssessmentPattern { get; set; }
    public Dictionary<string, int> ActivityCompletionCounts { get; set; } = new();
    public List<WellbeingObservation> Observations { get; set; } = new();
    public List<EvidenceRecordItem> EvidenceRecords { get; set; } = new();
    public List<string> MissingSources { get; set; } = new();
}

public class ParentSafeWellbeingEvidenceDto
{
    public int ChildProfileId { get; set; }
    public DateOnly ReportingDate { get; set; }
    public DateOnly ContextStartDate { get; set; }
    public DateOnly ContextEndDate { get; set; }
    public bool IsSufficientForPatterns { get; set; }
    public List<DailyDataCoverage> Coverage { get; set; } = new();
    public Dictionary<string, int> MoodDistribution { get; set; } = new();
    public Dictionary<string, int> JournalSentimentDistribution { get; set; } = new();
    public Dictionary<string, int> EmotionIndicatorCounts { get; set; } = new();
    public CategoryScoresDto? LatestAssessmentDomainSummary { get; set; }
    public string? LatestAssessmentPattern { get; set; }
    public Dictionary<string, int> ActivityCompletionCounts { get; set; } = new();
    public List<WellbeingObservation> Observations { get; set; } = new();
    public List<EvidenceRecordItem> EvidenceRecords { get; set; } = new();
    public List<string> MissingSources { get; set; } = new();
}
