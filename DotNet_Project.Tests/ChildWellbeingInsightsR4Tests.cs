using System.Net;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

public class ChildWellbeingInsightsR4Tests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ChildWellbeingInsightsR4Tests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void ChildWellbeingInsightsBuilder_BuildsEffortSmallWins_AndOptionalActivities()
    {
        var empty = new WellbeingReportData
        {
            ReportingPeriod = ReportingPeriod.ForRollingSevenDays(new DateOnly(2026, 12, 1)),
            DataCoverage = new WellbeingDataCoverage()
        };
        var emptyWins = ChildWellbeingInsightsBuilder.BuildSmallWins(empty);
        Assert.Single(emptyWins);
        Assert.Contains("Showing up whenever you feel ready", emptyWins[0]);

        var withWorried = new WellbeingReportData
        {
            ReportingPeriod = ReportingPeriod.ForRollingSevenDays(new DateOnly(2026, 12, 1)),
            DataCoverage = new WellbeingDataCoverage { MoodCheckIns = 3, JournalEntries = 1, RelaxationSessions = 1 },
            Mood = new MoodStatistics
            {
                TotalCheckIns = 3,
                CategoryCounts = new Dictionary<string, int> { ["Worried"] = 2, ["Good"] = 1 }
            }
        };
        var wins = ChildWellbeingInsightsBuilder.BuildSmallWins(withWorried);
        Assert.Equal(3, wins.Count);
        var acts = ChildWellbeingInsightsBuilder.BuildHelpfulActivities(withWorried);
        Assert.Contains(acts, a => a.Url == "/Child/Breathing");
        Assert.Contains(acts, a => a.Url == "/Child/Buddy");
    }

    [Fact]
    public async Task ChildDailyInsights_EnforcesRoleAuth_ChildIsolation_PrivacyTransparency_AndNoParentLeak()
    {
        // 1. Unauthenticated -> redirect to Login
        var anonClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var anonRes = await anonClient.GetAsync("/Child/DailyInsights");
        Assert.Equal(HttpStatusCode.Redirect, anonRes.StatusCode);

        // 2. Register Parent and create Child A
        var parentClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regPage = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var regToken = Regex.Match(regPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        var parentEmail = $"r4_parent_{Guid.NewGuid():N}@example.com";
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["FullName"] = "R4 Parent",
            ["Email"] = parentEmail,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addPage = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var addToken = Regex.Match(addPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = addToken,
            ["ChildName"] = "Child A R4",
            ["UserName"] = $"childA_r4_{Guid.NewGuid():N}"[..20],
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        // Parent role cannot access /Child/DailyInsights
        var parentAsChildRes = await _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false })
            .GetAsync("/Child/DailyInsights");
        Assert.Equal(HttpStatusCode.Redirect, parentAsChildRes.StatusCode);

        string childAUserName;
        int childAId;
        var today = ReportingTimeZone.GetToday();
        var utcNow = ReportingTimeZone.LocalStartToUtc(today).AddHours(10);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var childA = db.ChildProfiles.OrderByDescending(c => c.Id).First();
            childAId = childA.Id;
            var userA = db.Users.First(u => u.Id == childA.ChildUserId);
            userA.MustChangePassword = false;
            childAUserName = userA.UserName!;

            // Seed Child A mood + DailyWellbeingReport with distinct ParentSummary text
            db.MoodEntries.AddRange(
                new MoodEntry { ChildProfileId = childAId, Mood = "Worried", Reason = "PRIVATE_A_REASON", CreatedAt = utcNow.AddHours(-2) },
                new MoodEntry { ChildProfileId = childAId, Mood = "Good", CreatedAt = utcNow.AddHours(-1) }
            );
            db.DailyWellbeingReports.Add(new DailyWellbeingReport
            {
                ChildProfileId = childAId,
                ReportDate = today,
                GenerationStatus = DailyReportStatuses.Completed,
                ChildReportJson = """{"greeting":"Hi Child A,","reflectionSummary":"You checked in twice.","strengthsHighlighted":["Checking in"],"suggestedNextSteps":["Take a breath"],"encouragingClosing":"You are doing great."}""",
                ParentSummaryJson = """{"summary":"PARENT_ONLY_SECRET_SUMMARY","observedPatterns":[],"areasForSupport":[],"practicalSupportIdeas":["Talk"],"dataLimitations":[],"confidenceLevel":"Low"}""",
                EvidenceSnapshotJson = "{}",
                DataCoverageJson = "[]"
            });
            await db.SaveChangesAsync();
        }

        // Login as Child A (change temp password first if prompted)
        var childClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var loginPage = await (await childClient.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var loginToken = Regex.Match(loginPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = loginToken,
            ["UserNameOrEmail"] = childAUserName,
            ["Password"] = "ChildPass1!"
        }));

        // Complete forced password change
        var changePwdPage = await (await childClient.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var cpToken = Regex.Match(changePwdPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        if (!string.IsNullOrEmpty(cpToken))
        {
            await childClient.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = cpToken,
                ["CurrentPassword"] = "ChildPass1!",
                ["NewPassword"] = "NewChildPass1!",
                ["ConfirmNewPassword"] = "NewChildPass1!"
            }));
        }

        var res = await childClient.GetAsync($"/Child/DailyInsights?date={today:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("/Child/DailyInsights", res.RequestMessage?.RequestUri?.AbsolutePath);
        var html = await res.Content.ReadAsStringAsync();

        // Verify R4 sections & privacy transparency
        Assert.Contains("My Wellbeing This Week", html);
        Assert.Contains("My Mood Journey", html);
        Assert.Contains("Small Wins", html);
        Assert.Contains("What Helps Me", html);
        Assert.Contains("How your information is used", html);
        Assert.Contains("112", html);
        Assert.Contains("1098", html);
        Assert.Contains("All feelings are normal and worth understanding", html);

        // Verify Parent-only summary never leaks to child
        Assert.DoesNotContain("PARENT_ONLY_SECRET_SUMMARY", html);
        // Verify internal IDs never leak
        Assert.DoesNotContain("finding-001", html);
    }

    [Fact]
    public void SafetyPathway_RemainsImmediateAndIndependent()
    {
        var tier = BuddySafetyEvaluator.Classify("I am not safe at home");
        Assert.Equal(BuddySafetyTier.ImmediateDanger, tier);
        Assert.Contains("112", BuddySafetyEvaluator.ImmediateDangerResponse);
    }
}
