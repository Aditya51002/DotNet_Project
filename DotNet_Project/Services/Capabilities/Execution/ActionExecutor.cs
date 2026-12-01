using System.Diagnostics;
using DotNet_Project.DTOs;
using Microsoft.Extensions.Logging;

namespace DotNet_Project.Services.Capabilities.Execution;

public interface ICapabilityHandler
{
    string CapabilityId { get; }

    Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default);
}

public interface IActionExecutor
{
    bool HasHandler(string capabilityId);

    IReadOnlyList<string> FindUnimplementedEnabledCapabilities();

    Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default);
}

public class ActionExecutor : IActionExecutor
{
    private readonly ICapabilityRegistry _registry;
    private readonly ICapabilityParameterValidator _parameterValidator;
    private readonly ICapabilityAuthorizationService _authorizationService;
    private readonly Dictionary<string, ICapabilityHandler> _handlers;
    private readonly CapabilityObservabilityMetrics? _metrics;
    private readonly ILogger<ActionExecutor>? _logger;

    public ActionExecutor(
        ICapabilityRegistry registry,
        ICapabilityParameterValidator parameterValidator,
        ICapabilityAuthorizationService authorizationService,
        IEnumerable<ICapabilityHandler> handlers,
        CapabilityObservabilityMetrics? metrics = null,
        ILogger<ActionExecutor>? logger = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _parameterValidator = parameterValidator ?? throw new ArgumentNullException(nameof(parameterValidator));
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _metrics = metrics;
        _logger = logger;

        _handlers = new Dictionary<string, ICapabilityHandler>(StringComparer.OrdinalIgnoreCase);
        foreach (var handler in handlers ?? throw new ArgumentNullException(nameof(handlers)))
        {
            if (string.IsNullOrWhiteSpace(handler.CapabilityId))
            {
                throw new InvalidOperationException("Capability handler must define a non-empty CapabilityId.");
            }

            if (!_handlers.TryAdd(handler.CapabilityId.Trim(), handler))
            {
                throw new InvalidOperationException(
                    $"Duplicate capability handler registered for '{handler.CapabilityId}'.");
            }
        }
    }

    public bool HasHandler(string capabilityId) =>
        !string.IsNullOrWhiteSpace(capabilityId) && _handlers.ContainsKey(capabilityId.Trim());

    public IReadOnlyList<string> FindUnimplementedEnabledCapabilities() =>
        _registry.GetAll()
            .Where(c => c.IsEnabled && !_handlers.ContainsKey(c.Id))
            .Select(c => c.Id)
            .ToList();

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var correlationId = !string.IsNullOrWhiteSpace(request?.CorrelationId)
            ? request.CorrelationId
            : context?.CorrelationId;

        if (request is null || context is null || string.IsNullOrWhiteSpace(request.CapabilityId))
        {
            return BuildResult(
                request?.CapabilityId ?? string.Empty,
                correlationId,
                CapabilityExecutionStatus.ValidationFailed,
                "I couldn't run that action because the request was incomplete.",
                "INVALID_REQUEST",
                "CapabilityId and execution context are required.");
        }

        var capabilityId = request.CapabilityId.Trim();
        var capability = _registry.Get(capabilityId);
        if (capability is null)
        {
            return BuildResult(
                capabilityId,
                correlationId,
                CapabilityExecutionStatus.Rejected,
                "That action isn't available.",
                "CAPABILITY_NOT_FOUND",
                $"Capability '{capabilityId}' is not registered.");
        }

        if (!capability.IsEnabled)
        {
            return BuildResult(
                capability.Id,
                correlationId,
                CapabilityExecutionStatus.Rejected,
                "That action is currently turned off.",
                "CAPABILITY_DISABLED",
                $"Capability '{capability.Id}' is disabled.");
        }

        var validation = _parameterValidator.Validate(capability, request.Parameters);
        if (!validation.IsValid)
        {
            return BuildResult(
                capability.Id,
                correlationId,
                CapabilityExecutionStatus.ValidationFailed,
                "Some details for that action weren't quite right.",
                "VALIDATION_FAILED",
                string.Join(" ", validation.Errors));
        }

        var authorization = await _authorizationService.AuthorizeAsync(context, capability, cancellationToken);
        if (!authorization.IsAuthorized)
        {
            return BuildResult(
                capability.Id,
                correlationId,
                CapabilityExecutionStatus.Rejected,
                "You don't have permission to run that action here.",
                authorization.ErrorCode ?? "AUTHORIZATION_DENIED",
                authorization.Reason ?? $"Not authorized to execute '{capability.Id}'.");
        }

        var confirmed = request.ConfirmedByUser || context.ConfirmedByUser;
        if (capability.RequiresConfirmation && !confirmed)
        {
            return new CapabilityExecutionResult
            {
                CapabilityId = capability.Id,
                CorrelationId = correlationId ?? string.Empty,
                Status = CapabilityExecutionStatus.NeedsConfirmation,
                SpokenSummary = $"Please confirm before I {capability.Name.ToLowerInvariant()}.",
                Data = new Dictionary<string, object?>
                {
                    ["requiresConfirmation"] = true,
                    ["capabilityId"] = capability.Id
                },
                Error = new CapabilityExecutionError
                {
                    Code = "CONFIRMATION_REQUIRED",
                    Message = $"Capability '{capability.Id}' requires explicit user confirmation."
                }
            };
        }

        if (!_handlers.TryGetValue(capability.Id, out var handler))
        {
            return BuildResult(
                capability.Id,
                correlationId,
                CapabilityExecutionStatus.Failed,
                "That action isn't ready yet.",
                "HANDLER_NOT_FOUND",
                $"No handler is registered for capability '{capability.Id}'.");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await handler.ExecuteAsync(request, context, cancellationToken);
            sw.Stop();
            var succeeded = result.Status is CapabilityExecutionStatus.Completed or CapabilityExecutionStatus.NeedsConfirmation;
            _metrics?.RecordCapabilityExecution(succeeded, sw.ElapsedMilliseconds);
            _logger?.LogInformation(
                "Capability executed: CapabilityId={CapabilityId} Status={Status} DurationMs={DurationMs} CorrelationId={CorrelationId}",
                capability.Id, result.Status, sw.ElapsedMilliseconds, correlationId ?? result.CorrelationId);
            return new CapabilityExecutionResult
            {
                CapabilityId = capability.Id,
                CorrelationId = correlationId ?? result.CorrelationId,
                Status = result.Status,
                SpokenSummary = result.SpokenSummary,
                Data = result.Data,
                Error = result.Error
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            sw.Stop();
            _metrics?.RecordCapabilityExecution(false, sw.ElapsedMilliseconds);
            _logger?.LogWarning(
                "Capability execution failed: CapabilityId={CapabilityId} DurationMs={DurationMs} CorrelationId={CorrelationId}",
                capability.Id, sw.ElapsedMilliseconds, correlationId);
            return BuildResult(
                capability.Id,
                correlationId,
                CapabilityExecutionStatus.Failed,
                "Something went wrong while running that action.",
                "EXECUTION_ERROR",
                "An unexpected error occurred while executing the capability.");
        }
    }

    private static CapabilityExecutionResult BuildResult(
        string capabilityId,
        string? correlationId,
        CapabilityExecutionStatus status,
        string spokenSummary,
        string errorCode,
        string errorMessage) => new()
    {
        CapabilityId = capabilityId,
        CorrelationId = correlationId ?? string.Empty,
        Status = status,
        SpokenSummary = spokenSummary,
        Error = new CapabilityExecutionError
        {
            Code = errorCode,
            Message = errorMessage
        }
    };
}
