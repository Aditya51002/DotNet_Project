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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class WorkerAgentH6HardeningTests(TestWebApplicationFactory factory)
{
    private sealed class MaliciousNavWorkerClient : IWorkerAgentClient
    {
        public string RouteToReturn { get; set; } = "//evil.com";

        public Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnAsync(
            string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            string conversationId, string message, WorkerPageContextDto? pageContext, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?)>((true, new WorkerBuddyTurnResponse
            {
                TaskId = "t-nav",
                TaskStatus = "completed",
                HandledByWorker = true,
                NavigationRoute = RouteToReturn,
                Reply = "Navigating."
            }));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeInfoAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            Dictionary<string, object?> providedParams, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((true, null, 404));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeApprovalAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            bool approved, string? confirmationToken, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((true, null, 404));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> CancelAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((true, null, 404));
    }

    private static string ExtractAntiforgery(string html) =>
        Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

    [Fact]
    public async Task H6_BlocksOpenRedirects_And_CrossRoleNavigation()
    {
        var fakeWorker = new MaliciousNavWorkerClient();
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IWorkerAgentClient>();
                s.AddSingleton<IWorkerAgentClient>(fakeWorker);
            }));

        var parentClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regHtml = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(regHtml),
            ["FullName"] = "H6 Parent",
            ["Email"] = $"h6_p_{Guid.NewGuid():N}@test.com",
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addHtml = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var childUser = $"h6_c_{Guid.NewGuid():N}"[..18];
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(addHtml),
            ["ChildName"] = "H6 Child",
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        using (var scope = customFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var child = await db.Users.FirstAsync(u => u.UserName == childUser);
            child.MustChangePassword = false;
            await db.SaveChangesAsync();
        }

        var childClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var loginHtml = await (await childClient.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(loginHtml),
            ["UserNameOrEmail"] = childUser,
            ["Password"] = "ChildPass1!"
        }));
        var childDash = await (await childClient.GetAsync("/Child/Index")).Content.ReadAsStringAsync();
        childClient.DefaultRequestHeaders.Add("RequestVerificationToken", ExtractAntiforgery(childDash));

        // Protocol-relative redirect //evil.com is stripped
        fakeWorker.RouteToReturn = "//evil.com";
        var r1 = await (await childClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest { Message = "go" }))
            .Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.Null(r1!.NavigationRoute);

        // Cross-role /Parent/Dashboard is stripped for Child
        fakeWorker.RouteToReturn = "/Parent/Dashboard";
        var r2 = await (await childClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest { Message = "go" }))
            .Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.Null(r2!.NavigationRoute);

        // Approved internal child route /Child/Journal is preserved
        fakeWorker.RouteToReturn = "/Child/Journal";
        var r3 = await (await childClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest { Message = "go" }))
            .Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.Equal("/Child/Journal", r3!.NavigationRoute);
    }

    [Fact]
    public async Task H6_DiscoveryRejectsEndedVoiceSession_And_CoordinatorReclaimsStaleInProgress()
    {
        const string svcToken = "h6-svc-token";
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, cfg) =>
                cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["LiveKit:ServiceToken"] = svcToken })));

        var parentClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regHtml = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var parentEmail = $"h6_p2_{Guid.NewGuid():N}@test.com";
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(regHtml),
            ["FullName"] = "H6 Parent 2",
            ["Email"] = parentEmail,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        string parentId;
        var endedSid = $"h6-ended-{Guid.NewGuid():N}";
        using (var scope = customFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var parent = await db.Users.FirstAsync(u => u.Email == parentEmail);
            parentId = parent.Id;
            db.VoiceSessions.Add(new VoiceSession
            {
                SessionId = endedSid,
                UserId = parentId,
                VoiceMode = "ParentBuddy",
                Status = "Completed",
                StartedAt = DateTime.UtcNow.AddMinutes(-5),
                EndedAt = DateTime.UtcNow.AddMinutes(-1)
            });

            // Insert a stale InProgress record (> 2 minutes old) for F-04 verification
            var inputEl = JsonDocument.Parse("{}").RootElement;
            db.WorkerActionExecutions.Add(new WorkerActionExecution
            {
                ExecutionId = $"exec-stale-{Guid.NewGuid():N}"[..17],
                UserId = parentId,
                IdempotencyKey = "stale-key-1",
                TaskId = "t-stale",
                StepId = "s-1",
                CapabilityId = "parent.get_linked_children",
                InputHash = WorkerActionCoordinator.ComputeInputHash(inputEl, null),
                Status = "InProgress",
                CreatedAt = DateTime.UtcNow.AddMinutes(-5),
                UpdatedAt = DateTime.UtcNow.AddMinutes(-5),
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            });
            await db.SaveChangesAsync();
        }

        // F-03: Discovery rejects ended voice session
        var svcClient = customFactory.CreateClient();
        svcClient.DefaultRequestHeaders.Add("X-MindCare-Service-Token", svcToken);
        var capRes = await svcClient.GetAsync($"/api/worker/capabilities?sessionId={endedSid}");
        Assert.Equal(HttpStatusCode.Unauthorized, capRes.StatusCode);

        // F-04: Coordinator reclaims stale InProgress execution and succeeds
        using (var scope = customFactory.Services.CreateScope())
        {
            var coordinator = scope.ServiceProvider.GetRequiredService<IWorkerActionCoordinator>();
            var res = await coordinator.ExecuteAsync(
                new WorkerActionExecuteRequest
                {
                    TaskId = "t-stale",
                    StepId = "s-1",
                    CapabilityId = "parent.get_linked_children",
                    IdempotencyKey = "stale-key-1",
                    Input = JsonDocument.Parse("{}").RootElement
                },
                new CapabilityExecutionContext
                {
                    UserId = parentId,
                    Role = "Parent",
                    BuddyMode = VoiceModes.ParentBuddy
                });

            Assert.Equal(WorkerActionStatus.Succeeded, res.Status);
            Assert.True(res.Executed);
        }
    }
}
