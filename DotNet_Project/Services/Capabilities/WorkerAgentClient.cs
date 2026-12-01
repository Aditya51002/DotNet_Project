using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNet_Project.Configuration;
using DotNet_Project.DTOs;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Services.Capabilities;

public interface IWorkerAgentClient
{
    Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnAsync(
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        string conversationId,
        string message,
        WorkerPageContextDto? pageContext,
        CancellationToken cancellationToken = default);

    Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnWithContextAsync(
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        string conversationId,
        string message,
        WorkerPageContextDto? pageContext,
        MindCareResolvedContextDto? resolvedContext,
        CancellationToken cancellationToken = default) =>
        TurnAsync(userId, role, childProfileId, authorizedChildIds, conversationId, message, pageContext, cancellationToken);

    Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeInfoAsync(
        string taskId,
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        Dictionary<string, object?> providedParams,
        CancellationToken cancellationToken = default);

    Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeApprovalAsync(
        string taskId,
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        bool approved,
        string? confirmationToken,
        string? reason,
        CancellationToken cancellationToken = default);

    Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> CancelAsync(
        string taskId,
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        CancellationToken cancellationToken = default);
}

public sealed class WorkerAgentClient(
    IHttpClientFactory httpClientFactory,
    IOptions<LiveKitOptions> liveKitOptions,
    IConfiguration configuration,
    ILogger<WorkerAgentClient> logger) : IWorkerAgentClient
{
    private static readonly JsonSerializerOptions SnakeJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnAsync(
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        string conversationId,
        string message,
        WorkerPageContextDto? pageContext,
        CancellationToken cancellationToken = default) =>
        TurnWithContextAsync(userId, role, childProfileId, authorizedChildIds, conversationId, message, pageContext, null, cancellationToken);

    public async Task<(bool Available, WorkerBuddyTurnResponse? Response)> TurnWithContextAsync(
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        string conversationId,
        string message,
        WorkerPageContextDto? pageContext,
        MindCareResolvedContextDto? resolvedContext,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            request_id = $"req-{Guid.NewGuid():N}"[..16],
            user_context = BuildUserContext(userId, role, childProfileId, authorizedChildIds, resolvedContext),
            conversation_id = conversationId,
            input_text = message,
            input_source = "chat",
            current_route = pageContext?.RouteKey,
            page_context = pageContext is null ? null : new
            {
                routeKey = pageContext.RouteKey,
                pageTitle = pageContext.PageTitle,
                feature = pageContext.Feature,
                availableActions = pageContext.AvailableActions,
                fields = pageContext.Fields,
                selectedRecordId = pageContext.SelectedRecordId,
                unsavedValues = pageContext.UnsavedValues
            }
        };

        var (ok, res, _) = await PostAsync("/worker/turn", payload, cancellationToken);
        return (ok, res);
    }

    public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeInfoAsync(
        string taskId,
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        Dictionary<string, object?> providedParams,
        CancellationToken cancellationToken = default) =>
        PostAsync("/worker/resume-info", new
        {
            task_id = taskId,
            user_context = BuildUserContext(userId, role, childProfileId, authorizedChildIds),
            provided_params = providedParams
        }, cancellationToken);

    public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> ResumeApprovalAsync(
        string taskId,
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        bool approved,
        string? confirmationToken,
        string? reason,
        CancellationToken cancellationToken = default) =>
        PostAsync("/worker/resume-approval", new
        {
            task_id = taskId,
            user_context = BuildUserContext(userId, role, childProfileId, authorizedChildIds),
            decision = new
            {
                task_id = taskId,
                user_id = userId,
                approved,
                approval_token = confirmationToken,
                reason
            }
        }, cancellationToken);

    public Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> CancelAsync(
        string taskId,
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        CancellationToken cancellationToken = default) =>
        PostAsync("/worker/cancel", new
        {
            task_id = taskId,
            user_context = BuildUserContext(userId, role, childProfileId, authorizedChildIds)
        }, cancellationToken);

    private static object BuildUserContext(
        string userId,
        string role,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds,
        MindCareResolvedContextDto? resolvedContext = null) => new
        {
            user_id = userId,
            user_role = role,
            child_profile_id = resolvedContext?.ChildProfileId ?? childProfileId,
            authorized_child_ids = authorizedChildIds,
            parent_name = resolvedContext?.ParentName,
            linked_children = resolvedContext?.LinkedChildren ?? [],
            conversation_context = resolvedContext?.ConversationContext
        };

    private async Task<(bool Available, WorkerBuddyTurnResponse? Response, int StatusCode)> PostAsync(
        string path,
        object payload,
        CancellationToken cancellationToken)
    {
        var baseUrl = configuration["WorkerAgent:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return (false, null, 503);
        }

        var token = !string.IsNullOrWhiteSpace(liveKitOptions.Value.ServiceToken)
            ? liveKitOptions.Value.ServiceToken
            : configuration["MINDCARE_SERVICE_TOKEN"];

        try
        {
            var client = httpClientFactory.CreateClient("WorkerAgent");
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(15);

            using var req = new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/'))
            {
                Content = JsonContent.Create(payload, options: SnakeJson)
            };
            req.Headers.Add("X-Correlation-ID", Guid.NewGuid().ToString("N"));
            if (!string.IsNullOrWhiteSpace(token))
            {
                req.Headers.Add("X-MindCare-Service-Token", token);
            }

            using var res = await client.SendAsync(req, cancellationToken);
            if (!res.IsSuccessStatusCode)
            {
                return (false, null, (int)res.StatusCode);
            }

            var raw = await res.Content.ReadFromJsonAsync<PythonWorkerTurnDto>(SnakeJson, cancellationToken);
            if (raw is null) return (false, null, 502);

            return (true, new WorkerBuddyTurnResponse
            {
                TaskId = raw.TaskId,
                TaskStatus = raw.TaskStatus,
                HandledByWorker = raw.HandledByWorker,
                RequiresInformation = raw.RequiresInformation,
                MissingInformation = raw.MissingInformation,
                ClarificationQuestion = raw.ClarificationQuestion,
                RequiresApproval = raw.RequiresApproval,
                ApprovalRequest = raw.ApprovalRequest is null ? null : new WorkerApprovalRequestDto
                {
                    TaskId = raw.ApprovalRequest.TaskId,
                    StepId = raw.ApprovalRequest.StepId,
                    CapabilityId = raw.ApprovalRequest.CapabilityId,
                    Description = raw.ApprovalRequest.Description,
                    ConfirmationToken = raw.ApprovalRequest.ConfirmationToken
                },
                ProgressEvents = raw.ProgressEvents.Select(e => new WorkerProgressEventDto
                {
                    EventType = e.EventType,
                    TaskStatus = e.TaskStatus,
                    UserFacingMessage = e.UserFacingMessage
                }).ToList(),
                NavigationRoute = raw.NavigationRoute,
                Reply = raw.FinalResponse,
                Errors = raw.Errors,
                UpdatedContext = raw.UpdatedContext
            }, 200);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "WorkerAgent HTTP call failed for {Path}", path);
            return (false, null, 503);
        }
    }

    private sealed class PythonWorkerTurnDto
    {
        public string TaskId { get; set; } = string.Empty;
        public string TaskStatus { get; set; } = string.Empty;
        public bool HandledByWorker { get; set; }
        public bool RequiresInformation { get; set; }
        public List<string> MissingInformation { get; set; } = new();
        public string? ClarificationQuestion { get; set; }
        public bool RequiresApproval { get; set; }
        public PythonApprovalDto? ApprovalRequest { get; set; }
        public List<PythonProgressDto> ProgressEvents { get; set; } = new();
        public string? NavigationRoute { get; set; }
        public string FinalResponse { get; set; } = string.Empty;
        public List<string> Errors { get; set; } = new();
        public ConversationContextDto? UpdatedContext { get; set; }
    }

    private sealed class PythonApprovalDto
    {
        public string TaskId { get; set; } = string.Empty;
        public string StepId { get; set; } = string.Empty;
        public string CapabilityId { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? ConfirmationToken { get; set; }
    }

    private sealed class PythonProgressDto
    {
        public string EventType { get; set; } = string.Empty;
        public string TaskStatus { get; set; } = string.Empty;
        public string UserFacingMessage { get; set; } = string.Empty;
    }
}
