using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Capabilities.Execution;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class WorkerContextIntelligenceH8Tests(TestWebApplicationFactory factory)
{
    private static string ExtractAntiforgery(string html) =>
        Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

    private async Task<(HttpClient Client, string ParentId, int ChildId)> RegisterParentWithChildAsync(string childName)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regHtml = await (await client.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var email = $"h8_p_{Guid.NewGuid():N}@test.com";
        await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(regHtml),
            ["FullName"] = "H8 Parent",
            ["Email"] = email,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addHtml = await (await client.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var childUser = $"h8_c_{Guid.NewGuid():N}"[..18];
        await client.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(addHtml),
            ["ChildName"] = childName,
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var parent = await db.Users.FirstAsync(u => u.Email == email);
        var child = await db.Users.FirstAsync(u => u.UserName == childUser);
        var cp = await db.ChildProfiles.FirstAsync(c => c.ChildUserId == child.Id);
        return (client, parent.Id, cp.Id);
    }

    [Fact]
    public async Task H8_ContextEngine_PersistsAcrossTurns_AndClearsOnEndConversation()
    {
        var (parentClient, parentId, childId) = await RegisterParentWithChildAsync("Shreyansh");
        var convId = $"pconv-h8-{Guid.NewGuid():N}";

        using (var scope = factory.Services.CreateScope())
        {
            var ctxSvc = scope.ServiceProvider.GetRequiredService<IMindCareContextService>();
            await ctxSvc.SaveConversationContextAsync(parentId, "Parent", convId, new ConversationContextDto
            {
                ConversationId = convId,
                ActiveChildProfileId = childId,
                ActiveChildName = "Shreyansh",
                LastRouteKey = "parent_weekly_insights",
                LastCapabilityId = "insights.get_weekly"
            });

            var loaded = await ctxSvc.ResolveContextAsync(parentId, "Parent", convId);
            Assert.Equal(parentId, loaded.UserId);
            Assert.Equal("Parent", loaded.UserRole);
            Assert.Single(loaded.LinkedChildren);
            Assert.Equal("Shreyansh", loaded.LinkedChildren[0].ChildName);
            Assert.Equal(childId, loaded.ConversationContext?.ActiveChildProfileId);
            Assert.Equal("parent_weekly_insights", loaded.ConversationContext?.LastRouteKey);
        }

        // EndConversation clears durable conversation context
        var homeHtml = await (await parentClient.GetAsync("/Parent/Index")).Content.ReadAsStringAsync();
        var endReq = new HttpRequestMessage(HttpMethod.Post, "/api/worker/buddy/end-conversation")
        {
            Content = JsonContent.Create(new { conversationId = convId })
        };
        endReq.Headers.Add("RequestVerificationToken", ExtractAntiforgery(homeHtml));
        var endRes = await parentClient.SendAsync(endReq);
        Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var ctxSvc = scope.ServiceProvider.GetRequiredService<IMindCareContextService>();
            var afterEnd = await ctxSvc.ResolveContextAsync(parentId, "Parent", convId);
            Assert.Null(afterEnd.ConversationContext?.ActiveChildProfileId);
            Assert.Null(afterEnd.ConversationContext?.LastRouteKey);
        }
    }

    [Fact]
    public async Task H8_ParentCapabilities_Weekly_Assessment_MoodTrends_And_Navigation()
    {
        var (parentClient, parentId, childId) = await RegisterParentWithChildAsync("Shreyansh");
        var (_, _, otherChildId) = await RegisterParentWithChildAsync("OtherChild");

        // Seed mood check-in & private journal entry for Shreyansh
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.MoodEntries.Add(new MoodEntry
            {
                ChildProfileId = childId,
                Mood = "Calm",
                Reason = "PRIVATE_CHILD_MOOD_NOTE",
                CreatedAt = DateTime.UtcNow
            });
            db.JournalEntries.Add(new JournalEntry
            {
                ChildProfileId = childId,
                EntryDate = DateOnly.FromDateTime(DateTime.UtcNow),
                BestPart = "SECRET_JOURNAL_BEST_PART",
                DifficultPart = "SECRET_JOURNAL_DIFFICULT_PART",
                DayDescription = "SECRET_JOURNAL_DESC",
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var pageHtml = await (await parentClient.GetAsync("/Parent/Index")).Content.ReadAsStringAsync();
        var csrf = ExtractAntiforgery(pageHtml);

        async Task<(HttpStatusCode Status, JsonDocument Doc)> ExecAsync(string capId, object input, int? targetChildId = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/worker/actions/execute")
            {
                Content = JsonContent.Create(new
                {
                    taskId = $"wf-{Guid.NewGuid():N}"[..12],
                    stepId = "step-1",
                    capabilityId = capId,
                    idempotencyKey = Guid.NewGuid().ToString("N"),
                    childProfileId = targetChildId,
                    input
                })
            };
            req.Headers.Add("RequestVerificationToken", csrf);
            var res = await parentClient.SendAsync(req);
            var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return (res.StatusCode, doc);
        }

        // 1. Weekly insights resolves childName = "Shreyansh"
        var (s1, d1) = await ExecAsync("insights.get_weekly", new { childName = "Shreyansh" });
        Assert.Equal(HttpStatusCode.OK, s1);
        Assert.Equal("Succeeded", d1.RootElement.GetProperty("status").GetString());
        Assert.Equal("Shreyansh", d1.RootElement.GetProperty("data").GetProperty("childName").GetString());

        // 2. Mood trends returns aggregated mood without leaking private journal text
        var (s2, d2) = await ExecAsync("mood.get_trends", new { childName = "Shreyansh" });
        Assert.Equal(HttpStatusCode.OK, s2);
        var raw2 = d2.RootElement.GetRawText();
        Assert.Contains("Calm", raw2);
        Assert.DoesNotContain("SECRET_JOURNAL", raw2);
        Assert.DoesNotContain("PRIVATE_CHILD_MOOD_NOTE", raw2);

        // 3. Assessment history is allowed for Parent on owned child
        var (s3, d3) = await ExecAsync("assessment.get_history", new { childName = "Shreyansh" });
        Assert.Equal(HttpStatusCode.OK, s3);
        Assert.Equal("Succeeded", d3.RootElement.GetProperty("status").GetString());

        // 4. Navigation returns real ASP.NET route with childId query param
        var (s4, d4) = await ExecAsync("navigation.open_page", new { routeKey = "parent_weekly_insights" }, childId);
        Assert.Equal(HttpStatusCode.OK, s4);
        Assert.Equal($"/Parent/WeeklyInsights?childId={childId}", d4.RootElement.GetProperty("data").GetProperty("route").GetString());

        // 5. Authorization: Parent cannot access another parent's child
        var (s5, _) = await ExecAsync("insights.get_weekly", new { }, otherChildId);
        Assert.Equal(HttpStatusCode.Forbidden, s5);

        // 6. Privacy: Parent cannot execute child-only journal.get_entries
        var (s6, _) = await ExecAsync("journal.get_entries", new { }, childId);
        Assert.Equal(HttpStatusCode.Forbidden, s6);
    }
}
