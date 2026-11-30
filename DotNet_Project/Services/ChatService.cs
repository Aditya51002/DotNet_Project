using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Capabilities.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNet_Project.Services;

public interface IChatService
{
    Task<ChatSendMessageResponse> SendMessageAsync(int childProfileId, string message, string? conversationId);
    Task<ChatHistoryResponse> GetHistoryAsync(int childProfileId, string conversationId);
    Task<List<ChatConversationSummaryDto>> GetConversationsAsync(int childProfileId);
}

public class ChatService(
    ApplicationDbContext db,
    IGeminiAiService geminiService,
    IAIContextService? aiContextService = null,
    IAIContextFormatter? contextFormatter = null,
    ILogger<ChatService>? logger = null,
    IAIMemoryService? aiMemoryService = null,
    IActionPlanService? actionPlanService = null,
    IActionExecutor? actionExecutor = null) : IChatService
{
    public async Task<ChatSendMessageResponse> SendMessageAsync(int childProfileId, string message, string? conversationId)
    {
        var childProfile = await db.ChildProfiles.FirstOrDefaultAsync(c => c.Id == childProfileId);
        if (childProfile is null)
        {
            throw new KeyNotFoundException($"Child profile with ID {childProfileId} was not found.");
        }

        var activeConvId = string.IsNullOrWhiteSpace(conversationId)
            ? $"conv-{Guid.NewGuid():N}"
            : conversationId.Trim();

        var userMsg = new ChatMessage
        {
            ChildProfileId = childProfileId,
            ConversationId = activeConvId,
            Sender = "child",
            Message = message.Trim(),
            CreatedAt = DateTime.UtcNow
        };
        db.ChatMessages.Add(userMsg);
        await db.SaveChangesAsync();

        var recentHistory = await db.ChatMessages
            .Where(m => m.ChildProfileId == childProfileId && m.ConversationId == activeConvId && m.Id != userMsg.Id)
            .OrderByDescending(m => m.CreatedAt)
            .Take(6)
            .ToListAsync();
        recentHistory.Reverse();

        string? formattedContext = null;
        if (aiContextService is not null && contextFormatter is not null)
        {
            try
            {
                var childContext = await aiContextService.BuildChildContextAsync(childProfileId);
                formattedContext = contextFormatter.FormatChildContext(childContext);

                var memories = aiMemoryService is not null
                    ? await aiMemoryService.GetChildMemoriesAsync(childProfileId)
                    : new List<AIMemoryItem>();
                var feedback = actionPlanService is not null
                    ? await actionPlanService.GetChildFeedbackSummaryAsync(childProfileId)
                    : null;
                var memBlock = contextFormatter.FormatMemoryAndFeedback(memories, feedback);
                if (!string.IsNullOrWhiteSpace(memBlock))
                {
                    formattedContext = string.IsNullOrWhiteSpace(formattedContext)
                        ? memBlock
                        : $"{formattedContext}\n\n{memBlock}";
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to build child AI context for profile {ChildProfileId}. Proceeding without context.", childProfileId);
            }
        }

        var trimmedMessage = message.Trim();
        CapabilityExecutionResult? capabilityResult = null;
        string replyText;

        var capabilityRequest = actionExecutor is not null
            ? ChildCapabilityIntentDetector.Detect(trimmedMessage, recentHistory, activeConvId)
            : null;

        if (capabilityRequest is not null && actionExecutor is not null)
        {
            var execContext = new CapabilityExecutionContext
            {
                UserId = childProfile.ChildUserId ?? string.Empty,
                Role = "Child",
                BuddyMode = VoiceModes.ChildBuddy,
                ChildProfileId = childProfileId,
                SessionId = activeConvId,
                CorrelationId = capabilityRequest.CorrelationId,
                ConfirmedByUser = capabilityRequest.ConfirmedByUser
            };

            capabilityResult = await actionExecutor.ExecuteAsync(capabilityRequest, execContext);

            if (capabilityResult.CapabilityId == "mood.record" &&
                capabilityResult.Status == CapabilityExecutionStatus.ValidationFailed)
            {
                replyText = "I can help record your mood! How are you feeling right now — Great, Good, Okay, Low, or Worried?";
            }
            else if (capabilityResult.CapabilityId == "journal.submit" &&
                     capabilityResult.Status == CapabilityExecutionStatus.ValidationFailed)
            {
                var draftReq = new CapabilityExecutionRequest
                {
                    CapabilityId = "journal.draft",
                    SessionId = activeConvId,
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    Parameters = System.Text.Json.JsonSerializer.SerializeToElement(new { topic = "your day" })
                };
                capabilityResult = await actionExecutor.ExecuteAsync(draftReq, execContext);
                replyText = "Let's put your thoughts into a private journal draft first so you can review and confirm before saving.";
            }
            else
            {
                replyText = string.IsNullOrWhiteSpace(capabilityResult.SpokenSummary)
                    ? "Here is an activity we can do together."
                    : capabilityResult.SpokenSummary;
            }
        }
        else
        {
            replyText = await geminiService.GenerateBuddyReplyAsync(childProfile, trimmedMessage, recentHistory, formattedContext);
            if (actionExecutor is not null &&
                BuddySafetyEvaluator.Classify(trimmedMessage) == BuddySafetyTier.Ordinary &&
                ChildCapabilityIntentDetector.ShouldOfferBreathing(trimmedMessage) &&
                !replyText.Contains("breathing", StringComparison.OrdinalIgnoreCase))
            {
                replyText = $"{replyText} Would you like to try a short breathing exercise together?";
            }
        }

        if (aiMemoryService is not null)
        {
            try
            {
                await aiMemoryService.ExtractAndStoreFromChildTurnAsync(childProfileId, activeConvId, trimmedMessage, recentHistory);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to extract child memory for profile {ChildProfileId}.", childProfileId);
            }
        }

        var buddyMsg = new ChatMessage
        {
            ChildProfileId = childProfileId,
            ConversationId = activeConvId,
            Sender = "buddy",
            Message = replyText,
            CreatedAt = DateTime.UtcNow.AddSeconds(1)
        };
        db.ChatMessages.Add(buddyMsg);
        await db.SaveChangesAsync();

        return new ChatSendMessageResponse
        {
            ConversationId = activeConvId,
            UserMessage = new ChatMessageDto
            {
                Id = userMsg.Id,
                Sender = userMsg.Sender,
                Message = userMsg.Message,
                ConversationId = userMsg.ConversationId,
                CreatedAt = userMsg.CreatedAt
            },
            BuddyReply = new ChatMessageDto
            {
                Id = buddyMsg.Id,
                Sender = buddyMsg.Sender,
                Message = buddyMsg.Message,
                ConversationId = buddyMsg.ConversationId,
                CreatedAt = buddyMsg.CreatedAt
            },
            CapabilityResult = capabilityResult
        };
    }

    public async Task<ChatHistoryResponse> GetHistoryAsync(int childProfileId, string conversationId)
    {
        var messages = await db.ChatMessages
            .Where(m => m.ChildProfileId == childProfileId && m.ConversationId == conversationId)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new ChatMessageDto
            {
                Id = m.Id,
                Sender = m.Sender,
                Message = m.Message,
                ConversationId = m.ConversationId,
                CreatedAt = m.CreatedAt
            })
            .ToListAsync();

        return new ChatHistoryResponse
        {
            ConversationId = conversationId,
            Messages = messages
        };
    }

    public async Task<List<ChatConversationSummaryDto>> GetConversationsAsync(int childProfileId)
    {
        var messages = await db.ChatMessages
            .Where(m => m.ChildProfileId == childProfileId)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync();

        return messages
            .GroupBy(m => m.ConversationId)
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.CreatedAt).ToList();
                var last = ordered.Last();
                var firstChild = ordered.FirstOrDefault(x => x.Sender == "child") ?? ordered.First();
                var preview = firstChild.Message.Length > 60
                    ? firstChild.Message[..57] + "..."
                    : firstChild.Message;

                return new ChatConversationSummaryDto
                {
                    ConversationId = g.Key,
                    LastMessagePreview = preview,
                    MessageCount = ordered.Count,
                    StartedAt = ordered.First().CreatedAt,
                    LastMessageAt = last.CreatedAt
                };
            })
            .OrderByDescending(c => c.LastMessageAt)
            .ToList();
    }
}
