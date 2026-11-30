using System.Collections.Concurrent;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services.Voice;

public interface IVoiceConversationService
{
    Task<VoiceMessageResponse> PersistMessageAsync(
        VoiceSession session,
        VoiceMessageRequest request,
        CancellationToken cancellationToken = default);
}

public class VoiceConversationService(
    ApplicationDbContext db,
    IVoiceSafetyService safetyService,
    IAIMemoryService aiMemoryService) : IVoiceConversationService
{
    private static readonly ConcurrentDictionary<string, VoiceMessageResponse> IdempotencyCache = new();

    public async Task<VoiceMessageResponse> PersistMessageAsync(
        VoiceSession session,
        VoiceMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(request.ClientMessageId))
        {
            var idemKey = $"{session.SessionId}:{request.ClientMessageId.Trim()}";
            if (IdempotencyCache.TryGetValue(idemKey, out var cached))
            {
                return cached;
            }
        }

        var senderNorm = request.Sender.Trim().ToLowerInvariant();
        if (senderNorm is not ("user" or "assistant"))
        {
            throw new ArgumentException("Sender must be 'user' or 'assistant'.");
        }

        if (session.Status != VoiceSessionStatuses.Active)
        {
            throw new InvalidOperationException("Cannot persist messages to an inactive voice session.");
        }

        var convId = string.IsNullOrWhiteSpace(session.ConversationId)
            ? $"voice-{session.SessionId}"
            : session.ConversationId;
        var now = DateTime.UtcNow;
        var cleanMessage = request.Message.Trim();

        string safetyClass;
        if (senderNorm == "user")
        {
            safetyClass = safetyService.ClassifyUserMessage(session.VoiceMode, cleanMessage);
            if (safetyClass == nameof(BuddySafetyTier.ImmediateDanger))
            {
                db.VoiceSessionEvents.Add(new VoiceSessionEvent
                {
                    VoiceSessionId = session.Id,
                    EventType = "safety_event",
                    Metadata = $"mode={session.VoiceMode};tier={safetyClass}",
                    OccurredAt = now
                });
            }
        }
        else
        {
            safetyClass = request.SafetyTier ?? nameof(BuddySafetyTier.Ordinary);
            cleanMessage = safetyService.ValidateAssistantMessage(session.VoiceMode, safetyClass, cleanMessage);
        }

        int messageId;
        if (session.VoiceMode == VoiceModes.ChildBuddy)
        {
            if (!session.ChildProfileId.HasValue)
            {
                throw new InvalidOperationException("ChildProfileId is required for ChildBuddy sessions.");
            }

            var entity = new ChatMessage
            {
                ChildProfileId = session.ChildProfileId.Value,
                ConversationId = convId,
                Sender = senderNorm == "user" ? "child" : "buddy",
                Message = cleanMessage,
                CreatedAt = now
            };
            db.ChatMessages.Add(entity);
            session.TurnCount += 1;
            await db.SaveChangesAsync(cancellationToken);
            messageId = entity.Id;

            if (senderNorm == "user")
            {
                var recent = await db.ChatMessages
                    .AsNoTracking()
                    .Where(m => m.ChildProfileId == session.ChildProfileId.Value && m.ConversationId == convId && m.Id != entity.Id)
                    .OrderByDescending(m => m.CreatedAt)
                    .Take(6)
                    .ToListAsync(cancellationToken);
                recent.Reverse();
                await aiMemoryService.ExtractAndStoreFromChildTurnAsync(
                    session.ChildProfileId.Value, convId, cleanMessage, recent, cancellationToken);
            }
        }
        else
        {
            var entity = new ParentChatMessage
            {
                ParentUserId = session.UserId,
                ConversationId = convId,
                Sender = senderNorm == "user" ? "parent" : "buddy",
                Message = cleanMessage,
                CreatedAt = now
            };
            db.ParentChatMessages.Add(entity);
            session.TurnCount += 1;
            await db.SaveChangesAsync(cancellationToken);
            messageId = entity.Id;

            if (senderNorm == "user")
            {
                var recent = await db.ParentChatMessages
                    .AsNoTracking()
                    .Where(m => m.ParentUserId == session.UserId && m.ConversationId == convId && m.Id != entity.Id)
                    .OrderByDescending(m => m.CreatedAt)
                    .Take(6)
                    .ToListAsync(cancellationToken);
                recent.Reverse();
                await aiMemoryService.ExtractAndStoreFromParentTurnAsync(
                    session.UserId, convId, cleanMessage, recent, cancellationToken);
            }
        }

        var response = new VoiceMessageResponse
        {
            MessageId = messageId,
            SessionId = session.SessionId,
            Sender = senderNorm,
            SafetyClassification = safetyClass,
            CreatedAt = now
        };

        if (!string.IsNullOrWhiteSpace(request.ClientMessageId))
        {
            if (IdempotencyCache.Count > 5000) IdempotencyCache.Clear();
            IdempotencyCache.TryAdd($"{session.SessionId}:{request.ClientMessageId.Trim()}", response);
        }

        return response;
    }
}
