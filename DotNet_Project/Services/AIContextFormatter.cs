using System.Text;
using DotNet_Project.DTOs;
using DotNet_Project.Models;

namespace DotNet_Project.Services;

public interface IAIContextFormatter
{
    string FormatChildContext(ChildContextDto? context, int maxLength = 1500);
    string FormatParentContext(ParentContextDto? context, int maxLength = 1500);
    string FormatMemoryAndFeedback(List<AIMemoryItem> memories, ActionPlanFeedbackSummary? feedback, int maxLength = 700) => string.Empty;
}

public class AIContextFormatter : IAIContextFormatter
{
    public const int DefaultMaxLength = 1500;

    public string FormatChildContext(ChildContextDto? context, int maxLength = DefaultMaxLength)
    {
        if (context is null) return string.Empty;
        var cap = Math.Clamp(maxLength, 200, 4000);

        var sb = new StringBuilder();
        sb.AppendLine("[WELLBEING EVIDENCE - AGGREGATED]");
        sb.AppendLine($"Date (IST): {context.ReportingDate:yyyy-MM-dd} | Window: {context.ContextStartDate:yyyy-MM-dd} to {context.ContextEndDate:yyyy-MM-dd}");
        sb.AppendLine($"Child: {Sanitize(context.ChildFirstName, 40)} (Age {context.Age}, {Sanitize(context.GradeOrAgeGroup, 30)})");

        if (context.RecentMoodCounts.Count > 0)
        {
            var moods = string.Join(", ", context.RecentMoodCounts.Select(kv => $"{Sanitize(kv.Key, 20)}: {kv.Value}"));
            sb.AppendLine($"Recent moods: {moods}");
        }

        if (context.ActivityCompletionCounts.Count > 0)
        {
            var activities = string.Join(", ", context.ActivityCompletionCounts.Select(kv => $"{Sanitize(kv.Key, 30)}: {kv.Value}"));
            sb.AppendLine($"Completed activities: {activities}");
        }

        foreach (var obs in context.RecentObservations.Take(4))
        {
            sb.AppendLine($"- {Sanitize(obs, 140)}");
        }

        sb.AppendLine("[DATA LIMITATIONS]");
        if (!context.IsSufficientForPatterns)
        {
            sb.AppendLine($"Insufficient data (<{WellbeingEvidenceService.MinimumRecordsForPatterns} records) - do not infer patterns.");
        }
        if (context.MissingSources.Count > 0)
        {
            sb.AppendLine($"Missing recent sources: {string.Join(", ", context.MissingSources.Select(s => Sanitize(s, 25)))}");
        }
        if (context.IsSufficientForPatterns && context.MissingSources.Count == 0)
        {
            sb.AppendLine("All core wellbeing sources have recent entries.");
        }

        if (!string.IsNullOrWhiteSpace(context.LatestChildDailyReflectionSummary))
        {
            sb.AppendLine("[PRIOR AI SUMMARY - NON-CLINICAL]");
            sb.AppendLine($"Daily reflection ({context.LatestChildDailyReportDate:yyyy-MM-dd}): {Sanitize(context.LatestChildDailyReflectionSummary, 320)}");
            if (context.RecentStrengthsHighlighted.Count > 0)
            {
                var strengths = string.Join("; ", context.RecentStrengthsHighlighted.Take(3).Select(s => Sanitize(s, 80)));
                sb.AppendLine($"Strengths noted: {strengths}");
            }
        }

        return Truncate(sb.ToString().TrimEnd(), cap);
    }

    public string FormatParentContext(ParentContextDto? context, int maxLength = DefaultMaxLength)
    {
        if (context is null) return string.Empty;
        var cap = Math.Clamp(maxLength, 200, 4000);
        var ev = context.ParentSafeEvidence;

        var sb = new StringBuilder();
        sb.AppendLine("[WELLBEING EVIDENCE - AGGREGATED]");
        sb.AppendLine($"Date (IST): {context.ReportingDate:yyyy-MM-dd} | Window: {ev.ContextStartDate:yyyy-MM-dd} to {ev.ContextEndDate:yyyy-MM-dd}");
        sb.AppendLine($"Selected child: {Sanitize(context.ChildName, 50)} (Age {context.Age})");

        if (ev.MoodDistribution.Count > 0)
        {
            var moods = string.Join(", ", ev.MoodDistribution.Select(kv => $"{Sanitize(kv.Key, 20)}: {kv.Value}"));
            sb.AppendLine($"Mood trends: {moods}");
        }

        if (ev.JournalSentimentDistribution.Count > 0)
        {
            var sentiments = string.Join(", ", ev.JournalSentimentDistribution.Select(kv => $"{Sanitize(kv.Key, 20)}: {kv.Value}"));
            sb.AppendLine($"Journal sentiment trends (no raw text): {sentiments}");
        }

        if (!string.IsNullOrWhiteSpace(ev.LatestAssessmentPattern))
        {
            sb.AppendLine($"Latest assessment pattern: {Sanitize(ev.LatestAssessmentPattern, 30)}");
        }

        if (ev.ActivityCompletionCounts.Count > 0)
        {
            var activities = string.Join(", ", ev.ActivityCompletionCounts.Select(kv => $"{Sanitize(kv.Key, 30)}: {kv.Value}"));
            sb.AppendLine($"Completed activities: {activities}");
        }

        foreach (var obs in ev.Observations.Take(4))
        {
            sb.AppendLine($"- {Sanitize(obs.Fact, 140)}");
        }

        sb.AppendLine("[DATA LIMITATIONS]");
        if (!ev.IsSufficientForPatterns)
        {
            sb.AppendLine($"Insufficient data (<{WellbeingEvidenceService.MinimumRecordsForPatterns} records) - do not infer patterns.");
        }
        if (context.DataLimitations.Count > 0)
        {
            foreach (var lim in context.DataLimitations.Take(3))
            {
                sb.AppendLine($"- {Sanitize(lim, 140)}");
            }
        }
        else if (ev.IsSufficientForPatterns)
        {
            sb.AppendLine("No major data gaps in the 7-day window.");
        }

        if (!string.IsNullOrWhiteSpace(context.LatestParentDailySummary) ||
            !string.IsNullOrWhiteSpace(context.LatestWeeklyInsightSummary) ||
            context.SuggestedEngagementAreas.Count > 0)
        {
            sb.AppendLine("[PRIOR AI SUMMARY - NON-CLINICAL]");
            if (!string.IsNullOrWhiteSpace(context.LatestParentDailySummary))
            {
                sb.AppendLine($"Daily summary ({context.LatestParentDailyReportDate:yyyy-MM-dd}): {Sanitize(context.LatestParentDailySummary, 280)}");
            }
            if (!string.IsNullOrWhiteSpace(context.LatestWeeklyInsightSummary))
            {
                sb.AppendLine($"Weekly insight (week of {context.LatestWeeklyInsightWeekStart:yyyy-MM-dd}): {Sanitize(context.LatestWeeklyInsightSummary, 280)}");
            }
            if (context.SuggestedEngagementAreas.Count > 0)
            {
                var areas = string.Join("; ", context.SuggestedEngagementAreas.Take(3).Select(a => Sanitize(a, 100)));
                sb.AppendLine($"Supportive engagement ideas: {areas}");
            }
        }

        return Truncate(sb.ToString().TrimEnd(), cap);
    }

    public string FormatMemoryAndFeedback(List<AIMemoryItem> memories, ActionPlanFeedbackSummary? feedback, int maxLength = 700)
    {
        if ((memories is null || memories.Count == 0) && feedback is null) return string.Empty;
        var cap = Math.Clamp(maxLength, 150, 2000);
        var sb = new StringBuilder();

        if (memories is { Count: > 0 })
        {
            sb.AppendLine("[LONG-TERM MEMORY - CONTEXTUAL]");
            foreach (var m in memories.Take(6))
            {
                var tag = m.Confidence == AIMemoryConfidence.Confirmed ? "confirmed" : "inferred";
                sb.AppendLine($"- ({Sanitize(m.Category, 25)}, {tag}) {Sanitize(m.Value, 120)}");
            }
        }

        if (feedback is not null &&
            (feedback.HelpfulCategories.Count > 0 || feedback.UnhelpfulOrSkippedCategories.Count > 0 || feedback.RecentAssignedTitles.Count > 0))
        {
            sb.AppendLine("[ACTIVITY FEEDBACK SIGNALS]");
            if (feedback.HelpfulCategories.Count > 0)
            {
                sb.AppendLine($"Helpful categories: {string.Join(", ", feedback.HelpfulCategories.Select(c => Sanitize(c, 30)))}");
            }
            if (feedback.UnhelpfulOrSkippedCategories.Count > 0)
            {
                sb.AppendLine($"Less helpful or skipped categories (offer alternatives, never shame): {string.Join(", ", feedback.UnhelpfulOrSkippedCategories.Select(c => Sanitize(c, 30)))}");
            }
            if (feedback.RecentAssignedTitles.Count > 0)
            {
                sb.AppendLine($"Already assigned activities (avoid repeating): {string.Join(", ", feedback.RecentAssignedTitles.Take(5).Select(t => Sanitize(t, 40)))}");
            }
        }

        return Truncate(sb.ToString().TrimEnd(), cap);
    }

    private static string Sanitize(string? value, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var cleaned = value
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Replace("[", "(")
            .Replace("]", ")")
            .Trim();
        return cleaned.Length <= maxChars ? cleaned : cleaned[..maxChars].TrimEnd() + "...";
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength) return value;
        return value[..(maxLength - 3)].TrimEnd() + "...";
    }
}
