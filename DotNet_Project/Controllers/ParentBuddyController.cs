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
public class ParentBuddyController(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IParentBuddyService parentBuddyService,
    IAIMemoryService? aiMemoryService = null) : Controller
{
    [HttpGet("/Parent/Buddy")]
    public async Task<IActionResult> Index()
    {
        var parentId = userManager.GetUserId(User);
        ViewBag.Children = string.IsNullOrEmpty(parentId)
            ? new List<ChildProfile>()
            : await db.ChildProfiles
                .AsNoTracking()
                .Where(c => c.ParentUserId == parentId)
                .OrderBy(c => c.ChildName)
                .ToListAsync();
        return View("~/Views/Parent/Buddy.cshtml");
    }

    [HttpGet("/Parent/VoiceBuddy")]
    public async Task<IActionResult> VoiceBuddy()
    {
        var parentId = userManager.GetUserId(User);
        ViewBag.Children = string.IsNullOrEmpty(parentId)
            ? new List<ChildProfile>()
            : await db.ChildProfiles
                .AsNoTracking()
                .Where(c => c.ParentUserId == parentId)
                .OrderBy(c => c.ChildName)
                .ToListAsync();
        return View("~/Views/Parent/VoiceBuddy.cshtml");
    }

    [HttpPost("/Parent/Buddy/SendMessage")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendMessage([FromBody] ChatMessageRequest request)
    {
        if (string.IsNullOrWhiteSpace(request?.Message))
        {
            return BadRequest(ApiErrorResponse.WithError("Message cannot be empty.", "message"));
        }

        if (request.Message.Length > 500)
        {
            return BadRequest(ApiErrorResponse.WithError("Message cannot exceed 500 characters.", "message"));
        }

        var parentId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(parentId)) return Forbid();

        try
        {
            var result = await parentBuddyService.SendMessageAsync(parentId, request.Message, request.ConversationId, request.ChildProfileId);
            return Json(result);
        }
        catch (UnauthorizedAccessException)
        {
            return NotFound(ApiErrorResponse.WithError("Child profile not found.", "childProfileId"));
        }
    }

    [HttpGet("/api/parent-buddy/conversations")]
    public async Task<IActionResult> GetConversations()
    {
        var parentId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(parentId)) return Forbid();

        var conversations = await parentBuddyService.GetConversationsAsync(parentId);
        return Json(conversations);
    }

    [HttpGet("/api/parent-buddy/history/{conversationId}")]
    public async Task<IActionResult> GetHistory([FromRoute] string conversationId)
    {
        var parentId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(parentId)) return Forbid();

        var history = await parentBuddyService.GetHistoryAsync(parentId, conversationId);
        return Json(history);
    }

    [HttpGet("/api/parent-buddy/memories")]
    public async Task<IActionResult> GetMemories()
    {
        if (aiMemoryService is null) return Json(Array.Empty<AIMemoryItemDto>());
        var parentId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(parentId)) return Forbid();

        var items = await aiMemoryService.GetParentMemoriesAsync(parentId);
        return Json(items.Select(m => new AIMemoryItemDto
        {
            Id = m.Id,
            Category = m.Category,
            Key = m.Key,
            Value = m.Value,
            SourceType = m.SourceType,
            Confidence = m.Confidence,
            ExpiresAt = m.ExpiresAt,
            UpdatedAt = m.UpdatedAt
        }));
    }

    [HttpPut("/api/parent-buddy/memories/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateMemory([FromRoute] int id, [FromBody] UpdateMemoryValueRequest request)
    {
        if (aiMemoryService is null) return NotFound();
        var parentId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(parentId)) return Forbid();

        var updated = await aiMemoryService.UpdateParentMemoryAsync(parentId, id, request?.Value ?? string.Empty);
        return updated is null ? NotFound() : Json(new { updated.Id, updated.Value, updated.Confidence });
    }

    [HttpDelete("/api/parent-buddy/memories/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMemory([FromRoute] int id)
    {
        if (aiMemoryService is null) return NotFound();
        var parentId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(parentId)) return Forbid();

        var deleted = await aiMemoryService.DeleteParentMemoryAsync(parentId, id);
        return deleted ? Ok() : NotFound();
    }
}
