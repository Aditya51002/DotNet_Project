using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNet_Project.Tests;

public class DailyWellbeingAnalysisTests
{
    private static readonly DateOnly TargetDate = new(2026, 11, 30);

    private static IConfiguration BuildConfig() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gemini:Model"] = "gemini-test-model"
        }).Build();

    private static async Task SeedEvidenceAsync(ApplicationDbContext db, int childId, int count = 3)
    {
        var baseUtc = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < count; i++)
        {
            db.MoodEntries.Add(new MoodEntry
            {
                ChildProfileId = childId,
                Mood = "Calm",
                Reason = $"PRIVATE_MOOD_REASON_{i}",
                CreatedAt = baseUtc.AddHours(-i * 2)
            });
        }

        db.JournalEntries.Add(new JournalEntry
        {
            ChildProfileId = childId,
            EntryDate = TargetDate,
            BestPart = "SECRET_BEST_PART_QUOTE",
            DifficultPart = "SECRET_DIFFICULT_PART_QUOTE",
            DayDescription = "SECRET_DAY_DESCRIPTION",
            CreatedAt = baseUtc
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GenerateDailyReport_SavesBothReportTypes_AndExcludesPrivateDataFromParentPrompt()
    {
        var (db, conn, parent, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;
        await SeedEvidenceAsync(db, child.Id, count: 3);

        var stubGemini = new FakeDailyGemini();
        var service = new DailyWellbeingAnalysisService(
            db,
            new WellbeingEvidenceService(db),
            stubGemini,
            new WellbeingReportValidator(),
            BuildConfig(),
            NullLogger<DailyWellbeingAnalysisService>.Instance);

        var result = await service.GetParentDailyReportAsync(parent.Id, child.Id, TargetDate);

        Assert.NotNull(result);
        Assert.Equal(DailyReportStatuses.Completed, result!.GenerationStatus);
        Assert.NotNull(result.GeneratedAt);
        Assert.NotNull(result.ChildReport);
        Assert.NotNull(result.ParentSummary);
        Assert.False(result.ChildReport!.IsFallback);
        Assert.False(result.ParentSummary!.IsFallback);

        var saved = await db.DailyWellbeingReports.SingleAsync(r => r.ChildProfileId == child.Id && r.ReportDate == TargetDate);
        Assert.Contains($"Hi {child.ChildName}", saved.ChildReportJson);
        Assert.Contains("steady week", saved.ParentSummaryJson);

        Assert.NotNull(stubGemini.LastParentEvidence);
        var serializedParentPromptEvidence = System.Text.Json.JsonSerializer.Serialize(stubGemini.LastParentEvidence);
        Assert.DoesNotContain("SECRET_BEST_PART_QUOTE", serializedParentPromptEvidence);
        Assert.DoesNotContain("SECRET_DIFFICULT_PART_QUOTE", serializedParentPromptEvidence);
        Assert.DoesNotContain("PRIVATE_MOOD_REASON", serializedParentPromptEvidence);
    }

    [Fact]
    public void Validator_RejectsMalformedJson_Diagnoses_UnsubstantiatedClaims_PrivateContent_AndAgeInappropriate()
    {
        var validator = new WellbeingReportValidator();
        var limitedEvidence = new WellbeingEvidenceSnapshot
        {
            ChildProfileId = 1,
            IsSufficientForPatterns = false
        };
        var parentLimitedEvidence = new ParentSafeWellbeingEvidenceDto
        {
            ChildProfileId = 1,
            IsSufficientForPatterns = false
        };

        var malformed = validator.ValidateJson<ChildDailyReportDto>("{not-json", out _);
        Assert.False(malformed.IsValid);
        Assert.Equal("MALFORMED_JSON", malformed.ErrorCode);

        var diagChild = new ChildDailyReportDto
        {
            Greeting = "Hi there,",
            ReflectionSummary = "This looks like clinical depression or anxiety disorder.",
            StrengthsHighlighted = ["You checked in."],
            SuggestedNextSteps = ["Take a slow breath."],
            EncouragingClosing = "You got this."
        };
        Assert.Equal("UNSUPPORTED_DIAGNOSIS", validator.ValidateChildReport(diagChild, limitedEvidence).ErrorCode);

        var unsubChild = new ChildDailyReportDto
        {
            Greeting = "Hi there,",
            ReflectionSummary = "You show a consistent pattern of stress across weeks.",
            StrengthsHighlighted = ["You checked in."],
            SuggestedNextSteps = ["Take a slow breath."],
            EncouragingClosing = "You got this."
        };
        Assert.Equal("UNSUBSTANTIATED_CLAIM", validator.ValidateChildReport(unsubChild, limitedEvidence).ErrorCode);

        var ageBadChild = new ChildDailyReportDto
        {
            Greeting = "Hi there,",
            ReflectionSummary = "You had a busy school day today.",
            StrengthsHighlighted = ["You checked in."],
            SuggestedNextSteps = ["Try an energy drink before studying late."],
            EncouragingClosing = "You got this."
        };
        Assert.Equal("AGE_INAPPROPRIATE", validator.ValidateChildReport(ageBadChild, limitedEvidence).ErrorCode);

        var privateParent = new ParentDailySummaryDto
        {
            Summary = "Based on the chat transcript and buddy conversation, your child felt tired.",
            ObservedPatterns = [],
            AreasForSupport = [],
            PracticalSupportIdeas = ["Offer an early bedtime routine."],
            DataLimitations = [],
            ConfidenceLevel = "Low"
        };
        Assert.Equal("PROHIBITED_PRIVATE_CONTENT", validator.ValidateParentSummary(privateParent, parentLimitedEvidence).ErrorCode);
    }

    [Fact]
    public async Task GenerateDailyReport_GeminiUnavailable_SavesFallbackAndNeverMarksCompleted()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;
        await SeedEvidenceAsync(db, child.Id, count: 3);

        var unavailableGemini = new FakeDailyGemini { ReturnNullShared = true };
        var service = new DailyWellbeingAnalysisService(
            db,
            new WellbeingEvidenceService(db),
            unavailableGemini,
            new WellbeingReportValidator(),
            BuildConfig(),
            NullLogger<DailyWellbeingAnalysisService>.Instance);

        var result = await service.GetOrGenerateDailyReportAsync(child.Id, TargetDate);

        Assert.NotNull(result);
        Assert.Equal(DailyReportStatuses.Fallback, result!.GenerationStatus);
        Assert.Null(result.GeneratedAt);
        Assert.True(result.ChildReport!.IsFallback);
        Assert.True(result.ParentSummary!.IsFallback);
    }

    [Fact]
    public async Task GenerateDailyReport_PartialGenerationFailure_SavesPartialFallback()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;
        await SeedEvidenceAsync(db, child.Id, count: 3);

        var partialGemini = new FakeDailyGemini { ReturnInvalidParentAlways = true };
        var service = new DailyWellbeingAnalysisService(
            db,
            new WellbeingEvidenceService(db),
            partialGemini,
            new WellbeingReportValidator(),
            BuildConfig(),
            NullLogger<DailyWellbeingAnalysisService>.Instance);

        var result = await service.GetOrGenerateDailyReportAsync(child.Id, TargetDate);

        Assert.NotNull(result);
        Assert.Equal(DailyReportStatuses.PartialFallback, result!.GenerationStatus);
        Assert.Null(result.GeneratedAt);
        Assert.False(result.ChildReport!.IsFallback);
        Assert.True(result.ParentSummary!.IsFallback);
        Assert.Equal(2, partialGemini.ParentCalls); // 1 initial + 1 retry
    }

    [Fact]
    public async Task GenerateDailyReport_ConcurrentRequests_ProduceSingleUniqueRecord()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;
        await SeedEvidenceAsync(db, child.Id, count: 3);

        var gemini = new FakeDailyGemini { DelayMs = 60 };
        var service = new DailyWellbeingAnalysisService(
            db,
            new WellbeingEvidenceService(db),
            gemini,
            new WellbeingReportValidator(),
            BuildConfig(),
            NullLogger<DailyWellbeingAnalysisService>.Instance);

        var t1 = service.GetOrGenerateDailyReportAsync(child.Id, TargetDate);
        var t2 = service.GetOrGenerateDailyReportAsync(child.Id, TargetDate);
        var results = await Task.WhenAll(t1, t2);

        Assert.All(results, r =>
        {
            Assert.NotNull(r);
            Assert.Equal(DailyReportStatuses.Completed, r!.GenerationStatus);
        });
        Assert.Equal(1, gemini.SharedCalls);
        Assert.Equal(1, await db.DailyWellbeingReports.CountAsync(r => r.ChildProfileId == child.Id && r.ReportDate == TargetDate));
    }

    [Fact]
    public async Task WeeklyInsights_RemainUnchanged_WhenDailyWellbeingReportsExist()
    {
        var (db, conn, parent, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;
        await SeedEvidenceAsync(db, child.Id, count: 3);

        var gemini = new FakeDailyGemini();
        var dailyService = new DailyWellbeingAnalysisService(
            db,
            new WellbeingEvidenceService(db),
            gemini,
            new WellbeingReportValidator(),
            BuildConfig(),
            NullLogger<DailyWellbeingAnalysisService>.Instance);

        var dailyResult = await dailyService.GetOrGenerateDailyReportAsync(child.Id, TargetDate);
        Assert.Equal(DailyReportStatuses.Completed, dailyResult!.GenerationStatus);

        var weeklyService = new WeeklyInsightService(db, gemini, NullLogger<WeeklyInsightService>.Instance);
        var weekStart = new DateOnly(2026, 11, 30);
        var weeklyResult = await weeklyService.GetOrGenerateWeeklyInsightAsync(parent.Id, child.Id, weekStart);

        Assert.NotNull(weeklyResult);
        Assert.Equal(weekStart, weeklyResult!.WeekStartDate);
        Assert.Equal(1, await db.WeeklyInsights.CountAsync(w => w.ChildProfileId == child.Id));
    }

    private sealed class FakeDailyGemini : IGeminiAiService
    {
        public bool ReturnNullShared { get; set; }
        public bool ReturnInvalidParentAlways { get; set; }
        public int DelayMs { get; set; }
        public int SharedCalls { get; private set; }
        public int ParentCalls { get; private set; }
        public ParentSafeWellbeingEvidenceDto? LastParentEvidence { get; private set; }

        public Task<List<AssessmentQuestionItem>> GenerateQuestionsAsync(ChildProfile childProfile) => Task.FromResult(new List<AssessmentQuestionItem>());
        public Task<AIReport> GenerateReportAsync(Assessment assessment, ChildProfile childProfile, List<AssessmentAnswer> answers) => Task.FromResult(new AIReport());
        public Task<string> GenerateBuddyReplyAsync(ChildProfile childProfile, string userMessage, List<ChatMessage> conversationHistory) => Task.FromResult("Hello");
        public Task<string> GenerateParentBuddyReplyAsync(ApplicationUser parentUser, string userMessage, List<ParentChatMessage> conversationHistory) => Task.FromResult("Hello parent");
        public Task<JournalSentimentResult?> AnalyzeJournalSentimentAsync(string journalText, CancellationToken cancellationToken = default) => Task.FromResult<JournalSentimentResult?>(null);
        public Task<WeeklyInsightAiResult?> GenerateWeeklyInsightAsync(WeeklyAggregationResult aggregation, CancellationToken cancellationToken = default) =>
            Task.FromResult<WeeklyInsightAiResult?>(new WeeklyInsightAiResult
            {
                Summary = "Weekly summary unchanged.",
                Observations = ["3 mood check-ins recorded."],
                AreasForSupport = [],
                Recommendations = [new WeeklyRecommendationItem { Activity = "Calm Breathing", Reason = "Keep a calm evening routine." }],
                DataLimitations = []
            });

        public async Task<SharedWellbeingAnalysisDto?> GenerateSharedWellbeingAnalysisAsync(WellbeingEvidenceSnapshot evidence, int childAge, string gradeOrAgeGroup, CancellationToken cancellationToken = default)
        {
            SharedCalls++;
            if (DelayMs > 0) await Task.Delay(DelayMs, cancellationToken);
            if (ReturnNullShared) return null;

            return new SharedWellbeingAnalysisDto
            {
                KeyObservations = ["3 calm mood check-ins were recorded."],
                PositiveSignals = ["Consistent check-in engagement."],
                GentleAttentionAreas = [],
                DataLimitations = [],
                OverallTone = "Steady"
            };
        }

        public Task<ChildDailyReportDto?> GenerateChildDailyReportAsync(SharedWellbeingAnalysisDto sharedAnalysis, WellbeingEvidenceSnapshot evidence, string childName, int childAge, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<ChildDailyReportDto?>(new ChildDailyReportDto
            {
                Greeting = $"Hi {childName},",
                ReflectionSummary = "You took time to check in with your feelings this week and stayed steady.",
                StrengthsHighlighted = ["Checking in consistently."],
                SuggestedNextSteps = ["Take three slow breaths before homework."],
                EncouragingClosing = "Keep taking good care of yourself!"
            });
        }

        public Task<ParentDailySummaryDto?> GenerateParentDailySummaryAsync(SharedWellbeingAnalysisDto sharedAnalysis, ParentSafeWellbeingEvidenceDto parentSafeEvidence, string childName, int childAge, CancellationToken cancellationToken = default)
        {
            ParentCalls++;
            LastParentEvidence = parentSafeEvidence;

            if (ReturnInvalidParentAlways)
            {
                return Task.FromResult<ParentDailySummaryDto?>(new ParentDailySummaryDto
                {
                    Summary = "This looks like clinical depression.",
                    ObservedPatterns = [],
                    AreasForSupport = [],
                    PracticalSupportIdeas = ["Monitor rest."],
                    DataLimitations = [],
                    ConfidenceLevel = "Low"
                });
            }

            return Task.FromResult<ParentDailySummaryDto?>(new ParentDailySummaryDto
            {
                Summary = $"{childName} has had a steady week based on aggregated check-in activity.",
                ObservedPatterns = ["3 calm mood check-ins recorded in the 7-day window."],
                AreasForSupport = [],
                PracticalSupportIdeas = ["Keep a relaxed evening check-in routine."],
                DataLimitations = [],
                ConfidenceLevel = "Moderate"
            });
        }
    }
}
