using DotNet_Project.DTOs;

namespace DotNet_Project.ViewModels;

public class ChildDailyInsightsViewModel
{
    public string ChildName { get; set; } = string.Empty;
    public DateOnly ReportDate { get; set; }
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public ChildDailyReportDto? Report { get; set; }
    public List<string> EmotionThemes { get; set; } = new();
    public List<ChildDailyReportHistoryItem> History { get; set; } = new();
    public string? StatusMessage { get; set; }
}

public class ParentDailySummaryViewModel
{
    public int ChildProfileId { get; set; }
    public string ChildName { get; set; } = string.Empty;
    public DateOnly ReportDate { get; set; }
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public ParentDailySummaryDto? Summary { get; set; }
    public List<string> PositiveIndicators { get; set; } = new();
    public List<DailyDataCoverage> DataCoverage { get; set; } = new();
    public List<ParentDailySummaryHistoryItem> History { get; set; } = new();
    public string? StatusMessage { get; set; }
}
