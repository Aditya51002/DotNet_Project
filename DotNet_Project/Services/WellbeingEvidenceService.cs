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

public class WellbeingEvidenceService(ApplicationDbContext db) : IWellbeingEvidenceService
{
    public const int MinimumRecordsForPatterns = 3;

    public async Task<WellbeingEvidenceSnapshot?> BuildEvidenceSnapshotAsync(
        int childProfileId,
        DateTime? utcNowOverride = null,
        CancellationToken cancellationToken = default)
    {
        var childExists = await db.ChildProfiles
            .AnyAsync(c => c.Id == childProfileId, cancellationToken);
        if (!childExists) return null;

        var istZone = WeeklyInsightService.GetKolkataTimeZone();
        var utcNow = DateTime.SpecifyKind(utcNowOverride ?? DateTime.UtcNow, DateTimeKind.Utc);
        var istNow = TimeZoneInfo.ConvertTimeFromUtc(utcNow, istZone);
        var todayIst = DateOnly.FromDateTime(istNow);
        var contextStart = todayIst.AddDays(-6);

        var dailyStartUtc = TimeZoneInfo.ConvertTimeToUtc(todayIst.ToDateTime(TimeOnly.MinValue), istZone);
        var contextStartUtc = TimeZoneInfo.ConvertTimeToUtc(contextStart.ToDateTime(TimeOnly.MinValue), istZone);
        var endExclusiveUtc = TimeZoneInfo.ConvertTimeToUtc(todayIst.AddDays(1).ToDateTime(TimeOnly.MinValue), istZone);

        // 1. MoodEntries (strictly child-scoped)
        var moods = await db.MoodEntries
            .Where(m => m.ChildProfileId == childProfileId && m.CreatedAt >= contextStartUtc && m.CreatedAt < endExclusiveUtc)
            .Select(m => new { m.Mood, m.CreatedAt })
            .ToListAsync(cancellationToken);

        var dailyMoodCount = moods.Count(m => m.CreatedAt >= dailyStartUtc && m.CreatedAt < endExclusiveUtc);
        var moodDist = moods.GroupBy(m => m.Mood).ToDictionary(g => g.Key, g => g.Count());
        var latestMoodUtc = moods.Count > 0 ? moods.Max(m => m.CreatedAt) : (DateTime?)null;

        // 2. JournalEntries + JournalSentimentAnalyses (projected without raw journal text)
        var journals = await db.JournalEntries
            .Where(j => j.ChildProfileId == childProfileId && j.EntryDate >= contextStart && j.EntryDate <= todayIst)
            .Select(j => new
            {
                j.EntryDate,
                j.CreatedAt,
                Sentiment = j.SentimentAnalysis != null ? j.SentimentAnalysis.Sentiment : null,
                EmotionIndicators = j.SentimentAnalysis != null ? j.SentimentAnalysis.EmotionIndicators : null
            })
            .ToListAsync(cancellationToken);

        var dailyJournalCount = journals.Count(j => j.EntryDate == todayIst);
        var latestJournalUtc = journals.Count > 0 ? journals.Max(j => j.CreatedAt) : (DateTime?)null;

        var sentimentDist = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var emotionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var j in journals)
        {
            if (!string.IsNullOrWhiteSpace(j.Sentiment))
            {
                sentimentDist[j.Sentiment] = sentimentDist.GetValueOrDefault(j.Sentiment) + 1;
            }
            if (!string.IsNullOrWhiteSpace(j.EmotionIndicators))
            {
                try
                {
                    var emos = JsonSerializer.Deserialize<List<string>>(j.EmotionIndicators);
                    if (emos is not null)
                    {
                        foreach (var emo in emos)
                        {
                            if (!string.IsNullOrWhiteSpace(emo))
                            {
                                emotionCounts[emo] = emotionCounts.GetValueOrDefault(emo) + 1;
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    // Ignore malformed stored JSON
                }
            }
        }

        // 3. Submitted Assessments + existing AIReport domain summaries (no raw answers)
        var assessments = await db.Assessments
            .Where(a => a.ChildProfileId == childProfileId &&
                        a.Status == "Submitted" &&
                        a.AssessmentDate >= contextStart &&
                        a.AssessmentDate <= todayIst)
            .OrderByDescending(a => a.AssessmentDate)
            .ThenByDescending(a => a.CreatedAt)
            .Select(a => new
            {
                a.AssessmentDate,
                a.CreatedAt,
                OverallPattern = a.AIReport != null ? a.AIReport.OverallPattern : null,
                CategoryScoresJson = a.AIReport != null ? a.AIReport.CategoryScoresJson : null
            })
            .ToListAsync(cancellationToken);

        var dailyAssessmentCount = assessments.Count(a => a.AssessmentDate == todayIst);
        var latestAssessmentUtc = assessments.Count > 0 ? assessments.Max(a => a.CreatedAt) : (DateTime?)null;
        var latestReport = assessments.FirstOrDefault(a => a.OverallPattern != null || a.CategoryScoresJson != null);
        CategoryScoresDto? domainSummary = null;
        if (latestReport?.CategoryScoresJson is not null)
        {
            try
            {
                domainSummary = JsonSerializer.Deserialize<CategoryScoresDto>(latestReport.CategoryScoresJson);
            }
            catch (JsonException)
            {
                domainSummary = null;
            }
        }

        // 4. Completed ExerciseSessions
        var exercises = await db.ExerciseSessions
            .Where(e => e.ChildProfileId == childProfileId &&
                        e.WasCompleted &&
                        e.CompletedAt >= contextStartUtc &&
                        e.CompletedAt < endExclusiveUtc)
            .Select(e => new { e.ExerciseType, e.CompletedAt })
            .ToListAsync(cancellationToken);

        var dailyExerciseCount = exercises.Count(e => e.CompletedAt >= dailyStartUtc && e.CompletedAt < endExclusiveUtc);
        var activityCounts = exercises.GroupBy(e => e.ExerciseType).ToDictionary(g => g.Key, g => g.Count());
        var latestExerciseUtc = exercises.Count > 0 ? exercises.Max(e => e.CompletedAt) : (DateTime?)null;

        var coverage = new List<DailyDataCoverage>
        {
            new() { SourceName = "MoodEntries", DailyCount = dailyMoodCount, ContextWindowCount = moods.Count, WindowStartDate = contextStart, WindowEndDate = todayIst, LatestRecordUtc = latestMoodUtc, HasMissingData = moods.Count == 0 },
            new() { SourceName = "JournalEntries", DailyCount = dailyJournalCount, ContextWindowCount = journals.Count, WindowStartDate = contextStart, WindowEndDate = todayIst, LatestRecordUtc = latestJournalUtc, HasMissingData = journals.Count == 0 },
            new() { SourceName = "Assessments", DailyCount = dailyAssessmentCount, ContextWindowCount = assessments.Count, WindowStartDate = contextStart, WindowEndDate = todayIst, LatestRecordUtc = latestAssessmentUtc, HasMissingData = assessments.Count == 0 },
            new() { SourceName = "ExerciseSessions", DailyCount = dailyExerciseCount, ContextWindowCount = exercises.Count, WindowStartDate = contextStart, WindowEndDate = todayIst, LatestRecordUtc = latestExerciseUtc, HasMissingData = exercises.Count == 0 }
        };

        var missingSources = coverage.Where(c => c.HasMissingData).Select(c => c.SourceName).ToList();
        var totalDaily = dailyMoodCount + dailyJournalCount + dailyAssessmentCount + dailyExerciseCount;
        var totalContext = moods.Count + journals.Count + assessments.Count + exercises.Count;
        var emotionalRecordCount = moods.Count + journals.Count + assessments.Count;
        var isSufficient = emotionalRecordCount >= MinimumRecordsForPatterns;

        var observations = new List<WellbeingObservation>();
        if (moods.Count > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Mood",
                Fact = $"{moods.Count} mood check-in(s) recorded across the 7-day window ({dailyMoodCount} today).",
                RecordCount = moods.Count,
                IsPatternEligible = moods.Count >= MinimumRecordsForPatterns
            });
        }
        if (journals.Count > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Journal",
                Fact = $"{journals.Count} journal entry(ies) recorded across the 7-day window ({dailyJournalCount} today).",
                RecordCount = journals.Count,
                IsPatternEligible = journals.Count >= MinimumRecordsForPatterns
            });
        }
        if (assessments.Count > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Assessment",
                Fact = $"{assessments.Count} submitted assessment(s) in the 7-day window.",
                RecordCount = assessments.Count,
                IsPatternEligible = assessments.Count >= MinimumRecordsForPatterns
            });
        }
        if (exercises.Count > 0)
        {
            observations.Add(new WellbeingObservation
            {
                Source = "Relaxation",
                Fact = $"{exercises.Count} optional relaxation activity(ies) completed in the 7-day window.",
                RecordCount = exercises.Count,
                IsPatternEligible = false
            });
        }

        return new WellbeingEvidenceSnapshot
        {
            ChildProfileId = childProfileId,
            ReportingDate = todayIst,
            ContextStartDate = contextStart,
            ContextEndDate = todayIst,
            TotalDailyRecords = totalDaily,
            TotalContextRecords = totalContext,
            IsSufficientForPatterns = isSufficient,
            Coverage = coverage,
            MoodDistribution = moodDist,
            JournalSentimentDistribution = sentimentDist,
            EmotionIndicatorCounts = emotionCounts,
            LatestAssessmentDomainSummary = domainSummary,
            LatestAssessmentPattern = latestReport?.OverallPattern,
            ActivityCompletionCounts = activityCounts,
            Observations = observations,
            MissingSources = missingSources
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
            MissingSources = new List<string>(snapshot.MissingSources)
        };
    }
}
