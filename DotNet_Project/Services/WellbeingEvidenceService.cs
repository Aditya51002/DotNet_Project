using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services;

public interface IWellbeingEvidenceService
{
    Task<WellbeingEvidenceSnapshot?> BuildEvidenceSnapshotAsync(
        int childProfileId,
        DateTime? utcNowOverride = null,
        CancellationToken cancellationToken = default);

    Task<ParentSafeWellbeingEvidenceDto?> BuildParentSafeEvidenceAsync(
        string parentUserId,
        int childProfileId,
        DateTime? utcNowOverride = null,
        CancellationToken cancellationToken = default);
}

public class WellbeingEvidenceService(
    ApplicationDbContext db,
    IWellbeingReportDataService? reportDataService = null) : IWellbeingEvidenceService
{
    public const int MinimumRecordsForPatterns = WellbeingReportDataService.MinimumRecordsForPatterns;

    public async Task<WellbeingEvidenceSnapshot?> BuildEvidenceSnapshotAsync(
        int childProfileId,
        DateTime? utcNowOverride = null,
        CancellationToken cancellationToken = default)
    {
        var todayIst = ReportingTimeZone.GetToday(utcNowOverride);
        var contextPeriod = ReportingPeriod.ForRollingSevenDays(todayIst);
        var dailyPeriod = ReportingPeriod.ForSingleDay(todayIst);

        var dataService = reportDataService ?? new WellbeingReportDataService(db);
        var contextData = await dataService.GetReportDataAsync(childProfileId, contextPeriod, cancellationToken);
        if (contextData is null) return null;

        var dailyData = await dataService.GetReportDataAsync(childProfileId, dailyPeriod, cancellationToken);
        var dailyMoodCount = dailyData?.DataCoverage.MoodCheckIns ?? 0;
        var dailyJournalCount = dailyData?.DataCoverage.JournalEntries ?? 0;
        var dailyAssessmentCount = dailyData?.DataCoverage.Assessments ?? 0;
        var dailyExerciseCount = dailyData?.DataCoverage.RelaxationSessions ?? 0;

        var cov = contextData.DataCoverage;
        var coverage = new List<DailyDataCoverage>
        {
            new() { SourceName = "MoodEntries", DailyCount = dailyMoodCount, ContextWindowCount = cov.MoodCheckIns, WindowStartDate = contextPeriod.StartDate, WindowEndDate = todayIst, LatestRecordUtc = cov.LatestMoodUtc, HasMissingData = cov.MoodCheckIns == 0 },
            new() { SourceName = "JournalEntries", DailyCount = dailyJournalCount, ContextWindowCount = cov.JournalEntries, WindowStartDate = contextPeriod.StartDate, WindowEndDate = todayIst, LatestRecordUtc = cov.LatestJournalUtc, HasMissingData = cov.JournalEntries == 0 },
            new() { SourceName = "Assessments", DailyCount = dailyAssessmentCount, ContextWindowCount = cov.Assessments, WindowStartDate = contextPeriod.StartDate, WindowEndDate = todayIst, LatestRecordUtc = cov.LatestAssessmentUtc, HasMissingData = cov.Assessments == 0 },
            new() { SourceName = "ExerciseSessions", DailyCount = dailyExerciseCount, ContextWindowCount = cov.RelaxationSessions, WindowStartDate = contextPeriod.StartDate, WindowEndDate = todayIst, LatestRecordUtc = cov.LatestRelaxationUtc, HasMissingData = cov.RelaxationSessions == 0 }
        };

        var observations = new List<WellbeingObservation>();
        if (cov.MoodCheckIns > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Mood",
                Fact = $"{cov.MoodCheckIns} mood check-in(s) recorded across the 7-day window ({dailyMoodCount} today).",
                RecordCount = cov.MoodCheckIns,
                IsPatternEligible = cov.MoodCheckIns >= MinimumRecordsForPatterns
            });
        }
        if (cov.JournalEntries > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Journal",
                Fact = $"{cov.JournalEntries} journal entry(ies) recorded across the 7-day window ({dailyJournalCount} today).",
                RecordCount = cov.JournalEntries,
                IsPatternEligible = cov.JournalEntries >= MinimumRecordsForPatterns
            });
        }
        if (cov.Assessments > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Assessment",
                Fact = $"{cov.Assessments} submitted assessment(s) in the 7-day window.",
                RecordCount = cov.Assessments,
                IsPatternEligible = cov.Assessments >= MinimumRecordsForPatterns
            });
        }
        if (cov.RelaxationSessions > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Relaxation",
                Fact = $"{cov.RelaxationSessions} optional relaxation activity(ies) completed in the 7-day window.",
                RecordCount = cov.RelaxationSessions,
                IsPatternEligible = false
            });
        }

        return new WellbeingEvidenceSnapshot
        {
            ChildProfileId = childProfileId,
            ReportingDate = todayIst,
            ContextStartDate = contextPeriod.StartDate,
            ContextEndDate = todayIst,
            TotalDailyRecords = dailyMoodCount + dailyJournalCount + dailyAssessmentCount + dailyExerciseCount,
            TotalContextRecords = cov.TotalRecords,
            IsSufficientForPatterns = cov.IsSufficientForPatterns,
            Coverage = coverage,
            MoodDistribution = new Dictionary<string, int>(contextData.Mood.CategoryCounts),
            JournalSentimentDistribution = new Dictionary<string, int>(contextData.Journal.AiSentimentCounts, StringComparer.OrdinalIgnoreCase),
            EmotionIndicatorCounts = new Dictionary<string, int>(contextData.Journal.EmotionIndicatorCounts, StringComparer.OrdinalIgnoreCase),
            LatestAssessmentDomainSummary = null, // Unsupported numeric domain scores removed in R1
            LatestAssessmentPattern = contextData.Assessment.LatestOverallPattern,
            ActivityCompletionCounts = new Dictionary<string, int>(contextData.Activity.CategoryCounts),
            Observations = observations,
            EvidenceRecords = new List<EvidenceRecordItem>(contextData.EvidenceRecords),
            MissingSources = new List<string>(cov.MissingSources)
        };
    }

    public async Task<ParentSafeWellbeingEvidenceDto?> BuildParentSafeEvidenceAsync(
        string parentUserId,
        int childProfileId,
        DateTime? utcNowOverride = null,
        CancellationToken cancellationToken = default)
    {
        var ownsChild = await db.ChildProfiles
            .AnyAsync(c => c.Id == childProfileId && c.ParentUserId == parentUserId, cancellationToken);
        if (!ownsChild) return null;

        var snapshot = await BuildEvidenceSnapshotAsync(childProfileId, utcNowOverride, cancellationToken);
        if (snapshot is null) return null;

        // Explicit allowlist construction (never serialized/trimmed from another DTO)
        return new ParentSafeWellbeingEvidenceDto
        {
            ChildProfileId = snapshot.ChildProfileId,
            ReportingDate = snapshot.ReportingDate,
            ContextStartDate = snapshot.ContextStartDate,
            ContextEndDate = snapshot.ContextEndDate,
            IsSufficientForPatterns = snapshot.IsSufficientForPatterns,
            Coverage = snapshot.Coverage.Select(c => new DailyDataCoverage
            {
                SourceName = c.SourceName,
                DailyCount = c.DailyCount,
                ContextWindowCount = c.ContextWindowCount,
                WindowStartDate = c.WindowStartDate,
                WindowEndDate = c.WindowEndDate,
                LatestRecordUtc = c.LatestRecordUtc,
                HasMissingData = c.HasMissingData
            }).ToList(),
            MoodDistribution = new Dictionary<string, int>(snapshot.MoodDistribution),
            JournalSentimentDistribution = new Dictionary<string, int>(snapshot.JournalSentimentDistribution),
            EmotionIndicatorCounts = new Dictionary<string, int>(snapshot.EmotionIndicatorCounts),
            LatestAssessmentDomainSummary = snapshot.LatestAssessmentDomainSummary is null ? null : new CategoryScoresDto
            {
                EmotionalWellbeing = snapshot.LatestAssessmentDomainSummary.EmotionalWellbeing,
                AcademicStress = snapshot.LatestAssessmentDomainSummary.AcademicStress,
                SocialRelationships = snapshot.LatestAssessmentDomainSummary.SocialRelationships,
                SleepAndLifestyle = snapshot.LatestAssessmentDomainSummary.SleepAndLifestyle,
                SelfConfidence = snapshot.LatestAssessmentDomainSummary.SelfConfidence
            },
            LatestAssessmentPattern = snapshot.LatestAssessmentPattern,
            ActivityCompletionCounts = new Dictionary<string, int>(snapshot.ActivityCompletionCounts),
            Observations = snapshot.Observations.Select(o => new WellbeingObservation
            {
                Source = o.Source,
                Fact = o.Fact,
                RecordCount = o.RecordCount,
                IsPatternEligible = o.IsPatternEligible
            }).ToList(),
            EvidenceRecords = snapshot.EvidenceRecords.Select(r => new EvidenceRecordItem
            {
                SourceType = r.SourceType,
                SourceId = r.SourceId,
                Date = r.Date,
                Value = r.Value
            }).ToList(),
            MissingSources = new List<string>(snapshot.MissingSources)
        };
    }
}
