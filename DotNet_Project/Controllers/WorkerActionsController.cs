using System.Security.Cryptography;
using System.Text;
using DotNet_Project.Configuration;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Capabilities.Execution;
using DotNet_Project.Services.Voice;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Controllers;

/// <summary>
/// H4 Authoritative Action Execution API.
/// Enforces authentication, server-side role & ownership, confirmation, and durable idempotency.
/// </summary>
[ApiController]
[Route("api/worker/actions")]
public class WorkerActionsController(
    ApplicationDbContext db,
    IWorkerActionCoordinator coordinator,
    IVoiceSessionService sessionService,
    UserManager<ApplicationUser> userManager,
    IAntiforgery antiforgery,
    IOptions<LiveKitOptions> liveKitOptions,
    IConfiguration configuration,
    IWorkerExecutionTokenService? executionTokenService = null) : ControllerBase
{
    private static readonly TimeSpan MaxSessionAge = TimeSpan.FromHours(2);

    [HttpPost("execute")]
    public async Task<IActionResult> Execute(
        [FromBody] WorkerActionExecuteRequest request,
        CancellationToken cancellationToken)
    {
        var (context, failure) = await ResolveExecutionContextAsync(request, cancellationToken);
        if (failure is not null) return failure;

        var result = await coordinator.ExecuteAsync(request, context!, cancellationToken);
        return result.Status switch
        {
            WorkerActionStatus.Succeeded or WorkerActionStatus.AlreadyExecuted or WorkerActionStatus.AwaitingConfirmation => Ok(result),
            WorkerActionStatus.Rejected when result.ErrorCode == "CAPABILITY_NOT_FOUND" => NotFound(result),
            WorkerActionStatus.Rejected when result.ErrorCode is "DUPLICATE_EXECUTION" or "IDEMPOTENCY_CONFLICT" or "JOURNAL_ALREADY_EXISTS" => Conflict(result),
            WorkerActionStatus.Rejected when result.ErrorCode is "INVALID_REQUEST" or "VALIDATION_FAILED" or "JOURNAL_VALIDATION_FAILED" or "MOOD_VALIDATION_FAILED" or "INVALID_DATE" or "INVALID_ROUTE" => BadRequest(result),
            WorkerActionStatus.Rejected => StatusCode(StatusCodes.Status403Forbidden, result),
            _ => StatusCode(StatusCodes.Status500InternalServerError, result)
        };
    }

    [HttpPost("confirm")]
    [Authorize(Roles = "Parent,Child")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(
        [FromBody] WorkerActionConfirmRequest request,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var result = await coordinator.ConfirmAsync(request, userId, cancellationToken);
        return result.Status switch
        {
            "Approved" or "Rejected" => Ok(result),
            "Expired" or "AlreadyUsed" => Conflict(result),
            _ => NotFound(result)
        };
    }

    private async Task<(CapabilityExecutionContext? Context, IActionResult? Failure)> ResolveExecutionContextAsync(
        WorkerActionExecuteRequest request,
        CancellationToken cancellationToken)
    {
        if (Request.Headers.TryGetValue("X-MindCare-Service-Token", out var providedToken))
        {
            var expected = !string.IsNullOrWhiteSpace(liveKitOptions.Value.ServiceToken)
                ? liveKitOptions.Value.ServiceToken
                : configuration["MINDCARE_SERVICE_TOKEN"];

            if (string.IsNullOrWhiteSpace(expected) || !FixedTimeEquals(providedToken.ToString(), expected))
            {
                return (null, Unauthorized(ApiErrorResponse.WithError("Invalid service authentication token.")));
            }

            if (string.IsNullOrWhiteSpace(request.SessionId))
            {
                if (Request.Headers.TryGetValue("X-MindCare-Execution-Token", out var execToken) &&
                    executionTokenService is not null)
                {
                    var grant = executionTokenService.ValidateToken(execToken.ToString());
                    if (grant is null)
                    {
                        return (null, Unauthorized(ApiErrorResponse.WithError("Invalid or expired worker execution token.")));
                    }

                    var grantUser = await userManager.FindByIdAsync(grant.UserId);
                    if (grantUser is null)
                    {
                        return (null, Unauthorized(ApiErrorResponse.WithError("Authenticated execution user not found.")));
                    }

                    var grantRoles = await userManager.GetRolesAsync(grantUser);
                    var grantRole = grantRoles.Contains("Parent", StringComparer.OrdinalIgnoreCase)
                        ? "Parent"
                        : grantRoles.Contains("Child", StringComparer.OrdinalIgnoreCase)
                            ? "Child"
                            : null;
                    if (grantRole is null)
                    {
                        return (null, Forbid());
                    }

                    int? resolvedGrantChildId;
                    if (grantRole == "Child")
                    {
                        var childRow = await db.ChildProfiles.AsNoTracking()
                            .Where(c => c.ChildUserId == grant.UserId)
                            .Select(c => (int?)c.Id)
                            .FirstOrDefaultAsync(cancellationToken);
                        resolvedGrantChildId = childRow ?? grant.ChildProfileId;
                    }
                    else
                    {
                        resolvedGrantChildId = await ResolveParentChildProfileIdAsync(
                            grant.UserId,
                            request.ChildProfileId ?? grant.ChildProfileId,
                            request.Input,
                            cancellationToken);
                    }

                    return (new CapabilityExecutionContext
                    {
                        UserId = grant.UserId,
                        Role = grantRole,
                        BuddyMode = grantRole == "Parent" ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy,
                        ChildProfileId = resolvedGrantChildId,
                        SessionId = grant.ConversationId,
                        CorrelationId = request.CorrelationId ?? request.TaskId,
                        ConfirmedByUser = false
                    }, null);
                }

                return (null, BadRequest(ApiErrorResponse.WithError("SessionId is required for service action execution.")));
            }

            var session = await sessionService.GetAuthorizedSessionAsync(
                request.SessionId, authenticatedUserId: null, isServiceCall: true, cancellationToken);

            if (session is null ||
                !string.Equals(session.Status, "Active", StringComparison.OrdinalIgnoreCase) ||
                session.EndedAt is not null ||
                session.StartedAt < DateTime.UtcNow.Subtract(MaxSessionAge))
            {
                return (null, Unauthorized(ApiErrorResponse.WithError("Voice session is missing, expired, or no longer active.")));
            }

            var sessionUser = await userManager.FindByIdAsync(session.UserId);
            if (sessionUser is null)
            {
                return (null, Unauthorized(ApiErrorResponse.WithError("Authenticated session user not found.")));
            }

            var roles = await userManager.GetRolesAsync(sessionUser);
            var role = roles.Contains("Parent", StringComparer.OrdinalIgnoreCase)
                ? "Parent"
                : roles.Contains("Child", StringComparer.OrdinalIgnoreCase)
                    ? "Child"
                    : null;

            if (role is null)
            {
                return (null, Forbid());
            }

            var resolvedChildId = role == "Child"
                ? (session.ChildProfileId ?? request.ChildProfileId)
                : await ResolveParentChildProfileIdAsync(session.UserId, request.ChildProfileId ?? session.ChildProfileId, request.Input, cancellationToken);

            return (new CapabilityExecutionContext
            {
                UserId = session.UserId,
                Role = role,
                BuddyMode = session.VoiceMode,
                ChildProfileId = resolvedChildId,
                SessionId = session.SessionId,
                CorrelationId = request.CorrelationId ?? request.TaskId,
                ConfirmedByUser = false
            }, null);
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            return (null, Unauthorized(ApiErrorResponse.WithError("Authentication required.")));
        }

        try
        {
            await antiforgery.ValidateRequestAsync(HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return (null, BadRequest(ApiErrorResponse.WithError("Invalid antiforgery token.")));
        }

        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId))
        {
            return (null, Unauthorized());
        }

        var userRole = User.IsInRole("Parent") ? "Parent" : User.IsInRole("Child") ? "Child" : null;
        if (userRole is null)
        {
            return (null, Forbid());
        }

        VoiceSession? userSession = null;
        if (!string.IsNullOrWhiteSpace(request.SessionId))
        {
            userSession = await sessionService.GetAuthorizedSessionAsync(
                request.SessionId, userId, isServiceCall: false, cancellationToken);
            if (userSession is null)
            {
                return (null, NotFound(ApiErrorResponse.WithError("Voice session not found or access denied.")));
            }
        }

        var resolvedUserChildId = userRole == "Child"
            ? (userSession?.ChildProfileId ?? request.ChildProfileId)
            : await ResolveParentChildProfileIdAsync(userId, request.ChildProfileId ?? userSession?.ChildProfileId, request.Input, cancellationToken);

        return (new CapabilityExecutionContext
        {
            UserId = userId,
            Role = userRole,
            BuddyMode = userSession?.VoiceMode ?? (userRole == "Parent" ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy),
            ChildProfileId = resolvedUserChildId,
            SessionId = userSession?.SessionId ?? request.SessionId,
            CorrelationId = request.CorrelationId ?? request.TaskId,
            ConfirmedByUser = false
        }, null);
    }

    private async Task<int?> ResolveParentChildProfileIdAsync(
        string parentUserId,
        int? explicitChildId,
        System.Text.Json.JsonElement? input,
        CancellationToken cancellationToken)
    {
        if (explicitChildId.HasValue) return explicitChildId;

        var owned = await db.ChildProfiles
            .AsNoTracking()
            .Where(c => c.ParentUserId == parentUserId)
            .Select(c => new { c.Id, c.ChildName })
            .ToListAsync(cancellationToken);

        if (owned.Count == 0) return null;

        if (input.HasValue && input.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var prop in input.Value.EnumerateObject())
            {
                if (string.Equals(prop.Name, "childName", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var targetName = prop.Value.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(targetName))
                    {
                        var match = owned.FirstOrDefault(c => string.Equals(c.ChildName, targetName, StringComparison.OrdinalIgnoreCase));
                        if (match is not null) return match.Id;
                    }
                }
            }
        }

        return owned.Count == 1 ? owned[0].Id : null;
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }
}
