using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Services.Capabilities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class WorkerBuddyH5IntegrationTests(TestWebApplicationFactory factory)
{
    private sealed class FakeWorkerAgentClient : IWorkerAgentClient
    {
        public WorkerPageContextDto? LastPageContext { get; private set; }
        public string? LastUserId { get; private set; }

        public Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnAsync(
            string userId,
            string role,
            int? childProfileId,
            IReadOnlyList<int> authorizedChildIds,
            string conversationId,
            string message,
            WorkerPageContextDto? pageContext,
            CancellationToken cancellationToken = default)
        {
            LastUserId = userId;
            LastPageContext = pageContext;

            if (message.Contains("approval", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<(bool, WorkerBuddyTurnResponse?)>((true, new WorkerBuddyTurnResponse
                {
                    TaskId = "wf-h5-1",
                    TaskStatus = "awaiting_approval",
                    HandledByWorker = true,
                    RequiresApproval = true,
                    ApprovalRequest = new WorkerApprovalRequestDto
                    {
                        TaskId = "wf-h5-1",
                        StepId = "step-1",
                        CapabilityId = "journal.submit",
                        Description = "Save daily journal entry",
                        ConfirmationToken = "tok-h5"
                    },
                    Reply = "Please confirm saving your journal entry."
                }));
            }

            return Task.FromResult<(bool, WorkerBuddyTurnResponse?)>((true, new WorkerBuddyTurnResponse
            {
                TaskId = "wf-h5-0",
                TaskStatus = "completed",
                HandledByWorker = true,
                Reply = $"Worker handled for {role}."
            }));
        }

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeInfoAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            Dictionary<string, object?> providedParams, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((true, new WorkerBuddyTurnResponse
            {
                TaskId = taskId,
                TaskStatus = "completed",
                HandledByWorker = true,
                Reply = "Resumed with info."
            }, 200));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeApprovalAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            bool approved, string? confirmationToken, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((true, new WorkerBuddyTurnResponse
            {
                TaskId = taskId,
                TaskStatus = approved ? "completed" : "cancelled",
                HandledByWorker = true,
                Reply = approved ? "Saved and verified." : "Cancelled."
            }, 200));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> CancelAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((true, new WorkerBuddyTurnResponse
            {
                TaskId = taskId,
                TaskStatus = "cancelled",
                HandledByWorker = true,
                Reply = "Cancelled."
            }, 200));
    }

    private static string ExtractAntiforgery(string html) =>
        Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

    [Fact]
    public async Task WorkerBuddy_SanitizesContext_PreservesConversation_AndEnforcesAuth()
    {
        var anon = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var anonRes = await anon.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest { Message = "Hi" });
        Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);

        var fakeWorker = new FakeWorkerAgentClient();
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
            ["FullName"] = "H5 Parent",
            ["Email"] = $"h5_p_{Guid.NewGuid():N}@test.com",
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addHtml = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var childUser = $"h5_c_{Guid.NewGuid():N}"[..18];
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(addHtml),
            ["ChildName"] = "H5 Child",
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        int childProfileId;
        using (var scope = customFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var child = await db.Users.FirstAsync(u => u.UserName == childUser);
            child.MustChangePassword = false;
            await db.SaveChangesAsync();
            childProfileId = (await db.ChildProfiles.FirstAsync(c => c.ChildUserId == child.Id)).Id;
        }

        // Parent dashboard renders page-context.js & H5 approval card
        var parentDashHtml = await (await parentClient.GetAsync("/Parent/Index")).Content.ReadAsStringAsync();
        Assert.Contains("page-context.js", parentDashHtml);
        Assert.Contains("floatingBuddyApprovalCard", parentDashHtml);
        Assert.Contains("/api/worker/buddy/turn", parentDashHtml);
        parentClient.DefaultRequestHeaders.Add("RequestVerificationToken", ExtractAntiforgery(parentDashHtml));

        // Parent context strips journal & token fields
        var parentTurn = await parentClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Show weekly summary",
            ConversationId = "pconv-h5-1",
            PageContext = new WorkerPageContextDto
            {
                RouteKey = "parent_dashboard",
                UnsavedValues = new Dictionary<string, string?>
                {
                    ["__RequestVerificationToken"] = "secret-csrf",
                    ["password"] = "hunter2",
                    ["journalNote"] = "private-child-text",
                    ["selectedFilter"] = "7d"
                }
            }
        });
        Assert.Equal(HttpStatusCode.OK, parentTurn.StatusCode);
        Assert.NotNull(fakeWorker.LastPageContext);
        Assert.False(fakeWorker.LastPageContext!.UnsavedValues.ContainsKey("__RequestVerificationToken"));
        Assert.False(fakeWorker.LastPageContext.UnsavedValues.ContainsKey("password"));
        Assert.False(fakeWorker.LastPageContext.UnsavedValues.ContainsKey("journalNote"));
        Assert.True(fakeWorker.LastPageContext.UnsavedValues.ContainsKey("selectedFilter"));

        // Child login + turn + approval resume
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

        var childTurn = await childClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Please ask approval to save my journal",
            ConversationId = "conv-h5-1"
        });
        Assert.Equal(HttpStatusCode.OK, childTurn.StatusCode);
        var turnBody = await childTurn.Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.True(turnBody!.RequiresApproval);
        Assert.Equal("tok-h5", turnBody.ApprovalRequest!.ConfirmationToken);

        var resumeRes = await childClient.PostAsJsonAsync("/api/worker/buddy/resume-approval", new WorkerBuddyResumeApprovalRequest
        {
            TaskId = "wf-h5-1",
            ConversationId = "conv-h5-1",
            Approved = true,
            ConfirmationToken = "tok-h5"
        });
        Assert.Equal(HttpStatusCode.OK, resumeRes.StatusCode);

        using (var scope = customFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.True(await db.ChatMessages.AnyAsync(m => m.ChildProfileId == childProfileId && m.ConversationId == "conv-h5-1"));
            Assert.True(await db.ParentChatMessages.AnyAsync(m => m.ConversationId == "pconv-h5-1"));
        }
    }
}
