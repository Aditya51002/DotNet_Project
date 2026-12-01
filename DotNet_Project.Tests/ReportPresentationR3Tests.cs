using System.Net;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

public class ReportPresentationR3Tests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReportPresentationR3Tests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void ReportDisplayHelper_MapsRawNames_MoodCategories_AndWordBoundaryTruncation()
    {
        Assert.Equal("Mood check-ins", ReportDisplayHelper.GetCoverageSourceLabel("MoodEntries"));
        Assert.Equal("Journal entries", ReportDisplayHelper.GetCoverageSourceLabel("JournalEntries"));
        Assert.Equal("Assessments completed", ReportDisplayHelper.GetCoverageSourceLabel("Assessments"));
        Assert.Equal("Relaxation sessions", ReportDisplayHelper.GetCoverageSourceLabel("ExerciseSessions"));

        var (lowCss, _, lowLabel) = ReportDisplayHelper.GetMoodPresentation("Low");
        var (worriedCss, _, worriedLabel) = ReportDisplayHelper.GetMoodPresentation("Worried");
        var (goodCss, _, goodLabel) = ReportDisplayHelper.GetMoodPresentation("Good");
        var (okayCss, _, okayLabel) = ReportDisplayHelper.GetMoodPresentation("Okay");

        Assert.DoesNotContain("success", lowCss);
        Assert.DoesNotContain("danger", lowCss);
        Assert.Equal("Gentle attention", lowLabel);
        Assert.DoesNotContain("success", worriedCss);
        Assert.Equal("Gentle attention", worriedLabel);
        Assert.Contains("success", goodCss);
        Assert.Equal("Positive", goodLabel);
        Assert.Equal("Neutral", okayLabel);
        Assert.Contains("bg-light", okayCss);

        var truncated = ReportDisplayHelper.TruncateOnWordBoundary("One two three four five six seven", 15);
        Assert.EndsWith("…", truncated);
        Assert.DoesNotContain("...", truncated);
    }

    [Fact]
    public async Task AllThreeParentReportPages_RenderCleanLabels_SeparatedFindings_AndProtectPrivacy()
    {
        var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = true });
        var email = $"r3_parent_{Guid.NewGuid():N}@example.com";
        await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "R3 Parent",
            ["Email"] = email,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        await client.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ChildName"] = "Sam R3",
            ["DateOfBirth"] = "2014-06-01"
        }));

        int childId;
        int assessmentId;
        var today = ReportingTimeZone.GetToday();
        var utcNow = ReportingTimeZone.LocalStartToUtc(today).AddHours(10);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var child = db.ChildProfiles.OrderByDescending(c => c.Id).First();
            childId = child.Id;

            db.MoodEntries.AddRange(
                new MoodEntry { ChildProfileId = childId, Mood = "Worried", Reason = "PRIVATE_MOOD_REASON", CreatedAt = utcNow.AddHours(-2) },
                new MoodEntry { ChildProfileId = childId, Mood = "Worried", CreatedAt = utcNow.AddHours(-1) },
                new MoodEntry { ChildProfileId = childId, Mood = "Good", CreatedAt = utcNow }
            );
            db.JournalEntries.Add(new JournalEntry
            {
                ChildProfileId = childId,
                EntryDate = today,
                BestPart = "PRIVATE_JOURNAL_TEXT",
                DifficultPart = "PRIVATE_DIFFICULT_TEXT",
                DayDescription = "PRIVATE_DAY_TEXT",
                CreatedAt = utcNow
            });
            db.ExerciseSessions.Add(new ExerciseSession
            {
                ChildProfileId = childId,
                ExerciseType = "Breathing",
                DurationSeconds = 120,
                WasCompleted = true,
                CompletedAt = utcNow
            });
            var assessment = new Assessment
            {
                ChildProfileId = childId,
                AssessmentDate = today,
                Status = "Submitted",
                CreatedAt = utcNow
            };
            db.Assessments.Add(assessment);
            await db.SaveChangesAsync();
            assessmentId = assessment.Id;

            db.AIReports.Add(new AIReport
            {
                AssessmentId = assessmentId,
                Summary = "Qualitative summary.",
                Strengths = "- Positive engagement",
                AreasOfConcern = "- Continue gentle check-ins",
                Suggestions = "- Keep open dialogue",
                OverallPattern = "Steady"
            });
            await db.SaveChangesAsync();
        }

        // 1. Daily Wellbeing Summary
        var dailyHtml = await (await client.GetAsync($"/Parent/DailyWellbeingSummary?childId={childId}&date={today:yyyy-MM-dd}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Positive Indicators", dailyHtml);
        Assert.DoesNotContain("MoodEntries", dailyHtml);
        Assert.DoesNotContain("JournalEntries", dailyHtml);
        Assert.DoesNotContain("ExerciseSessions", dailyHtml);
        Assert.DoesNotContain("PRIVATE_MOOD_REASON", dailyHtml);
        Assert.DoesNotContain("PRIVATE_JOURNAL_TEXT", dailyHtml);
        Assert.DoesNotContain("finding-001", dailyHtml);
        Assert.Contains("Rolling 7-day window:", dailyHtml);
        Assert.Contains("Mood check-ins", dailyHtml);
        Assert.Contains("Recorded observation", dailyHtml);
        Assert.Contains("What this might suggest", dailyHtml);

        // 2. Weekly Insights
        var weekStart = ReportingPeriod.ForCalendarWeek(today).StartDate;
        var weeklyHtml = await (await client.GetAsync($"/Parent/WeeklyInsights?childId={childId}&weekStart={weekStart:yyyy-MM-dd}")).Content.ReadAsStringAsync();
        Assert.Contains("Calendar week:", weeklyHtml);
        Assert.Contains("Recorded observation", weeklyHtml);
        Assert.DoesNotContain("PRIVATE_MOOD_REASON", weeklyHtml);
        Assert.DoesNotContain("PRIVATE_JOURNAL_TEXT", weeklyHtml);

        // 3. Detailed Report
        var reportHtml = await (await client.GetAsync($"/Parent/Report?id={assessmentId}&childId={childId}")).Content.ReadAsStringAsync();
        Assert.Contains("Recorded observation", reportHtml);
        Assert.Contains("7-day context coverage", reportHtml);
        Assert.DoesNotContain("Wellbeing score", reportHtml);
        Assert.DoesNotContain("Coping score", reportHtml);
        Assert.DoesNotContain("Connection score", reportHtml);
        Assert.DoesNotContain("Lifestyle score", reportHtml);
    }
}
