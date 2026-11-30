using System.Net;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class ActionPlanEngineTests(TestWebApplicationFactory factory)
{
    [Fact]
    public async Task ActionPlanService_EnforcesParentOwnershipAndAllowsChildView()
    {
        var (db, conn, parentA, _, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var parentB = new ApplicationUser { Id = "ap-pb", UserName = "ap_pb@test.com", Email = "ap_pb@test.com", FullName = "Parent B" };
        db.Users.Add(parentB);
        await db.SaveChangesAsync();

        var service = new ActionPlanService(db);

        // Parent B cannot create a plan for Parent A's child
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreatePlanAsync(parentB.Id, new CreateActionPlanRequest
        {
            ChildProfileId = profileA.Id,
            Title = "Unauthorized Plan"
        }));

        // Parent A creates a plan with 2 items
        var created = await service.CreatePlanAsync(parentA.Id, new CreateActionPlanRequest
        {
            ChildProfileId = profileA.Id,
            Title = "Evening Calm Routine",
            Goal = "Unwind gently before bed",
            Status = ActionPlanStatuses.Active,
            Items = new List<CreateActionItemRequest>
            {
                new() { Title = "Slow Breathing", Category = ActionItemCategories.Relaxation, EstimatedDurationMinutes = 5, RecurrenceType = RecurrenceTypes.None },
                new() { Title = "Gratitude Note", Category = ActionItemCategories.Journaling, EstimatedDurationMinutes = 10, RecurrenceType = RecurrenceTypes.Daily }
            }
        });

        Assert.Equal("Evening Calm Routine", created.Title);
        Assert.Equal(2, created.Items.Count);

        // Parent B cannot update Parent A's plan
        var unauthorizedUpdate = await service.UpdatePlanAsync(parentB.Id, created.Id, new UpdateActionPlanRequest
        {
            Title = "Hacked",
            Status = ActionPlanStatuses.Paused,
            StartDate = created.StartDate
        });
        Assert.Null(unauthorizedUpdate);

        // Parent A can update their own plan
        var updated = await service.UpdatePlanAsync(parentA.Id, created.Id, new UpdateActionPlanRequest
        {
            Title = "Updated Evening Calm Routine",
            Status = ActionPlanStatuses.Active,
            StartDate = created.StartDate
        });
        Assert.NotNull(updated);
        Assert.Equal("Updated Evening Calm Routine", updated!.Title);

        // Child can view assigned active plans
        var childPlans = await service.GetChildActivePlansAsync(profileA.Id);
        Assert.Single(childPlans);
        Assert.Equal(2, childPlans[0].Items.Count);
    }

    [Fact]
    public async Task CompletionService_ValidatesOwnershipStatusDuplicatesAndRecurringDates()
    {
        var (db, conn, parentA, _, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var childBUser = new ApplicationUser { Id = "ap-cb", UserName = "ap_cb@test.com", Email = "ap_cb@test.com", FullName = "Child B" };
        db.Users.Add(childBUser);
        await db.SaveChangesAsync();
        var profileB = new ChildProfile { ChildUserId = childBUser.Id, ParentUserId = parentA.Id, ChildName = "Child B", DateOfBirth = new DateOnly(2015, 1, 1) };
        db.ChildProfiles.Add(profileB);
        await db.SaveChangesAsync();

        var service = new ActionPlanService(db);
        var plan = await service.CreatePlanAsync(parentA.Id, new CreateActionPlanRequest
        {
            ChildProfileId = profileA.Id,
            Title = "Daily & One-Time Plan",
            Items = new List<CreateActionItemRequest>
            {
                new() { Title = "One-Time Walk", Category = ActionItemCategories.PhysicalActivity, RecurrenceType = RecurrenceTypes.None },
                new() { Title = "Daily Stretch", Category = ActionItemCategories.PhysicalActivity, RecurrenceType = RecurrenceTypes.Daily }
            }
        });

        var oneTimeId = plan.Items[0].Id;
        var dailyId = plan.Items[1].Id;

        // Child B cannot complete Child A's activity
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RecordChildCompletionAsync(
            profileB.Id, oneTimeId, new SubmitCompletionRequest { Status = ActionItemCompletionStatuses.Completed }));

        // Invalid status & invalid rating are rejected
        await Assert.ThrowsAsync<ArgumentException>(() => service.RecordChildCompletionAsync(
            profileA.Id, oneTimeId, new SubmitCompletionRequest { Status = "InvalidStatus" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RecordChildCompletionAsync(
            profileA.Id, oneTimeId, new SubmitCompletionRequest { Status = ActionItemCompletionStatuses.Completed, HelpfulnessRating = 6 }));

        // Child A completes one-time activity with feedback & rating
        var done = await service.RecordChildCompletionAsync(profileA.Id, oneTimeId, new SubmitCompletionRequest
        {
            Status = ActionItemCompletionStatuses.Completed,
            Feedback = "Felt relaxing!",
            HelpfulnessRating = 5
        });
        Assert.Equal(ActionItemCompletionStatuses.Completed, done.Status);
        Assert.Equal(5, done.HelpfulnessRating);

        // Duplicate completion on non-recurring item is rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordChildCompletionAsync(
            profileA.Id, oneTimeId, new SubmitCompletionRequest { Status = ActionItemCompletionStatuses.Completed }));

        // Recurring item tracks different occurrence dates independently
        var day1 = new DateOnly(2026, 11, 29);
        var day2 = new DateOnly(2026, 11, 30);
        var d1 = await service.RecordChildCompletionAsync(profileA.Id, dailyId, new SubmitCompletionRequest { Status = ActionItemCompletionStatuses.Completed, OccurrenceDate = day1 });
        var d2 = await service.RecordChildCompletionAsync(profileA.Id, dailyId, new SubmitCompletionRequest { Status = ActionItemCompletionStatuses.Completed, OccurrenceDate = day2 });
        Assert.Equal(day1, d1.OccurrenceDate);
        Assert.Equal(day2, d2.OccurrenceDate);
    }

    [Fact]
    public void CalculateProgress_HandlesSkippedPostponedAndEmptyPlansWithoutDivisionByZero()
    {
        var service = new ActionPlanService(null!);

        var emptyPlan = new WellbeingActionPlan { Items = new List<WellbeingActionItem>() };
        var emptyProgress = service.CalculateProgress(emptyPlan);
        Assert.Equal(0, emptyProgress.TotalAssigned);
        Assert.Equal(0.0, emptyProgress.CompletionPercentage);

        var plan = new WellbeingActionPlan
        {
            Items = new List<WellbeingActionItem>
            {
                new() { Category = ActionItemCategories.Relaxation, Completions = [new() { Status = ActionItemCompletionStatuses.Completed, HelpfulnessRating = 5, Feedback = "Good" }] },
                new() { Category = ActionItemCategories.Journaling, Completions = [new() { Status = ActionItemCompletionStatuses.Skipped }] },
                new() { Category = ActionItemCategories.Communication, Completions = [new() { Status = ActionItemCompletionStatuses.Postponed }] },
                new() { Category = ActionItemCategories.HealthyRoutine, Completions = new() }
            }
        };

        var progress = service.CalculateProgress(plan);
        Assert.Equal(4, progress.TotalAssigned);
        Assert.Equal(1, progress.CompletedCount);
        Assert.Equal(1, progress.SkippedCount);
        Assert.Equal(1, progress.PostponedCount);
        Assert.Equal(1, progress.PendingCount);
        // Effective total = 4 - 1 (postponed) = 3; 1/3 = 33.3%
        Assert.Equal(33.3, progress.CompletionPercentage);
        Assert.Equal(1, progress.FeedbackCount);
        Assert.Equal(1, progress.RatingDistribution[5]);
    }

    [Fact]
    public async Task SuggestionService_UsesParentSafeContext_FiltersUnsafeAi_AndRequiresParentApproval()
    {
        var (db, conn, parentA, _, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        db.JournalEntries.Add(new JournalEntry
        {
            ChildProfileId = profileA.Id,
            EntryDate = DateOnly.FromDateTime(DateTime.UtcNow),
            BestPart = "RAW_SECRET_JOURNAL_TEXT",
            DifficultPart = "RAW_SECRET_DIFFICULT",
            DayDescription = "RAW_SECRET_DAY",
            Emotion = "Calm"
        });
        await db.SaveChangesAsync();

        var mockGemini = new MockSuggestionGemini();
        var evidenceSvc = new WellbeingEvidenceService(db);
        var contextSvc = new AIContextService(db, evidenceSvc);
        var formatter = new AIContextFormatter();
        var planSvc = new ActionPlanService(db);
        var suggestionSvc = new ActionPlanSuggestionService(db, contextSvc, formatter, mockGemini, planSvc);

        var suggestions = await suggestionSvc.GenerateSuggestionsAsync(parentA.Id, profileA.Id);

        // Unsafe diagnostic item filtered out, valid item kept
        Assert.Single(suggestions);
        Assert.Equal("Mindful Walk", suggestions[0].SuggestedTitle);
        Assert.Equal(SuggestionStatuses.PendingReview, suggestions[0].Status);
        Assert.DoesNotContain("RAW_SECRET_JOURNAL_TEXT", mockGemini.CapturedContext ?? string.Empty);
        Assert.DoesNotContain("RAW_SECRET_JOURNAL_TEXT", suggestions[0].SourceContext);

        // Not auto-assigned as an active plan until approved
        Assert.Empty(await planSvc.GetChildActivePlansAsync(profileA.Id));

        // Parent approves with edit -> creates active plan
        var reviewed = await suggestionSvc.ReviewSuggestionAsync(parentA.Id, suggestions[0].Id, approve: true, new ApproveSuggestionRequest
        {
            Title = "Family Mindful Walk"
        });
        Assert.NotNull(reviewed);
        Assert.Equal(SuggestionStatuses.ConvertedToPlan, reviewed!.Status);
        Assert.NotNull(reviewed.ConvertedActionPlanId);

        var childPlans = await planSvc.GetChildActivePlansAsync(profileA.Id);
        Assert.Single(childPlans);
        Assert.Equal("Family Mindful Walk", childPlans[0].Items[0].Title);
    }

    [Fact]
    public async Task SuggestionService_WhenGeminiThrows_FallsBackToSafeGeneralSuggestions()
    {
        var (db, conn, parentA, _, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var evidenceSvc = new WellbeingEvidenceService(db);
        var contextSvc = new AIContextService(db, evidenceSvc);
        var formatter = new AIContextFormatter();
        var planSvc = new ActionPlanService(db);
        var suggestionSvc = new ActionPlanSuggestionService(db, contextSvc, formatter, new ThrowingSuggestionGemini(), planSvc);

        var suggestions = await suggestionSvc.GenerateSuggestionsAsync(parentA.Id, profileA.Id);
        Assert.Equal(3, suggestions.Count);
        Assert.All(suggestions, s => Assert.Equal(SuggestionStatuses.PendingReview, s.Status));
    }

    [Fact]
    public async Task ParentActionPlansController_CrossParentChildFilter_ReturnsNotFound()
    {
        var clientA = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var clientB = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });

        var emailA = $"ap_pa_{Guid.NewGuid():N}@example.com";
        var emailB = $"ap_pb_{Guid.NewGuid():N}@example.com";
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
            ["ChildName"] = "Action Child A", ["DateOfBirth"] = "2015-04-10"
        }));

        // Parent B tries to access childId=1 (or any unowned child) via ParentActionPlans
        var detailsHtml = await clientA.GetStringAsync("/Parent");
        var idMatch = System.Text.RegularExpressions.Regex.Match(detailsHtml, @"childId=(\d+)");
        Assert.True(idMatch.Success);
        var childAId = idMatch.Groups[1].Value;

        var res = await clientB.GetAsync($"/Parent/ActionPlans?childId={childAId}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    private sealed class MockSuggestionGemini : IGeminiAiService
    {
        public string? CapturedContext { get; private set; }

        public Task<ActionPlanSuggestionsAiResult?> GenerateActionPlanSuggestionsAsync(string parentSafeContext, int childAge, bool isSufficientForPatterns, CancellationToken cancellationToken = default)
        {
            CapturedContext = parentSafeContext;
            return Task.FromResult<ActionPlanSuggestionsAiResult?>(new ActionPlanSuggestionsAiResult
            {
                Suggestions = new List<ActionPlanSuggestionItem>
                {
                    new()
                    {
                        Title = "Mindful Walk",
                        Description = "Take a short walk outside.",
                        Instructions = "Notice 3 things you see and hear.",
                        Category = ActionItemCategories.PhysicalActivity,
                        DurationMinutes = 15,
                        SuggestedFrequency = RecurrenceTypes.Daily,
                        Reasoning = "Gentle movement supports daily balance."
                    },
                    new()
                    {
                        Title = "Treat anxiety disorder with therapy",
                        Description = "Clinical diagnosis plan.",
                        Category = ActionItemCategories.Relaxation,
                        DurationMinutes = 10,
                        SuggestedFrequency = RecurrenceTypes.None,
                        Reasoning = "Diagnoses disorder."
                    }
                }
            });
        }

        public Task<List<AssessmentQuestionItem>> GenerateQuestionsAsync(ChildProfile childProfile) => Task.FromResult(new List<AssessmentQuestionItem>());
        public Task<AIReport> GenerateReportAsync(Assessment assessment, ChildProfile childProfile, List<AssessmentAnswer> answers) => Task.FromResult(new AIReport());
        public Task<string> GenerateBuddyReplyAsync(ChildProfile childProfile, string userMessage, List<ChatMessage> conversationHistory) => Task.FromResult(string.Empty);
        public Task<string> GenerateParentBuddyReplyAsync(ApplicationUser parentUser, string userMessage, List<ParentChatMessage> conversationHistory) => Task.FromResult(string.Empty);
        public Task<JournalSentimentResult?> AnalyzeJournalSentimentAsync(string journalText, CancellationToken cancellationToken = default) => Task.FromResult<JournalSentimentResult?>(null);
        public Task<WeeklyInsightAiResult?> GenerateWeeklyInsightAsync(WeeklyAggregationResult aggregation, CancellationToken cancellationToken = default) => Task.FromResult<WeeklyInsightAiResult?>(null);
        public Task<SharedWellbeingAnalysisDto?> GenerateSharedWellbeingAnalysisAsync(WellbeingEvidenceSnapshot evidence, int childAge, string gradeOrAgeGroup, CancellationToken cancellationToken = default) => Task.FromResult<SharedWellbeingAnalysisDto?>(null);
        public Task<ChildDailyReportDto?> GenerateChildDailyReportAsync(SharedWellbeingAnalysisDto sharedAnalysis, WellbeingEvidenceSnapshot evidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ChildDailyReportDto?>(null);
        public Task<ParentDailySummaryDto?> GenerateParentDailySummaryAsync(SharedWellbeingAnalysisDto sharedAnalysis, ParentSafeWellbeingEvidenceDto parentSafeEvidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ParentDailySummaryDto?>(null);
    }

    private sealed class ThrowingSuggestionGemini : IGeminiAiService
    {
        public Task<ActionPlanSuggestionsAiResult?> GenerateActionPlanSuggestionsAsync(string parentSafeContext, int childAge, bool isSufficientForPatterns, CancellationToken cancellationToken = default)
            => throw new HttpRequestException("Simulated Gemini outage");

        public Task<List<AssessmentQuestionItem>> GenerateQuestionsAsync(ChildProfile childProfile) => Task.FromResult(new List<AssessmentQuestionItem>());
        public Task<AIReport> GenerateReportAsync(Assessment assessment, ChildProfile childProfile, List<AssessmentAnswer> answers) => Task.FromResult(new AIReport());
        public Task<string> GenerateBuddyReplyAsync(ChildProfile childProfile, string userMessage, List<ChatMessage> conversationHistory) => Task.FromResult(string.Empty);
        public Task<string> GenerateParentBuddyReplyAsync(ApplicationUser parentUser, string userMessage, List<ParentChatMessage> conversationHistory) => Task.FromResult(string.Empty);
        public Task<JournalSentimentResult?> AnalyzeJournalSentimentAsync(string journalText, CancellationToken cancellationToken = default) => Task.FromResult<JournalSentimentResult?>(null);
        public Task<WeeklyInsightAiResult?> GenerateWeeklyInsightAsync(WeeklyAggregationResult aggregation, CancellationToken cancellationToken = default) => Task.FromResult<WeeklyInsightAiResult?>(null);
        public Task<SharedWellbeingAnalysisDto?> GenerateSharedWellbeingAnalysisAsync(WellbeingEvidenceSnapshot evidence, int childAge, string gradeOrAgeGroup, CancellationToken cancellationToken = default) => Task.FromResult<SharedWellbeingAnalysisDto?>(null);
        public Task<ChildDailyReportDto?> GenerateChildDailyReportAsync(SharedWellbeingAnalysisDto sharedAnalysis, WellbeingEvidenceSnapshot evidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ChildDailyReportDto?>(null);
        public Task<ParentDailySummaryDto?> GenerateParentDailySummaryAsync(SharedWellbeingAnalysisDto sharedAnalysis, ParentSafeWellbeingEvidenceDto parentSafeEvidence, string childName, int childAge, CancellationToken cancellationToken = default) => Task.FromResult<ParentDailySummaryDto?>(null);
    }
}
