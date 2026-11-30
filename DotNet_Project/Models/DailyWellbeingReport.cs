namespace DotNet_Project.Models;

public class DailyWellbeingReport
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public DateOnly ReportDate { get; set; }
    public string ChildReportJson { get; set; } = string.Empty;
    public string ParentSummaryJson { get; set; } = string.Empty;
    public string EvidenceSnapshotJson { get; set; } = string.Empty;
    public string DataCoverageJson { get; set; } = string.Empty;
    public string GenerationStatus { get; set; } = string.Empty;
    public DateTime? GeneratedAt { get; set; }
    public DateTime LastAttemptedAt { get; set; } = DateTime.UtcNow;
    public string PromptVersion { get; set; } = "v1";
    public string ModelName { get; set; } = string.Empty;
    public string? ErrorCode { get; set; }

    public ChildProfile ChildProfile { get; set; } = null!;
}
