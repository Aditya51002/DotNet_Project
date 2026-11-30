using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services;

public interface IAIContextService
{
    Task<ChildContextDto?> BuildChildContextAsync(
        int childProfileId,
        CancellationToken cancellationToken = default);

    Task<ParentContextDto?> BuildParentContextAsync(
        string parentUserId,
        int childProfileId,
        CancellationToken cancellationToken = default);
}

public class AIContextService(
    ApplicationDbContext db,
    IWellbeingEvidenceService evidenceService) : IAIContextService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<ChildContextDto?> BuildChildContextAsync(
        int childProfileId,
        CancellationToken cancellationToken = default)
    {
        var child = await db.ChildProfiles
            .AsNoTracking()
            .Where(c => c.Id == childProfileId)
            .Select(c => new { c.Id, c.ChildName, c.DateOfBirth, c.GradeOrAgeGroup })
            .FirstOrDefaultAsync(cancellationToken);

        if (child is null) return null;

        var evidence = await evidenceService.BuildEvidenceSnapshotAsync(childProfileId, cancellationToken: cancellationToken);
        if (evidence is null) return null;

        var age = CalculateAge(child.DateOfBirth);
        var firstName = ExtractFirstName(child.ChildName);
        var grade = string.IsNullOrWhiteSpace(child.GradeOrAgeGroup) ? $"Age {age}" : child.GradeOrAgeGroup;

        var latestDaily = await db.DailyWellbeingReports
            .AsNoTracking()
            .Where(r => r.ChildProfileId == childProfileId &&
                        r.ReportDate >= evidence.ContextStartDate &&
                        !string.IsNullOrEmpty(r.ChildReportJson))
            .OrderByDescending(r => r.ReportDate)
            .Select(r => new { r.ReportDate, r.ChildReportJson })
            .FirstOrDefaultAsync(cancellationToken);

        ChildDailyReportDto? parsedChildDaily = null;
        if (latestDaily is not null)
        {
            parsedChildDaily = DeserializeSafe<ChildDailyReportDto>(latestDaily.ChildReportJson);
        }

        return new ChildContextDto
        {
            ChildProfileId = child.Id,
            ChildFirstName = firstName,
            Age = age,
            GradeOrAgeGroup = grade,
            ReportingDate = evidence.ReportingDate,
            ContextStartDate = evidence.ContextStartDate,
            ContextEndDate = evidence.ContextEndDate,
            TotalContextRecords = evidence.TotalContextRecords,
            IsSufficientForPatterns = evidence.IsSufficientForPatterns,
            RecentMoodCounts = new Dictionary<string, int>(evidence.MoodDistribution),
            ActivityCompletionCounts = new Dictionary<string, int>(evidence.ActivityCompletionCounts),
            RecentObservations = evidence.Observations.Select(o => o.Fact).ToList(),
            LatestChildDailyReflectionSummary = parsedChildDaily?.ReflectionSummary,
            LatestChildDailyReportDate = parsedChildDaily is not null ? latestDaily!.ReportDate : null,
            RecentStrengthsHighlighted = parsedChildDaily?.StrengthsHighlighted.Take(3).ToList() ?? new(),
            MissingSources = evidence.MissingSources.ToList()
        };
    }

    public async Task<ParentContextDto?> BuildParentContextAsync(
        string parentUserId,
        int childProfileId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(parentUserId)) return null;

        var child = await db.ChildProfiles
            .AsNoTracking()
            .Where(c => c.Id == childProfileId && c.ParentUserId == parentUserId)
            .Select(c => new { c.Id, c.ChildName, c.DateOfBirth })
            .FirstOrDefaultAsync(cancellationToken);

        if (child is null) return null;

        var parentSafeEvidence = await evidenceService.BuildParentSafeEvidenceAsync(
            parentUserId, childProfileId, cancellationToken: cancellationToken);
        if (parentSafeEvidence is null) return null;

        var latestDaily = await db.DailyWellbeingReports
            .AsNoTracking()
            .Where(r => r.ChildProfileId == childProfileId &&
                        r.ReportDate >= parentSafeEvidence.ContextStartDate &&
                        !string.IsNullOrEmpty(r.ParentSummaryJson))
            .OrderByDescending(r => r.ReportDate)
            .Select(r => new { r.ReportDate, r.ParentSummaryJson })
            .FirstOrDefaultAsync(cancellationToken);

        var parsedDaily = latestDaily is not null
            ? DeserializeSafe<ParentDailySummaryDto>(latestDaily.ParentSummaryJson)
            : null;

        var latestWeekly = await db.WeeklyInsights
            .AsNoTracking()
            .Where(w => w.ChildProfileId == childProfileId)
            .OrderByDescending(w => w.WeekStartDate)
            .Select(w => new { w.WeekStartDate, w.Summary, w.AreasForSupportJson, w.DataLimitationsJson })
            .FirstOrDefaultAsync(cancellationToken);

        var engagementAreas = new List<string>();
        if (parsedDaily?.PracticalSupportIdeas is { Count: > 0 })
        {
            engagementAreas.AddRange(parsedDaily.PracticalSupportIdeas.Take(3));
        }
        if (latestWeekly is not null && engagementAreas.Count < 3)
        {
            var weeklyAreas = DeserializeSafe<List<string>>(latestWeekly.AreasForSupportJson);
            if (weeklyAreas is not null)
            {
                foreach (var area in weeklyAreas)
                {
                    if (engagementAreas.Count >= 3) break;
                    if (!string.IsNullOrWhiteSpace(area) && !engagementAreas.Contains(area))
                    {
                        engagementAreas.Add(area);
                    }
                }
            }
        }

        var limitations = new List<string>();
        if (!parentSafeEvidence.IsSufficientForPatterns)
        {
            limitations.Add($"Insufficient data (<{WellbeingEvidenceService.MinimumRecordsForPatterns} records) in the 7-day window.");
        }
        if (parentSafeEvidence.MissingSources.Count > 0)
        {
            limitations.Add($"No recent records for: {string.Join(", ", parentSafeEvidence.MissingSources)}.");
        }
        if (parsedDaily?.DataLimitations is { Count: > 0 })
        {
            foreach (var lim in parsedDaily.DataLimitations.Take(2))
            {
                if (!string.IsNullOrWhiteSpace(lim) && !limitations.Contains(lim))
                {
                    limitations.Add(lim);
                }
            }
        }

        return new ParentContextDto
        {
            ChildProfileId = child.Id,
            ChildName = child.ChildName,
            Age = CalculateAge(child.DateOfBirth),
            ReportingDate = parentSafeEvidence.ReportingDate,
            ParentSafeEvidence = parentSafeEvidence,
            LatestParentDailySummary = parsedDaily?.Summary,
            LatestParentDailyReportDate = parsedDaily is not null ? latestDaily!.ReportDate : null,
            LatestWeeklyInsightSummary = latestWeekly?.Summary,
            LatestWeeklyInsightWeekStart = latestWeekly?.WeekStartDate,
            SuggestedEngagementAreas = engagementAreas,
            DataLimitations = limitations
        };
    }

    private static string ExtractFirstName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return "Friend";
        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : "Friend";
    }

    private static int CalculateAge(DateOnly dob)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var age = today.Year - dob.Year;
        if (dob > today.AddYears(-age)) age--;
        return Math.Max(0, age);
    }

    private static T? DeserializeSafe<T>(string json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
