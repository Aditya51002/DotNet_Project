namespace DotNet_Project.DTOs;

public static class DailyReportStatuses
{
    public const string Completed = "Completed";
    public const string PartialFallback = "PartialFallback";
    public const string Fallback = "Fallback";
    public const string InsufficientData = "InsufficientData";
    public const string Stale = "Stale";
    public const string Generating = "Generating";
    public const string Failed = "Failed";
}

public class SharedWellbeingAnalysisDto
{
    public List<string> KeyObservations { get; set; } = new();
    public List<string> PositiveSignals { get; set; } = new();
    public List<string> GentleAttentionAreas { get; set; } = new();
    public List<string> DataLimitations { get; set; } = new();
    public string OverallTone { get; set; } = "Steady";
}

public class ChildDailyReportDto
{
    public string Greeting { get; set; } = string.Empty;
    public string ReflectionSummary { get; set; } = string.Empty;
    public List<string> StrengthsHighlighted { get; set; } = new();
    public List<string> SuggestedNextSteps { get; set; } = new();
    public string EncouragingClosing { get; set; } = string.Empty;
    public bool IsFallback { get; set; }
}

public class ParentDailySummaryDto
{
    public string Summary { get; set; } = string.Empty;
    public List<string> ObservedPatterns { get; set; } = new();
    public List<string> AreasForSupport { get; set; } = new();
    public List<string> PracticalSupportIdeas { get; set; } = new();
    public List<string> DataLimitations { get; set; } = new();
    public string ConfidenceLevel { get; set; } = "Low";
    public bool IsFallback { get; set; }
    public List<ReportFinding> Findings { get; set; } = new();
}

public class DailyWellbeingReportResult
{
    public int ReportId { get; set; }
    public int ChildProfileId { get; set; }
    public DateOnly ReportDate { get; set; }
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public DateTime LastAttemptedAt { get; set; }
    public string PromptVersion { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string? ErrorCode { get; set; }
    public ChildDailyReportDto? ChildReport { get; set; }
    public ParentDailySummaryDto? ParentSummary { get; set; }
    public WellbeingEvidenceSnapshot? EvidenceSnapshot { get; set; }
    public List<DailyDataCoverage> DataCoverage { get; set; } = new();
    public bool CooldownActive { get; set; }
    public int CooldownRemainingSeconds { get; set; }
}

public class ChildDailyReportHistoryItem
{
    public DateOnly ReportDate { get; set; }
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public ChildDailyReportDto? Report { get; set; }
}

public class ParentDailySummaryHistoryItem
{
    public DateOnly ReportDate { get; set; }
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public ParentDailySummaryDto? Summary { get; set; }
}
