using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services.Capabilities.Execution;

public interface IWorkerActionCoordinator
{
    Task<WorkerActionExecutionResponse> ExecuteAsync(
        WorkerActionExecuteRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default);

    Task<WorkerActionConfirmResponse> ConfirmAsync(
        WorkerActionConfirmRequest request,
        string authenticatedUserId,
        CancellationToken cancellationToken = default);
}

public sealed class WorkerActionCoordinator(
    ApplicationDbContext db,
    ICapabilityRegistry registry,
    ICapabilityParameterValidator parameterValidator,
    ICapabilityAuthorizationService authorizationService,
    IActionExecutor actionExecutor,
    ILogger<WorkerActionCoordinator> logger) : IWorkerActionCoordinator
{
    private static readonly TimeSpan ConfirmationTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ExecutionRetention = TimeSpan.FromHours(24);

    public async Task<WorkerActionExecutionResponse> ExecuteAsync(
        WorkerActionExecuteRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var executionId = $"exec-{Guid.NewGuid():N}"[..17];
        var taskId = request.TaskId?.Trim() ?? string.Empty;
        var stepId = request.StepId?.Trim() ?? string.Empty;
        var capabilityId = request.CapabilityId?.Trim() ?? string.Empty;
        var idempotencyKey = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? request.IdempotencyKey.Trim()
            : (!string.IsNullOrWhiteSpace(taskId) && !string.IsNullOrWhiteSpace(stepId) ? $"{taskId}:{stepId}" : string.Empty);

        if (string.IsNullOrWhiteSpace(capabilityId) || string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Reject(executionId, taskId, stepId, capabilityId, "INVALID_REQUEST", "validation_error",
                "CapabilityId and IdempotencyKey (or TaskId + StepId) are required.");
        }

        // 1. Registry + handler availability check
        var capability = registry.Get(capabilityId);
        if (capability is null)
        {
            return Reject(executionId, taskId, stepId, capabilityId, "CAPABILITY_NOT_FOUND", "capability_unavailable",
                "That action is not available.");
        }

        if (!capability.IsEnabled)
        {
            return Reject(executionId, taskId, stepId, capability.Id, "CAPABILITY_DISABLED", "capability_unavailable",
                "That action is currently turned off.");
        }

        if (!actionExecutor.HasHandler(capability.Id))
        {
            return Reject(executionId, taskId, stepId, capability.Id, "CAPABILITY_NOT_IMPLEMENTED", "capability_unavailable",
                "That action is not supported for execution yet.");
        }

        // 2. Server-side authorization BEFORE idempotency or confirmation
        var auth = await authorizationService.AuthorizeAsync(context, capability, cancellationToken);
        if (!auth.IsAuthorized)
        {
            return Reject(executionId, taskId, stepId, capability.Id,
                auth.ErrorCode ?? "AUTHORIZATION_DENIED", "authorization_failure",
                "You do not have permission to perform that action.");
        }

        var inputElement = request.Input ?? default;

        // 3. Input schema validation
        var validation = parameterValidator.Validate(capability, inputElement);
        if (!validation.IsValid)
        {
            return Reject(executionId, taskId, stepId, capability.Id, "VALIDATION_FAILED", "validation_error",
                string.Join(" ", validation.Errors));
        }

        var inputHash = ComputeInputHash(inputElement, context.ChildProfileId);
        var now = DateTime.UtcNow;

        // 4. Idempotency check (scoped strictly to authenticated UserId)
        var existing = await db.WorkerActionExecutions
            .FirstOrDefaultAsync(x => x.UserId == context.UserId && x.IdempotencyKey == idempotencyKey, cancellationToken);

        if (existing is not null)
        {
            if (!string.Equals(existing.CapabilityId, capability.Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(existing.InputHash, inputHash, StringComparison.Ordinal))
            {
                return Reject(executionId, taskId, stepId, capability.Id, "IDEMPOTENCY_CONFLICT", "validation_error",
                    "Idempotency key cannot be reused with a different capability or input.");
            }

            if (existing.Status == "Succeeded" && existing.ExpiresAt > now && !string.IsNullOrWhiteSpace(existing.ResultJson))
            {
                var cached = JsonSerializer.Deserialize<WorkerActionExecutionResponse>(existing.ResultJson);
                if (cached is not null)
                {
                    return new WorkerActionExecutionResponse
                    {
                        ExecutionId = cached.ExecutionId,
                        TaskId = cached.TaskId,
                        StepId = cached.StepId,
                        CapabilityId = cached.CapabilityId,
                        Status = WorkerActionStatus.AlreadyExecuted,
                        Executed = false,
                        AlreadyExecuted = true,
                        Data = cached.Data,
                        Summary = cached.Summary,
                        Timestamp = cached.Timestamp
                    };
                }
            }

            var staleLeaseCutoff = now.AddMinutes(-2);
            if (existing.Status == "InProgress" && existing.UpdatedAt >= staleLeaseCutoff)
            {
                return Reject(executionId, taskId, stepId, capability.Id, "DUPLICATE_EXECUTION", "duplicate_execution",
                    "This action is already in progress.");
            }
        }

        // 5. Server-authoritative confirmation check
        var serverConfirmed = !capability.RequiresConfirmation;
        if (capability.RequiresConfirmation)
        {
            if (string.IsNullOrWhiteSpace(request.ConfirmationToken))
            {
                var pending = await CreatePendingConfirmationAsync(context.UserId, capability.Id, taskId, stepId, inputHash, now, cancellationToken);
                return new WorkerActionExecutionResponse
                {
                    ExecutionId = executionId,
                    TaskId = taskId,
                    StepId = stepId,
                    CapabilityId = capability.Id,
                    Status = WorkerActionStatus.AwaitingConfirmation,
                    Executed = false,
                    AlreadyExecuted = false,
                    Summary = $"Please confirm before I {capability.Name.ToLowerInvariant()}.",
                    ErrorCode = "CONFIRMATION_REQUIRED",
                    ErrorCategory = "approval_required",
                    ConfirmationToken = pending.ConfirmationToken,
                    ConfirmationExpiresAt = pending.ExpiresAt,
                    Data = new Dictionary<string, object?>
                    {
                        ["requiresConfirmation"] = true,
                        ["confirmationToken"] = pending.ConfirmationToken,
                        ["expiresAt"] = pending.ExpiresAt
                    },
                    Timestamp = now
                };
            }

            var token = request.ConfirmationToken.Trim();
            var consumedRows = await db.WorkerActionConfirmations
                .Where(c =>
                    c.ConfirmationToken == token &&
                    c.UserId == context.UserId &&
                    c.CapabilityId == capability.Id &&
                    c.TaskId == taskId &&
                    c.StepId == stepId &&
                    c.InputHash == inputHash &&
                    c.Status == "Approved" &&
                    c.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Status, "Consumed")
                    .SetProperty(c => c.ConsumedAt, now), cancellationToken);

            if (consumedRows == 0)
            {
                return Reject(executionId, taskId, stepId, capability.Id, "CONFIRMATION_INVALID", "authorization_failure",
                    "Confirmation token is missing, expired, already used, or does not match this exact operation.");
            }

            serverConfirmed = true;
        }

        // 6. Claim idempotency slot atomically before invoking handler
        WorkerActionExecution executionRecord;
        var staleCutoff = now.AddMinutes(-2);
        if (existing is not null &&
            (existing.Status == "Failed" ||
             existing.ExpiresAt <= now ||
             (existing.Status == "InProgress" && existing.UpdatedAt < staleCutoff)))
        {
            var claimed = await db.WorkerActionExecutions
                .Where(x => x.Id == existing.Id &&
                            (x.Status == "Failed" ||
                             x.ExpiresAt <= now ||
                             (x.Status == "InProgress" && x.UpdatedAt < staleCutoff)))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, "InProgress")
                    .SetProperty(x => x.ExecutionId, executionId)
                    .SetProperty(x => x.UpdatedAt, now)
                    .SetProperty(x => x.ExpiresAt, now.Add(ExecutionRetention)), cancellationToken);

            if (claimed == 0)
            {
                return Reject(executionId, taskId, stepId, capability.Id, "DUPLICATE_EXECUTION", "duplicate_execution",
                    "Concurrent execution already claimed this idempotency key.");
            }

            await db.Entry(existing).ReloadAsync(cancellationToken);
            executionRecord = existing;
        }
        else
        {
            executionRecord = new WorkerActionExecution
            {
                ExecutionId = executionId,
                UserId = context.UserId,
                IdempotencyKey = idempotencyKey,
                TaskId = taskId,
                StepId = stepId,
                CapabilityId = capability.Id,
                InputHash = inputHash,
                Status = "InProgress",
                CreatedAt = now,
                UpdatedAt = now,
                ExpiresAt = now.Add(ExecutionRetention)
            };
            db.WorkerActionExecutions.Add(executionRecord);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                db.Entry(executionRecord).State = EntityState.Detached;
                return Reject(executionId, taskId, stepId, capability.Id, "DUPLICATE_EXECUTION", "duplicate_execution",
                    "A concurrent request with this idempotency key was already received.");
            }
        }

        // 7. Execute via ActionExecutor with server-verified confirmation
        var execRequest = new CapabilityExecutionRequest
        {
            CapabilityId = capability.Id,
            Parameters = inputElement,
            SessionId = request.SessionId,
            CorrelationId = request.CorrelationId ?? taskId,
            ConfirmedByUser = serverConfirmed,
            ChildProfileId = context.ChildProfileId
        };
        var verifiedContext = new CapabilityExecutionContext
        {
            UserId = context.UserId,
            Role = context.Role,
            BuddyMode = context.BuddyMode,
            ChildProfileId = context.ChildProfileId,
            SessionId = context.SessionId,
            CorrelationId = execRequest.CorrelationId,
            ConfirmedByUser = serverConfirmed
        };

        var result = await actionExecutor.ExecuteAsync(execRequest, verifiedContext, cancellationToken);
        var response = MapResult(executionId, taskId, stepId, result);

        // 8. Persist final outcome
        executionRecord.Status = response.Status == WorkerActionStatus.Succeeded ? "Succeeded" : "Failed";
        executionRecord.ErrorCategory = response.ErrorCategory;
        executionRecord.ResultJson = JsonSerializer.Serialize(response);
        executionRecord.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "WorkerActionExecuted ExecutionId={ExecutionId} CapabilityId={CapabilityId} Status={Status}",
            executionId, capability.Id, response.Status);

        return response;
    }

    public async Task<WorkerActionConfirmResponse> ConfirmAsync(
        WorkerActionConfirmRequest request,
        string authenticatedUserId,
        CancellationToken cancellationToken = default)
    {
        var token = request.ConfirmationToken?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(authenticatedUserId))
        {
            return new WorkerActionConfirmResponse { ConfirmationToken = token, Status = "NotFound", Approved = false };
        }

        var record = await db.WorkerActionConfirmations
            .FirstOrDefaultAsync(c => c.ConfirmationToken == token && c.UserId == authenticatedUserId, cancellationToken);

        if (record is null)
        {
            return new WorkerActionConfirmResponse { ConfirmationToken = token, Status = "NotFound", Approved = false };
        }

        var now = DateTime.UtcNow;
        if (record.ExpiresAt <= now && record.Status == "Pending")
        {
            record.Status = "Expired";
            await db.SaveChangesAsync(cancellationToken);
            return new WorkerActionConfirmResponse
            {
                ConfirmationToken = token,
                CapabilityId = record.CapabilityId,
                TaskId = record.TaskId,
                StepId = record.StepId,
                Status = "Expired",
                Approved = false,
                ExpiresAt = record.ExpiresAt
            };
        }

        if (record.Status != "Pending")
        {
            return new WorkerActionConfirmResponse
            {
                ConfirmationToken = token,
                CapabilityId = record.CapabilityId,
                TaskId = record.TaskId,
                StepId = record.StepId,
                Status = record.Status == "Consumed" ? "AlreadyUsed" : record.Status,
                Approved = false,
                ExpiresAt = record.ExpiresAt
            };
        }

        record.Status = request.Approved ? "Approved" : "Rejected";
        if (request.Approved) record.ApprovedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        return new WorkerActionConfirmResponse
        {
            ConfirmationToken = token,
            CapabilityId = record.CapabilityId,
            TaskId = record.TaskId,
            StepId = record.StepId,
            Status = record.Status,
            Approved = request.Approved,
            ExpiresAt = record.ExpiresAt
        };
    }

    private async Task<WorkerActionConfirmation> CreatePendingConfirmationAsync(
        string userId,
        string capabilityId,
        string taskId,
        string stepId,
        string inputHash,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var tokenBytes = RandomNumberGenerator.GetBytes(24);
        var token = Convert.ToHexString(tokenBytes).ToLowerInvariant();
        var record = new WorkerActionConfirmation
        {
            ConfirmationToken = token,
            UserId = userId,
            CapabilityId = capabilityId,
            TaskId = taskId,
            StepId = stepId,
            InputHash = inputHash,
            Status = "Pending",
            CreatedAt = now,
            ExpiresAt = now.Add(ConfirmationTtl)
        };
        db.WorkerActionConfirmations.Add(record);
        await db.SaveChangesAsync(cancellationToken);
        return record;
    }

    private static WorkerActionExecutionResponse MapResult(
        string executionId,
        string taskId,
        string stepId,
        CapabilityExecutionResult result)
    {
        var status = result.Status switch
        {
            CapabilityExecutionStatus.Completed => WorkerActionStatus.Succeeded,
            CapabilityExecutionStatus.NeedsConfirmation => WorkerActionStatus.AwaitingConfirmation,
            CapabilityExecutionStatus.Rejected or CapabilityExecutionStatus.ValidationFailed => WorkerActionStatus.Rejected,
            _ => WorkerActionStatus.Failed
        };

        var errorCategory = result.Status switch
        {
            CapabilityExecutionStatus.Completed => null,
            CapabilityExecutionStatus.NeedsConfirmation => "approval_required",
            CapabilityExecutionStatus.ValidationFailed => "validation_error",
            CapabilityExecutionStatus.Rejected when result.Error?.Code is "CAPABILITY_NOT_FOUND" or "CAPABILITY_DISABLED" or "CAPABILITY_NOT_IMPLEMENTED" => "capability_unavailable",
            CapabilityExecutionStatus.Rejected when result.Error?.Code is "ROLE_DENIED" or "MODE_DENIED" or "OWNERSHIP_DENIED" or "OWNERSHIP_REQUIRED" => "authorization_failure",
            CapabilityExecutionStatus.Rejected => "capability_execution_failure",
            _ => "capability_execution_failure"
        };

        return new WorkerActionExecutionResponse
        {
            ExecutionId = executionId,
            TaskId = taskId,
            StepId = stepId,
            CapabilityId = result.CapabilityId,
            Status = status,
            Executed = status == WorkerActionStatus.Succeeded,
            AlreadyExecuted = false,
            Data = result.Data,
            Summary = result.SpokenSummary,
            ErrorCode = result.Error?.Code,
            ErrorCategory = errorCategory,
            Timestamp = DateTime.UtcNow
        };
    }

    private static WorkerActionExecutionResponse Reject(
        string executionId,
        string taskId,
        string stepId,
        string capabilityId,
        string errorCode,
        string errorCategory,
        string summary) => new()
        {
            ExecutionId = executionId,
            TaskId = taskId,
            StepId = stepId,
            CapabilityId = capabilityId,
            Status = WorkerActionStatus.Rejected,
            Executed = false,
            AlreadyExecuted = false,
            Summary = summary,
            ErrorCode = errorCode,
            ErrorCategory = errorCategory,
            Timestamp = DateTime.UtcNow
        };

    public static string ComputeInputHash(JsonElement input, int? childProfileId)
    {
        var canonical = Canonicalize(input);
        var payload = $"{childProfileId?.ToString() ?? "none"}|{canonical}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string Canonicalize(JsonElement el)
    {
        return el.ValueKind switch
        {
            JsonValueKind.Object => "{" + string.Join(",",
                el.EnumerateObject()
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(p => $"{JsonSerializer.Serialize(p.Name.ToLowerInvariant())}:{Canonicalize(p.Value)}")) + "}",
            JsonValueKind.Array => "[" + string.Join(",", el.EnumerateArray().Select(Canonicalize)) + "]",
            JsonValueKind.Undefined or JsonValueKind.Null => "null",
            _ => el.GetRawText()
        };
    }
}
