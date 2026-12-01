using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using DotNet_Project.Services.Capabilities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class WorkerIntegrationH8_1Tests(TestWebApplicationFactory factory)
{
    private sealed class H81WorkerClientFake : IWorkerAgentClient
    {
        public bool Available { get; set; } = true;
        public WorkerBuddyTurnResponse? NextResponse { get; set; }
        public string? LastConversationId { get; private set; }
        public string? LastExecutionToken { get; private set; }
        public MindCareResolvedContextDto? LastResolvedContext { get; private set; }

        public Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnAsync(
            string userId,
            string role,
            int? childProfileId,
            IReadOnlyList<int> authorizedChildIds,
            string conversationId,
            string message,
            WorkerPageContextDto? pageContext,
            CancellationToken cancellationToken = default) =>
            Task.FromResult((Available, NextResponse));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnWithContextAsync(
            string userId,
            string role,
            int? childProfileId,
            IReadOnlyList<int> authorizedChildIds,
            string conversationId,
            string message,
            WorkerPageContextDto? pageContext,
            MindCareResolvedContextDto? resolvedContext,
            string? executionToken,
            string? correlationId,
            CancellationToken cancellationToken = default)
        {
            LastConversationId = conversationId;
            LastExecutionToken = executionToken;
            LastResolvedContext = resolvedContext;
            return Task.FromResult((Available, NextResponse));
        }

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeInfoAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            Dictionary<string, object?> providedParams, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((false, null, 503));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeApprovalAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            bool approved, string? confirmationToken, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((false, null, 503));

        public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> CancelAsync(
            string taskId, string userId, string role, int? childProfileId, IReadOnlyList<int> authorizedChildIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(bool, WorkerBuddyTurnResponse?, int)>((false, null, 503));
    }

    private sealed class RecordingParentBuddyService : IParentBuddyService
    {
        public int Calls { get; private set; }

        public Task<ChatHistoryResponse> GetHistoryAsync(string parentUserId, string? conversationId = null) =>
            Task.FromResult(new ChatHistoryResponse());

        public Task<List<ChatConversationSummaryDto>> GetConversationsAsync(string parentUserId) =>
            Task.FromResult(new List<ChatConversationSummaryDto>());

        public Task<ChatSendMessageResponse> SendMessageAsync(
            string parentUserId,
            string userMessage,
            string? conversationId = null,
            int? childProfileId = null)
        {
            Calls++;
            return Task.FromResult(new ChatSendMessageResponse
            {
                ConversationId = conversationId ?? "pconv-rec",
                UserMessage = new ChatMessageDto { Sender = "parent", Message = userMessage },
                BuddyReply = new ChatMessageDto { Sender = "buddy", Message = "Supportive legacy parenting guidance." }
            });
        }
    }

    private static string ExtractAntiforgery(string html) =>
        Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

    private static async Task<(HttpClient ParentClient, string ParentUserId, int ShreyanshId, int AaravId, string ServiceToken)>
        SeedParentWithTwoChildrenAsync(WebApplicationFactory<Program> customFactory)
    {
        var parentClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true,
            HandleCookies = true
        });
        var email = $"h81_p_{Guid.NewGuid():N}@test.com";
        var regHtml = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(regHtml),
            ["FullName"] = "H81 Parent",
            ["Email"] = email,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        int AddChildFormChildId = 0;
        foreach (var childName in new[] { "Shreyansh", "Aarav" })
        {
            var addHtml = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
            await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = ExtractAntiforgery(addHtml),
                ["ChildName"] = childName,
                ["UserName"] = $"h81_{childName.ToLower()}_{Guid.NewGuid():N}"[..18],
                ["Password"] = "ChildPass1!",
                ["ConfirmPassword"] = "ChildPass1!",
                ["DateOfBirth"] = "2014-05-01"
            }));
        }

        var dashHtml = await (await parentClient.GetAsync("/Parent/Index")).Content.ReadAsStringAsync();
        parentClient.DefaultRequestHeaders.Add("RequestVerificationToken", ExtractAntiforgery(dashHtml));

        using var scope = customFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var parentUser = await db.Users.FirstAsync(u => u.Email == email);
        var children = await db.ChildProfiles.Where(c => c.ParentUserId == parentUser.Id).OrderBy(c => c.Id).ToListAsync();
        AddChildFormChildId = children.First(c => c.ChildName == "Shreyansh").Id;
        var aaravId = children.First(c => c.ChildName == "Aarav").Id;

        db.WeeklyInsights.Add(new WeeklyInsight
        {
            ChildProfileId = AddChildFormChildId,
            WeekStartDate = ReportingPeriod.ForCalendarWeek(ReportingTimeZone.GetToday()).StartDate,
            WeekEndDate = ReportingPeriod.ForCalendarWeek(ReportingTimeZone.GetToday()).EndDate,
            Summary = "Shreyansh had a steady week with calm reflections.",
            ObservationsJson = JsonSerializer.Serialize(new[] { "Completed 4 Calm check-ins this week." }),
            AreasForSupportJson = JsonSerializer.Serialize(new[] { "Keep consistent bedtime relaxation." }),
            RecommendationsJson = JsonSerializer.Serialize(new[] { new WeeklyRecommendationItem { Activity = "Box Breathing", Reason = "Evening relaxation", ActivityUrl = "/Child/Breathing" } }),
            DataLimitationsJson = "[]",
            GeneratedAt = DateTime.UtcNow
        });
        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = AddChildFormChildId, Mood = "Calm", CreatedAt = DateTime.UtcNow },
            new MoodEntry { ChildProfileId = AddChildFormChildId, Mood = "Calm", CreatedAt = DateTime.UtcNow.AddHours(-2) },
            new MoodEntry { ChildProfileId = AddChildFormChildId, Mood = "Happy", CreatedAt = DateTime.UtcNow.AddHours(-4) }
        );
        await db.SaveChangesAsync();

        var cfg = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var svcToken = cfg["LiveKit:ServiceToken"] ?? cfg["MINDCARE_SERVICE_TOKEN"] ?? "test-service-token";
        return (parentClient, parentUser.Id, AddChildFormChildId, aaravId, svcToken);
    }

    private const string TestSvcToken = "test-python-service-token";

    private WebApplicationFactory<Program> CreateConfiguredFactory(
        IWorkerAgentClient workerClient,
        IParentBuddyService? parentBuddyService = null) =>
        factory.WithWebHostBuilder(b => b
            .ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LiveKit:Url"] = "ws://127.0.0.1:7880",
                ["LiveKit:ApiKey"] = "test-lk-key",
                ["LiveKit:ApiSecret"] = "test-lk-secret-which-is-long-enough-for-hs256",
                ["LiveKit:TokenTtlMinutes"] = "10",
                ["LiveKit:ServiceToken"] = TestSvcToken
            }))
            .ConfigureServices(s =>
            {
                s.RemoveAll<IWorkerAgentClient>();
                s.AddSingleton(workerClient);
                if (parentBuddyService is not null)
                {
                    s.RemoveAll<IParentBuddyService>();
                    s.AddSingleton(parentBuddyService);
                }
            }));

    [Fact]
    public async Task H8_1_TextExecutionToken_AllowsServiceDiscoveryAndReportExecution_WithoutVoiceSession()
    {
        var fakeWorker = new H81WorkerClientFake();
        using var customFactory = CreateConfiguredFactory(fakeWorker);

        var (parentClient, _, shreyanshId, _, svcToken) = await SeedParentWithTwoChildrenAsync(customFactory);
        fakeWorker.NextResponse = new WorkerBuddyTurnResponse
        {
            TaskId = "t-exec",
            TaskStatus = "completed",
            HandledByWorker = true,
            RoutingCategory = WorkerRoutingCategories.ApplicationSpecific,
            RoutingStatus = WorkerRoutingStatuses.Executed,
            Reply = "Shreyansh's weekly insight shows Calm as the most common mood.",
            UpdatedContext = new ConversationContextDto
            {
                ActiveChildProfileId = shreyanshId,
                ActiveChildName = "Shreyansh",
                LastRouteKey = "parent_weekly_insights"
            }
        };

        var turnRes = await parentClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Fetch weekly insights of Shreyansh."
        });
        Assert.Equal(HttpStatusCode.OK, turnRes.StatusCode);
        var turnBody = await turnRes.Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.NotNull(turnBody);
        Assert.NotEqual("default", turnBody!.ConversationId);
        Assert.False(string.IsNullOrWhiteSpace(fakeWorker.LastExecutionToken));

        // Now Python Worker calls back into ASP.NET WITHOUT VoiceSessionId using X-MindCare-Execution-Token
        var svcClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var discReq = new HttpRequestMessage(HttpMethod.Get, "/api/worker/capabilities");
        discReq.Headers.Add("X-MindCare-Service-Token", svcToken);
        discReq.Headers.Add("X-MindCare-Execution-Token", fakeWorker.LastExecutionToken!);
        var discRes = await svcClient.SendAsync(discReq);
        Assert.Equal(HttpStatusCode.OK, discRes.StatusCode);

        var execReq = new HttpRequestMessage(HttpMethod.Post, "/api/worker/actions/execute")
        {
            Content = JsonContent.Create(new WorkerActionExecuteRequest
            {
                TaskId = "t-exec",
                StepId = "step-1",
                CapabilityId = "insights.get_weekly",
                IdempotencyKey = $"t-exec:{Guid.NewGuid():N}",
                ChildProfileId = shreyanshId
            })
        };
        execReq.Headers.Add("X-MindCare-Service-Token", svcToken);
        execReq.Headers.Add("X-MindCare-Execution-Token", fakeWorker.LastExecutionToken!);
        var execRes = await svcClient.SendAsync(execReq);
        Assert.Equal(HttpStatusCode.OK, execRes.StatusCode);

        var execJson = await execRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Succeeded", execJson.GetProperty("status").GetString());
        var data = execJson.GetProperty("data");
        Assert.Equal("2.0", data.GetProperty("contractVersion").GetString());
        Assert.Equal("Success", data.GetProperty("resultState").GetString());
        Assert.Equal("Shreyansh", data.GetProperty("childName").GetString());
        Assert.Equal("Calm", data.GetProperty("mostCommonMood").GetString());
        Assert.True(data.TryGetProperty("previousWeekComparison", out _));
    }

    [Fact]
    public async Task H8_1_WorkerUnavailable_BlocksLegacyFallbackForAppRequests_ButAllowsOrdinaryChat()
    {
        var fakeWorker = new H81WorkerClientFake { Available = false, NextResponse = null };
        var recorder = new RecordingParentBuddyService();
        using var customFactory = CreateConfiguredFactory(fakeWorker, recorder);

        var (parentClient, _, _, _, _) = await SeedParentWithTwoChildrenAsync(customFactory);

        // 1. Application-specific request MUST fail explicitly with 503 and NEVER call ParentBuddyService
        var appRes = await parentClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Fetch weekly insights of Shreyansh."
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, appRes.StatusCode);
        Assert.Equal(0, recorder.Calls);
        var appBody = await appRes.Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.Equal(WorkerRoutingCategories.ApplicationSpecific, appBody!.RoutingCategory);
        Assert.Equal(WorkerRoutingStatuses.WorkerUnavailable, appBody.RoutingStatus);

        // 2. Ordinary conversation retains ParentBuddyService cleanly
        var chatRes = await parentClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Parenting feels overwhelming today, thank you for listening."
        });
        Assert.Equal(HttpStatusCode.OK, chatRes.StatusCode);
        Assert.Equal(1, recorder.Calls);
        var chatBody = await chatRes.Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        Assert.Equal(WorkerRoutingCategories.OrdinaryConversation, chatBody!.RoutingCategory);
        Assert.Equal(WorkerRoutingStatuses.OrdinaryChat, chatBody.RoutingStatus);
    }

    [Fact]
    public async Task H8_1_NavigationConfirmation_EndConversationIsolation_And_CrossChannelVoiceIdentity()
    {
        var fakeWorker = new H81WorkerClientFake();
        using var customFactory = CreateConfiguredFactory(fakeWorker);

        var (parentClient, _, shreyanshId, _, _) = await SeedParentWithTwoChildrenAsync(customFactory);

        // Step 1: Text turn establishes conversation identity and active child
        fakeWorker.NextResponse = new WorkerBuddyTurnResponse
        {
            TaskId = "t-1",
            TaskStatus = "completed",
            HandledByWorker = true,
            RoutingCategory = WorkerRoutingCategories.ApplicationSpecific,
            RoutingStatus = WorkerRoutingStatuses.Executed,
            NavigationRoute = $"/Parent/WeeklyInsights?childId={shreyanshId}",
            Reply = $"Opening weekly insights for Shreyansh now.",
            UpdatedContext = new ConversationContextDto
            {
                ActiveChildProfileId = shreyanshId,
                ActiveChildName = "Shreyansh",
                LastRouteKey = "parent_weekly_insights"
            }
        };
        var textTurn = await parentClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Take me to Shreyansh's weekly insights."
        });
        Assert.Equal(HttpStatusCode.OK, textTurn.StatusCode);
        var textBody = await textTurn.Content.ReadFromJsonAsync<WorkerBuddyTurnResponse>();
        var convId = textBody!.ConversationId;

        // Step 2: Frontend confirms navigation to ASP.NET backend; cross-role route is rejected
        var badNav = await parentClient.PostAsJsonAsync("/api/worker/buddy/confirm-navigation", new WorkerNavigationConfirmRequest
        {
            ConversationId = convId,
            Route = "/Child/Mood"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badNav.StatusCode);

        var okNav = await parentClient.PostAsJsonAsync("/api/worker/buddy/confirm-navigation", new WorkerNavigationConfirmRequest
        {
            ConversationId = convId,
            Route = $"/Parent/WeeklyInsights?childId={shreyanshId}",
            RouteKey = "parent_weekly_insights",
            TaskId = "t-1"
        });
        Assert.Equal(HttpStatusCode.OK, okNav.StatusCode);

        // Step 3: Starting a voice session automatically inherits exact same ConversationId in LiveKit dispatch metadata
        var voiceRes = await parentClient.PostAsJsonAsync("/api/voice/session", new VoiceSessionRequest
        {
            VoiceMode = VoiceModes.ParentBuddy,
            PreferredLanguage = VoiceLanguages.English
        });
        Assert.Equal(HttpStatusCode.OK, voiceRes.StatusCode);
        var voiceBody = await voiceRes.Content.ReadFromJsonAsync<VoiceSessionResponse>();
        Assert.Equal(convId, voiceBody!.ConversationId);

        var payloadSegment = voiceBody.Token.Split('.')[1]
            .Replace('-', '+')
            .Replace('_', '/');
        payloadSegment = payloadSegment.PadRight(payloadSegment.Length + (4 - payloadSegment.Length % 4) % 4, '=');
        var payloadJson = Encoding.UTF8.GetString(Convert.FromBase64String(payloadSegment));
        Assert.Contains(convId, payloadJson);

        // Step 4: Active conversation reflects persisted active child and confirmed route
        var activeRes = await (await parentClient.GetAsync("/api/worker/buddy/active-conversation")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(activeRes.GetProperty("hasActive").GetBoolean());
        Assert.Equal(convId, activeRes.GetProperty("conversationId").GetString());
        Assert.Equal("Shreyansh", activeRes.GetProperty("activeChildName").GetString());

        // Step 5: Ending conversation seals it permanently — active-conversation returns hasActive=false!
        var endRes = await parentClient.PostAsJsonAsync("/api/worker/buddy/end-conversation", new WorkerEndConversationRequest
        {
            ConversationId = convId,
            SessionId = voiceBody.SessionId
        });
        Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);

        var afterEnd = await (await parentClient.GetAsync("/api/worker/buddy/active-conversation")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(afterEnd.GetProperty("hasActive").GetBoolean());
    }

    [Fact]
    public async Task H8_1_ChildRoutes_And_NoData_Vs_Unauthorized_Distinction()
    {
        var fakeWorker = new H81WorkerClientFake();
        using var customFactory = CreateConfiguredFactory(fakeWorker);

        var (parentClient, _, _, aaravId, svcToken) = await SeedParentWithTwoChildrenAsync(customFactory);

        // Parent querying Aarav (who exists and is owned, but has 0 mood/journal records) -> NoData, NOT ChildNotFound!
        fakeWorker.NextResponse = new WorkerBuddyTurnResponse { HandledByWorker = true, Reply = "ok" };
        await parentClient.PostAsJsonAsync("/api/worker/buddy/turn", new WorkerBuddyTurnRequest
        {
            Message = "Check Aarav's weekly insights",
            ChildProfileId = aaravId
        });

        var svcClient = customFactory.CreateClient();
        var aaravReq = new HttpRequestMessage(HttpMethod.Post, "/api/worker/actions/execute")
        {
            Content = JsonContent.Create(new WorkerActionExecuteRequest
            {
                TaskId = "t-nodata",
                StepId = "step-1",
                CapabilityId = "insights.get_weekly",
                IdempotencyKey = $"t-nd:{Guid.NewGuid():N}",
                ChildProfileId = aaravId
            })
        };
        aaravReq.Headers.Add("X-MindCare-Service-Token", svcToken);
        aaravReq.Headers.Add("X-MindCare-Execution-Token", fakeWorker.LastExecutionToken!);
        var aaravRes = await svcClient.SendAsync(aaravReq);
        Assert.Equal(HttpStatusCode.OK, aaravRes.StatusCode);
        var aaravJson = await aaravRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NoData", aaravJson.GetProperty("data").GetProperty("resultState").GetString());
        Assert.Equal("Aarav", aaravJson.GetProperty("data").GetProperty("childName").GetString());

        // Cross-parent unauthorized child attempt -> 403 Forbidden
        var unauthReq = new HttpRequestMessage(HttpMethod.Post, "/api/worker/actions/execute")
        {
            Content = JsonContent.Create(new WorkerActionExecuteRequest
            {
                TaskId = "t-unauth",
                StepId = "step-1",
                CapabilityId = "insights.get_weekly",
                IdempotencyKey = $"t-ua:{Guid.NewGuid():N}",
                ChildProfileId = 99999
            })
        };
        unauthReq.Headers.Add("X-MindCare-Service-Token", svcToken);
        unauthReq.Headers.Add("X-MindCare-Execution-Token", fakeWorker.LastExecutionToken!);
        var unauthRes = await svcClient.SendAsync(unauthReq);
        Assert.Equal(HttpStatusCode.Forbidden, unauthRes.StatusCode);

        // Verify Child alias routes (/Child/Mood, /Child/Insights) reject Parent cleanly (403)
        var forbiddenMood = await parentClient.GetAsync("/Child/Mood");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenMood.StatusCode);
    }
}
