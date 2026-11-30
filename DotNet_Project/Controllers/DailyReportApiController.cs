using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DotNet_Project.Controllers;

[ApiController]
[Route("api/daily-report")]
public class DailyReportApiController(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IDailyWellbeingAnalysisService dailyAnalysisService) : ControllerBase
{
    [HttpGet("child/today")]
    [Authorize(Roles = "Child")]
    public async Task<IActionResult> GetChildToday(CancellationToken cancellationToken)
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var result = await dailyAnalysisService.GetOrGenerateDailyReportAsync(profile.Id, cancellationToken: cancellationToken);
        if (result?.ChildReport is null)
        {
            return NotFound(ApiErrorResponse.WithError("Daily report is not available."));
        }

        return Ok(result.ChildReport);
    }

    [HttpGet("child/history")]
    [Authorize(Roles = "Child")]
    public async Task<IActionResult> GetChildHistory([FromQuery] int take = 14, CancellationToken cancellationToken = default)
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var history = await dailyAnalysisService.GetChildHistoryAsync(profile.Id, take, cancellationToken);
        return Ok(history);
    }

    [HttpPost("child/regenerate")]
    [Authorize(Roles = "Child")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateChild(CancellationToken cancellationToken)
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var result = await dailyAnalysisService.GetOrGenerateDailyReportAsync(profile.Id, forceRegenerate: true, cancellationToken: cancellationToken);
        if (result is null)
        {
            return NotFound(ApiErrorResponse.WithError("Child profile not found."));
        }

        if (result.CooldownActive)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests,
                ApiErrorResponse.WithError($"Please wait {result.CooldownRemainingSeconds} seconds before regenerating."));
        }

        return Ok(result.ChildReport);
    }

    [HttpGet("parent/today")]
    [Authorize(Roles = "Parent")]
    public async Task<IActionResult> GetParentToday([FromQuery] int childId, CancellationToken cancellationToken)
    {
        if (childId <= 0)
        {
            return BadRequest(ApiErrorResponse.WithError("A valid childId is required.", "childId"));
        }

        var parentId = userManager.GetUserId(User)!;
        var result = await dailyAnalysisService.GetParentDailyReportAsync(parentId, childId, cancellationToken: cancellationToken);
        if (result?.ParentSummary is null)
        {
            return NotFound(ApiErrorResponse.WithError("Daily summary not found for this child."));
        }

        return Ok(result.ParentSummary);
    }

    [HttpGet("parent/history")]
    [Authorize(Roles = "Parent")]
    public async Task<IActionResult> GetParentHistory([FromQuery] int childId, [FromQuery] int take = 14, CancellationToken cancellationToken = default)
    {
        if (childId <= 0)
        {
            return BadRequest(ApiErrorResponse.WithError("A valid childId is required.", "childId"));
        }

        var parentId = userManager.GetUserId(User)!;
        var history = await dailyAnalysisService.GetParentHistoryAsync(parentId, childId, take, cancellationToken);
        if (history is null)
        {
            return NotFound(ApiErrorResponse.WithError("Child profile not found."));
        }

        return Ok(history);
    }

    [HttpPost("parent/regenerate")]
    [Authorize(Roles = "Parent")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateParent([FromQuery] int childId, CancellationToken cancellationToken)
    {
        if (childId <= 0)
        {
            return BadRequest(ApiErrorResponse.WithError("A valid childId is required.", "childId"));
        }

        var parentId = userManager.GetUserId(User)!;
        var result = await dailyAnalysisService.GetParentDailyReportAsync(parentId, childId, forceRegenerate: true, cancellationToken: cancellationToken);
        if (result is null)
        {
            return NotFound(ApiErrorResponse.WithError("Child profile not found."));
        }

        if (result.CooldownActive)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests,
                ApiErrorResponse.WithError($"Please wait {result.CooldownRemainingSeconds} seconds before regenerating."));
        }

        return Ok(result.ParentSummary);
    }
}
