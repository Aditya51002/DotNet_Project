using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Controllers;

[Authorize(Roles = "Parent")]
[Route("Parent/ActionPlans")]
public class ParentActionPlansController(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IActionPlanService actionPlanService,
    IActionPlanSuggestionService suggestionService) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] int? childId = null, [FromQuery] string? status = null)
    {
        var parentId = userManager.GetUserId(User)!;
        var children = await db.ChildProfiles
            .AsNoTracking()
            .Where(c => c.ParentUserId == parentId)
            .OrderBy(c => c.ChildName)
            .ToListAsync();

        if (childId.HasValue && !children.Any(c => c.Id == childId.Value))
        {
            return NotFound();
        }

        var plans = await actionPlanService.GetParentPlansAsync(parentId, childId, status);
        var selectedChildId = childId ?? children.FirstOrDefault()?.Id;
        var pendingSuggestions = selectedChildId.HasValue
            ? await suggestionService.GetPendingSuggestionsAsync(parentId, selectedChildId.Value)
            : new List<ActionPlanSuggestion>();

        ViewBag.Children = children;
        ViewBag.SelectedChildId = selectedChildId;
        ViewBag.FilterChildId = childId;
        ViewBag.FilterStatus = status;
        ViewBag.PendingSuggestions = pendingSuggestions;
        return View("~/Views/Parent/ActionPlans.cshtml", plans);
    }

    [HttpGet("Create")]
    public async Task<IActionResult> Create([FromQuery] int? childId = null)
    {
        var parentId = userManager.GetUserId(User)!;
        var children = await db.ChildProfiles
            .AsNoTracking()
            .Where(c => c.ParentUserId == parentId)
            .OrderBy(c => c.ChildName)
            .ToListAsync();

        ViewBag.Children = children;
        var model = new CreateActionPlanRequest
        {
            ChildProfileId = childId ?? children.FirstOrDefault()?.Id ?? 0,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Items = new List<CreateActionItemRequest> { new() }
        };
        return View("~/Views/Parent/ActionPlanCreate.cshtml", model);
    }

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([FromForm] CreateActionPlanRequest request)
    {
        var parentId = userManager.GetUserId(User)!;
        if (!ModelState.IsValid)
        {
            ViewBag.Children = await db.ChildProfiles.AsNoTracking().Where(c => c.ParentUserId == parentId).ToListAsync();
            return View("~/Views/Parent/ActionPlanCreate.cshtml", request);
        }

        try
        {
            var created = await actionPlanService.CreatePlanAsync(parentId, request);
            TempData["ActionPlanMessage"] = "Action plan created.";
            return RedirectToAction(nameof(Details), new { id = created.Id });
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
        catch (ArgumentException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            ViewBag.Children = await db.ChildProfiles.AsNoTracking().Where(c => c.ParentUserId == parentId).ToListAsync();
            return View("~/Views/Parent/ActionPlanCreate.cshtml", request);
        }
    }

    [HttpGet("Details/{id:int}")]
    public async Task<IActionResult> Details(int id)
    {
        var parentId = userManager.GetUserId(User)!;
        var plan = await actionPlanService.GetParentPlanDetailAsync(parentId, id);
        if (plan is null) return NotFound();

        return View("~/Views/Parent/ActionPlanDetails.cshtml", plan);
    }

    [HttpPost("UpdateStatus")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStatus([FromForm] int planId, [FromForm] string status)
    {
        var parentId = userManager.GetUserId(User)!;
        var ok = await actionPlanService.UpdatePlanStatusAsync(parentId, planId, status);
        if (!ok) return NotFound();

        TempData["ActionPlanMessage"] = $"Plan status updated to {status}.";
        return RedirectToAction(nameof(Details), new { id = planId });
    }

    [HttpPost("AddItem")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddItem([FromForm] int planId, [FromForm] CreateActionItemRequest item)
    {
        var parentId = userManager.GetUserId(User)!;
        if (!ModelState.IsValid)
        {
            TempData["ActionPlanError"] = "Please provide a valid activity title and duration.";
            return RedirectToAction(nameof(Details), new { id = planId });
        }

        var added = await actionPlanService.AddItemToPlanAsync(parentId, planId, item);
        if (added is null) return NotFound();

        TempData["ActionPlanMessage"] = "Activity added to action plan.";
        return RedirectToAction(nameof(Details), new { id = planId });
    }

    [HttpPost("GenerateSuggestions")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateSuggestions([FromForm] int childId)
    {
        var parentId = userManager.GetUserId(User)!;
        try
        {
            await suggestionService.GenerateSuggestionsAsync(parentId, childId);
            TempData["ActionPlanMessage"] = "Personalized activity suggestions are ready for your review.";
            return RedirectToAction(nameof(Index), new { childId });
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
    }

    [HttpPost("ReviewSuggestion")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReviewSuggestion(
        [FromForm] int suggestionId,
        [FromForm] int childId,
        [FromForm] bool approve,
        [FromForm] ApproveSuggestionRequest? edits = null)
    {
        var parentId = userManager.GetUserId(User)!;
        try
        {
            var reviewed = await suggestionService.ReviewSuggestionAsync(parentId, suggestionId, approve, edits);
            if (reviewed is null) return NotFound();

            TempData["ActionPlanMessage"] = approve
                ? "Suggestion approved and converted into an active action plan."
                : "Suggestion dismissed.";
            return RedirectToAction(nameof(Index), new { childId });
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound();
        }
    }
}
