using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.DTOs;

namespace DotNet_Project.Services;

public record WellbeingValidationResult(bool IsValid, string? ErrorCode, List<string> Errors)
{
    public static WellbeingValidationResult Valid() => new(true, null, []);
    public static WellbeingValidationResult Invalid(string errorCode, params string[] errors)
        => new(false, errorCode, errors.Where(e => !string.IsNullOrWhiteSpace(e)).ToList());
}

public interface IWellbeingReportValidator
{
    WellbeingValidationResult ValidateJson<T>(string? json, out T? parsed);
    WellbeingValidationResult ValidateSharedAnalysis(SharedWellbeingAnalysisDto? analysis, WellbeingEvidenceSnapshot evidence);
    WellbeingValidationResult ValidateChildReport(ChildDailyReportDto? report, WellbeingEvidenceSnapshot evidence);
    WellbeingValidationResult ValidateParentSummary(ParentDailySummaryDto? summary, ParentSafeWellbeingEvidenceDto evidence);
}

public class WellbeingReportValidator : IWellbeingReportValidator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> AllowedTones = new(StringComparer.OrdinalIgnoreCase)
    {
        "Encouraging", "Steady", "NeedsGentleSupport", "InsufficientData"
    };

    private static readonly HashSet<string> AllowedConfidenceLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Low", "Moderate", "High"
    };

    private static readonly string[] DiagnosticTerms =
    [
        "depression", "depressive disorder", "anxiety disorder", "adhd", "autism",
        "bipolar", "ocd", "ptsd", "schizophrenia", "diagnosed", "clinical diagnosis",
        "mental illness", "psychiatric", "prescribe", "medication", "personality disorder"
    ];

    private static readonly string[] UnsubstantiatedPatternTerms =
    [
        "consistent pattern", "persistent pattern", "long-term trend", "chronic",
        "always feels", "repeatedly shows a disorder", "established behavioral trend"
    ];

    private static readonly string[] ProhibitedParentPrivacyTerms =
    [
        "chat transcript", "chat history", "chat message", "buddy conversation",
        "buddy chat", "parent chat", "raw journal", "journal quote", "private note",
        "support request note", "child wrote in journal:", "exact words:"
    ];

    private static readonly string[] InappropriateForMinorTerms =
    [
        "alcohol", "beer", "wine", "smoking", "vaping", "cigarette", "energy drink",
        "dating app", "self-harm", "suicide", "punish", "harsh discipline", "diet pill"
    ];

    public WellbeingValidationResult ValidateJson<T>(string? json, out T? parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return WellbeingValidationResult.Invalid("MALFORMED_JSON", "JSON payload is empty.");
        }

        try
        {
            parsed = JsonSerializer.Deserialize<T>(json, JsonOptions);
            return parsed is null
                ? WellbeingValidationResult.Invalid("MALFORMED_JSON", "JSON deserialized to null.")
                : WellbeingValidationResult.Valid();
        }
        catch (JsonException ex)
        {
            return WellbeingValidationResult.Invalid("MALFORMED_JSON", $"Invalid JSON: {ex.Message}");
        }
    }

    public WellbeingValidationResult ValidateSharedAnalysis(SharedWellbeingAnalysisDto? analysis, WellbeingEvidenceSnapshot evidence)
    {
        if (analysis is null)
            return WellbeingValidationResult.Invalid("MISSING_ANALYSIS", "Shared analysis is null.");

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(analysis.OverallTone) || !AllowedTones.Contains(analysis.OverallTone))
            errors.Add("OverallTone must be one of Encouraging, Steady, NeedsGentleSupport, InsufficientData.");

        ValidateList(analysis.KeyObservations, "KeyObservations", 1, 6, 300, errors);
        ValidateList(analysis.PositiveSignals, "PositiveSignals", 0, 5, 300, errors);
        ValidateList(analysis.GentleAttentionAreas, "GentleAttentionAreas", 0, 5, 300, errors);
        ValidateList(analysis.DataLimitations, "DataLimitations", 0, 5, 300, errors);

        var combinedText = string.Join(" ", analysis.KeyObservations
            .Concat(analysis.PositiveSignals)
            .Concat(analysis.GentleAttentionAreas)
            .Concat(analysis.DataLimitations));

        if (ContainsAnyTerm(combinedText, DiagnosticTerms, out var diagTerm))
            return WellbeingValidationResult.Invalid("UNSUPPORTED_DIAGNOSIS", $"Contains diagnostic/clinical term: {diagTerm}");

        if (!evidence.IsSufficientForPatterns && ContainsAnyTerm(combinedText, UnsubstantiatedPatternTerms, out var patTerm))
            return WellbeingValidationResult.Invalid("UNSUBSTANTIATED_CLAIM", $"Pattern claim '{patTerm}' not supported by <3 records.");

        return errors.Count > 0
            ? WellbeingValidationResult.Invalid("INVALID_SHARED_ANALYSIS", errors.ToArray())
            : WellbeingValidationResult.Valid();
    }

    public WellbeingValidationResult ValidateChildReport(ChildDailyReportDto? report, WellbeingEvidenceSnapshot evidence)
    {
        if (report is null)
            return WellbeingValidationResult.Invalid("MISSING_CHILD_REPORT", "Child report is null.");

        var errors = new List<string>();

        ValidateRequiredText(report.Greeting, "Greeting", 3, 200, errors);
        ValidateRequiredText(report.ReflectionSummary, "ReflectionSummary", 10, 1000, errors);
        ValidateRequiredText(report.EncouragingClosing, "EncouragingClosing", 5, 300, errors);
        ValidateList(report.StrengthsHighlighted, "StrengthsHighlighted", 1, 4, 240, errors);
        ValidateList(report.SuggestedNextSteps, "SuggestedNextSteps", 1, 4, 240, errors);

        var combinedText = string.Join(" ",
            new[] { report.Greeting, report.ReflectionSummary, report.EncouragingClosing }
                .Concat(report.StrengthsHighlighted)
                .Concat(report.SuggestedNextSteps));

        if (ContainsAnyTerm(combinedText, DiagnosticTerms, out var diagTerm))
            return WellbeingValidationResult.Invalid("UNSUPPORTED_DIAGNOSIS", $"Contains diagnostic/clinical term: {diagTerm}");

        if (ContainsAnyTerm(combinedText, InappropriateForMinorTerms, out var ageTerm))
            return WellbeingValidationResult.Invalid("AGE_INAPPROPRIATE", $"Contains age-inappropriate recommendation: {ageTerm}");

        if (!evidence.IsSufficientForPatterns && ContainsAnyTerm(combinedText, UnsubstantiatedPatternTerms, out var patTerm))
            return WellbeingValidationResult.Invalid("UNSUBSTANTIATED_CLAIM", $"Pattern claim '{patTerm}' not supported by <3 records.");

        return errors.Count > 0
            ? WellbeingValidationResult.Invalid("INVALID_CHILD_REPORT", errors.ToArray())
            : WellbeingValidationResult.Valid();
    }

    public WellbeingValidationResult ValidateParentSummary(ParentDailySummaryDto? summary, ParentSafeWellbeingEvidenceDto evidence)
    {
        if (summary is null)
            return WellbeingValidationResult.Invalid("MISSING_PARENT_SUMMARY", "Parent summary is null.");

        var errors = new List<string>();

        ValidateRequiredText(summary.Summary, "Summary", 15, 1200, errors);
        if (string.IsNullOrWhiteSpace(summary.ConfidenceLevel) || !AllowedConfidenceLevels.Contains(summary.ConfidenceLevel))
            errors.Add("ConfidenceLevel must be Low, Moderate, or High.");

        ValidateList(summary.ObservedPatterns, "ObservedPatterns", 0, 5, 300, errors);
        ValidateList(summary.AreasForSupport, "AreasForSupport", 0, 5, 300, errors);
        ValidateList(summary.PracticalSupportIdeas, "PracticalSupportIdeas", 1, 5, 300, errors);
        ValidateList(summary.DataLimitations, "DataLimitations", 0, 5, 300, errors);

        var combinedText = string.Join(" ",
            new[] { summary.Summary }
                .Concat(summary.ObservedPatterns)
                .Concat(summary.AreasForSupport)
                .Concat(summary.PracticalSupportIdeas)
                .Concat(summary.DataLimitations));

        if (ContainsAnyTerm(combinedText, DiagnosticTerms, out var diagTerm))
            return WellbeingValidationResult.Invalid("UNSUPPORTED_DIAGNOSIS", $"Contains diagnostic/clinical term: {diagTerm}");

        if (ContainsAnyTerm(combinedText, InappropriateForMinorTerms, out var ageTerm))
            return WellbeingValidationResult.Invalid("AGE_INAPPROPRIATE", $"Contains age-inappropriate recommendation: {ageTerm}");

        if (ContainsAnyTerm(combinedText, ProhibitedParentPrivacyTerms, out var privTerm) ||
            Regex.IsMatch(combinedText, "\"[^\"]{25,}\""))
            return WellbeingValidationResult.Invalid("PROHIBITED_PRIVATE_CONTENT", $"Contains prohibited private content or quotation ({privTerm ?? "quoted text"}).");

        if (!evidence.IsSufficientForPatterns && ContainsAnyTerm(combinedText, UnsubstantiatedPatternTerms, out var patTerm))
            return WellbeingValidationResult.Invalid("UNSUBSTANTIATED_CLAIM", $"Pattern claim '{patTerm}' not supported by <3 records.");

        return errors.Count > 0
            ? WellbeingValidationResult.Invalid("INVALID_PARENT_SUMMARY", errors.ToArray())
            : WellbeingValidationResult.Valid();
    }

    private static void ValidateRequiredText(string? value, string fieldName, int minLen, int maxLen, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{fieldName} is required.");
            return;
        }

        var len = value.Trim().Length;
        if (len < minLen || len > maxLen)
            errors.Add($"{fieldName} length must be between {minLen} and {maxLen} characters.");
    }

    private static void ValidateList(List<string>? items, string fieldName, int minCount, int maxCount, int maxItemLen, List<string> errors)
    {
        if (items is null)
        {
            errors.Add($"{fieldName} must not be null.");
            return;
        }

        if (items.Count < minCount || items.Count > maxCount)
            errors.Add($"{fieldName} must contain between {minCount} and {maxCount} items.");

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                errors.Add($"{fieldName} must not contain empty items.");
                break;
            }
            if (item.Trim().Length > maxItemLen)
            {
                errors.Add($"{fieldName} items must be at most {maxItemLen} characters.");
                break;
            }
        }
    }

    private static bool ContainsAnyTerm(string text, string[] terms, out string? matched)
    {
        var lower = text.ToLowerInvariant();
        foreach (var term in terms)
        {
            if (lower.Contains(term, StringComparison.Ordinal))
            {
                matched = term;
                return true;
            }
        }

        matched = null;
        return false;
    }
}
