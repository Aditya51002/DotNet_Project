using System.Net;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNet_Project.Tests;

public class ReportDataFoundationR1Tests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReportDataFoundationR1Tests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DateWindow_HalfOpenBoundaries_MonthAndYearTransitions_AreExact()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        // Year-crossing calendar week: Mon 2025-12-29 .. Sun 2026-01-04 (Asia/Kolkata)
        var period = ReportingPeriod.ForCalendarWeek(new DateOnly(2025, 12, 31));
        Assert.Equal(new DateOnly(2025, 12, 29), period.StartDate);
        Assert.Equal(new DateOnly(2026, 1, 4), period.EndDate);
        Assert.Equal(new DateOnly(2026, 1, 5), period.EndExclusiveDate);

        // 2025-12-29 00:00:00 IST == 2025-12-28 18:30:00 UTC
        var startUtc = period.StartUtcInclusive;
        // 2026-01-05 00:00:00 IST == 2026-01-04 18:30:00 UTC
        var endExclusiveUtc = period.EndUtcExclusive;

        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = child.Id, Mood = "Low", CreatedAt = startUtc.AddSeconds(-1) },      // outside (before start)
            new MoodEntry { ChildProfileId = child.Id, Mood = "Great", CreatedAt = startUtc },                    // inside (exact start)
            new MoodEntry { ChildProfileId = child.Id, Mood = "Good", CreatedAt = endExclusiveUtc.AddSeconds(-1) }, // inside (just before end)
            new MoodEntry { ChildProfileId = child.Id, Mood = "Worried", CreatedAt = endExclusiveUtc }            // outside (exact end)
        );
        await db.SaveChangesAsync();

        var service = new WellbeingReportDataService(db);
        var data = await service.GetReportDataAsync(child.Id, period);

        Assert.NotNull(data);
        Assert.Equal(2, data!.Mood.TotalCheckIns);
        Assert.Equal(1, data.Mood.CategoryCounts["Great"]);
        Assert.Equal(1, data.Mood.CategoryCounts["Good"]);
        Assert.False(data.Mood.CategoryCounts.ContainsKey("Low"));
        Assert.False(data.Mood.CategoryCounts.ContainsKey("Worried"));
    }

    [Fact]
    public async Task DateWindow_MonthTransition_AndRollingSevenDays_ConsistentAcrossServices()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        // Rolling 7-day window ending 2026-12-01 IST -> 2026-11-25 .. 2026-12-01 (crosses Nov->Dec)
        var utcNow = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var period = ReportingPeriod.ForRollingSevenDays(new DateOnly(2026, 12, 1));
        Assert.Equal(new DateOnly(2026, 11, 25), period.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 1), period.EndDate);

        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = child.Id, Mood = "Good", CreatedAt = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc) },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Great", CreatedAt = new DateTime(2026, 11, 30, 19, 0, 0, DateTimeKind.Utc) } // 2026-12-01 00:30 IST
        );
        db.JournalEntries.Add(new JournalEntry
        {
            ChildProfileId = child.Id,
            EntryDate = new DateOnly(2026, 11, 30),
            BestPart = "Read a book",
            DifficultPart = "Homework",
            DayDescription = "Good day",
            CreatedAt = new DateTime(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc)
        });
        db.ExerciseSessions.Add(new ExerciseSession
        {
            ChildProfileId = child.Id,
            ExerciseType = "Breathing",
            DurationSeconds = 120,
            WasCompleted = true,
            CompletedAt = new DateTime(2026, 12, 1, 5, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        var reportDataService = new WellbeingReportDataService(db);
        var evidenceService = new WellbeingEvidenceService(db, reportDataService);

        var data = await reportDataService.GetReportDataAsync(child.Id, period);
        var snapshot = await evidenceService.BuildEvidenceSnapshotAsync(child.Id, utcNow);

        Assert.NotNull(data);
        Assert.NotNull(snapshot);
        Assert.Equal(data!.DataCoverage.MoodCheckIns, snapshot!.MoodDistribution.Values.Sum());
        Assert.Equal(2, data.DataCoverage.MoodCheckIns);
        Assert.Equal(1, data.DataCoverage.JournalEntries);
        Assert.Equal(1, data.DataCoverage.RelaxationSessions);
        Assert.Equal(0, data.DataCoverage.Assessments);
        Assert.Null(snapshot.LatestAssessmentDomainSummary);
    }

    [Fact]
    public async Task Aggregation_WeeklyAndReportDataService_MatchOnIdenticalCalendarWeek()
    {
        var (db, conn, parent, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var weekStart = new DateOnly(2026, 11, 23);
        var period = ReportingPeriod.ForCalendarWeek(weekStart);

        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = child.Id, Mood = "Okay", CreatedAt = new DateTime(2026, 11, 24, 9, 0, 0, DateTimeKind.Utc) },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Good", CreatedAt = new DateTime(2026, 11, 25, 9, 0, 0, DateTimeKind.Utc) }
        );
        db.ExerciseSessions.Add(new ExerciseSession
        {
            ChildProfileId = child.Id,
            ExerciseType = "Grounding",
            DurationSeconds = 90,
            WasCompleted = true,
            CompletedAt = new DateTime(2026, 11, 26, 9, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        var reportDataService = new WellbeingReportDataService(db);
        var weeklyService = new WeeklyInsightService(db, new StubGemini(), NullLogger<WeeklyInsightService>.Instance, reportDataService);

        var reportData = await reportDataService.GetParentReportDataAsync(parent.Id, child.Id, period);
        var weeklyAgg = await weeklyService.AggregateWeekAsync(child.Id, weekStart, new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc));

        Assert.NotNull(reportData);
        Assert.Equal(reportData!.DataCoverage.MoodCheckIns, weeklyAgg.TotalMoodCheckIns);
        Assert.Equal(reportData.DataCoverage.JournalEntries, weeklyAgg.TotalJournalEntries);
        Assert.Equal(reportData.DataCoverage.RelaxationSessions, weeklyAgg.TotalRelaxationSessions);
    }

    [Fact]
    public async Task Aggregation_EmptyData_AndCrossParentIsolation()
    {
        var (db, conn, parentA, _, childA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var reportDataService = new WellbeingReportDataService(db);
        var period = ReportingPeriod.ForRollingSevenDays(new DateOnly(2026, 12, 1));

        // Empty dataset: missing != negative
        var emptyData = await reportDataService.GetParentReportDataAsync(parentA.Id, childA.Id, period);
        Assert.NotNull(emptyData);
        Assert.False(emptyData!.DataCoverage.HasAnyData);
        Assert.False(emptyData.DataCoverage.IsSufficientForPatterns);
        Assert.True(emptyData.Mood.HasMissingData);
        Assert.True(emptyData.Journal.HasMissingData);
        Assert.Equal(4, emptyData.DataCoverage.MissingSources.Count);

        // Unauthorized parent cannot access child data
        var unauthorized = await reportDataService.GetParentReportDataAsync("other-parent-id", childA.Id, period);
        Assert.Null(unauthorized);
    }

    [Fact]
    public void ChildProfilePolicy_AgeCalculation_BirthdayBoundary_AndAdultHandling()
    {
        var dob = new DateOnly(2014, 12, 1);

        // Day before 12th birthday -> 11
        Assert.Equal(11, ChildProfilePolicy.CalculateAge(dob, new DateOnly(2026, 11, 30)));
        // On 12th birthday -> 12
        Assert.Equal(12, ChildProfilePolicy.CalculateAge(dob, new DateOnly(2026, 12, 1)));

        // Valid child age (12)
        var valid = ChildProfilePolicy.ValidateDateOfBirth(dob, new DateOnly(2026, 12, 1));
        Assert.True(valid.IsValid);
        Assert.Equal(12, valid.Age);
        Assert.False(valid.IsAdultOrOutOfRange);

        // Invalid adult age (22)
        var adultDob = new DateOnly(2004, 1, 1);
        var adultCheck = ChildProfilePolicy.ValidateDateOfBirth(adultDob, new DateOnly(2026, 12, 1));
        Assert.False(adultCheck.IsValid);
        Assert.Equal(22, adultCheck.Age);
        Assert.True(adultCheck.IsAdultOrOutOfRange);

        // Invalid underage (3)
        var toddlerCheck = ChildProfilePolicy.ValidateDateOfBirth(new DateOnly(2023, 1, 1), new DateOnly(2026, 12, 1));
        Assert.False(toddlerCheck.IsValid);
        Assert.Equal(3, toddlerCheck.Age);

        // Existing adult profile summary & neutral pronoun fallback
        var adultProfile = new ChildProfile { Id = 99, ChildName = "Demo Adult", DateOfBirth = adultDob };
        var summary = ChildProfilePolicy.BuildSummary(adultProfile, new DateOnly(2026, 12, 1));
        Assert.False(summary.IsSupportedChildAge);
        Assert.True(summary.IsAdultOrOutOfRange);
        Assert.Equal("AdultOrOutOfRange", summary.ProfileClassification);
        Assert.Equal("they/them", summary.PreferredPronoun);
        Assert.Contains("Adult / Out-of-Range Profile (Age 22)", ChildProfilePolicy.FormatAgeDisplay(summary));

        // Missing DOB
        var missingDobSummary = ChildProfilePolicy.BuildSummary(new ChildProfile { Id = 100, ChildName = "NoDob" }, new DateOnly(2026, 12, 1));
        Assert.Equal("MissingDob", missingDobSummary.ProfileClassification);
        Assert.Equal("they/them", missingDobSummary.PreferredPronoun);
    }

    [Fact]
    public async Task AddChild_RejectsAdultAge22_AndReportDoesNotShowUnsupportedPercentageScores()
    {
        var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Register a parent
        var email = $"r1_parent_{Guid.NewGuid():N}@example.com";
        await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "R1 Parent",
            ["Email"] = email,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        // Attempt to add an adult (age 22) as a child -> should fail validation (200 with validation error, not redirect)
        var addAdultRes = await client.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ChildName"] = "Adult User",
            ["DateOfBirth"] = "2004-01-01"
        }));
        Assert.Equal(HttpStatusCode.OK, addAdultRes.StatusCode);
        var addAdultHtml = await addAdultRes.Content.ReadAsStringAsync();
        Assert.Contains("Adult profiles cannot be registered as children", addAdultHtml);

        // Add valid child (age 12)
        var addChildRes = await client.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ChildName"] = "Valid Child",
            ["DateOfBirth"] = "2014-05-01"
        }));
        Assert.Equal(HttpStatusCode.Redirect, addChildRes.StatusCode);

        // Seed an assessment + report and verify /Parent/Report does not render unsupported score labels
        int childId;
        int assessmentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var child = db.ChildProfiles.OrderByDescending(c => c.Id).First();
            childId = child.Id;
            var assessment = new Assessment
            {
                ChildProfileId = childId,
                AssessmentDate = new DateOnly(2026, 12, 1),
                Status = "Submitted"
            };
            db.Assessments.Add(assessment);
            await db.SaveChangesAsync();
            assessmentId = assessment.Id;
            db.AIReports.Add(new AIReport
            {
                AssessmentId = assessmentId,
                Summary = "Qualitative summary only.",
                Strengths = "Positive engagement",
                AreasOfConcern = "Keep checking in",
                Suggestions = "Talk openly",
                OverallPattern = "Steady",
                CategoryScoresJson = "{\"EmotionalWellbeing\":85}"
            });
            await db.SaveChangesAsync();
        }

        var reportRes = await client.GetAsync($"/Parent/Report?id={assessmentId}&childId={childId}");
        Assert.Equal(HttpStatusCode.OK, reportRes.StatusCode);
        var reportHtml = await reportRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Wellbeing score", reportHtml);
        Assert.DoesNotContain("Coping score", reportHtml);
        Assert.DoesNotContain("Connection score", reportHtml);
        Assert.DoesNotContain("Lifestyle score", reportHtml);
        Assert.Contains("7-day context coverage", reportHtml);
    }

    private sealed class StubGemini : IGeminiAiService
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
