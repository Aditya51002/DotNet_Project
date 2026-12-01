using System.Net;
using System.Text.Json;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNet_Project.Tests;

public class EvidenceGroundedAIReportsR2Tests
{
    private static WellbeingReportData BuildSampleReportData(
        int childId = 1,
        params EvidenceRecordItem[] records)
    {
        var moods = records.Where(r => r.SourceType == EvidenceSourceType.MoodEntry).ToList();
        var journals = records.Where(r => r.SourceType == EvidenceSourceType.JournalEntry).ToList();
        var assessments = records.Where(r => r.SourceType == EvidenceSourceType.Assessment).ToList();
        var activities = records.Where(r => r.SourceType == EvidenceSourceType.ExerciseSession).ToList();

        var moodCounts = moods.GroupBy(m => m.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var activityCounts = activities.GroupBy(a => a.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var emotionalCount = moods.Count + journals.Count + assessments.Count;

        return new WellbeingReportData
        {
            ChildProfile = new ChildProfileReportSummary
            {
                ChildProfileId = childId,
                ChildName = "Alex",
                CalculatedAge = 12,
                IsSupportedChildAge = true,
                ProfileClassification = "Child",
                PreferredPronoun = "they/them"
            },
            ReportingPeriod = ReportingPeriod.ForRollingSevenDays(new DateOnly(2026, 12, 1)),
            DataCoverage = new WellbeingDataCoverage
            {
                MoodCheckIns = moods.Count,
                JournalEntries = journals.Count,
                Assessments = assessments.Count,
                RelaxationSessions = activities.Count,
                IsSufficientForPatterns = emotionalCount >= WellbeingReportDataService.MinimumRecordsForPatterns
            },
            Mood = new MoodStatistics
            {
                TotalCheckIns = moods.Count,
                CategoryCounts = moodCounts
            },
            Journal = new JournalStatistics { TotalEntries = journals.Count },
            Assessment = new AssessmentStatistics { CompletedCount = assessments.Count },
            Activity = new ActivityStatistics
            {
                TotalCompletedSessions = activities.Count,
                CategoryCounts = activityCounts
            },
            EvidenceRecords = records.ToList()
        };
    }

    [Fact]
    public void Validation_AcceptsValidEvidence_AndRejectsFabricatedOrContradictoryEvidence()
    {
        var svc = new AIReportValidationService();
        var context = BuildSampleReportData(1,
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "10", Date = "2026-11-28", Value = "Worried" },
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "11", Date = "2026-11-29", Value = "Worried" },
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "12", Date = "2026-11-30", Value = "Good" }
        );

        // 1. Valid finding
        var valid = new ReportFinding
        {
            Id = "f-1",
            Category = FindingCategory.Mood,
            Title = "Moments of worry",
            Observation = "2 mood check-ins were recorded as Worried.",
            Evidence =
            [
                new EvidenceReference { SourceType = EvidenceSourceType.MoodEntry, SourceId = "10", Date = "2026-11-28", Value = "Worried" },
                new EvidenceReference { SourceType = EvidenceSourceType.MoodEntry, SourceId = "11", Date = "2026-11-29", Value = "Worried" }
            ],
            Interpretation = "There may have been recurring moments of worry.",
            EvidenceStrength = EvidenceStrength.Moderate,
            Limitations = ["Does not identify the cause."],
            Recommendation = "Offer a low-pressure opportunity to talk."
        };
        Assert.True(svc.ValidateFindings([valid], context, out var validated).IsValid);
        Assert.Single(validated);

        // 2. Unknown source ID
        var unknownId = Clone(valid);
        unknownId.Evidence[0].SourceId = "999";
        Assert.Equal("UNKNOWN_SOURCE_ID", svc.ValidateFindings([unknownId], context, out _).ErrorCode);

        // 3. Wrong date
        var wrongDate = Clone(valid);
        wrongDate.Evidence[0].Date = "2026-11-25";
        Assert.Equal("INVALID_SOURCE_DATE", svc.ValidateFindings([wrongDate], context, out _).ErrorCode);

        // 4. Wrong value
        var wrongValue = Clone(valid);
        wrongValue.Evidence[0].Value = "Great";
        Assert.Equal("INVALID_SOURCE_VALUE", svc.ValidateFindings([wrongValue], context, out _).ErrorCode);

        // 5. Duplicate evidence reference
        var dup = Clone(valid);
        dup.Evidence[1] = new EvidenceReference { SourceType = EvidenceSourceType.MoodEntry, SourceId = "10", Date = "2026-11-28", Value = "Worried" };
        Assert.Equal("DUPLICATE_EVIDENCE", svc.ValidateFindings([dup], context, out _).ErrorCode);

        // 6. Missing evidence
        var missingEv = Clone(valid);
        missingEv.Evidence.Clear();
        Assert.Equal("MISSING_EVIDENCE", svc.ValidateFindings([missingEv], context, out _).ErrorCode);

        // 7. Unsupported count (claims 5 mood check-ins when only 3 exist)
        var badCount = Clone(valid);
        badCount.Observation = "5 mood check-ins were recorded as Worried.";
        Assert.Equal("CONTRADICTORY_OBSERVATION", svc.ValidateFindings([badCount], context, out _).ErrorCode);

        // 8. Diagnostic term rejected
        var diag = Clone(valid);
        diag.Interpretation = "The child shows clinical diagnosis of anxiety disorder.";
        Assert.Equal("UNSUPPORTED_DIAGNOSIS", svc.ValidateFindings([diag], context, out _).ErrorCode);
    }

    [Fact]
    public void Validation_RejectsMalformedJson_MissingFields_InvalidEnum_AndEmptyResponse()
    {
        var svc = new AIReportValidationService();
        var context = BuildSampleReportData();

        Assert.Equal("EMPTY_RESPONSE", svc.ValidateFindingsJson("", context, out _).ErrorCode);
        Assert.Equal("MALFORMED_JSON", svc.ValidateFindingsJson("{not-json", context, out _).ErrorCode);
        Assert.Equal("MISSING_REQUIRED_FIELDS", svc.ValidateFindingsJson("""[{"id":"f1","title":"","observation":"x","interpretation":"y"}]""", context, out _).ErrorCode);
        Assert.Equal("MALFORMED_JSON", svc.ValidateFindingsJson("""[{"id":"f1","category":"BogusCat","title":"T","observation":"x","interpretation":"y"}]""", context, out _).ErrorCode);
    }

    [Fact]
    public void DeterministicAnalysis_HandlesIsolatedLow_RepeatedWorried_Empty_AndActivityOnly()
    {
        var svc = new AIReportValidationService();

        // Isolated Low mood
        var lowCtx = BuildSampleReportData(1,
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "1", Date = "2026-11-30", Value = "Low" });
        var lowFindings = svc.BuildDeterministicFindings(lowCtx);
        Assert.Single(lowFindings);
        Assert.Equal(EvidenceStrength.Insufficient, lowFindings[0].EvidenceStrength);
        Assert.NotEmpty(lowFindings[0].Limitations);

        // Repeated Worried moods
        var worriedCtx = BuildSampleReportData(1,
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "1", Date = "2026-11-28", Value = "Worried" },
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "2", Date = "2026-11-30", Value = "Worried" },
            new EvidenceRecordItem { SourceType = EvidenceSourceType.MoodEntry, SourceId = "3", Date = "2026-12-01", Value = "Good" });
        var worriedFindings = svc.BuildDeterministicFindings(worriedCtx);
        Assert.Contains(worriedFindings, f => f.Title == "Recurring worried check-ins" && f.Evidence.Count == 2);

        // Empty dataset
        var emptyCtx = BuildSampleReportData();
        var emptyFindings = svc.BuildDeterministicFindings(emptyCtx);
        Assert.Single(emptyFindings);
        Assert.Equal(FindingCategory.Coverage, emptyFindings[0].Category);
        Assert.Equal(EvidenceStrength.Insufficient, emptyFindings[0].EvidenceStrength);

        // Activity-only without mood data
        var activityCtx = BuildSampleReportData(1,
            new EvidenceRecordItem { SourceType = EvidenceSourceType.ExerciseSession, SourceId = "50", Date = "2026-12-01", Value = "Breathing" });
        var activityFindings = svc.BuildDeterministicFindings(activityCtx);
        Assert.Single(activityFindings);
        Assert.Equal(FindingCategory.Activity, activityFindings[0].Category);
        Assert.Equal("50", activityFindings[0].Evidence[0].SourceId);
    }

    [Fact]
    public async Task GeminiFailure_TimeoutAndRateLimit_FallBackSafelyWithGroundedFindings()
    {
        var (db, conn, parent, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var utcNow = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = child.Id, Mood = "Worried", Reason = "PRIVATE_REASON_DO_NOT_LEAK", CreatedAt = utcNow.AddDays(-2) },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Worried", CreatedAt = utcNow.AddDays(-1) },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Good", CreatedAt = utcNow }
        );
        await db.SaveChangesAsync();

        var failingGemini = new FailingGeminiService();
        var reportDataService = new WellbeingReportDataService(db);
        var evidenceService = new WellbeingEvidenceService(db, reportDataService);
        var validationService = new AIReportValidationService();

        var weeklySvc = new WeeklyInsightService(db, failingGemini, NullLogger<WeeklyInsightService>.Instance, reportDataService, validationService);
        var weeklyVm = await weeklySvc.GetOrGenerateWeeklyInsightAsync(parent.Id, child.Id, new DateOnly(2026, 11, 30), utcNowOverride: utcNow);

        Assert.NotNull(weeklyVm);
        Assert.False(weeklyVm!.UsedAiGeneration);
        Assert.NotEmpty(weeklyVm.Findings);
        Assert.DoesNotContain("PRIVATE_REASON_DO_NOT_LEAK", JsonSerializer.Serialize(weeklyVm));

        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var dailySvc = new DailyWellbeingAnalysisService(
            db, evidenceService, failingGemini, new WellbeingReportValidator(), config,
            NullLogger<DailyWellbeingAnalysisService>.Instance, reportDataService, validationService);

        var dailyRes = await dailySvc.GetParentDailyReportAsync(parent.Id, child.Id, new DateOnly(2026, 12, 1));
        Assert.NotNull(dailyRes);
        Assert.Equal(DailyReportStatuses.Fallback, dailyRes!.GenerationStatus);
        Assert.NotNull(dailyRes.ParentSummary);
        Assert.NotEmpty(dailyRes.ParentSummary!.Findings);
        Assert.DoesNotContain("PRIVATE_REASON_DO_NOT_LEAK", JsonSerializer.Serialize(dailyRes.ParentSummary));
    }

    [Fact]
    public void SafetyEscalation_RemainsImmediateAndUnaffected()
    {
        var tier = BuddySafetyEvaluator.Classify("I want to hurt myself");
        Assert.Equal(BuddySafetyTier.ImmediateDanger, tier);
        Assert.Contains("112", BuddySafetyEvaluator.ImmediateDangerResponse);
    }

    private static ReportFinding Clone(ReportFinding src) =>
        JsonSerializer.Deserialize<ReportFinding>(JsonSerializer.Serialize(src))!;

    private sealed class FailingGeminiService : IGeminiAiService
    {
        public Task<List<AssessmentQuestionItem>> GenerateQuestionsAsync(ChildProfile childProfile) => Task.FromResult(new List<AssessmentQuestionItem>());
        public Task<AIReport> GenerateReportAsync(Assessment assessment, ChildProfile childProfile, List<AssessmentAnswer> answers) => Task.FromResult(new AIReport());
        public Task<string> GenerateBuddyReplyAsync(ChildProfile childProfile, string userMessage, List<ChatMessage> conversationHistory) => Task.FromResult("ok");
        public Task<string> GenerateParentBuddyReplyAsync(ApplicationUser parentUser, string userMessage, List<ParentChatMessage> conversationHistory) => Task.FromResult("ok");
        public Task<JournalSentimentResult?> AnalyzeJournalSentimentAsync(string journalText, CancellationToken cancellationToken = default) => Task.FromResult<JournalSentimentResult?>(null);
        public Task<WeeklyInsightAiResult?> GenerateWeeklyInsightAsync(WeeklyAggregationResult aggregation, CancellationToken cancellationToken = default) => Task.FromResult<WeeklyInsightAiResult?>(null);
        public Task<SharedWellbeingAnalysisDto?> GenerateSharedWellbeingAnalysisAsync(WellbeingEvidenceSnapshot evidence, int childAge, string gradeOrAgeGroup, CancellationToken cancellationToken = default) => Task.FromResult<SharedWellbeingAnalysisDto?>(null);
        public Task<ChildDailyReportDto?> GenerateChildDailyReportAsync(SharedWellbeingAnalysisDto sharedAnalysis, WellbeingEvidenceSnapshot evidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ChildDailyReportDto?>(null);
        public Task<ParentDailySummaryDto?> GenerateParentDailySummaryAsync(SharedWellbeingAnalysisDto sharedAnalysis, ParentSafeWellbeingEvidenceDto parentSafeEvidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ParentDailySummaryDto?>(null);
    }
}
