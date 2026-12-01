using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Services.Capabilities.Execution;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services.Capabilities.Handlers;

public sealed class NavigationOpenPageHandler : ICapabilityHandler
{
    public string CapabilityId => "navigation.open_page";

    private static readonly Dictionary<string, (string Route, string[] Roles, bool NeedsChildQuery)> ApprovedRoutes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["child_dashboard"] = ("/Child/Index", ["Child"], false),
            ["journal"] = ("/Child/Journal", ["Child"], false),
            ["mood"] = ("/Child/Mood", ["Child"], false),
            ["child_insights"] = ("/Child/Insights", ["Child"], false),
            ["relaxation"] = ("/Child/Relaxation", ["Child"], false),
            ["assessment"] = ("/Assessment/Index", ["Child"], false),
            ["parent_dashboard"] = ("/Parent/Index", ["Parent"], false),
            ["parent_weekly_insights"] = ("/Parent/WeeklyInsights", ["Parent"], true),
            ["parent_daily_summary"] = ("/Parent/DailyWellbeingSummary", ["Parent"], true),
            ["parent_report"] = ("/Parent/Report", ["Parent"], true),
            ["parent_assessment_history"] = ("/Parent/History", ["Parent"], true),
            ["parent_buddy"] = ("/Parent/Buddy", ["Parent"], false)
        };

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var page = CapabilityHandlerHelpers.GetString(request.Parameters, "routeKey") ?? string.Empty;
        if (!ApprovedRoutes.TryGetValue(page, out var routeInfo))
        {
            return Task.FromResult(new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
                Status = CapabilityExecutionStatus.ValidationFailed,
                SpokenSummary = "That page is not an approved MindCare destination.",
                Error = new CapabilityExecutionError { Code = "INVALID_ROUTE", Message = "Unapproved navigation target." }
            });
        }

        if (!routeInfo.Roles.Contains(context.Role, StringComparer.OrdinalIgnoreCase))
        {
            return Task.FromResult(new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
                Status = CapabilityExecutionStatus.Rejected,
                SpokenSummary = "You don't have access to that page.",
                Error = new CapabilityExecutionError { Code = "ROLE_DENIED", Message = "Role cannot navigate to target page." }
            });
        }

        var finalRoute = routeInfo.Route;
        if (routeInfo.NeedsChildQuery)
        {
            var childId = context.ChildProfileId ?? CapabilityHandlerHelpers.GetInt(request.Parameters, "childProfileId");
            if (childId.HasValue && childId.Value > 0)
            {
                finalRoute = $"{routeInfo.Route}?childId={childId.Value}";
            }
            else if (string.Equals(page, "parent_weekly_insights", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(page, "parent_daily_summary", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new CapabilityExecutionResult
                {
                    CapabilityId = CapabilityId,
                    CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
                    Status = CapabilityExecutionStatus.ValidationFailed,
                    SpokenSummary = "Which child's page would you like me to open?",
                    Error = new CapabilityExecutionError { Code = "CHILD_REQUIRED", Message = "ChildProfileId is required for this parent page." }
                });
            }
        }

        return Task.FromResult(new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"Opening {page.Replace('_', ' ')} for you.",
            Data = new Dictionary<string, object?>
            {
                ["route"] = finalRoute,
                ["page"] = page,
                ["childProfileId"] = context.ChildProfileId
            }
        });
    }
}

public sealed class FixedNavigationHandler(string capabilityId, string route, string label) : ICapabilityHandler
{
    public string CapabilityId => capabilityId;

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"Opening {label}.",
            Data = new Dictionary<string, object?> { ["route"] = route }
        });
}

public sealed class ActivityRecommendHandler(
    IActionPlanSuggestionService suggestionService) : ICapabilityHandler
{
    public string CapabilityId => "activity.recommend";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (!context.ChildProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var suggestions = await suggestionService.GetPendingSuggestionsAsync(
            context.UserId, context.ChildProfileId.Value, cancellationToken);

        if (suggestions.Count == 0)
        {
            suggestions = await suggestionService.GenerateSuggestionsAsync(
                context.UserId, context.ChildProfileId.Value, cancellationToken);
        }

        var items = suggestions.Take(3).Select(s => new
        {
            title = s.SuggestedTitle,
            description = s.SuggestedDescription,
            category = s.Category,
            status = s.Status
        }).ToList();

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = items.Count > 0
                ? $"I found {items.Count} supportive activity suggestion(s) for your child."
                : "There are no new activity suggestions right now.",
            Data = new Dictionary<string, object?> { ["count"] = items.Count, ["suggestions"] = items }
        };
    }
}

public sealed class JournalGetEntriesHandler(
    IJournalService journalService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "journal.get_entries";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var limit = CapabilityHandlerHelpers.GetInt(request.Parameters, "limit") ?? 5;
        var history = await journalService.GetHistoryAsync(childProfileId.Value, 1, Math.Clamp(limit, 1, 20));
        var entries = history.Entries.Select(i => new
        {
            id = i.Id,
            entryDate = i.EntryDate,
            emotion = i.Emotion,
            createdAt = i.CreatedAt
        }).ToList();

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"You have {history.TotalCount} journal entry(ies) recorded.",
            Data = new Dictionary<string, object?>
            {
                ["totalCount"] = history.TotalCount,
                ["entries"] = entries
            }
        };
    }
}

public sealed class MoodGetTodayHandler(
    IMoodService moodService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "mood.get_today";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var today = await moodService.GetTodayEntriesAsync(childProfileId.Value);
        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = today.Entries.Count > 0
                ? $"You have {today.Entries.Count} mood check-in(s) today."
                : "You haven't logged a mood check-in yet today.",
            Data = new Dictionary<string, object?>
            {
                ["count"] = today.Entries.Count,
                ["entries"] = today.Entries.Select(e => new { id = e.Id, mood = e.Mood, createdAt = e.CreatedAt }).ToList()
            }
        };
    }
}

public sealed class AssessmentStartHandler : ICapabilityHandler
{
    public string CapabilityId => "assessment.start";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = "Opening your wellbeing check-in questionnaire. This is for reflection only, not a medical diagnosis.",
            Data = new Dictionary<string, object?>
            {
                ["route"] = "/Assessment/Index",
                ["questionCount"] = AssessmentQuestions.Definitions.Count
            }
        });
}

public sealed class AssessmentGetHistoryHandler(
    IAssessmentService assessmentService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "assessment.get_history";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = context.ChildProfileId
            ?? await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var childName = await db.ChildProfiles.AsNoTracking()
            .Where(c => c.Id == childProfileId.Value)
            .Select(c => c.ChildName)
            .FirstOrDefaultAsync(cancellationToken) ?? "your child";

        var limit = CapabilityHandlerHelpers.GetInt(request.Parameters, "limit") ?? 5;
        var history = await assessmentService.GetHistoryAsync(childProfileId.Value, 1, Math.Clamp(limit, 1, 20));
        var isParent = string.Equals(context.Role, "Parent", StringComparison.OrdinalIgnoreCase);
        var resultState = history.TotalCount > 0 ? "Success" : "NoData";
        var spoken = history.TotalCount > 0
            ? (isParent
                ? $"{childName} has {history.TotalCount} completed wellbeing assessment(s). The most recent was on {history.Assessments[0].AssessmentDate:yyyy-MM-dd}."
                : $"You have completed {history.TotalCount} wellbeing check-in(s).")
            : (isParent
                ? $"No completed wellbeing assessments were found for {childName} yet."
                : "You haven't completed any wellbeing check-ins yet.");

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = spoken,
            Data = new Dictionary<string, object?>
            {
                ["resultState"] = resultState,
                ["childProfileId"] = childProfileId.Value,
                ["childName"] = childName,
                ["routeKey"] = isParent ? "parent_assessment_history" : "assessment",
                ["retrievedAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["totalCount"] = history.TotalCount,
                ["items"] = history.Assessments.Select(i => new { id = i.Id, assessmentDate = i.AssessmentDate, status = i.Status, createdAt = i.CreatedAt }).ToList()
            }
        };
    }
}

public sealed class InsightsGetChildSummaryHandler(
    IWellbeingReportDataService reportDataService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "insights.get_child_summary";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var endDate = ReportingTimeZone.GetToday();
        var period = new ReportingPeriod
        {
            StartDate = endDate.AddDays(-6),
            EndDate = endDate,
            PeriodKind = "Rolling7Days"
        };
        var data = await reportDataService.GetReportDataAsync(childProfileId.Value, period, cancellationToken);
        var wins = data is null ? [] : ChildWellbeingInsightsBuilder.BuildSmallWins(data);

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = wins.Count > 0 ? wins[0] : "Keep checking in at your own pace—every small step counts.",
            Data = new Dictionary<string, object?>
            {
                ["windowDays"] = 7,
                ["smallWins"] = wins,
                ["moodCheckIns"] = data?.DataCoverage.MoodCheckIns ?? 0,
                ["journalEntries"] = data?.DataCoverage.JournalEntries ?? 0
            }
        };
    }
}

public sealed class InsightsGetWeeklyHandler(IWeeklyInsightService weeklyInsightService) : ICapabilityHandler
{
    public string CapabilityId => "insights.get_weekly";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (!context.ChildProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var insight = await weeklyInsightService.GetOrGenerateWeeklyInsightAsync(
            context.UserId, context.ChildProfileId.Value);

        if (insight is null)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var mostCommonMood = insight.MoodCounts.Count > 0
            ? insight.MoodCounts.OrderByDescending(kv => kv.Value).First().Key
            : null;
        var resultState = insight.HasData ? "Success" : "NoData";

        var spoken = !insight.HasData
            ? $"I couldn't find a generated weekly report with wellbeing data for {insight.ChildName} between {insight.WeekStartDate:yyyy-MM-dd} and {insight.WeekEndDate:yyyy-MM-dd} yet."
            : $"I've retrieved {insight.ChildName}'s weekly insights ({insight.WeekStartDate:yyyy-MM-dd} to {insight.WeekEndDate:yyyy-MM-dd}): {insight.Summary}";

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = spoken,
            Data = new Dictionary<string, object?>
            {
                ["resultState"] = resultState,
                ["childProfileId"] = context.ChildProfileId.Value,
                ["childName"] = insight.ChildName,
                ["weekStartDate"] = insight.WeekStartDate.ToString("yyyy-MM-dd"),
                ["weekEndDate"] = insight.WeekEndDate.ToString("yyyy-MM-dd"),
                ["hasData"] = insight.HasData,
                ["hasSufficientData"] = insight.HasSufficientData,
                ["totalMoodCheckIns"] = insight.TotalMoodCheckIns,
                ["mostCommonMood"] = mostCommonMood,
                ["moodCounts"] = insight.MoodCounts,
                ["summary"] = insight.Summary,
                ["routeKey"] = "parent_weekly_insights",
                ["retrievedAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["source"] = "WeeklyInsightService"
            }
        };
    }
}

public sealed class InsightsGetDailySummaryHandler(IDailyWellbeingAnalysisService dailyService) : ICapabilityHandler
{
    public string CapabilityId => "insights.get_daily_summary";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (!context.ChildProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        DateOnly? reportDate = null;
        var rawDate = CapabilityHandlerHelpers.GetString(request.Parameters, "date");
        if (!string.IsNullOrWhiteSpace(rawDate))
        {
            if (!DateOnly.TryParse(rawDate, out var parsed))
            {
                return new CapabilityExecutionResult
                {
                    CapabilityId = CapabilityId,
                    CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
                    Status = CapabilityExecutionStatus.ValidationFailed,
                    SpokenSummary = "Please provide a valid date in YYYY-MM-DD format.",
                    Error = new CapabilityExecutionError { Code = "INVALID_DATE", Message = "Invalid date format." }
                };
            }
            reportDate = parsed;
        }

        var report = await dailyService.GetParentDailyReportAsync(
            context.UserId, context.ChildProfileId.Value, reportDate, cancellationToken: cancellationToken);

        var summaryText = report?.ParentSummary?.Summary;
        var hasSummary = !string.IsNullOrWhiteSpace(summaryText);
        var resultState = report is null ? "NotGenerated" : hasSummary ? "Success" : "NoData";

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = hasSummary
                ? $"Daily summary for {report!.ReportDate:yyyy-MM-dd}: {summaryText}"
                : "No daily wellbeing summary is available for that date yet.",
            Data = new Dictionary<string, object?>
            {
                ["resultState"] = resultState,
                ["childProfileId"] = context.ChildProfileId.Value,
                ["hasReport"] = report is not null,
                ["reportDate"] = report?.ReportDate.ToString("yyyy-MM-dd"),
                ["summary"] = summaryText,
                ["routeKey"] = "parent_daily_summary",
                ["retrievedAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["source"] = "DailyWellbeingAnalysisService"
            }
        };
    }
}

public sealed class MoodGetTrendsHandler(
    IWellbeingReportDataService reportDataService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "mood.get_trends";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = context.ChildProfileId
            ?? await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var endDate = ReportingTimeZone.GetToday();
        var period = new ReportingPeriod
        {
            StartDate = endDate.AddDays(-6),
            EndDate = endDate,
            PeriodKind = "Rolling7Days"
        };

        var data = string.Equals(context.Role, "Parent", StringComparison.OrdinalIgnoreCase)
            ? await reportDataService.GetParentReportDataAsync(context.UserId, childProfileId.Value, period, cancellationToken)
            : await reportDataService.GetReportDataAsync(childProfileId.Value, period, cancellationToken);

        if (data is null)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var moodCounts = data.Mood.CategoryCounts;
        var mostCommon = moodCounts.Count > 0
            ? moodCounts.OrderByDescending(kv => kv.Value).First()
            : default;
        var hasData = data.Mood.TotalCheckIns > 0;
        var childName = data.ChildProfile.ChildName;
        var summary = hasData
            ? $"{childName} recorded {data.Mood.TotalCheckIns} mood check-in(s) over the last 7 days, with {mostCommon.Key} ({mostCommon.Value}) being the most common."
            : $"No mood check-ins were recorded for {childName} over the last 7 days.";

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = summary,
            Data = new Dictionary<string, object?>
            {
                ["resultState"] = hasData ? "Success" : "NoData",
                ["childProfileId"] = childProfileId.Value,
                ["childName"] = childName,
                ["totalCheckIns"] = data.Mood.TotalCheckIns,
                ["mostCommonMood"] = hasData ? mostCommon.Key : null,
                ["moodCounts"] = moodCounts,
                ["routeKey"] = string.Equals(context.Role, "Parent", StringComparison.OrdinalIgnoreCase) ? "parent_weekly_insights" : "mood",
                ["retrievedAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["source"] = "WellbeingReportDataService"
            }
        };
    }
}

public sealed class ReportsGetLatestHandler(IWellbeingReportDataService reportDataService) : ICapabilityHandler
{
    public string CapabilityId => "reports.get_latest";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (!context.ChildProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var endDate = ReportingTimeZone.GetToday();
        var period = new ReportingPeriod
        {
            StartDate = endDate.AddDays(-6),
            EndDate = endDate,
            PeriodKind = "Rolling7Days"
        };
        var data = await reportDataService.GetParentReportDataAsync(
            context.UserId, context.ChildProfileId.Value, period, cancellationToken);

        if (data is null)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var mostCommonMood = data.Mood.CategoryCounts.Count > 0
            ? data.Mood.CategoryCounts.OrderByDescending(kv => kv.Value).First().Key
            : null;
        var hasAnyData = data.DataCoverage.MoodCheckIns > 0 || data.DataCoverage.Assessments > 0 || data.DataCoverage.RelaxationSessions > 0;
        var childName = data.ChildProfile.ChildName;

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = hasAnyData
                ? $"Rolling 7-day report for {childName}: {data.DataCoverage.MoodCheckIns} mood check-in(s) and {data.DataCoverage.Assessments} assessment(s)."
                : $"No recent wellbeing report data was found for {childName} in the last 7 days.",
            Data = new Dictionary<string, object?>
            {
                ["resultState"] = hasAnyData ? "Success" : "NoData",
                ["childProfileId"] = context.ChildProfileId.Value,
                ["childName"] = childName,
                ["windowDays"] = 7,
                ["moodCheckIns"] = data.DataCoverage.MoodCheckIns,
                ["mostCommonMood"] = mostCommonMood,
                ["moodCounts"] = data.Mood.CategoryCounts,
                ["journalEntriesCount"] = data.DataCoverage.JournalEntries,
                ["assessmentsCount"] = data.DataCoverage.Assessments,
                ["relaxationSessions"] = data.DataCoverage.RelaxationSessions,
                ["routeKey"] = "parent_report",
                ["retrievedAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["source"] = "WellbeingReportDataService"
            }
        };
    }
}

public sealed class ParentGetLinkedChildrenHandler(IParentActivityService parentActivityService) : ICapabilityHandler
{
    public string CapabilityId => "parent.get_linked_children";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var children = await parentActivityService.GetChildrenForParentAsync(context.UserId);
        var items = children.Select(c => new
        {
            childProfileId = c.Id,
            childName = c.ChildName,
            gradeOrAgeGroup = c.GradeOrAgeGroup
        }).ToList();

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"You have {items.Count} linked child profile(s).",
            Data = new Dictionary<string, object?> { ["count"] = items.Count, ["children"] = items }
        };
    }
}

public sealed class ParentGetChildSummaryHandler(IParentActivityService parentActivityService) : ICapabilityHandler
{
    public string CapabilityId => "parent.get_child_summary";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (!context.ChildProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var activity = await parentActivityService.GetDailyActivityAsync(
            context.UserId, context.ChildProfileId.Value, null);

        if (activity is null)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"{activity.ChildName} has {activity.MoodEntries.Count} mood check-in(s) today.",
            Data = new Dictionary<string, object?>
            {
                ["childProfileId"] = context.ChildProfileId.Value,
                ["childName"] = activity.ChildName,
                ["moodCount"] = activity.MoodEntries.Count,
                ["hasAssessment"] = activity.LatestAssessment is not null,
                ["journalSubmitted"] = activity.Journal is not null
            }
        };
    }
}

public sealed class ProfileGetCurrentHandler(ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "profile.get_current";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == context.UserId)
            .Select(u => new { u.Id, u.FullName })
            .FirstOrDefaultAsync(cancellationToken);

        if (user is null)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var childProfileId = context.ChildProfileId;
        if (!childProfileId.HasValue && string.Equals(context.Role, "Child", StringComparison.OrdinalIgnoreCase))
        {
            childProfileId = await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        }

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId ?? string.Empty,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"Signed in as {user.FullName} ({context.Role}).",
            Data = new Dictionary<string, object?>
            {
                ["userId"] = user.Id,
                ["fullName"] = user.FullName,
                ["role"] = context.Role,
                ["childProfileId"] = childProfileId
            }
        };
    }
}
