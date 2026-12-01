using DotNet_Project.DTOs;
using DotNet_Project.Services;

namespace DotNet_Project.ViewModels;

public class ChildDailyInsightsViewModel
{
    public string ChildName { get; set; } = string.Empty;
    public DateOnly ReportDate { get; set; }
    public DateOnly ContextStartDate { get; set; }
    public DateOnly ContextEndDate { get; set; }
    public ChildProfileReportSummary ProfileSummary { get; set; } = new();
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public ChildDailyReportDto? Report { get; set; }
    public WellbeingDataCoverage DataCoverage { get; set; } = new();
    public Dictionary<string, int> MoodCounts { get; set; } = new();
    public List<EvidenceRecordItem> MoodTimeline { get; set; } = new();
    public List<ReportFinding> Findings { get; set; } = new();
    public List<string> SmallWins { get; set; } = new();
    public List<ChildActivitySuggestion> HelpfulActivities { get; set; } = new();
    public List<string> EmotionThemes { get; set; } = new();
    public List<ChildDailyReportHistoryItem> History { get; set; } = new();
    public string? StatusMessage { get; set; }
}

public class ParentDailySummaryViewModel
{
    public int ChildProfileId { get; set; }
    public string ChildName { get; set; } = string.Empty;
    public DateOnly ReportDate { get; set; }
    public DateOnly ContextStartDate { get; set; }
    public DateOnly ContextEndDate { get; set; }
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public ParentDailySummaryDto? Summary { get; set; }
    public List<string> PositiveIndicators { get; set; } = new();
    public Dictionary<string, int> MoodCounts { get; set; } = new();
    public Dictionary<string, int> RelaxationCounts { get; set; } = new();
    public List<ReportFinding> Findings { get; set; } = new();
    public List<DailyDataCoverage> DataCoverage { get; set; } = new();
    public List<ParentDailySummaryHistoryItem> History { get; set; } = new();
    public string? StatusMessage { get; set; }
}
