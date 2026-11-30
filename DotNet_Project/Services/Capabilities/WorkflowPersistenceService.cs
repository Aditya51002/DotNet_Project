using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNet_Project.Services.Capabilities;

public sealed class CapabilityObservabilityMetrics
{
    private long _workflowsCreated;
    private long _workflowsCompleted;
    private long _workflowsFailed;
    private long _workflowsCancelled;
    private long _capabilityExecutions;
    private long _capabilityFailures;
    private long _totalExecutionDurationMs;

    public void RecordWorkflowState(string previousState, string newState, bool isNew)
    {
        if (isNew) Interlocked.Increment(ref _workflowsCreated);
        if (string.Equals(previousState, newState, StringComparison.OrdinalIgnoreCase)) return;

        if (string.Equals(newState, WorkflowStates.Completed, StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _workflowsCompleted);
        else if (string.Equals(newState, WorkflowStates.Failed, StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _workflowsFailed);
        else if (string.Equals(newState, WorkflowStates.Cancelled, StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _workflowsCancelled);
    }

    public void RecordCapabilityExecution(bool succeeded, long durationMs)
    {
        Interlocked.Increment(ref _capabilityExecutions);
        Interlocked.Add(ref _totalExecutionDurationMs, Math.Max(0, durationMs));
        if (!succeeded) Interlocked.Increment(ref _capabilityFailures);
    }

    public CapabilityObservabilitySnapshot Snapshot() => new()
    {
        WorkflowsCreated = Interlocked.Read(ref _workflowsCreated),
        WorkflowsCompleted = Interlocked.Read(ref _workflowsCompleted),
        WorkflowsFailed = Interlocked.Read(ref _workflowsFailed),
        WorkflowsCancelled = Interlocked.Read(ref _workflowsCancelled),
        CapabilityExecutions = Interlocked.Read(ref _capabilityExecutions),
        CapabilityFailures = Interlocked.Read(ref _capabilityFailures),
        TotalExecutionDurationMs = Interlocked.Read(ref _totalExecutionDurationMs)
    };
}

public interface IWorkflowPersistenceService
{
    Task<(WorkflowStateDto? Workflow, string? Error)> UpsertAsync(
        WorkflowUpsertRequest request,
        string userId,
        string role,
        string buddyMode,
        CancellationToken cancellationToken = default);

    Task<WorkflowStateDto?> GetAsync(
        string workflowId,
        string userId,
        CancellationToken cancellationToken = default);

    Task<List<WorkflowStateDto>> GetRecoverableForSessionAsync(
        string sessionId,
        string userId,
        CancellationToken cancellationToken = default);
}

public class WorkflowPersistenceService(
    ApplicationDbContext db,
    CapabilityObservabilityMetrics metrics,
    ILogger<WorkflowPersistenceService>? logger = null) : IWorkflowPersistenceService
{
    public const int MaxActiveWorkflowsPerUser = 3;
    public const int MaxPendingWorkflowsPerSession = 2;

    public async Task<(WorkflowStateDto? Workflow, string? Error)> UpsertAsync(
        WorkflowUpsertRequest request,
        string userId,
        string role,
        string buddyMode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.WorkflowId) ||
            string.IsNullOrWhiteSpace(request.SessionId) ||
            string.IsNullOrWhiteSpace(request.WorkflowType) ||
            string.IsNullOrWhiteSpace(userId))
        {
            return (null, "WorkflowId, SessionId, WorkflowType, and authenticated UserId are required.");
        }

        var now = DateTime.UtcNow;
        var existing = await db.WorkflowInstances
            .FirstOrDefaultAsync(w => w.WorkflowId == request.WorkflowId.Trim(), cancellationToken);

        if (existing is not null)
        {
            if (!string.Equals(existing.UserId, userId, StringComparison.Ordinal))
            {
                return (null, "Access denied to workflow instance.");
            }

            var prev = existing.State;
            existing.State = request.State;
            existing.CurrentStepIndex = request.CurrentStepIndex;
            existing.StepsJson = string.IsNullOrWhiteSpace(request.StepsJson) ? "[]" : request.StepsJson;
            existing.CorrelationId = request.CorrelationId;
            existing.ExpiresAt = request.ExpiresAt ?? existing.ExpiresAt;
            existing.UpdatedAt = now;

            await db.SaveChangesAsync(cancellationToken);
            metrics.RecordWorkflowState(prev, existing.State, isNew: false);
            logger?.LogInformation(
                "Workflow updated: WorkflowId={WorkflowId} WorkflowType={WorkflowType} State={State} StepIndex={StepIndex} CorrelationId={CorrelationId}",
                existing.WorkflowId, existing.WorkflowType, existing.State, existing.CurrentStepIndex, existing.CorrelationId);
            return (ToDto(existing), null);
        }

        var activeForUser = await db.WorkflowInstances
            .CountAsync(w => w.UserId == userId &&
                             w.ExpiresAt > now &&
                             WorkflowStates.ActiveStates.Contains(w.State), cancellationToken);
        if (activeForUser >= MaxActiveWorkflowsPerUser)
        {
            return (null, $"Maximum concurrent active workflows ({MaxActiveWorkflowsPerUser}) reached for user.");
        }

        if (WorkflowStates.PendingStates.Contains(request.State))
        {
            var pendingForSession = await db.WorkflowInstances
                .CountAsync(w => w.SessionId == request.SessionId &&
                                 w.UserId == userId &&
                                 w.ExpiresAt > now &&
                                 WorkflowStates.PendingStates.Contains(w.State), cancellationToken);
            if (pendingForSession >= MaxPendingWorkflowsPerSession)
            {
                return (null, $"Maximum pending workflows ({MaxPendingWorkflowsPerSession}) reached for session.");
            }
        }

        var entity = new WorkflowInstance
        {
            WorkflowId = request.WorkflowId.Trim(),
            UserId = userId,
            Role = role,
            BuddyMode = buddyMode,
            ChildProfileId = request.ChildProfileId,
            SessionId = request.SessionId.Trim(),
            WorkflowType = request.WorkflowType.Trim(),
            State = request.State,
            CurrentStepIndex = request.CurrentStepIndex,
            StepsJson = string.IsNullOrWhiteSpace(request.StepsJson) ? "[]" : request.StepsJson,
            CorrelationId = request.CorrelationId,
            ExpiresAt = request.ExpiresAt ?? now.AddMinutes(30),
            CreatedAt = now,
            UpdatedAt = now
        };

        db.WorkflowInstances.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        metrics.RecordWorkflowState(string.Empty, entity.State, isNew: true);
        logger?.LogInformation(
            "Workflow created: WorkflowId={WorkflowId} WorkflowType={WorkflowType} State={State} CorrelationId={CorrelationId}",
            entity.WorkflowId, entity.WorkflowType, entity.State, entity.CorrelationId);

        return (ToDto(entity), null);
    }

    public async Task<WorkflowStateDto?> GetAsync(
        string workflowId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workflowId) || string.IsNullOrWhiteSpace(userId)) return null;

        var entity = await db.WorkflowInstances
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.WorkflowId == workflowId.Trim() && w.UserId == userId, cancellationToken);

        return entity is null ? null : ToDto(entity);
    }

    public async Task<List<WorkflowStateDto>> GetRecoverableForSessionAsync(
        string sessionId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(userId)) return [];

        var now = DateTime.UtcNow;
        var items = await db.WorkflowInstances
            .AsNoTracking()
            .Where(w => w.SessionId == sessionId.Trim() &&
                        w.UserId == userId &&
                        w.ExpiresAt > now &&
                        (w.State == WorkflowStates.Paused ||
                         w.State == WorkflowStates.WaitingForInput ||
                         w.State == WorkflowStates.WaitingForConfirmation ||
                         w.State == WorkflowStates.Running))
            .OrderByDescending(w => w.UpdatedAt)
            .Take(MaxPendingWorkflowsPerSession)
            .ToListAsync(cancellationToken);

        return items.Select(ToDto).ToList();
    }

    private static WorkflowStateDto ToDto(WorkflowInstance w) => new()
    {
        WorkflowId = w.WorkflowId,
        UserId = w.UserId,
        Role = w.Role,
        BuddyMode = w.BuddyMode,
        ChildProfileId = w.ChildProfileId,
        SessionId = w.SessionId,
        WorkflowType = w.WorkflowType,
        State = w.State,
        CurrentStepIndex = w.CurrentStepIndex,
        StepsJson = w.StepsJson,
        CorrelationId = w.CorrelationId,
        ExpiresAt = w.ExpiresAt,
        CreatedAt = w.CreatedAt,
        UpdatedAt = w.UpdatedAt
    };
}
