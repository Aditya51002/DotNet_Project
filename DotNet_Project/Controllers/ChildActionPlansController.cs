using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DotNet_Project.Controllers;

[Authorize(Roles = "Child")]
[Route("Child/ActionPlans")]
public class ChildActionPlansController(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IActionPlanService actionPlanService) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var plans = await actionPlanService.GetChildActivePlansAsync(profile.Id);
        ViewBag.ChildName = profile.ChildName;
        return View("~/Views/Child/ActionPlans.cshtml", plans);
    }

    [HttpPost("CompleteItem")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteItem([FromForm] int actionItemId, [FromForm] SubmitCompletionRequest request)
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        try
        {
            await actionPlanService.RecordChildCompletionAsync(profile.Id, actionItemId, request);
            TempData["ChildActionMessage"] = request.Status == ActionItemCompletionStatuses.Completed
                ? "Nice job! Every small step counts."
                : "That's completely okay—you can try this again later whenever you're ready.";
            return RedirectToAction(nameof(Index));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["ChildActionError"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }
}
