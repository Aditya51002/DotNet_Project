using System.Security.Cryptography;
using System.Text;
using DotNet_Project.Configuration;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Voice;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Controllers;

/// <summary>
/// H3 Capability Discovery API. Exposes role-filtered, machine-readable capability metadata
/// without executing actions or trusting client-supplied roles.
/// </summary>
[ApiController]
[Route("api/worker/capabilities")]
public class WorkerCapabilitiesController(
    ICapabilityRegistry registry,
    IVoiceSessionService sessionService,
    UserManager<ApplicationUser> userManager,
    IOptions<LiveKitOptions> liveKitOptions,
    IConfiguration configuration,
    ILogger<WorkerCapabilitiesController> logger,
    IWorkerExecutionTokenService? executionTokenService = null) : ControllerBase
{
    [HttpGet("")]
    public async Task<IActionResult> List(
        [FromQuery] CapabilityCategory? category = null,
        [FromQuery] string? search = null,
        [FromQuery] string? tag = null,
        [FromQuery] string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        var (role, failure) = await ResolveAuthoritativeRoleAsync(sessionId, cancellationToken);
        if (failure is not null) return failure;

        var items = registry.Query(role!, category, search, tag);
        logger.LogInformation("WorkerCapabilityDiscovery Role={Role} Count={Count}", role, items.Count);
        return Ok(items);
    }

    [HttpGet("categories")]
    public async Task<IActionResult> GetCategories(
        [FromQuery] string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        var (role, failure) = await ResolveAuthoritativeRoleAsync(sessionId, cancellationToken);
        if (failure is not null) return failure;

        return Ok(registry.GetCategoriesForRole(role!));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(
        [FromRoute] string id,
        [FromQuery] string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        var (role, failure) = await ResolveAuthoritativeRoleAsync(sessionId, cancellationToken);
        if (failure is not null) return failure;

        var def = registry.Get(id);
        if (def is null || !def.IsEnabled || !def.AllowedRoles.Contains(role!, StringComparer.OrdinalIgnoreCase))
        {
            return NotFound(ApiErrorResponse.WithError("Capability not found or not available for your role."));
        }

        return Ok(def);
    }

    private async Task<(string? Role, IActionResult? Failure)> ResolveAuthoritativeRoleAsync(
        string? sessionId,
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

            if (string.IsNullOrWhiteSpace(sessionId))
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

                    return grantRole is null ? (null, Forbid()) : (grantRole, null);
                }

                return (null, BadRequest(ApiErrorResponse.WithError("sessionId is required for service capability discovery.")));
            }

            var session = await sessionService.GetAuthorizedSessionAsync(sessionId, null, isServiceCall: true, cancellationToken);
            if (session is null ||
                !string.Equals(session.Status, "Active", StringComparison.OrdinalIgnoreCase) ||
                session.EndedAt is not null ||
                session.StartedAt < DateTime.UtcNow.AddHours(-2))
            {
                return (null, Unauthorized(ApiErrorResponse.WithError("Voice session is missing, expired, or no longer active.")));
            }

            var user = await userManager.FindByIdAsync(session.UserId);
            if (user is null)
            {
                return (null, Unauthorized(ApiErrorResponse.WithError("Authenticated session user not found.")));
            }

            var roles = await userManager.GetRolesAsync(user);
            var resolved = roles.Contains("Parent", StringComparer.OrdinalIgnoreCase)
                ? "Parent"
                : roles.Contains("Child", StringComparer.OrdinalIgnoreCase)
                    ? "Child"
                    : null;

            if (resolved is null)
            {
                return (null, Forbid());
            }

            return (resolved, null);
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            return (null, Unauthorized(ApiErrorResponse.WithError("Authentication required.")));
        }

        if (User.IsInRole("Parent")) return ("Parent", null);
        if (User.IsInRole("Child")) return ("Child", null);

        return (null, Forbid());
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var aBytes = Encoding.UTF8.GetBytes(a);
        var bBytes = Encoding.UTF8.GetBytes(b);
        return aBytes.Length == bBytes.Length && CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }
}
