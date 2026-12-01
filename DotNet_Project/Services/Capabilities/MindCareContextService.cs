using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services.Capabilities;

public interface IMindCareContextService
{
    Task<MindCareResolvedContextDto> ResolveContextAsync(
        string userId,
        string role,
        string? conversationId,
        int? requestedChildId = null,
        string authSource = "asp_net_identity",
        CancellationToken cancellationToken = default);

    Task SaveConversationContextAsync(
        string userId,
        string role,
        string conversationId,
        ConversationContextDto context,
        CancellationToken cancellationToken = default);

    Task ClearConversationContextAsync(
        string userId,
        string? conversationId,
        CancellationToken cancellationToken = default);
}

public sealed class MindCareContextService(ApplicationDbContext db) : IMindCareContextService
{
    private const string ContextWorkflowType = "BuddyConversationContext";
    private static readonly string[] ParentSafeCategories =
        ["weekly_insights", "daily_insights", "latest_reports", "assessment_history", "mood_trends", "child_profile"];
    private static readonly string[] ChildSelfCategories =
        ["journal", "mood", "assessment", "insights", "relaxation", "profile"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<MindCareResolvedContextDto> ResolveContextAsync(
        string userId,
        string role,
        string? conversationId,
        int? requestedChildId = null,
        string authSource = "asp_net_identity",
        CancellationToken cancellationToken = default)
    {
        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.FullName })
            .FirstOrDefaultAsync(cancellationToken);

        List<LinkedChildContextDto> linkedChildren;
        List<int> authorizedIds;
        int? activeChildId = null;

        if (string.Equals(role, "Parent", StringComparison.OrdinalIgnoreCase))
        {
            linkedChildren = await db.ChildProfiles
                .AsNoTracking()
                .Where(c => c.ParentUserId == userId)
                .OrderBy(c => c.ChildName)
                .Select(c => new LinkedChildContextDto
                {
                    ChildProfileId = c.Id,
                    ChildName = c.ChildName,
                    AgeGroup = c.GradeOrAgeGroup
                })
                .ToListAsync(cancellationToken);

            authorizedIds = linkedChildren.Select(c => c.ChildProfileId).ToList();
        }
        else
        {
            linkedChildren = await db.ChildProfiles
                .AsNoTracking()
                .Where(c => c.ChildUserId == userId)
                .Select(c => new LinkedChildContextDto
                {
                    ChildProfileId = c.Id,
                    ChildName = c.ChildName,
                    AgeGroup = c.GradeOrAgeGroup
                })
                .ToListAsync(cancellationToken);

            authorizedIds = linkedChildren.Select(c => c.ChildProfileId).ToList();
            activeChildId = authorizedIds.FirstOrDefault();
            if (activeChildId == 0) activeChildId = null;
        }

        ConversationContextDto? convContext = null;
        if (!string.IsNullOrWhiteSpace(conversationId))
        {
            var wfId = BuildContextWorkflowId(userId, conversationId.Trim());
            var saved = await db.WorkflowInstances
                .AsNoTracking()
                .Where(w => w.WorkflowId == wfId &&
                            w.UserId == userId &&
                            w.WorkflowType == ContextWorkflowType &&
                            w.State == WorkflowStates.Running &&
                            w.ExpiresAt > DateTime.UtcNow)
                .FirstOrDefaultAsync(cancellationToken);

            if (saved is not null && !string.IsNullOrWhiteSpace(saved.StepsJson))
            {
                try
                {
                    convContext = JsonSerializer.Deserialize<ConversationContextDto>(saved.StepsJson, JsonOpts);
                }
                catch
                {
                    convContext = null;
                }
            }

            convContext ??= new ConversationContextDto { ConversationId = conversationId.Trim() };
            convContext.ConversationId = conversationId.Trim();

            // Revalidate active child ownership against current authorized list
            if (convContext.ActiveChildProfileId.HasValue && !authorizedIds.Contains(convContext.ActiveChildProfileId.Value))
            {
                convContext.ActiveChildProfileId = null;
                convContext.ActiveChildName = null;
                convContext.LastReport = null;
            }

            // Explicit requested child (e.g., from voice child selector) overrides if owned
            if (requestedChildId.HasValue && authorizedIds.Contains(requestedChildId.Value))
            {
                var matched = linkedChildren.First(c => c.ChildProfileId == requestedChildId.Value);
                convContext.ActiveChildProfileId = matched.ChildProfileId;
                convContext.ActiveChildName = matched.ChildName;
            }

            // Populate active child name if missing
            if (convContext.ActiveChildProfileId.HasValue && string.IsNullOrWhiteSpace(convContext.ActiveChildName))
            {
                convContext.ActiveChildName = linkedChildren
                    .FirstOrDefault(c => c.ChildProfileId == convContext.ActiveChildProfileId.Value)?.ChildName;
            }

            convContext.RecentHistory = await LoadRecentHistoryAsync(userId, role, activeChildId, convContext.ConversationId, cancellationToken);
        }

        var resolvedChildId = string.Equals(role, "Parent", StringComparison.OrdinalIgnoreCase)
            ? (convContext?.ActiveChildProfileId ?? (requestedChildId.HasValue && authorizedIds.Contains(requestedChildId.Value) ? requestedChildId : null))
            : activeChildId;

        return new MindCareResolvedContextDto
        {
            UserId = userId,
            UserRole = role,
            AuthSource = authSource,
            ParentName = user?.FullName,
            ChildProfileId = resolvedChildId,
            AuthorizedChildIds = authorizedIds,
            LinkedChildren = linkedChildren,
            AvailableCategories = string.Equals(role, "Parent", StringComparison.OrdinalIgnoreCase)
                ? [.. ParentSafeCategories]
                : [.. ChildSelfCategories],
            ConversationContext = convContext
        };
    }

    public async Task SaveConversationContextAsync(
        string userId,
        string role,
        string conversationId,
        ConversationContextDto context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(conversationId)) return;

        var trimmedConvId = conversationId.Trim();
        var authorizedIds = string.Equals(role, "Parent", StringComparison.OrdinalIgnoreCase)
            ? await db.ChildProfiles.AsNoTracking().Where(c => c.ParentUserId == userId).Select(c => c.Id).ToListAsync(cancellationToken)
            : await db.ChildProfiles.AsNoTracking().Where(c => c.ChildUserId == userId).Select(c => c.Id).ToListAsync(cancellationToken);

        if (context.ActiveChildProfileId.HasValue && !authorizedIds.Contains(context.ActiveChildProfileId.Value))
        {
            context.ActiveChildProfileId = null;
            context.ActiveChildName = null;
        }

        context.ConversationId = trimmedConvId;
        // Do not duplicate recent_history inside StepsJson; it is always loaded authoritatively from ChatMessages/ParentChatMessages.
        var toStore = new ConversationContextDto
        {
            ConversationId = context.ConversationId,
            ActiveChildProfileId = context.ActiveChildProfileId,
            ActiveChildName = context.ActiveChildName,
            LastCapabilityId = context.LastCapabilityId,
            LastRouteKey = context.LastRouteKey,
            LastReport = context.LastReport,
            PendingClarification = context.PendingClarification,
            PendingApprovalTaskId = context.PendingApprovalTaskId,
            RecentHistory = []
        };

        var json = JsonSerializer.Serialize(toStore, JsonOpts);
        var wfId = BuildContextWorkflowId(userId, trimmedConvId);
        var now = DateTime.UtcNow;

        var existing = await db.WorkflowInstances
            .FirstOrDefaultAsync(w => w.WorkflowId == wfId && w.UserId == userId, cancellationToken);

        if (existing is null)
        {
            db.WorkflowInstances.Add(new WorkflowInstance
            {
                WorkflowId = wfId,
                UserId = userId,
                Role = role,
                BuddyMode = string.Equals(role, "Parent", StringComparison.OrdinalIgnoreCase) ? VoiceModes.ParentBuddy : VoiceModes.ChildBuddy,
                ChildProfileId = toStore.ActiveChildProfileId,
                SessionId = trimmedConvId.Length > 120 ? trimmedConvId[..120] : trimmedConvId,
                WorkflowType = ContextWorkflowType,
                State = WorkflowStates.Running,
                StepsJson = json,
                ExpiresAt = now.AddHours(12),
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        else
        {
            existing.ChildProfileId = toStore.ActiveChildProfileId;
            existing.State = WorkflowStates.Running;
            existing.StepsJson = json;
            existing.ExpiresAt = now.AddHours(12);
            existing.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearConversationContextAsync(
        string userId,
        string? conversationId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;

        var query = db.WorkflowInstances.Where(w =>
            w.UserId == userId &&
            w.WorkflowType == ContextWorkflowType &&
            w.State == WorkflowStates.Running);

        if (!string.IsNullOrWhiteSpace(conversationId))
        {
            var wfId = BuildContextWorkflowId(userId, conversationId.Trim());
            query = query.Where(w => w.WorkflowId == wfId);
        }

        var items = await query.ToListAsync(cancellationToken);
        if (items.Count == 0) return;

        var now = DateTime.UtcNow;
        foreach (var item in items)
        {
            item.State = WorkflowStates.Completed;
            item.UpdatedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<ConversationTurnHistoryDto>> LoadRecentHistoryAsync(
        string userId,
        string role,
        int? childProfileId,
        string conversationId,
        CancellationToken cancellationToken)
    {
        if (string.Equals(role, "Parent", StringComparison.OrdinalIgnoreCase))
        {
            var rows = await db.ParentChatMessages
                .AsNoTracking()
                .Where(m => m.ParentUserId == userId && m.ConversationId == conversationId)
                .OrderByDescending(m => m.CreatedAt)
                .Take(8)
                .Select(m => new ConversationTurnHistoryDto { Sender = m.Sender, Message = m.Message })
                .ToListAsync(cancellationToken);
            rows.Reverse();
            return rows;
        }

        if (childProfileId.HasValue)
        {
            var rows = await db.ChatMessages
                .AsNoTracking()
                .Where(m => m.ChildProfileId == childProfileId.Value && m.ConversationId == conversationId)
                .OrderByDescending(m => m.CreatedAt)
                .Take(8)
                .Select(m => new ConversationTurnHistoryDto { Sender = m.Sender, Message = m.Message })
                .ToListAsync(cancellationToken);
            rows.Reverse();
            return rows;
        }

        return [];
    }

    private static string BuildContextWorkflowId(string userId, string conversationId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}:{conversationId}"));
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"ctx-{hex[..60]}";
    }
}
