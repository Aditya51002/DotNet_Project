using DotNet_Project.DTOs;

namespace DotNet_Project.Services;

public sealed class ChildActivitySuggestion
{
    public string Title { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public string Url { get; init; } = "/Child/Relaxation";
    public string IconClass { get; init; } = "bi-wind";
}

/// <summary>
/// Builds age-appropriate, effort-focused small wins and optional evidence-linked
/// activity suggestions for the child-facing wellbeing insights page.
/// </summary>
public static class ChildWellbeingInsightsBuilder
{
    public static List<string> BuildSmallWins(WellbeingReportData data)
    {
        var wins = new List<string>();

        if (data.DataCoverage.MoodCheckIns > 0)
        {
            wins.Add($"You checked in with your feelings {data.DataCoverage.MoodCheckIns} time(s) during this 7-day window.");
        }

        if (data.DataCoverage.JournalEntries > 0)
        {
            wins.Add($"You took time to write {data.DataCoverage.JournalEntries} journal reflection(s). Taking a moment to reflect is a helpful habit.");
        }

        if (data.DataCoverage.RelaxationSessions > 0)
        {
            wins.Add($"You tried {data.DataCoverage.RelaxationSessions} optional relaxation activity(ies) to give yourself a calm break.");
        }

        if (data.DataCoverage.Assessments > 0)
        {
            wins.Add($"You completed {data.DataCoverage.Assessments} wellbeing check-in questionnaire(s).");
        }

        if (wins.Count == 0)
        {
            wins.Add("You visited your wellbeing space today. Showing up whenever you feel ready is enough.");
        }

        return wins;
    }

    public static List<ChildActivitySuggestion> BuildHelpfulActivities(WellbeingReportData data)
    {
        var list = new List<ChildActivitySuggestion>();

        var hasWorriedOrLow = data.Mood.CategoryCounts.ContainsKey("Worried") ||
                              data.Mood.CategoryCounts.ContainsKey("Low");

        if (hasWorriedOrLow)
        {
            list.Add(new ChildActivitySuggestion
            {
                Title = "Box Breathing (Optional)",
                Reason = "You recorded some worried or low moments recently. A slow 2-minute breathing break can be a gentle pause—only if you want to try it.",
                Url = "/Child/Breathing",
                IconClass = "bi-wind"
            });
            list.Add(new ChildActivitySuggestion
            {
                Title = "Chat with MindCare Buddy",
                Reason = "If you want to talk through anything on your mind, MindCare Buddy is here to listen, or you can talk with a trusted adult.",
                Url = "/Child/Buddy",
                IconClass = "bi-chat-heart"
            });
        }

        if (data.DataCoverage.JournalEntries == 0)
        {
            list.Add(new ChildActivitySuggestion
            {
                Title = "Write a Quick Journal Reflection",
                Reason = "You haven't logged a journal entry in this window yet. Sharing one good or tricky moment is always optional.",
                Url = "/Child/Journal",
                IconClass = "bi-journal-text"
            });
        }
        else
        {
            list.Add(new ChildActivitySuggestion
            {
                Title = "5-4-3-2-1 Grounding",
                Reason = "Since you've been reflecting in your journal, a short grounding activity can help you notice calm things around you.",
                Url = "/Child/Grounding",
                IconClass = "bi-compass"
            });
        }

        if (list.Count < 3)
        {
            list.Add(new ChildActivitySuggestion
            {
                Title = "Positive Affirmations",
                Reason = "Read a few kind reminders whenever you'd like a gentle boost.",
                Url = "/Child/Affirmations",
                IconClass = "bi-stars"
            });
        }

        return list.Take(4).ToList();
    }
}
