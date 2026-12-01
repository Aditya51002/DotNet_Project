using System.Security.Cryptography;
using System.Text;
using DotNet_Project.Configuration;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Capabilities.Execution;
using DotNet_Project.Services.Voice;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Controllers;

[ApiController]
[Route("api/capabilities")]
public class CapabilitiesController(
    ICapabilityRegistry registry,
    IActionExecutor actionExecutor,
    IVoiceSessionService sessionService,
    UserManager<ApplicationUser> userManager,
    IAntiforgery antiforgery,
    IOptions<LiveKitOptions> liveKitOptions,
    IConfiguration configuration,
    IWorkflowPersistenceService? workflowPersistence = null,
    CapabilityObservabilityMetrics? metrics = null,
    IWorkerExecutionTokenService? executionTokenService = null) : ControllerBase
{
    [HttpGet("")]
    [Authorize(Roles = "Parent,Child")]
    public IActionResult GetForCurrentRole()
    {
        var role = User.IsInRole("Parent") ? "Parent" : "Child";
        var capabilities = registry.GetAll()
            .Where(c => c.IsEnabled && c.AllowedRoles.Contains(role, StringComparer.OrdinalIgnoreCase))
            .ToList();
        return Ok(capabilities);
    }

    [HttpGet("{id}")]
    [Authorize(Roles = "Parent,Child")]
    public IActionResult GetById([FromRoute] string id)
    {
        var role = User.IsInRole("Parent") ? "Parent" : "Child";
        var def = registry.Get(id);
        if (def is null || !def.IsEnabled || !def.AllowedRoles.Contains(role, StringComparer.OrdinalIgnoreCase))
        {
            return NotFound(ApiErrorResponse.WithError("Capability not found or not available for your role."));
        }
        return Ok(def);
    }

    [HttpPost("execute")]
    public async Task<IActionResult> Execute(
        [FromBody] CapabilityExecutionRequest request,
        CancellationToken cancellationToken)
    {
        var auth = await AuthorizeUserOrServiceAsync(validateAntiforgery: true);
        if (auth.FailureResult is not null) return auth.FailureResult;

        CapabilityExecutionContext context;
        if (auth.IsServiceCall)
        {
            if (string.IsNullOrWhiteSpace(request.SessionId))
            {
                return BadRequest(ApiErrorResponse.WithError("SessionId is required for internal service capability execution."));
            }

            var session = await sessionService.GetAuthorizedSessionAsync(
                request.SessionId,
                authenticatedUserId: null,
                isServiceCall: true,
                cancellationToken);

            if (session is null)
            {
                return NotFound(ApiErrorResponse.WithError("Voice session not found or access denied."));
            }

            var sessionUser = await userManager.FindByIdAsync(session.UserId);
            var roles = sessionUser is null ? [] : await userManager.GetRolesAsync(sessionUser);
            var role = roles.Contains("Parent", StringComparer.OrdinalIgnoreCase)
                ? "Parent"
                : roles.Contains("Child", StringComparer.OrdinalIgnoreCase)
                    ? "Child"
                    : (string.Equals(session.VoiceMode, VoiceModes.ParentBuddy, StringComparison.OrdinalIgnoreCase) ? "Parent" : "Child");

            context = new CapabilityExecutionContext
            {
                UserId = session.UserId,
                Role = role,
                BuddyMode = session.VoiceMode,
                ChildProfileId = session.ChildProfileId ?? request.ChildProfileId,
                SessionId = session.SessionId,
                CorrelationId = request.CorrelationId,
                ConfirmedByUser = request.ConfirmedByUser
            };
        }
        else
        {
            if (!User.IsInRole("Parent") && !User.IsInRole("Child"))
            {
                return Forbid();
            }

            var role = User.IsInRole("Parent") ? "Parent" : "Child";
            VoiceSession? session = null;
            if (!string.IsNullOrWhiteSpace(request.SessionId))
            {
                session = await sessionService.GetAuthorizedSessionAsync(
                    request.SessionId,
                    auth.UserId,
                    isServiceCall: false,
                    cancellationToken);

                if (session is null)
                {
                    return NotFound(ApiErrorResponse.WithError("Voice session not found or access denied."));
                }
            }

            context = new CapabilityExecutionContext
            {
                UserId = auth.UserId ?? string.Empty,
                Role = role,
                BuddyMode = session?.VoiceMode ?? (role == "Parent" ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy),
                ChildProfileId = session?.ChildProfileId ?? request.ChildProfileId,
                SessionId = session?.SessionId ?? request.SessionId,
                CorrelationId = request.CorrelationId,
                ConfirmedByUser = request.ConfirmedByUser
            };
        }

        var result = await actionExecutor.ExecuteAsync(request, context, cancellationToken);
        return result.Status switch
        {
            CapabilityExecutionStatus.Completed or CapabilityExecutionStatus.NeedsConfirmation => Ok(result),
            CapabilityExecutionStatus.ValidationFailed => BadRequest(result),
            CapabilityExecutionStatus.Rejected when result.Error?.Code == "CAPABILITY_NOT_FOUND" => NotFound(result),
            CapabilityExecutionStatus.Rejected when result.Error?.Code == "JOURNAL_ALREADY_EXISTS" => Conflict(result),
            CapabilityExecutionStatus.Rejected => StatusCode(StatusCodes.Status403Forbidden, result),
            _ => StatusCode(StatusCodes.Status500InternalServerError, result)
        };
    }

    [HttpPost("workflows")]
    public async Task<IActionResult> UpsertWorkflow(
        [FromBody] WorkflowUpsertRequest request,
        CancellationToken cancellationToken)
    {
        if (workflowPersistence is null) return NotFound();
        var auth = await AuthorizeUserOrServiceAsync(validateAntiforgery: true);
        if (auth.FailureResult is not null) return auth.FailureResult;

        string userId;
        string role;
        string buddyMode;
        int? childProfileId = request.ChildProfileId;

        if (auth.IsServiceCall)
        {
            if (string.IsNullOrWhiteSpace(request.SessionId))
            {
                var grant = TryResolveExecutionGrant();
                if (grant is null)
                {
                    return Request.Headers.ContainsKey("X-MindCare-Execution-Token")
                        ? Unauthorized(ApiErrorResponse.WithError("Invalid or expired worker execution token."))
                        : BadRequest(ApiErrorResponse.WithError("SessionId is required for service workflow calls."));
                }

                var grantUser = await userManager.FindByIdAsync(grant.UserId);
                if (grantUser is null)
                {
                    return Unauthorized(ApiErrorResponse.WithError("Authenticated execution user not found."));
                }

                var grantRoles = await userManager.GetRolesAsync(grantUser);
                role = grantRoles.Contains("Parent", StringComparer.OrdinalIgnoreCase) ? "Parent"
                    : grantRoles.Contains("Child", StringComparer.OrdinalIgnoreCase) ? "Child"
                    : grant.Role;
                userId = grant.UserId;
                buddyMode = role == "Parent" ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy;
                childProfileId ??= grant.ChildProfileId;
                request.SessionId = grant.ConversationId;
            }
            else
            {
                var session = await sessionService.GetAuthorizedSessionAsync(request.SessionId, null, isServiceCall: true, cancellationToken);
                if (session is null && TryResolveExecutionGrant() is { } grant && string.Equals(grant.ConversationId, request.SessionId, StringComparison.Ordinal))
                {
                    var grantUser = await userManager.FindByIdAsync(grant.UserId);
                    var grantRoles = grantUser is null ? [] : await userManager.GetRolesAsync(grantUser);
                    role = grantRoles.Contains("Parent", StringComparer.OrdinalIgnoreCase) ? "Parent"
                        : grantRoles.Contains("Child", StringComparer.OrdinalIgnoreCase) ? "Child"
                        : grant.Role;
                    userId = grant.UserId;
                    buddyMode = role == "Parent" ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy;
                    childProfileId ??= grant.ChildProfileId;
                }
                else
                {
                    if (session is null) return NotFound(ApiErrorResponse.WithError("Voice session not found or access denied."));

                    var sessionUser = await userManager.FindByIdAsync(session.UserId);
                    var roles = sessionUser is null ? [] : await userManager.GetRolesAsync(sessionUser);
                    role = roles.Contains("Parent", StringComparer.OrdinalIgnoreCase) ? "Parent"
                        : roles.Contains("Child", StringComparer.OrdinalIgnoreCase) ? "Child"
                        : (string.Equals(session.VoiceMode, VoiceModes.ParentBuddy, StringComparison.OrdinalIgnoreCase) ? "Parent" : "Child");
                    userId = session.UserId;
                    buddyMode = session.VoiceMode;
                    childProfileId ??= session.ChildProfileId;
                }
            }
        }
        else
        {
            if (!User.IsInRole("Parent") && !User.IsInRole("Child")) return Forbid();
            userId = auth.UserId ?? string.Empty;
            role = User.IsInRole("Parent") ? "Parent" : "Child";
            buddyMode = role == "Parent" ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy;
        }

        request.ChildProfileId = childProfileId;
        var (workflow, error) = await workflowPersistence.UpsertAsync(request, userId, role, buddyMode, cancellationToken);
        if (workflow is null) return BadRequest(ApiErrorResponse.WithError(error ?? "Unable to save workflow state."));
        return Ok(workflow);
    }

    [HttpGet("workflows/{workflowId}")]
    public async Task<IActionResult> GetWorkflow(
        [FromRoute] string workflowId,
        [FromQuery] string? sessionId,
        CancellationToken cancellationToken)
    {
        if (workflowPersistence is null) return NotFound();
        var auth = await AuthorizeUserOrServiceAsync(validateAntiforgery: false);
        if (auth.FailureResult is not null) return auth.FailureResult;

        string? userId = auth.UserId;
        if (auth.IsServiceCall)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                var grant = TryResolveExecutionGrant();
                if (grant is null)
                {
                    return Request.Headers.ContainsKey("X-MindCare-Execution-Token")
                        ? Unauthorized(ApiErrorResponse.WithError("Invalid or expired worker execution token."))
                        : BadRequest(ApiErrorResponse.WithError("sessionId is required for service workflow lookup."));
                }
                userId = grant.UserId;
            }
            else
            {
                var session = await sessionService.GetAuthorizedSessionAsync(sessionId, null, isServiceCall: true, cancellationToken);
                if (session is null && TryResolveExecutionGrant() is { } grant && string.Equals(grant.ConversationId, sessionId, StringComparison.Ordinal))
                {
                    userId = grant.UserId;
                }
                else
                {
                    if (session is null) return NotFound();
                    userId = session.UserId;
                }
            }
        }

        var wf = await workflowPersistence.GetAsync(workflowId, userId ?? string.Empty, cancellationToken);
        return wf is null ? NotFound() : Ok(wf);
    }

    [HttpGet("workflows/session/{sessionId}")]
    public async Task<IActionResult> GetRecoverableSessionWorkflows(
        [FromRoute] string sessionId,
        CancellationToken cancellationToken)
    {
        if (workflowPersistence is null) return Ok(Array.Empty<WorkflowStateDto>());
        var auth = await AuthorizeUserOrServiceAsync(validateAntiforgery: false);
        if (auth.FailureResult is not null) return auth.FailureResult;

        string? userId = auth.UserId;
        if (auth.IsServiceCall)
        {
            var session = await sessionService.GetAuthorizedSessionAsync(sessionId, null, isServiceCall: true, cancellationToken);
            if (session is null) return NotFound();
            userId = session.UserId;
        }

        var items = await workflowPersistence.GetRecoverableForSessionAsync(sessionId, userId ?? string.Empty, cancellationToken);
        return Ok(items);
    }

    [HttpGet("metrics")]
    public async Task<IActionResult> GetMetrics()
    {
        var auth = await AuthorizeUserOrServiceAsync(validateAntiforgery: false);
        if (auth.FailureResult is not null) return auth.FailureResult;
        if (!auth.IsServiceCall && !User.IsInRole("Parent") && !User.IsInRole("Child")) return Forbid();
        return Ok(metrics?.Snapshot() ?? new CapabilityObservabilitySnapshot());
    }

    private async Task<(bool IsServiceCall, string? UserId, IActionResult? FailureResult)> AuthorizeUserOrServiceAsync(bool validateAntiforgery)
    {
        if (Request.Headers.TryGetValue("X-MindCare-Service-Token", out var providedToken))
        {
            var expected = !string.IsNullOrWhiteSpace(liveKitOptions.Value.ServiceToken)
                ? liveKitOptions.Value.ServiceToken
                : configuration["MINDCARE_SERVICE_TOKEN"];

            if (string.IsNullOrWhiteSpace(expected) ||
                !FixedTimeEquals(providedToken.ToString(), expected))
            {
                return (false, null, Unauthorized(ApiErrorResponse.WithError("Invalid service authentication token.")));
            }
            return (true, null, null);
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            return (false, null, Unauthorized(ApiErrorResponse.WithError("Authentication required.")));
        }

        if (validateAntiforgery)
        {
            try
            {
                await antiforgery.ValidateRequestAsync(HttpContext);
            }
            catch (AntiforgeryValidationException)
            {
                return (false, null, BadRequest(ApiErrorResponse.WithError("Invalid antiforgery token.")));
            }
        }

        return (false, userManager.GetUserId(User), null);
    }

    private WorkerExecutionGrant? TryResolveExecutionGrant()
    {
        if (executionTokenService is null ||
            !Request.Headers.TryGetValue("X-MindCare-Execution-Token", out var execToken))
        {
            return null;
        }

        return executionTokenService.ValidateToken(execToken.ToString());
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var aBytes = Encoding.UTF8.GetBytes(a);
        var bBytes = Encoding.UTF8.GetBytes(b);
        return aBytes.Length == bBytes.Length && CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }
}
