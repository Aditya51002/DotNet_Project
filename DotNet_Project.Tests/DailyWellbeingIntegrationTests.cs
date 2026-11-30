using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class DailyWellbeingIntegrationTests
{
    private readonly TestWebApplicationFactory _factory;

    public DailyWellbeingIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DailyReport_ApisAndViews_EnforceRoleAuth_Ownership_DtoIsolation_AndRenderDashboards()
    {
        var parentA = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var parentB = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var childClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var anonClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        // 1. Register Parent A & Parent B
        await RegisterParentAsync(parentA, "Daily Parent A", $"dpa_{Guid.NewGuid():N}@example.com");
        await RegisterParentAsync(parentB, "Daily Parent B", $"dpb_{Guid.NewGuid():N}@example.com");

        // 2. Parent A creates Child
        var addPage = await (await parentA.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var addToken = Regex.Match(addPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        var addRes = await parentA.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = addToken,
            ["ChildName"] = "Daily Child",
            ["DateOfBirth"] = "2015-04-04"
        }));
        var credHtml = await addRes.Content.ReadAsStringAsync();
        var childIdStr = Regex.Match(credHtml, @"id=""credChildId""[^>]*>([^<]+)<").Groups[1].Value.Trim();
        var tempPwd = WebUtility.HtmlDecode(Regex.Match(credHtml, @"id=""credTempPassword""[^>]*>([^<]+)<").Groups[1].Value.Trim());

        int childProfileId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            childProfileId = (await db.ChildProfiles.FirstAsync(c => c.ChildUser.UserName == childIdStr)).Id;
        }

        // 3. Log in Child & change password
        var childLoginPage = await (await childClient.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var loginToken = Regex.Match(childLoginPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = loginToken,
            ["UserNameOrEmail"] = childIdStr,
            ["Password"] = tempPwd
        }));
        var changePwdPage = await (await childClient.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var cpToken = Regex.Match(changePwdPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await childClient.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = cpToken,
            ["CurrentPassword"] = tempPwd,
            ["NewPassword"] = "ChildPass1!",
            ["ConfirmNewPassword"] = "ChildPass1!"
        }));

        // 4. Unauthenticated access rejected
        var anonRes = await anonClient.GetAsync("/api/daily-report/child/today");
        Assert.True(anonRes.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);

        // 5. Role isolation
        Assert.Equal(HttpStatusCode.Forbidden, (await childClient.GetAsync($"/api/daily-report/parent/today?childId={childProfileId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await parentA.GetAsync("/api/daily-report/child/today")).StatusCode);

        // 6. Cross-parent ownership isolation
        Assert.Equal(HttpStatusCode.NotFound, (await parentB.GetAsync($"/api/daily-report/parent/today?childId={childProfileId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await parentB.GetAsync($"/api/daily-report/parent/history?childId={childProfileId}")).StatusCode);
        var p2SummaryRes = await parentB.GetAsync($"/Parent/DailyWellbeingSummary?childId={childProfileId}");
        Assert.Equal(HttpStatusCode.Redirect, p2SummaryRes.StatusCode);
        Assert.Contains("AccessDenied", p2SummaryRes.Headers.Location?.ToString() ?? string.Empty);

        // 7. Child API returns ONLY ChildDailyReportDto (no parentSummary or evidenceSnapshot)
        var childTodayRes = await childClient.GetAsync("/api/daily-report/child/today");
        Assert.Equal(HttpStatusCode.OK, childTodayRes.StatusCode);
        var childJson = await childTodayRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("parentSummary", childJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evidenceSnapshot", childJson, StringComparison.OrdinalIgnoreCase);
        var childDto = JsonSerializer.Deserialize<ChildDailyReportDto>(childJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(childDto);
        Assert.False(string.IsNullOrWhiteSpace(childDto!.Greeting));

        var childHistoryRes = await childClient.GetAsync("/api/daily-report/child/history");
        Assert.Equal(HttpStatusCode.OK, childHistoryRes.StatusCode);

        // 8. Parent API returns ONLY ParentDailySummaryDto (no childReport or DailyWellbeingReport entity)
        var parentTodayRes = await parentA.GetAsync($"/api/daily-report/parent/today?childId={childProfileId}");
        Assert.Equal(HttpStatusCode.OK, parentTodayRes.StatusCode);
        var parentJson = await parentTodayRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("childReport", parentJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evidenceSnapshot", parentJson, StringComparison.OrdinalIgnoreCase);
        var parentDto = JsonSerializer.Deserialize<ParentDailySummaryDto>(parentJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(parentDto);
        Assert.False(string.IsNullOrWhiteSpace(parentDto!.Summary));

        var parentHistoryRes = await parentA.GetAsync($"/api/daily-report/parent/history?childId={childProfileId}");
        Assert.Equal(HttpStatusCode.OK, parentHistoryRes.StatusCode);

        // 9. Dashboards & views render cleanly
        var childDashHtml = await (await childClient.GetAsync("/Child/Index")).Content.ReadAsStringAsync();
        Assert.Contains("My Daily Insights", childDashHtml);

        var childInsightsHtml = await (await childClient.GetAsync("/Child/DailyInsights")).Content.ReadAsStringAsync();
        Assert.Contains("My Daily Reflection", childInsightsHtml);
        Assert.Contains("not a medical or clinical diagnosis", childInsightsHtml, StringComparison.OrdinalIgnoreCase);

        var parentDetailsHtml = await (await parentA.GetAsync($"/Parent/ChildDetails/{childProfileId}")).Content.ReadAsStringAsync();
        Assert.Contains("Daily Wellbeing Summary", parentDetailsHtml);

        var parentSummaryHtml = await (await parentA.GetAsync($"/Parent/DailyWellbeingSummary?childId={childProfileId}")).Content.ReadAsStringAsync();
        Assert.Contains("Daily Wellbeing Summary", parentSummaryHtml);
        Assert.Contains("not a clinical assessment or diagnosis", parentSummaryHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StaleMarking_Cooldown_AndBackgroundWorker_BehaveCorrectly()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gemini:Model"] = "gemini-test-model",
            ["DailyWellbeing:ExecutionTimeIst"] = "20:00",
            ["DailyWellbeing:RegenerationCooldownMinutes"] = "10"
        }).Build();

        var istNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, WeeklyInsightService.GetKolkataTimeZone());
        var todayIst = DateOnly.FromDateTime(istNow);

        var analysisService = new DailyWellbeingAnalysisService(
            db,
            new WellbeingEvidenceService(db),
            TestGeminiFactory.CreateTestService(),
            new WellbeingReportValidator(),
            config,
            NullLogger<DailyWellbeingAnalysisService>.Instance);

        // Generate initial report for today
        var first = await analysisService.GetOrGenerateDailyReportAsync(child.Id, todayIst);
        Assert.NotNull(first);

        // Cooldown blocks immediate forceRegenerate
        var cooled = await analysisService.GetOrGenerateDailyReportAsync(child.Id, todayIst, forceRegenerate: true);
        Assert.True(cooled!.CooldownActive);
        Assert.True(cooled.CooldownRemainingSeconds > 0);

        // Adding a mood entry via MoodService marks today's report Stale
        var moodService = new MoodService(db, analysisService);
        var (moodRes, moodErr) = await moodService.CheckInAsync(child.Id, new MoodCheckInRequest { Mood = "Good" });
        Assert.Null(moodErr);
        Assert.NotNull(moodRes);

        var entity = await db.DailyWellbeingReports.SingleAsync(r => r.ChildProfileId == child.Id && r.ReportDate == todayIst);
        Assert.Equal(DailyReportStatuses.Stale, entity.GenerationStatus);

        // Worker skips before 20:00 IST and processes at 20:30 IST
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton<IDailyWellbeingAnalysisService>(analysisService);
        using var provider = services.BuildServiceProvider();

        var worker = new DailyWellbeingBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            config,
            NullLogger<DailyWellbeingBackgroundService>.Instance);

        var istZone = WeeklyInsightService.GetKolkataTimeZone();
        var beforeTimeUtc = TimeZoneInfo.ConvertTimeToUtc(todayIst.ToDateTime(new TimeOnly(19, 30)), istZone);
        Assert.Equal(0, await worker.RunOnceAsync(CancellationToken.None, beforeTimeUtc));

        var afterTimeUtc = TimeZoneInfo.ConvertTimeToUtc(todayIst.ToDateTime(new TimeOnly(20, 30)), istZone);
        Assert.Equal(1, await worker.RunOnceAsync(CancellationToken.None, afterTimeUtc));
    }

    private static async Task RegisterParentAsync(HttpClient client, string fullName, string email)
    {
        var regPage = await (await client.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var token = Regex.Match(regPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["FullName"] = fullName,
            ["Email"] = email,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));
    }
}
