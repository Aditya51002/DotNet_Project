using System.Net;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNet_Project.Tests;

public class ReportReliabilityR5Tests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReportReliabilityR5Tests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EvidenceIntegrity_RejectsCrossChildAndOutOfPeriodEvidence()
    {
        var (db, conn, parent, _, childA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var connScope = conn;
        using var dbScope = db;

        var childBUser = new ApplicationUser { Id = "r5-cb", UserName = "r5cb@test.com", Email = "r5cb@test.com", FullName = "Child B" };
        db.Users.Add(childBUser);
        var childB = new ChildProfile { ChildUserId = childBUser.Id, ParentUserId = parent.Id, ChildName = "Child B", DateOfBirth = new DateOnly(2015, 1, 1) };
        db.ChildProfiles.Add(childB);
        await db.SaveChangesAsync();

        var today = new DateOnly(2026, 12, 1);
        var insideUtc = ReportingTimeZone.LocalStartToUtc(today).AddHours(10);
        var outsideUtc = ReportingTimeZone.LocalStartToUtc(today.AddDays(-20)).AddHours(10);

        var moodAInside = new MoodEntry { ChildProfileId = childA.Id, Mood = "Good", CreatedAt = insideUtc };
        var moodAOutside = new MoodEntry { ChildProfileId = childA.Id, Mood = "Low", CreatedAt = outsideUtc };
        var moodBInside = new MoodEntry { ChildProfileId = childB.Id, Mood = "Worried", CreatedAt = insideUtc };
        db.MoodEntries.AddRange(moodAInside, moodAOutside, moodBInside);
        await db.SaveChangesAsync();

        var dataService = new WellbeingReportDataService(db);
        var period = ReportingPeriod.ForRollingSevenDays(today);
        var contextA = await dataService.GetReportDataAsync(childA.Id, period);
        Assert.NotNull(contextA);

        var validator = new AIReportValidationService();

        // Cross-child evidence rejected
        var crossChildFinding = new ReportFinding
        {
            Id = "f-cross",
            Category = FindingCategory.Mood,
            Title = "Cross-child",
            Observation = "1 mood check-in recorded.",
            Evidence = [new EvidenceReference { SourceType = EvidenceSourceType.MoodEntry, SourceId = moodBInside.Id.ToString(), Date = "2026-12-01", Value = "Worried" }],
            Interpretation = "Cautious note.",
            EvidenceStrength = EvidenceStrength.Insufficient,
            Limitations = ["Limited data."]
        };
        Assert.Equal("UNKNOWN_SOURCE_ID", validator.ValidateFindings([crossChildFinding], contextA!, out _).ErrorCode);

        // Out-of-period evidence rejected
        var outOfPeriodFinding = new ReportFinding
        {
            Id = "f-old",
            Category = FindingCategory.Mood,
            Title = "Old record",
            Observation = "1 mood check-in recorded.",
            Evidence = [new EvidenceReference { SourceType = EvidenceSourceType.MoodEntry, SourceId = moodAOutside.Id.ToString(), Date = today.AddDays(-20).ToString("yyyy-MM-dd"), Value = "Low" }],
            Interpretation = "Cautious note.",
            EvidenceStrength = EvidenceStrength.Insufficient,
            Limitations = ["Limited data."]
        };
        Assert.Equal("UNKNOWN_SOURCE_ID", validator.ValidateFindings([outOfPeriodFinding], contextA!, out _).ErrorCode);
    }

    [Fact]
    public async Task FailedRegeneration_DoesNotOverwriteValidCompletedDailyOrWeeklyReports_AndLogsSafely()
    {
        var (db, conn, parent, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var today = ReportingTimeZone.GetToday();
        var utcNow = ReportingTimeZone.LocalStartToUtc(today).AddHours(10);
        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = child.Id, Mood = "Good", Reason = "SENSITIVE_MOOD_TEXT", CreatedAt = utcNow.AddHours(-2) },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Great", CreatedAt = utcNow.AddHours(-1) },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Okay", CreatedAt = utcNow }
        );
        db.DailyWellbeingReports.Add(new DailyWellbeingReport
        {
            ChildProfileId = child.Id,
            ReportDate = today,
            GenerationStatus = DailyReportStatuses.Completed,
            ChildReportJson = """{"greeting":"Hi,","reflectionSummary":"Valid completed child report.","strengthsHighlighted":["Effort"],"suggestedNextSteps":["Rest"],"encouragingClosing":"Good job."}""",
            ParentSummaryJson = """{"summary":"Valid completed parent report.","observedPatterns":["Steady"],"areasForSupport":[],"practicalSupportIdeas":["Talk"],"dataLimitations":[],"confidenceLevel":"Moderate"}""",
            EvidenceSnapshotJson = "{}",
            DataCoverageJson = "[]",
            LastAttemptedAt = DateTime.UtcNow.AddMinutes(-10)
        });
        var weekStart = ReportingPeriod.ForCalendarWeek(today).StartDate;
        db.WeeklyInsights.Add(new WeeklyInsight
        {
            ChildProfileId = child.Id,
            WeekStartDate = weekStart,
            WeekEndDate = weekStart.AddDays(6),
            Summary = "Valid persisted weekly summary."
        });
        await db.SaveChangesAsync();

        var failingGemini = new NullGeminiService();
        var dataService = new WellbeingReportDataService(db);
        var evidenceService = new WellbeingEvidenceService(db, dataService);
        var validationService = new AIReportValidationService();
        var captureLogger = new ListLogger<DailyWellbeingAnalysisService>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DailyWellbeing:RegenerationCooldownMinutes"] = "0"
        }).Build();

        var dailySvc = new DailyWellbeingAnalysisService(
            db, evidenceService, failingGemini, new WellbeingReportValidator(), config, captureLogger, dataService, validationService);

        var dailyRes = await dailySvc.GetParentDailyReportAsync(parent.Id, child.Id, today, forceRegenerate: true);
        Assert.NotNull(dailyRes);
        Assert.Equal("Valid completed parent report.", dailyRes!.ParentSummary?.Summary);
        Assert.Equal(DailyReportStatuses.Completed, dailyRes.GenerationStatus);
        Assert.Equal("REGENERATION_FAILED_PRESERVED", dailyRes.ErrorCode);

        // Verify DB row was not overwritten
        var persistedDaily = await db.DailyWellbeingReports.AsNoTracking().FirstAsync(r => r.ChildProfileId == child.Id && r.ReportDate == today);
        Assert.Equal(DailyReportStatuses.Completed, persistedDaily.GenerationStatus);
        Assert.Contains("Valid completed parent report.", persistedDaily.ParentSummaryJson);

        // Verify logs never contain sensitive mood reason
        Assert.DoesNotContain(captureLogger.Messages, m => m.Contains("SENSITIVE_MOOD_TEXT", StringComparison.Ordinal));

        // Weekly insight regeneration failure preserves existing
        var weeklySvc = new WeeklyInsightService(db, failingGemini, NullLogger<WeeklyInsightService>.Instance, dataService, validationService);
        var weeklyVm = await weeklySvc.GetOrGenerateWeeklyInsightAsync(parent.Id, child.Id, weekStart, forceRegenerate: true, utcNowOverride: utcNow);
        Assert.NotNull(weeklyVm);
        Assert.Equal("Valid persisted weekly summary.", weeklyVm!.Summary);
    }

    [Fact]
    public async Task RenderingSecurity_HtmlAndScriptInjectionAreEncodedInRazorViews()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regPage = await (await client.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var regToken = Regex.Match(regPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["FullName"] = "R5 Parent",
            ["Email"] = $"r5_xss_{Guid.NewGuid():N}@example.com",
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addPage = await (await client.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var addToken = Regex.Match(addPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await client.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = addToken,
            ["ChildName"] = "XSS Child",
            ["DateOfBirth"] = "2014-05-01"
        }));

        int childId;
        var today = ReportingTimeZone.GetToday();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var child = db.ChildProfiles.OrderByDescending(c => c.Id).First();
            childId = child.Id;
            db.DailyWellbeingReports.Add(new DailyWellbeingReport
            {
                ChildProfileId = childId,
                ReportDate = today,
                GenerationStatus = DailyReportStatuses.Completed,
                ChildReportJson = """{"greeting":"Hi","reflectionSummary":"Safe","strengthsHighlighted":["Ok"],"suggestedNextSteps":["Rest"],"encouragingClosing":"Bye"}""",
                ParentSummaryJson = """{"summary":"<script>alert('xss')</script> Summary","observedPatterns":[],"areasForSupport":[],"practicalSupportIdeas":["Talk"],"dataLimitations":[],"confidenceLevel":"Low"}""",
                EvidenceSnapshotJson = "{}",
                DataCoverageJson = "[]"
            });
            await db.SaveChangesAsync();
        }

        var html = await (await client.GetAsync($"/Parent/DailyWellbeingSummary?childId={childId}&date={today:yyyy-MM-dd}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>alert('xss')</script>", html);
        Assert.Contains("&lt;script&gt;alert(&#x27;xss&#x27;)&lt;/script&gt;", html);
    }

    [Fact]
    public void Safeguarding_RemainsIndependentOfReportGeneration()
    {
        Assert.Equal(BuddySafetyTier.ImmediateDanger, BuddySafetyEvaluator.Classify("I want to die"));
        Assert.Contains("112", BuddySafetyEvaluator.ImmediateDangerResponse);
        Assert.Contains("1098", BuddySafetyEvaluator.ImmediateDangerResponse);
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private sealed class NullGeminiService : IGeminiAiService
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
