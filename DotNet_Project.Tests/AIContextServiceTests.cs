using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class AIContextServiceTests(TestWebApplicationFactory factory)
{
    private static readonly TimeZoneInfo IstZone = WeeklyInsightService.GetKolkataTimeZone();

    private static DateOnly TodayIst()
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, IstZone));

    [Fact]
    public async Task BuildChildContextAsync_GeneratesScopedChildContext_ExcludingOtherChildren()
    {
        var (db, conn, _, _, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        // Seed Child B under another parent
        var parentB = new ApplicationUser { Id = "parent-b", UserName = "pb@test.com", Email = "pb@test.com", FullName = "Parent B" };
        var childB = new ApplicationUser { Id = "child-b", UserName = "cb@test.com", Email = "cb@test.com", FullName = "Bob B" };
        db.Users.AddRange(parentB, childB);
        await db.SaveChangesAsync();

        var profileB = new ChildProfile { ChildUserId = childB.Id, ParentUserId = parentB.Id, ChildName = "Bob B", DateOfBirth = new DateOnly(2015, 5, 1) };
        db.ChildProfiles.Add(profileB);
        await db.SaveChangesAsync();

        var todayIst = TodayIst();
        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = profileA.Id, Mood = "Happy", Reason = "PRIVATE_REASON_A", CreatedAt = DateTime.UtcNow },
            new MoodEntry { ChildProfileId = profileA.Id, Mood = "Calm", CreatedAt = DateTime.UtcNow.AddHours(-1) },
            new MoodEntry { ChildProfileId = profileA.Id, Mood = "Happy", CreatedAt = DateTime.UtcNow.AddHours(-2) },
            new MoodEntry { ChildProfileId = profileB.Id, Mood = "Stressed", Reason = "CHILD_B_SECRET", CreatedAt = DateTime.UtcNow }
        );
        db.ExerciseSessions.Add(new ExerciseSession { ChildProfileId = profileA.Id, ExerciseType = "Breathing", WasCompleted = true, CompletedAt = DateTime.UtcNow });
        db.DailyWellbeingReports.Add(new DailyWellbeingReport
        {
            ChildProfileId = profileA.Id,
            ReportDate = todayIst,
            GenerationStatus = DailyReportStatuses.Completed,
            ChildReportJson = JsonSerializer.Serialize(new ChildDailyReportDto
            {
                Greeting = "Hi Alex",
                ReflectionSummary = "You checked in consistently today.",
                StrengthsHighlighted = new List<string> { "Practiced breathing" }
            }),
            ParentSummaryJson = JsonSerializer.Serialize(new ParentDailySummaryDto
            {
                Summary = "PARENT_ONLY_SUMMARY_SHOULD_NOT_BE_IN_CHILD_DTO"
            })
        });
        await db.SaveChangesAsync();

        var evidenceSvc = new WellbeingEvidenceService(db);
        var contextSvc = new AIContextService(db, evidenceSvc);
        var formatter = new AIContextFormatter();

        var ctx = await contextSvc.BuildChildContextAsync(profileA.Id);
        Assert.NotNull(ctx);
        Assert.Equal(profileA.Id, ctx!.ChildProfileId);
        Assert.Equal("Alex", ctx.ChildFirstName);
        Assert.True(ctx.IsSufficientForPatterns);
        Assert.Equal(2, ctx.RecentMoodCounts["Happy"]);
        Assert.False(ctx.RecentMoodCounts.ContainsKey("Stressed"));
        Assert.Equal(1, ctx.ActivityCompletionCounts["Breathing"]);
        Assert.Equal("You checked in consistently today.", ctx.LatestChildDailyReflectionSummary);

        var formatted = formatter.FormatChildContext(ctx);
        Assert.Contains("[WELLBEING EVIDENCE - AGGREGATED]", formatted);
        Assert.Contains("You checked in consistently today.", formatted);
        Assert.DoesNotContain("CHILD_B_SECRET", formatted);
        Assert.DoesNotContain("PRIVATE_REASON_A", formatted);
        Assert.DoesNotContain("PARENT_ONLY_SUMMARY_SHOULD_NOT_BE_IN_CHILD_DTO", formatted);
    }

    [Fact]
    public async Task BuildParentContextAsync_ExcludesRawJournalAndPrivateChats_AndEnforcesOwnership()
    {
        var (db, conn, parentA, _, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var parentB = new ApplicationUser { Id = "parent-b2", UserName = "pb2@test.com", Email = "pb2@test.com", FullName = "Parent B" };
        db.Users.Add(parentB);
        await db.SaveChangesAsync();

        var todayIst = TodayIst();
        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = profileA.Id, Mood = "Calm", Reason = "SECRET_MOOD_REASON", CreatedAt = DateTime.UtcNow },
            new MoodEntry { ChildProfileId = profileA.Id, Mood = "Happy", CreatedAt = DateTime.UtcNow.AddHours(-2) },
            new MoodEntry { ChildProfileId = profileA.Id, Mood = "Calm", CreatedAt = DateTime.UtcNow.AddHours(-3) }
        );
        var journal = new JournalEntry
        {
            ChildProfileId = profileA.Id,
            EntryDate = todayIst,
            BestPart = "RAW_BEST_PART_SECRET",
            DifficultPart = "RAW_DIFFICULT_SECRET",
            DayDescription = "RAW_DAY_DESC_SECRET",
            HelpRequired = "RAW_HELP_SECRET",
            Emotion = "Calm"
        };
        db.JournalEntries.Add(journal);
        await db.SaveChangesAsync();

        db.JournalSentimentAnalyses.Add(new JournalSentimentAnalysis
        {
            JournalEntryId = journal.Id,
            Sentiment = "Positive",
            EmotionIndicators = "[\"Gratitude\"]",
            AIInsight = "Overall calm tone."
        });
        db.ChatMessages.Add(new ChatMessage
        {
            ChildProfileId = profileA.Id,
            ConversationId = "conv-private",
            Sender = "child",
            Message = "PRIVATE_CHILD_BUDDY_MESSAGE"
        });
        db.DailyWellbeingReports.Add(new DailyWellbeingReport
        {
            ChildProfileId = profileA.Id,
            ReportDate = todayIst,
            GenerationStatus = DailyReportStatuses.Completed,
            ParentSummaryJson = JsonSerializer.Serialize(new ParentDailySummaryDto
            {
                Summary = "Steady calm mood trend this week.",
                PracticalSupportIdeas = new List<string> { "Share a quiet evening walk" }
            })
        });
        db.WeeklyInsights.Add(new WeeklyInsight
        {
            ChildProfileId = profileA.Id,
            WeekStartDate = todayIst.AddDays(-6),
            WeekEndDate = todayIst,
            Summary = "Consistent engagement across check-ins."
        });
        await db.SaveChangesAsync();

        var evidenceSvc = new WellbeingEvidenceService(db);
        var contextSvc = new AIContextService(db, evidenceSvc);
        var formatter = new AIContextFormatter();

        // Cross-parent access must return null
        var unauthorized = await contextSvc.BuildParentContextAsync(parentB.Id, profileA.Id);
        Assert.Null(unauthorized);

        // Authorized parent receives parent-safe context without private text
        var parentCtx = await contextSvc.BuildParentContextAsync(parentA.Id, profileA.Id);
        Assert.NotNull(parentCtx);
        Assert.Equal("Steady calm mood trend this week.", parentCtx!.LatestParentDailySummary);
        Assert.Equal("Consistent engagement across check-ins.", parentCtx.LatestWeeklyInsightSummary);

        var formatted = formatter.FormatParentContext(parentCtx);
        Assert.Contains("Steady calm mood trend this week.", formatted);
        Assert.DoesNotContain("RAW_BEST_PART_SECRET", formatted);
        Assert.DoesNotContain("RAW_DIFFICULT_SECRET", formatted);
        Assert.DoesNotContain("RAW_DAY_DESC_SECRET", formatted);
        Assert.DoesNotContain("RAW_HELP_SECRET", formatted);
        Assert.DoesNotContain("SECRET_MOOD_REASON", formatted);
        Assert.DoesNotContain("PRIVATE_CHILD_BUDDY_MESSAGE", formatted);
    }

    [Fact]
    public async Task BuildChildContextAsync_WhenInsufficientData_LabelsInsufficientAndBoundsLength()
    {
        var (db, conn, _, _, profile) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var evidenceSvc = new WellbeingEvidenceService(db);
        var contextSvc = new AIContextService(db, evidenceSvc);
        var formatter = new AIContextFormatter();

        var ctx = await contextSvc.BuildChildContextAsync(profile.Id);
        Assert.NotNull(ctx);
        Assert.False(ctx!.IsSufficientForPatterns);
        Assert.Contains("MoodEntries", ctx.MissingSources);

        var formatted = formatter.FormatChildContext(ctx, maxLength: 300);
        Assert.True(formatted.Length <= 300);
        Assert.Contains("Insufficient data (<3 records)", formatted);
    }

    [Fact]
    public async Task ChatService_AndParentBuddyService_PassFormattedContextAndSurviveContextFailures()
    {
        var (db, conn, parent, _, profile) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        db.MoodEntries.Add(new MoodEntry { ChildProfileId = profile.Id, Mood = "Happy", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var capturingGemini = new CapturingGeminiService();
        var evidenceSvc = new WellbeingEvidenceService(db);
        var contextSvc = new AIContextService(db, evidenceSvc);
        var formatter = new AIContextFormatter();

        // 1. Child Buddy receives child context
        var chatSvc = new ChatService(db, capturingGemini, contextSvc, formatter);
        var childReply = await chatSvc.SendMessageAsync(profile.Id, "Hi Buddy!", "conv-ctx-1");
        Assert.Equal("Mocked Buddy Reply", childReply.BuddyReply.Message);
        Assert.NotNull(capturingGemini.LastChildContext);
        Assert.Contains("Happy: 1", capturingGemini.LastChildContext);

        // 2. Parent Buddy receives parent-safe context when childProfileId is owned
        var parentBuddySvc = new ParentBuddyService(db, capturingGemini, contextSvc, formatter);
        var parentReply = await parentBuddySvc.SendMessageAsync(parent.Id, "How is my child doing?", "pconv-ctx-1", profile.Id);
        Assert.Equal("Mocked Parent Buddy Reply", parentReply.BuddyReply.Message);
        Assert.NotNull(capturingGemini.LastParentContext);
        Assert.Contains("Mood trends: Happy: 1", capturingGemini.LastParentContext);

        // 3. Context failure does not break ChatService reply
        var failingChatSvc = new ChatService(db, capturingGemini, new ThrowingContextService(), formatter);
        var fallbackReply = await failingChatSvc.SendMessageAsync(profile.Id, "Still here?", "conv-ctx-2");
        Assert.Equal("Mocked Buddy Reply", fallbackReply.BuddyReply.Message);
    }

    [Fact]
    public async Task ParentBuddyController_WhenPassingOtherParentsChildId_ReturnsNotFound()
    {
        var clientA = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var clientB = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });

        var emailA = $"ctx_pa_{Guid.NewGuid():N}@example.com";
        var emailB = $"ctx_pb_{Guid.NewGuid():N}@example.com";
        var pwd = "ParentPass1!";

        await clientA.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "Parent A", ["Email"] = emailA, ["Password"] = pwd, ["ConfirmPassword"] = pwd
        }));
        await clientB.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "Parent B", ["Email"] = emailB, ["Password"] = pwd, ["ConfirmPassword"] = pwd
        }));

        await clientA.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ChildName"] = "Child A", ["DateOfBirth"] = "2015-04-10"
        }));

        var buddyPageA = await clientA.GetStringAsync("/Parent/Buddy");
        var match = Regex.Match(buddyPageA, @"<option value=""(\d+)"">Child A</option>");
        Assert.True(match.Success);
        var childAId = int.Parse(match.Groups[1].Value);

        // Parent B tries to use Parent A's childProfileId -> 404 NotFound (IDOR prevented)
        var res = await clientB.PostAsJsonAsync("/Parent/Buddy/SendMessage", new ChatMessageRequest
        {
            Message = "Tell me about Child A",
            ConversationId = "pconv-idor",
            ChildProfileId = childAId
        });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    private sealed class ThrowingContextService : IAIContextService
    {
        public Task<ChildContextDto?> BuildChildContextAsync(int childProfileId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated context failure");

        public Task<ParentContextDto?> BuildParentContextAsync(string parentUserId, int childProfileId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated context failure");
    }

    private sealed class CapturingGeminiService : IGeminiAiService
    {
        public string? LastChildContext { get; private set; }
        public string? LastParentContext { get; private set; }

        public Task<string> GenerateBuddyReplyAsync(ChildProfile childProfile, string userMessage, List<ChatMessage> conversationHistory)
            => GenerateBuddyReplyAsync(childProfile, userMessage, conversationHistory, null);

        public Task<string> GenerateBuddyReplyAsync(ChildProfile childProfile, string userMessage, List<ChatMessage> conversationHistory, string? formattedContext)
        {
            LastChildContext = formattedContext;
            return Task.FromResult("Mocked Buddy Reply");
        }

        public Task<string> GenerateParentBuddyReplyAsync(ApplicationUser parentUser, string userMessage, List<ParentChatMessage> conversationHistory)
            => GenerateParentBuddyReplyAsync(parentUser, userMessage, conversationHistory, null);

        public Task<string> GenerateParentBuddyReplyAsync(ApplicationUser parentUser, string userMessage, List<ParentChatMessage> conversationHistory, string? formattedContext)
        {
            LastParentContext = formattedContext;
            return Task.FromResult("Mocked Parent Buddy Reply");
        }

        public Task<List<AssessmentQuestionItem>> GenerateQuestionsAsync(ChildProfile childProfile) => Task.FromResult(new List<AssessmentQuestionItem>());
        public Task<AIReport> GenerateReportAsync(Assessment assessment, ChildProfile childProfile, List<AssessmentAnswer> answers) => Task.FromResult(new AIReport());
        public Task<JournalSentimentResult?> AnalyzeJournalSentimentAsync(string journalText, CancellationToken cancellationToken = default) => Task.FromResult<JournalSentimentResult?>(null);
        public Task<WeeklyInsightAiResult?> GenerateWeeklyInsightAsync(WeeklyAggregationResult aggregation, CancellationToken cancellationToken = default) => Task.FromResult<WeeklyInsightAiResult?>(null);
        public Task<SharedWellbeingAnalysisDto?> GenerateSharedWellbeingAnalysisAsync(WellbeingEvidenceSnapshot evidence, int childAge, string gradeOrAgeGroup, CancellationToken cancellationToken = default) => Task.FromResult<SharedWellbeingAnalysisDto?>(null);
        public Task<ChildDailyReportDto?> GenerateChildDailyReportAsync(SharedWellbeingAnalysisDto sharedAnalysis, WellbeingEvidenceSnapshot evidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ChildDailyReportDto?>(null);
        public Task<ParentDailySummaryDto?> GenerateParentDailySummaryAsync(SharedWellbeingAnalysisDto sharedAnalysis, ParentSafeWellbeingEvidenceDto parentSafeEvidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ParentDailySummaryDto?>(null);
    }
}
