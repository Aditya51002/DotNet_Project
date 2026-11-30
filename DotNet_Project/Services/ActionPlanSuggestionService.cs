using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services;

public interface IActionPlanSuggestionService
{
    Task<List<ActionPlanSuggestion>> GenerateSuggestionsAsync(string parentUserId, int childProfileId, CancellationToken cancellationToken = default);
    Task<List<ActionPlanSuggestion>> GetPendingSuggestionsAsync(string parentUserId, int childProfileId, CancellationToken cancellationToken = default);
    Task<ActionPlanSuggestion?> ReviewSuggestionAsync(string parentUserId, int suggestionId, bool approve, ApproveSuggestionRequest? edits = null, CancellationToken cancellationToken = default);
}

public class ActionPlanSuggestionService(
    ApplicationDbContext db,
    IAIContextService aiContextService,
    IAIContextFormatter contextFormatter,
    IGeminiAiService geminiAiService,
    IActionPlanService actionPlanService) : IActionPlanSuggestionService
{
    private static readonly string[] ProhibitedTerms =
    [
        "diagnos", "disorder", "adhd", "autism", "depression", "anxiety disorder",
        "medication", "prescrib", "therapy", "cure", "treat ", "punish", "shame"
    ];

    public async Task<List<ActionPlanSuggestion>> GenerateSuggestionsAsync(
        string parentUserId,
        int childProfileId,
        CancellationToken cancellationToken = default)
    {
        var parentContext = await aiContextService.BuildParentContextAsync(parentUserId, childProfileId, cancellationToken);
        if (parentContext is null)
        {
            throw new UnauthorizedAccessException("Child profile not found or not owned by parent.");
        }

        var formattedContext = contextFormatter.FormatParentContext(parentContext, 1000);
        var isSufficient = parentContext.ParentSafeEvidence.IsSufficientForPatterns;

        var feedback = await actionPlanService.GetChildFeedbackSummaryAsync(childProfileId, cancellationToken);
        var existingPendingTitles = await db.ActionPlanSuggestions
            .AsNoTracking()
            .Where(s => s.ChildProfileId == childProfileId && s.Status == SuggestionStatuses.PendingReview)
            .Select(s => s.SuggestedTitle)
            .ToListAsync(cancellationToken);

        var excludeTitles = new HashSet<string>(feedback.RecentAssignedTitles, StringComparer.OrdinalIgnoreCase);
        foreach (var t in existingPendingTitles) excludeTitles.Add(t);

        var feedbackBlock = BuildFeedbackContextBlock(feedback, excludeTitles);
        var combinedContext = string.IsNullOrWhiteSpace(feedbackBlock)
            ? formattedContext
            : $"{formattedContext}\n{feedbackBlock}";

        ActionPlanSuggestionsAiResult? aiResult = null;
        try
        {
            aiResult = await geminiAiService.GenerateActionPlanSuggestionsAsync(
                combinedContext,
                parentContext.Age,
                isSufficient,
                cancellationToken);
        }
        catch
        {
            aiResult = null;
        }

        var validatedItems = ValidateAndFilterSuggestions(aiResult, excludeTitles);
        if (validatedItems.Count == 0)
        {
            validatedItems = GetSafeFallbackSuggestions(isSufficient, feedback, excludeTitles);
        }

        var now = DateTime.UtcNow;
        var entities = validatedItems.Select(item => new ActionPlanSuggestion
        {
            ChildProfileId = childProfileId,
            SuggestedTitle = item.Title,
            SuggestedDescription = item.Description,
            SuggestedInstructions = string.IsNullOrWhiteSpace(item.Instructions) ? item.Description : item.Instructions,
            Category = item.Category,
            DurationMinutes = item.DurationMinutes,
            SuggestedFrequency = item.SuggestedFrequency,
            Reasoning = item.Reasoning,
            SourceContext = formattedContext.Length > 1000 ? formattedContext[..1000] : formattedContext,
            Status = SuggestionStatuses.PendingReview,
            GeneratedAt = now
        }).ToList();

        db.ActionPlanSuggestions.AddRange(entities);
        await db.SaveChangesAsync(cancellationToken);
        return entities;
    }

    public async Task<List<ActionPlanSuggestion>> GetPendingSuggestionsAsync(
        string parentUserId,
        int childProfileId,
        CancellationToken cancellationToken = default)
    {
        var ownsChild = await db.ChildProfiles
            .AsNoTracking()
            .AnyAsync(c => c.Id == childProfileId && c.ParentUserId == parentUserId, cancellationToken);
        if (!ownsChild) return new List<ActionPlanSuggestion>();

        return await db.ActionPlanSuggestions
            .AsNoTracking()
            .Where(s => s.ChildProfileId == childProfileId && s.Status == SuggestionStatuses.PendingReview)
            .OrderByDescending(s => s.GeneratedAt)
            .Take(10)
            .ToListAsync(cancellationToken);
    }

    public async Task<ActionPlanSuggestion?> ReviewSuggestionAsync(
        string parentUserId,
        int suggestionId,
        bool approve,
        ApproveSuggestionRequest? edits = null,
        CancellationToken cancellationToken = default)
    {
        var suggestion = await db.ActionPlanSuggestions
            .Include(s => s.ChildProfile)
            .FirstOrDefaultAsync(s => s.Id == suggestionId &&
                                      s.ChildProfile.ParentUserId == parentUserId, cancellationToken);

        if (suggestion is null) return null;
        if (suggestion.Status != SuggestionStatuses.PendingReview) return suggestion;

        var now = DateTime.UtcNow;
        suggestion.ReviewedAt = now;
        suggestion.ReviewedByParentUserId = parentUserId;

        if (!approve)
        {
            suggestion.Status = SuggestionStatuses.Rejected;
            await db.SaveChangesAsync(cancellationToken);
            return suggestion;
        }

        var title = string.IsNullOrWhiteSpace(edits?.Title) ? suggestion.SuggestedTitle : edits.Title.Trim();
        var description = string.IsNullOrWhiteSpace(edits?.Description) ? suggestion.SuggestedDescription : edits.Description.Trim();
        var instructions = string.IsNullOrWhiteSpace(edits?.Instructions) ? suggestion.SuggestedInstructions : edits.Instructions.Trim();
        var category = !string.IsNullOrWhiteSpace(edits?.Category) && ActionItemCategories.All.Contains(edits.Category)
            ? edits.Category
            : suggestion.Category;
        var duration = edits?.DurationMinutes is >= 1 and <= 180 ? edits.DurationMinutes.Value : suggestion.DurationMinutes;
        var recurrence = !string.IsNullOrWhiteSpace(edits?.RecurrenceType) && RecurrenceTypes.All.Contains(edits.RecurrenceType)
            ? edits.RecurrenceType
            : suggestion.SuggestedFrequency;

        var itemReq = new CreateActionItemRequest
        {
            Title = title,
            Description = description,
            Instructions = instructions,
            Category = category,
            EstimatedDurationMinutes = duration,
            RecurrenceType = recurrence,
            IsRequired = false
        };

        int planId;
        if (edits?.TargetPlanId is > 0)
        {
            var added = await actionPlanService.AddItemToPlanAsync(parentUserId, edits.TargetPlanId.Value, itemReq, cancellationToken);
            if (added is null)
            {
                throw new UnauthorizedAccessException("Target action plan not found or not owned by parent.");
            }
            planId = edits.TargetPlanId.Value;
        }
        else
        {
            var created = await actionPlanService.CreatePlanAsync(parentUserId, new CreateActionPlanRequest
            {
                ChildProfileId = suggestion.ChildProfileId,
                Title = $"{title} Plan",
                Description = description,
                Goal = suggestion.Reasoning,
                Status = ActionPlanStatuses.Active,
                StartDate = DateOnly.FromDateTime(now),
                Items = new List<CreateActionItemRequest> { itemReq }
            }, cancellationToken);
            planId = created.Id;
        }

        suggestion.Status = SuggestionStatuses.ConvertedToPlan;
        suggestion.ConvertedActionPlanId = planId;
        await db.SaveChangesAsync(cancellationToken);
        return suggestion;
    }

    private static string BuildFeedbackContextBlock(ActionPlanFeedbackSummary feedback, HashSet<string> excludeTitles)
    {
        var parts = new List<string>();
        if (feedback.HelpfulCategories.Count > 0)
        {
            parts.Add($"Helpful categories: {string.Join(", ", feedback.HelpfulCategories)}");
        }
        if (feedback.UnhelpfulOrSkippedCategories.Count > 0)
        {
            parts.Add($"Categories rated low or skipped often (suggest alternatives): {string.Join(", ", feedback.UnhelpfulOrSkippedCategories)}");
        }
        if (excludeTitles.Count > 0)
        {
            parts.Add($"Avoid repeating already assigned/pending titles: {string.Join(", ", excludeTitles.Take(8))}");
        }
        return parts.Count == 0 ? string.Empty : "[ACTIVITY FEEDBACK SIGNALS]\n" + string.Join("\n", parts);
    }

    private static List<ActionPlanSuggestionItem> ValidateAndFilterSuggestions(ActionPlanSuggestionsAiResult? aiResult, HashSet<string> excludeTitles)
    {
        if (aiResult?.Suggestions is null || aiResult.Suggestions.Count == 0)
        {
            return new List<ActionPlanSuggestionItem>();
        }

        var valid = new List<ActionPlanSuggestionItem>();
        foreach (var item in aiResult.Suggestions.Take(5))
        {
            if (string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.Description))
            {
                continue;
            }

            if (excludeTitles.Contains(item.Title.Trim()))
            {
                continue;
            }

            var combined = $"{item.Title} {item.Description} {item.Instructions} {item.Reasoning}".ToLowerInvariant();
            if (ProhibitedTerms.Any(term => combined.Contains(term)))
            {
                continue;
            }

            excludeTitles.Add(item.Title.Trim());
            valid.Add(new ActionPlanSuggestionItem
            {
                Title = item.Title.Trim()[..Math.Min(200, item.Title.Trim().Length)],
                Description = item.Description.Trim()[..Math.Min(1000, item.Description.Trim().Length)],
                Instructions = (item.Instructions ?? string.Empty).Trim()[..Math.Min(1500, (item.Instructions ?? string.Empty).Trim().Length)],
                Category = ActionItemCategories.All.Contains(item.Category) ? item.Category : ActionItemCategories.HealthyRoutine,
                DurationMinutes = Math.Clamp(item.DurationMinutes <= 0 ? 10 : item.DurationMinutes, 5, 60),
                SuggestedFrequency = RecurrenceTypes.All.Contains(item.SuggestedFrequency) ? item.SuggestedFrequency : RecurrenceTypes.None,
                Reasoning = (item.Reasoning ?? string.Empty).Trim()[..Math.Min(500, (item.Reasoning ?? string.Empty).Trim().Length)]
            });
        }

        return valid;
    }

    private static List<ActionPlanSuggestionItem> GetSafeFallbackSuggestions(
        bool isSufficient,
        ActionPlanFeedbackSummary feedback,
        HashSet<string> excludeTitles)
    {
        var suffix = isSufficient
            ? "Suggested as an optional supportive routine based on recent check-in patterns."
            : "General optional wellbeing suggestion (insufficient recent check-in data for specific patterns).";

        var pool = new List<ActionPlanSuggestionItem>
        {
            new()
            {
                Title = "5-Minute Calm Breathing Break",
                Description = "A short quiet pause to practice slow, steady breathing.",
                Instructions = "Sit comfortably, breathe in slowly for 4 seconds, and breathe out for 4 seconds, 5 times.",
                Category = ActionItemCategories.Relaxation,
                DurationMinutes = 5,
                SuggestedFrequency = RecurrenceTypes.Daily,
                Reasoning = suffix
            },
            new()
            {
                Title = "Evening Family Check-In",
                Description = "Share one highlight and one tricky moment from the day together.",
                Instructions = "Spend 10 unhurried minutes chatting over a snack or walk with no screens.",
                Category = ActionItemCategories.FamilyBonding,
                DurationMinutes = 10,
                SuggestedFrequency = RecurrenceTypes.Daily,
                Reasoning = suffix
            },
            new()
            {
                Title = "Outdoor Movement Break",
                Description = "A light physical activity or stretch break after schoolwork.",
                Instructions = "Take a 15-minute walk, stretch, or play outside to refresh energy.",
                Category = ActionItemCategories.PhysicalActivity,
                DurationMinutes = 15,
                SuggestedFrequency = RecurrenceTypes.Weekly,
                Reasoning = suffix
            },
            new()
            {
                Title = "Creative Doodle & Reflection",
                Description = "Draw or jot down one thing you enjoyed today.",
                Instructions = "Spend 10 minutes sketching or writing freely with no pressure.",
                Category = ActionItemCategories.Journaling,
                DurationMinutes = 10,
                SuggestedFrequency = RecurrenceTypes.Weekly,
                Reasoning = "Alternative gentle creative activity tailored away from skipped/low-rated categories."
            }
        };

        var filtered = pool
            .Where(s => !excludeTitles.Contains(s.Title) && !feedback.UnhelpfulOrSkippedCategories.Contains(s.Category, StringComparer.OrdinalIgnoreCase))
            .Take(3)
            .ToList();

        return filtered.Count > 0 ? filtered : pool.Where(s => !excludeTitles.Contains(s.Title)).Take(3).ToList();
    }
}
