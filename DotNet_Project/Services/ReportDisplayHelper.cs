using DotNet_Project.DTOs;

namespace DotNet_Project.Services;

/// <summary>
/// Shared UI presentation helpers for parent-facing wellbeing reports.
/// Maps internal schema names, mood categories, and evidence strength to
/// consistent, non-clinical, accessible labels and semantic styles.
/// </summary>
public static class ReportDisplayHelper
{
    public static string GetCoverageSourceLabel(string sourceName) => sourceName switch
    {
        "MoodEntries" => "Mood check-ins",
        "JournalEntries" => "Journal entries",
        "Assessments" => "Assessments completed",
        "ExerciseSessions" => "Relaxation sessions",
        "AIReports" => "Wellbeing reports",
        "ChatMessages" => "Buddy conversations",
        _ => sourceName
    };

    public static (string BadgeClass, string IconClass, string CategoryLabel) GetMoodPresentation(string mood)
    {
        var normalized = mood?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized switch
        {
            "great" or "good" => ("bg-success-subtle text-success-emphasis border border-success-subtle", "bi-emoji-smile", "Positive"),
            "okay" => ("bg-light text-dark border", "bi-emoji-neutral", "Neutral"),
            "low" or "worried" => ("bg-warning-subtle text-warning-emphasis border border-warning-subtle", "bi-cloud-sun", "Gentle attention"),
            _ => ("bg-light text-secondary border", "bi-dot", "Recorded")
        };
    }

    public static (string BadgeClass, string Label) GetEvidenceStrengthBadge(EvidenceStrength strength) => strength switch
    {
        EvidenceStrength.Insufficient => ("bg-light text-secondary border", "Insufficient evidence"),
        EvidenceStrength.Limited => ("bg-warning-subtle text-warning-emphasis border border-warning-subtle", "Limited evidence"),
        EvidenceStrength.Moderate => ("bg-info-subtle text-info-emphasis border border-info-subtle", "Moderate evidence"),
        EvidenceStrength.Strong => ("bg-success-subtle text-success-emphasis border border-success-subtle", "Strong evidence"),
        _ => ("bg-light text-secondary border", "Recorded")
    };

    public static string FormatEvidenceDate(string dateStr) =>
        DateOnly.TryParse(dateStr, out var d) ? d.ToString("MMM dd, yyyy") : dateStr;

    public static string TruncateOnWordBoundary(string? text, int maxLength = 110)
    {
        if (string.IsNullOrWhiteSpace(text)) return "No summary available.";
        var trimmed = text.Trim();
        if (trimmed.Length <= maxLength) return trimmed;

        var slice = trimmed[..maxLength];
        var lastSpace = slice.LastIndexOf(' ');
        if (lastSpace > maxLength / 2)
        {
            slice = slice[..lastSpace];
        }
        return slice.TrimEnd('.', ',', ';', ':', ' ') + "…";
    }

    public static string FormatBulletText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return text.Trim().TrimStart('-', '•', '*', ' ').Trim();
    }
}
