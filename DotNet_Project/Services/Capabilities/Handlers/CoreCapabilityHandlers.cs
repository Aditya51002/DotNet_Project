using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Services.Capabilities.Execution;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services.Capabilities.Handlers;

internal static class CapabilityHandlerHelpers
{
    public static string? GetString(JsonElement parameters, string propertyName)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return null;

        foreach (var prop in parameters.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString()?.Trim();
            }
        }

        return null;
    }

    public static int? GetInt(JsonElement parameters, string propertyName)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return null;

        foreach (var prop in parameters.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Number &&
                prop.Value.TryGetInt32(out var value))
            {
                return value;
            }
        }

        return null;
    }

    public static async Task<int?> ResolveChildProfileIdAsync(
        ApplicationDbContext db,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.ChildProfileId.HasValue)
        {
            return context.ChildProfileId.Value;
        }

        if (string.IsNullOrWhiteSpace(context.UserId))
        {
            return null;
        }

        return await db.ChildProfiles
            .AsNoTracking()
            .Where(c => c.ChildUserId == context.UserId)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public static CapabilityExecutionResult ChildNotFound(string capabilityId, string? correlationId) => new()
    {
        CapabilityId = capabilityId,
        CorrelationId = correlationId,
        Status = CapabilityExecutionStatus.Rejected,
        SpokenSummary = "I couldn't find your child profile for that action.",
        Error = new CapabilityExecutionError
        {
            Code = "CHILD_PROFILE_NOT_FOUND",
            Message = "No child profile is associated with the execution context."
        }
    };
}

public sealed class BreathingStartHandler : ICapabilityHandler
{
    public string CapabilityId => "breathing.start";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var rawStyle = CapabilityHandlerHelpers.GetString(request.Parameters, "style");
        var style = string.Equals(rawStyle, "Box", StringComparison.OrdinalIgnoreCase) ? "Box" : "Gentle";
        var durationMinutes = CapabilityHandlerHelpers.GetInt(request.Parameters, "durationMinutes") ?? 3;

        var steps = style == "Box"
            ? new[] { "Breathe in slowly for 4 seconds.", "Hold gently for 4 seconds.", "Breathe out for 4 seconds.", "Rest for 4 seconds." }
            : new[] { "Breathe in softly for 4 seconds.", "Breathe out slowly for 6 seconds." };

        return Task.FromResult(new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"Let's start a {durationMinutes}-minute {style.ToLowerInvariant()} breathing exercise. Follow along at your own pace.",
            Data = new Dictionary<string, object?>
            {
                ["started"] = true,
                ["completed"] = false,
                ["style"] = style,
                ["durationMinutes"] = durationMinutes,
                ["steps"] = steps
            }
        });
    }
}

public sealed class GameStartHandler : ICapabilityHandler
{
    public string CapabilityId => "game.start";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var gameType = CapabilityHandlerHelpers.GetString(request.Parameters, "gameType");

        if (string.Equals(gameType, "Grounding", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId,
                Status = CapabilityExecutionStatus.Completed,
                SpokenSummary = "Let's try the 5-4-3-2-1 grounding activity together. Look around and name five things you can see.",
                Data = new Dictionary<string, object?>
                {
                    ["started"] = true,
                    ["completed"] = false,
                    ["gameType"] = "Grounding",
                    ["prompts"] = new[]
                    {
                        "Name 5 things you can see.",
                        "Notice 4 things you can feel.",
                        "Listen for 3 sounds you can hear.",
                        "Notice 2 things you can smell.",
                        "Think of 1 thing you appreciate right now."
                    }
                }
            });
        }

        if (string.Equals(gameType, "Affirmations", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId,
                Status = CapabilityExecutionStatus.Completed,
                SpokenSummary = "Let's start a calm affirmations moment. Repeat whichever sentence feels helpful to you.",
                Data = new Dictionary<string, object?>
                {
                    ["started"] = true,
                    ["completed"] = false,
                    ["gameType"] = "Affirmations",
                    ["prompts"] = new[]
                    {
                        "I can take things one small step at a time.",
                        "My feelings are okay, and I can ask for help when I need it.",
                        "I am safe right now."
                    }
                }
            });
        }

        return Task.FromResult(new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId,
            Status = CapabilityExecutionStatus.ValidationFailed,
            SpokenSummary = "I can only start the Grounding or Affirmations activity.",
            Error = new CapabilityExecutionError
            {
                Code = "UNSUPPORTED_GAME_TYPE",
                Message = "Supported gameType values are 'Grounding' and 'Affirmations'."
            }
        });
    }
}

public sealed class JournalDraftHandler : ICapabilityHandler
{
    public string CapabilityId => "journal.draft";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var topic = CapabilityHandlerHelpers.GetString(request.Parameters, "topic");
        var emotion = CapabilityHandlerHelpers.GetString(request.Parameters, "emotion");

        var topicHint = string.IsNullOrWhiteSpace(topic)
            ? "your day"
            : topic;

        var emotionNote = string.IsNullOrWhiteSpace(emotion)
            ? "Take your time—only share what feels comfortable."
            : $"It sounds like you're feeling {emotion.ToLowerInvariant()}. Only share what feels comfortable.";

        return Task.FromResult(new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"Here is a private journal draft about {topicHint}. Nothing is saved unless you choose to submit it.",
            Data = new Dictionary<string, object?>
            {
                ["persisted"] = false,
                ["requiresConfirmationToSave"] = true,
                ["prompts"] = new Dictionary<string, string>
                {
                    ["bestPart"] = $"What was one okay or good moment around {topicHint}?",
                    ["difficultPart"] = $"Was anything tricky or heavy about {topicHint}?",
                    ["dayDescription"] = emotionNote
                }
            }
        });
    }
}

public sealed class JournalSubmitHandler(
    IJournalService journalService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "journal.submit";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var submitRequest = new JournalSubmitRequest
        {
            BestPart = CapabilityHandlerHelpers.GetString(request.Parameters, "bestPart") ?? string.Empty,
            DifficultPart = CapabilityHandlerHelpers.GetString(request.Parameters, "difficultPart") ?? string.Empty,
            DayDescription = CapabilityHandlerHelpers.GetString(request.Parameters, "dayDescription") ?? string.Empty,
            HelpRequired = CapabilityHandlerHelpers.GetString(request.Parameters, "helpRequired"),
            Emotion = CapabilityHandlerHelpers.GetString(request.Parameters, "emotion")
        };

        var (response, conflictError, validationError) =
            await journalService.SubmitAsync(childProfileId.Value, submitRequest);

        if (!string.IsNullOrWhiteSpace(validationError))
        {
            return new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId,
                Status = CapabilityExecutionStatus.ValidationFailed,
                SpokenSummary = validationError,
                Error = new CapabilityExecutionError
                {
                    Code = "JOURNAL_VALIDATION_FAILED",
                    Message = validationError
                }
            };
        }

        if (!string.IsNullOrWhiteSpace(conflictError))
        {
            return new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId,
                Status = CapabilityExecutionStatus.Rejected,
                SpokenSummary = "You already saved a journal entry for today.",
                Error = new CapabilityExecutionError
                {
                    Code = "JOURNAL_ALREADY_EXISTS",
                    Message = conflictError
                }
            };
        }

        if (response is null)
        {
            return new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId,
                Status = CapabilityExecutionStatus.Failed,
                SpokenSummary = "I couldn't save your journal entry right now.",
                Error = new CapabilityExecutionError
                {
                    Code = "JOURNAL_SAVE_FAILED",
                    Message = "Journal service did not return a saved entry."
                }
            };
        }

        // Privacy rule: never echo private journal text back in SpokenSummary or Data.
        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = "Your private journal entry for today has been saved.",
            Data = new Dictionary<string, object?>
            {
                ["saved"] = true,
                ["entryId"] = response.Id,
                ["entryDate"] = response.EntryDate,
                ["emotion"] = submitRequest.Emotion
            }
        };
    }
}

public sealed class MoodRecordHandler(
    IMoodService moodService,
    ApplicationDbContext db) : ICapabilityHandler
{
    public string CapabilityId => "mood.record";

    public async Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityExecutionRequest request,
        CapabilityExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var childProfileId = await CapabilityHandlerHelpers.ResolveChildProfileIdAsync(db, context, cancellationToken);
        if (!childProfileId.HasValue)
        {
            return CapabilityHandlerHelpers.ChildNotFound(CapabilityId, request.CorrelationId ?? context.CorrelationId);
        }

        var mood = CapabilityHandlerHelpers.GetString(request.Parameters, "mood") ?? string.Empty;
        var reason = CapabilityHandlerHelpers.GetString(request.Parameters, "reason");

        var (response, error) = await moodService.CheckInAsync(childProfileId.Value, new MoodCheckInRequest
        {
            Mood = mood,
            Reason = reason
        });

        if (!string.IsNullOrWhiteSpace(error) || response is null)
        {
            return new CapabilityExecutionResult
            {
                CapabilityId = CapabilityId,
                CorrelationId = request.CorrelationId ?? context.CorrelationId,
                Status = CapabilityExecutionStatus.ValidationFailed,
                SpokenSummary = error ?? "I couldn't record that mood check-in.",
                Error = new CapabilityExecutionError
                {
                    Code = "MOOD_VALIDATION_FAILED",
                    Message = error ?? "Mood check-in failed."
                }
            };
        }

        return new CapabilityExecutionResult
        {
            CapabilityId = CapabilityId,
            CorrelationId = request.CorrelationId ?? context.CorrelationId,
            Status = CapabilityExecutionStatus.Completed,
            SpokenSummary = $"I've recorded your mood check-in as {response.Mood}.",
            Data = new Dictionary<string, object?>
            {
                ["id"] = response.Id,
                ["mood"] = response.Mood,
                ["createdAt"] = response.CreatedAt
            }
        };
    }
}
