using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DotNet_Project.Controllers;

[Authorize(Roles = "Child")]
public class ChatController(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IChatService chatService,
    IAIMemoryService? aiMemoryService = null) : Controller
{
    [HttpPost("/Chat/SendMessage")]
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

        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var result = await chatService.SendMessageAsync(profile.Id, request.Message, request.ConversationId);
        return Json(result);
    }

    [HttpGet("/api/chat/conversations")]
    public async Task<IActionResult> GetConversations()
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var conversations = await chatService.GetConversationsAsync(profile.Id);
        return Json(conversations);
    }

    [HttpGet("/api/chat/history/{conversationId}")]
    public async Task<IActionResult> GetHistory([FromRoute] string conversationId)
    {
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var history = await chatService.GetHistoryAsync(profile.Id, conversationId);
        return Json(history);
    }

    [HttpGet("/api/chat/memories")]
    public async Task<IActionResult> GetMemories()
    {
        if (aiMemoryService is null) return Json(Array.Empty<AIMemoryItemDto>());
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var items = await aiMemoryService.GetChildMemoriesAsync(profile.Id);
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

    [HttpPut("/api/chat/memories/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateMemory([FromRoute] int id, [FromBody] UpdateMemoryValueRequest request)
    {
        if (aiMemoryService is null) return NotFound();
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var updated = await aiMemoryService.UpdateChildMemoryAsync(profile.Id, id, request?.Value ?? string.Empty);
        return updated is null ? NotFound() : Json(new { updated.Id, updated.Value, updated.Confidence });
    }

    [HttpDelete("/api/chat/memories/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMemory([FromRoute] int id)
    {
        if (aiMemoryService is null) return NotFound();
        var profile = await User.GetCurrentChildProfileAsync(db, userManager);
        if (profile is null) return Forbid();

        var deleted = await aiMemoryService.DeleteChildMemoryAsync(profile.Id, id);
        return deleted ? Ok() : NotFound();
    }
}
