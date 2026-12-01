using System.Security.Cryptography;
using System.Text;
using DotNet_Project.Configuration;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Voice;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Controllers;

/// <summary>
/// H5/H8 Global Buddy orchestration controller.
/// Connects text/voice interactions + sanitized page context to Python MainAIAgent/WorkerOrchestrator
/// and MindCareContextService while preserving ChatMessages / ParentChatMessages persistence and role isolation.
/// </summary>
[ApiController]
[Authorize(Roles = "Parent,Child")]
[Route("api/worker/buddy")]
public class WorkerBuddyController(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IWorkerAgentClient workerClient,
    IChatService chatService,
    IParentBuddyService parentBuddyService,
    IMindCareContextService contextService,
    IVoiceSessionService sessionService,
    IOptions<LiveKitOptions> liveKitOptions,
    IConfiguration configuration) : ControllerBase
{
    private static readonly HashSet<string> ChildAllowedNavRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Child/Index", "/Child/Journal", "/Child/Mood", "/Child/Insights", "/Child/Relaxation", "/Assessment/Index"
    };

    private static readonly HashSet<string> ParentAllowedNavRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Parent/Index", "/Parent/WeeklyInsights", "/Parent/DailyWellbeingSummary",
        "/Parent/Report", "/Parent/History", "/Parent/Buddy", "/Parent/ChildDetails", "/Parent/DailyActivity"
    };

    private static string? ValidateApprovedNavigationRoute(string? route, string role)
    {
        if (string.IsNullOrWhiteSpace(route)) return null;
        var trimmed = route.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.Contains('\\') || trimmed.Contains(':'))
            return null;

        var qIdx = trimmed.IndexOf('?');
        var path = qIdx >= 0 ? trimmed[..qIdx] : trimmed;
        var allowed = role == "Parent" ? ParentAllowedNavRoutes : ChildAllowedNavRoutes;
        return allowed.Contains(path) ? trimmed : null;
    }

    private static readonly HashSet<string> BlockedUnsavedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "__RequestVerificationToken", "password", "confirmPassword", "token", "serviceToken", "secret"
    };

    [HttpGet("active-conversation")]
    public async Task<IActionResult> GetActiveConversation(CancellationToken cancellationToken)
    {
        var (userId, role, childProfileId, _) = await ResolveIdentityAsync(null, cancellationToken);
        if (string.IsNullOrEmpty(userId) || role is null) return Forbid();

        var activeVoice = await db.VoiceSessions
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.Status == "Active" && s.EndedAt == null)
            .OrderByDescending(s => s.StartedAt)
            .Select(s => new { s.SessionId, s.ConversationId, s.ChildProfileId })
            .FirstOrDefaultAsync(cancellationToken);

        string? conversationId = activeVoice?.ConversationId;
        var messages = new List<object>();

        if (role == "Child" && childProfileId.HasValue)
        {
            if (string.IsNullOrWhiteSpace(conversationId))
            {
                conversationId = await db.ChatMessages
                    .AsNoTracking()
                    .Where(m => m.ChildProfileId == childProfileId.Value)
                    .OrderByDescending(m => m.CreatedAt)
                    .Select(m => m.ConversationId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(conversationId))
            {
                messages = await db.ChatMessages
                    .AsNoTracking()
                    .Where(m => m.ChildProfileId == childProfileId.Value && m.ConversationId == conversationId)
                    .OrderBy(m => m.CreatedAt)
                    .Select(m => (object)new { sender = m.Sender, message = m.Message, createdAt = m.CreatedAt })
                    .ToListAsync(cancellationToken);
            }
        }
        else if (role == "Parent")
        {
            if (string.IsNullOrWhiteSpace(conversationId))
            {
                conversationId = await db.ParentChatMessages
                    .AsNoTracking()
                    .Where(m => m.ParentUserId == userId)
                    .OrderByDescending(m => m.CreatedAt)
                    .Select(m => m.ConversationId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(conversationId))
            {
                messages = await db.ParentChatMessages
                    .AsNoTracking()
                    .Where(m => m.ParentUserId == userId && m.ConversationId == conversationId)
                    .OrderBy(m => m.CreatedAt)
                    .Select(m => (object)new { sender = m.Sender, message = m.Message, createdAt = m.CreatedAt })
                    .ToListAsync(cancellationToken);
            }
        }

        if (string.IsNullOrWhiteSpace(conversationId))
        {
            return Ok(new { hasActive = false });
        }

        return Ok(new
        {
            hasActive = true,
            conversationId,
            childProfileId = activeVoice?.ChildProfileId ?? childProfileId,
            activeVoiceSessionId = activeVoice?.SessionId,
            messages
        });
    }

    [HttpPost("end-conversation")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EndConversation(
        [FromBody] WorkerEndConversationRequest? request,
        CancellationToken cancellationToken)
    {
        var (userId, role, _, _) = await ResolveIdentityAsync(null, cancellationToken);
        if (string.IsNullOrEmpty(userId) || role is null) return Forbid();

        var now = DateTime.UtcNow;
        var activeSessions = await db.VoiceSessions
            .Where(s => s.UserId == userId && s.Status == "Active" && s.EndedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var s in activeSessions)
        {
            if (string.IsNullOrWhiteSpace(request?.ConversationId) ||
                string.Equals(s.ConversationId, request.ConversationId, StringComparison.Ordinal) ||
                string.Equals(s.SessionId, request.SessionId, StringComparison.Ordinal))
            {
                s.Status = "Completed";
                s.EndedAt = now;
                s.DurationSeconds = (int)Math.Max(0, (now - s.StartedAt).TotalSeconds);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await contextService.ClearConversationContextAsync(userId, request?.ConversationId, cancellationToken);

        var prefix = role == "Parent" ? "pconv" : "conv";
        return Ok(new { ended = true, nextConversationId = $"{prefix}-{Guid.NewGuid():N}" });
    }

    [AllowAnonymous]
    [HttpGet("context")]
    public async Task<IActionResult> GetContext(
        [FromQuery] string? conversationId = null,
        [FromQuery] string? sessionId = null,
        [FromQuery] int? childProfileId = null,
        CancellationToken cancellationToken = default)
    {
        var (userId, role, authSource, resolvedConvId, resolvedChildId, failure) =
            await ResolveContextCallerAsync(sessionId, conversationId, childProfileId, cancellationToken);
        if (failure is not null) return failure;

        var ctx = await contextService.ResolveContextAsync(
            userId!, role!, resolvedConvId, resolvedChildId, authSource!, cancellationToken);
        return Ok(ctx);
    }

    [AllowAnonymous]
    [HttpPost("context")]
    public async Task<IActionResult> SaveContext(
        [FromBody] ConversationContextDto request,
        [FromQuery] string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId))
        {
            return BadRequest(ApiErrorResponse.WithError("ConversationId is required."));
        }

        var (userId, role, _, _, _, failure) =
            await ResolveContextCallerAsync(sessionId, request.ConversationId, request.ActiveChildProfileId, cancellationToken);
        if (failure is not null) return failure;

        await contextService.SaveConversationContextAsync(userId!, role!, request.ConversationId, request, cancellationToken);
        return Ok(new { saved = true });
    }

    [HttpPost("turn")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Turn(
        [FromBody] WorkerBuddyTurnRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request?.Message) || request.Message.Length > 500)
        {
            return BadRequest(ApiErrorResponse.WithError("Message must be between 1 and 500 characters."));
        }

        var (userId, role, childProfileId, authorizedChildIds) = await ResolveIdentityAsync(request.ChildProfileId, cancellationToken);
        if (string.IsNullOrEmpty(userId) || role is null) return Forbid();

        var convId = string.IsNullOrWhiteSpace(request.ConversationId)
            ? $"{(role == "Parent" ? "pconv" : "conv")}-{Guid.NewGuid():N}"
            : request.ConversationId.Trim();

        var sanitizedContext = SanitizePageContext(request.PageContext, role);
        var resolved = await contextService.ResolveContextAsync(
            userId, role, convId, request.ChildProfileId, "asp_net_identity", cancellationToken);

        var (available, workerRes) = await workerClient.TurnWithContextAsync(
            userId, role, resolved.ChildProfileId ?? childProfileId, resolved.AuthorizedChildIds,
            convId, request.Message.Trim(), sanitizedContext, resolved, cancellationToken);

        if (available && workerRes is not null && workerRes.HandledByWorker)
        {
            workerRes.ConversationId = convId;
            workerRes.NavigationRoute = ValidateApprovedNavigationRoute(workerRes.NavigationRoute, role);
            if (workerRes.UpdatedContext is not null)
            {
                await contextService.SaveConversationContextAsync(userId, role, convId, workerRes.UpdatedContext, cancellationToken);
            }
            await PersistConversationTurnAsync(role, userId, resolved.ChildProfileId ?? childProfileId, convId, request.Message.Trim(), workerRes.Reply, cancellationToken);
            return Ok(workerRes);
        }

        // Conversational fallback via existing ChatService / ParentBuddyService
        if (role == "Child" && childProfileId.HasValue)
        {
            var chatRes = await chatService.SendMessageAsync(childProfileId.Value, request.Message.Trim(), convId);
            return Ok(new WorkerBuddyTurnResponse
            {
                ConversationId = chatRes.ConversationId,
                TaskId = $"chat-{Guid.NewGuid():N}"[..13],
                TaskStatus = "completed",
                HandledByWorker = false,
                Reply = chatRes.BuddyReply?.Message ?? string.Empty
            });
        }

        if (role == "Parent")
        {
            var parentRes = await parentBuddyService.SendMessageAsync(userId, request.Message.Trim(), convId, resolved.ChildProfileId ?? childProfileId);
            return Ok(new WorkerBuddyTurnResponse
            {
                ConversationId = parentRes.ConversationId,
                TaskId = $"chat-{Guid.NewGuid():N}"[..13],
                TaskStatus = "completed",
                HandledByWorker = false,
                Reply = parentRes.BuddyReply?.Message ?? string.Empty
            });
        }

        return Forbid();
    }

    [HttpPost("resume-info")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResumeInfo(
        [FromBody] WorkerBuddyResumeInfoRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TaskId))
        {
            return BadRequest(ApiErrorResponse.WithError("TaskId is required."));
        }

        var (userId, role, childProfileId, authorizedChildIds) = await ResolveIdentityAsync(null, cancellationToken);
        if (string.IsNullOrEmpty(userId) || role is null) return Forbid();

        var (available, res, code) = await workerClient.ResumeInfoAsync(
            request.TaskId, userId, role, childProfileId, authorizedChildIds, request.ProvidedParams, cancellationToken);

        if (!available || res is null)
        {
            return StatusCode(code == 403 ? 403 : 503, ApiErrorResponse.WithError("Unable to resume workflow right now."));
        }

        res.ConversationId = request.ConversationId ?? string.Empty;
        res.NavigationRoute = ValidateApprovedNavigationRoute(res.NavigationRoute, role);
        if (!string.IsNullOrWhiteSpace(res.ConversationId) && !string.IsNullOrWhiteSpace(res.Reply))
        {
            await PersistBotMessageAsync(role, userId, childProfileId, res.ConversationId, res.Reply, cancellationToken);
        }
        return Ok(res);
    }

    [HttpPost("resume-approval")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResumeApproval(
        [FromBody] WorkerBuddyResumeApprovalRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TaskId))
        {
            return BadRequest(ApiErrorResponse.WithError("TaskId is required."));
        }

        var (userId, role, childProfileId, authorizedChildIds) = await ResolveIdentityAsync(null, cancellationToken);
        if (string.IsNullOrEmpty(userId) || role is null) return Forbid();

        var (available, res, code) = await workerClient.ResumeApprovalAsync(
            request.TaskId, userId, role, childProfileId, authorizedChildIds,
            request.Approved, request.ConfirmationToken, request.Reason, cancellationToken);

        if (!available || res is null)
        {
            return StatusCode(code == 403 ? 403 : 503, ApiErrorResponse.WithError("Unable to resume approval workflow right now."));
        }

        res.ConversationId = request.ConversationId ?? string.Empty;
        res.NavigationRoute = ValidateApprovedNavigationRoute(res.NavigationRoute, role);
        if (!string.IsNullOrWhiteSpace(res.ConversationId) && !string.IsNullOrWhiteSpace(res.Reply))
        {
            await PersistBotMessageAsync(role, userId, childProfileId, res.ConversationId, res.Reply, cancellationToken);
        }
        return Ok(res);
    }

    [HttpPost("cancel")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(
        [FromBody] WorkerBuddyCancelRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TaskId))
        {
            return BadRequest(ApiErrorResponse.WithError("TaskId is required."));
        }

        var (userId, role, childProfileId, authorizedChildIds) = await ResolveIdentityAsync(null, cancellationToken);
        if (string.IsNullOrEmpty(userId) || role is null) return Forbid();

        var (available, res, code) = await workerClient.CancelAsync(
            request.TaskId, userId, role, childProfileId, authorizedChildIds, cancellationToken);

        if (!available || res is null)
        {
            return StatusCode(code == 403 ? 403 : 503, ApiErrorResponse.WithError("Unable to cancel workflow right now."));
        }

        return Ok(res);
    }

    private async Task<(string UserId, string? Role, int? ChildProfileId, List<int> AuthorizedChildIds)> ResolveIdentityAsync(
        int? requestedChildId,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User) ?? string.Empty;
        if (string.IsNullOrEmpty(userId)) return (string.Empty, null, null, []);

        if (User.IsInRole("Child"))
        {
            var cpId = await db.ChildProfiles
                .AsNoTracking()
                .Where(c => c.ChildUserId == userId)
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync(cancellationToken);
            return (userId, "Child", cpId, cpId.HasValue ? [cpId.Value] : []);
        }

        if (User.IsInRole("Parent"))
        {
            var ownedIds = await db.ChildProfiles
                .AsNoTracking()
                .Where(c => c.ParentUserId == userId)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);

            var selected = requestedChildId.HasValue && ownedIds.Contains(requestedChildId.Value)
                ? requestedChildId
                : ownedIds.FirstOrDefault();

            return (userId, "Parent", selected > 0 ? selected : null, ownedIds);
        }

        return (userId, null, null, []);
    }

    private static WorkerPageContextDto? SanitizePageContext(WorkerPageContextDto? raw, string role)
    {
        if (raw is null) return null;

        var cleanUnsaved = new Dictionary<string, string?>();
        foreach (var kv in raw.UnsavedValues.Take(10))
        {
            if (BlockedUnsavedKeys.Contains(kv.Key)) continue;
            if (role == "Parent" && kv.Key.Contains("journal", StringComparison.OrdinalIgnoreCase)) continue;
            cleanUnsaved[kv.Key] = kv.Value is { Length: > 500 } ? kv.Value[..500] : kv.Value;
        }

        return new WorkerPageContextDto
        {
            RouteKey = raw.RouteKey,
            PageTitle = raw.PageTitle,
            Feature = raw.Feature,
            AvailableActions = raw.AvailableActions.Take(12).ToList(),
            Fields = raw.Fields.Take(12).ToList(),
            SelectedRecordId = raw.SelectedRecordId,
            UnsavedValues = cleanUnsaved
        };
    }

    private async Task PersistConversationTurnAsync(
        string role,
        string userId,
        int? childProfileId,
        string conversationId,
        string userMessage,
        string botReply,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        if (role == "Child" && childProfileId.HasValue)
        {
            db.ChatMessages.Add(new ChatMessage
            {
                ChildProfileId = childProfileId.Value,
                ConversationId = conversationId,
                Sender = "child",
                Message = userMessage,
                CreatedAt = now
            });
            db.ChatMessages.Add(new ChatMessage
            {
                ChildProfileId = childProfileId.Value,
                ConversationId = conversationId,
                Sender = "buddy",
                Message = botReply,
                CreatedAt = now.AddMilliseconds(10)
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        else if (role == "Parent")
        {
            db.ParentChatMessages.Add(new ParentChatMessage
            {
                ParentUserId = userId,
                ConversationId = conversationId,
                Sender = "parent",
                Message = userMessage,
                CreatedAt = now
            });
            db.ParentChatMessages.Add(new ParentChatMessage
            {
                ParentUserId = userId,
                ConversationId = conversationId,
                Sender = "buddy",
                Message = botReply,
                CreatedAt = now.AddMilliseconds(10)
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task PersistBotMessageAsync(
        string role,
        string userId,
        int? childProfileId,
        string conversationId,
        string botReply,
        CancellationToken cancellationToken)
    {
        if (role == "Child" && childProfileId.HasValue)
        {
            db.ChatMessages.Add(new ChatMessage
            {
                ChildProfileId = childProfileId.Value,
                ConversationId = conversationId,
                Sender = "buddy",
                Message = botReply,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        else if (role == "Parent")
        {
            db.ParentChatMessages.Add(new ParentChatMessage
            {
                ParentUserId = userId,
                ConversationId = conversationId,
                Sender = "buddy",
                Message = botReply,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<(string? UserId, string? Role, string? AuthSource, string? ConversationId, int? ChildId, IActionResult? Failure)> ResolveContextCallerAsync(
        string? sessionId,
        string? conversationId,
        int? childProfileId,
        CancellationToken cancellationToken)
    {
        if (Request.Headers.TryGetValue("X-MindCare-Service-Token", out var providedToken))
        {
            var expected = !string.IsNullOrWhiteSpace(liveKitOptions.Value.ServiceToken)
                ? liveKitOptions.Value.ServiceToken
                : configuration["MINDCARE_SERVICE_TOKEN"];

            if (string.IsNullOrWhiteSpace(expected) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(providedToken.ToString()),
                    Encoding.UTF8.GetBytes(expected)))
            {
                return (null, null, null, null, null, Unauthorized(ApiErrorResponse.WithError("Invalid service token.")));
            }

            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return (null, null, null, null, null, BadRequest(ApiErrorResponse.WithError("sessionId is required for service context calls.")));
            }

            var session = await sessionService.GetAuthorizedSessionAsync(sessionId, null, isServiceCall: true, cancellationToken);
            if (session is null || !string.Equals(session.Status, "Active", StringComparison.OrdinalIgnoreCase) || session.EndedAt is not null)
            {
                return (null, null, null, null, null, Unauthorized(ApiErrorResponse.WithError("Voice session is missing or no longer active.")));
            }

            var user = await userManager.FindByIdAsync(session.UserId);
            if (user is null) return (null, null, null, null, null, Unauthorized());

            var roles = await userManager.GetRolesAsync(user);
            var role = roles.Contains("Parent", StringComparer.OrdinalIgnoreCase)
                ? "Parent"
                : roles.Contains("Child", StringComparer.OrdinalIgnoreCase)
                    ? "Child"
                    : null;
            if (role is null) return (null, null, null, null, null, Forbid());

            return (session.UserId, role, "voice_session", conversationId ?? session.ConversationId, childProfileId ?? session.ChildProfileId, null);
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            return (null, null, null, null, null, Unauthorized());
        }

        var (uid, urole, cpId, _) = await ResolveIdentityAsync(childProfileId, cancellationToken);
        if (string.IsNullOrEmpty(uid) || urole is null)
        {
            return (null, null, null, null, null, Forbid());
        }

        return (uid, urole, "asp_net_identity", conversationId, childProfileId ?? cpId, null);
    }
}
