using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.DTOs;
using DotNet_Project.Models;

namespace DotNet_Project.Services;

public interface IAIReportValidationService
{
    WellbeingValidationResult ValidateFindings(
        IEnumerable<ReportFinding>? findings,
        WellbeingReportData context,
        out List<ReportFinding> validatedFindings);

    WellbeingValidationResult ValidateFindingsJson(
        string? rawJson,
        WellbeingReportData context,
        out List<ReportFinding> validatedFindings);

    WellbeingValidationResult ValidateAssessmentReport(AIReport? report);

    List<ReportFinding> BuildDeterministicFindings(WellbeingReportData context);
}

public class AIReportValidationService : IAIReportValidationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] DiagnosticTerms =
    [
        "depression", "depressive disorder", "anxiety disorder", "adhd", "autism",
        "bipolar", "ocd", "ptsd", "schizophrenia", "diagnosed", "clinical diagnosis",
        "mental illness", "psychiatric", "prescribe", "medication", "personality disorder"
    ];

    private static readonly string[] ProhibitedPrivacyTerms =
    [
        "chat transcript", "chat history", "chat message", "buddy conversation",
        "raw journal", "journal quote", "private note", "voice transcript"
    ];

    public WellbeingValidationResult ValidateFindingsJson(
        string? rawJson,
        WellbeingReportData context,
        out List<ReportFinding> validatedFindings)
    {
        validatedFindings = new List<ReportFinding>();
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return WellbeingValidationResult.Invalid("EMPTY_RESPONSE", "AI response is empty.");
        }

        var cleaned = StripCodeFences(rawJson);
        List<ReportFinding>? parsed = null;
        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                parsed = JsonSerializer.Deserialize<List<ReportFinding>>(cleaned, JsonOptions);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                     doc.RootElement.TryGetProperty("findings", out var findingsElem) &&
                     findingsElem.ValueKind == JsonValueKind.Array)
            {
                parsed = JsonSerializer.Deserialize<List<ReportFinding>>(findingsElem.GetRawText(), JsonOptions);
            }
            else
            {
                return WellbeingValidationResult.Invalid("MISSING_FINDINGS", "JSON does not contain a findings array.");
            }
        }
        catch (JsonException ex)
        {
            return WellbeingValidationResult.Invalid("MALFORMED_JSON", $"Invalid JSON: {ex.Message}");
        }

        return ValidateFindings(parsed, context, out validatedFindings);
    }

    public WellbeingValidationResult ValidateFindings(
        IEnumerable<ReportFinding>? findings,
        WellbeingReportData context,
        out List<ReportFinding> validatedFindings)
    {
        validatedFindings = new List<ReportFinding>();
        if (findings is null)
        {
            return WellbeingValidationResult.Invalid("MISSING_FINDINGS", "Findings collection is null.");
        }

        var list = findings.ToList();
        if (list.Count == 0)
        {
            return WellbeingValidationResult.Invalid("MISSING_FINDINGS", "At least one finding is required.");
        }

        var recordIndex = context.EvidenceRecords
            .ToDictionary(r => (r.SourceType, r.SourceId), r => r);

        var errors = new List<string>();

        foreach (var f in list)
        {
            if (string.IsNullOrWhiteSpace(f.Id) ||
                string.IsNullOrWhiteSpace(f.Title) ||
                string.IsNullOrWhiteSpace(f.Observation) ||
                string.IsNullOrWhiteSpace(f.Interpretation))
            {
                return WellbeingValidationResult.Invalid("MISSING_REQUIRED_FIELDS", "Finding is missing required id, title, observation, or interpretation.");
            }

            if (!Enum.IsDefined(f.Category) || !Enum.IsDefined(f.EvidenceStrength))
            {
                return WellbeingValidationResult.Invalid("INVALID_ENUM", "Finding contains an invalid category or evidenceStrength.");
            }

            // Safety & privacy check
            var combined = string.Join(" ", f.Title, f.Observation, f.Interpretation, f.Recommendation ?? string.Empty, string.Join(" ", f.Limitations));
            if (ContainsTerm(combined, DiagnosticTerms, out var diag))
            {
                return WellbeingValidationResult.Invalid("UNSUPPORTED_DIAGNOSIS", $"Diagnostic/clinical term '{diag}' is not permitted.");
            }
            if (ContainsTerm(combined, ProhibitedPrivacyTerms, out var priv))
            {
                return WellbeingValidationResult.Invalid("PROHIBITED_PRIVATE_CONTENT", $"Prohibited privacy term '{priv}' is not permitted.");
            }

            if (!string.IsNullOrWhiteSpace(f.Recommendation) && f.Recommendation.Trim().Length > 350)
            {
                return WellbeingValidationResult.Invalid("INVALID_RECOMMENDATION", "Recommendation exceeds maximum length of 350 characters.");
            }

            // Sufficiency vs EvidenceStrength guard
            if (!context.DataCoverage.IsSufficientForPatterns &&
                (f.EvidenceStrength == EvidenceStrength.Moderate || f.EvidenceStrength == EvidenceStrength.Strong))
            {
                return WellbeingValidationResult.Invalid("UNSUPPORTED_EVIDENCE_STRENGTH", "Cannot claim moderate/strong evidence when data is insufficient.");
            }

            // Limitations required when evidence is insufficient or limited
            if ((f.EvidenceStrength <= EvidenceStrength.Limited || !context.DataCoverage.IsSufficientForPatterns) &&
                (f.Limitations is null || f.Limitations.Count == 0 || f.Limitations.All(string.IsNullOrWhiteSpace)))
            {
                return WellbeingValidationResult.Invalid("MISSING_LIMITATIONS", "Limitations are required when evidence is insufficient or limited.");
            }

            // Evidence reference verification
            if (f.Category != FindingCategory.Coverage && (f.Evidence is null || f.Evidence.Count == 0))
            {
                return WellbeingValidationResult.Invalid("MISSING_EVIDENCE", $"Finding '{f.Id}' has no supporting evidence references.");
            }

            var seenRefs = new HashSet<(EvidenceSourceType, string)>();
            foreach (var ev in f.Evidence ?? [])
            {
                if (!Enum.IsDefined(ev.SourceType) || string.IsNullOrWhiteSpace(ev.SourceId))
                {
                    return WellbeingValidationResult.Invalid("MALFORMED_EVIDENCE", $"Finding '{f.Id}' has malformed evidence reference.");
                }

                var key = (ev.SourceType, ev.SourceId.Trim());
                if (!seenRefs.Add(key))
                {
                    return WellbeingValidationResult.Invalid("DUPLICATE_EVIDENCE", $"Finding '{f.Id}' contains duplicate evidence reference {ev.SourceType}:{ev.SourceId}.");
                }

                if (!recordIndex.TryGetValue(key, out var actual))
                {
                    return WellbeingValidationResult.Invalid("UNKNOWN_SOURCE_ID", $"Finding '{f.Id}' references unknown record {ev.SourceType}:{ev.SourceId}.");
                }

                if (!string.Equals(ev.Date?.Trim(), actual.Date, StringComparison.Ordinal))
                {
                    return WellbeingValidationResult.Invalid("INVALID_SOURCE_DATE", $"Finding '{f.Id}' has date '{ev.Date}' for {ev.SourceType}:{ev.SourceId}, expected '{actual.Date}'.");
                }

                if (!string.Equals(ev.Value?.Trim(), actual.Value, StringComparison.OrdinalIgnoreCase))
                {
                    return WellbeingValidationResult.Invalid("INVALID_SOURCE_VALUE", $"Finding '{f.Id}' has value '{ev.Value}' for {ev.SourceType}:{ev.SourceId}, expected '{actual.Value}'.");
                }
            }

            // Contradictory count check against source data
            if (HasContradictoryCount(f, context, out var countErr))
            {
                return WellbeingValidationResult.Invalid("CONTRADICTORY_OBSERVATION", countErr!);
            }

            validatedFindings.Add(f);
        }

        return errors.Count > 0
            ? WellbeingValidationResult.Invalid("INVALID_FINDINGS", errors.ToArray())
            : WellbeingValidationResult.Valid();
    }

    public WellbeingValidationResult ValidateAssessmentReport(AIReport? report)
    {
        if (report is null || string.IsNullOrWhiteSpace(report.Summary))
        {
            return WellbeingValidationResult.Invalid("MISSING_REPORT", "Assessment report or summary is missing.");
        }

        var combined = string.Join(" ", report.Summary, report.Strengths, report.AreasOfConcern, report.Suggestions);
        if (ContainsTerm(combined, DiagnosticTerms, out var diag))
        {
            return WellbeingValidationResult.Invalid("UNSUPPORTED_DIAGNOSIS", $"Diagnostic/clinical term '{diag}' is not permitted.");
        }

        if (ContainsTerm(combined, ProhibitedPrivacyTerms, out var priv))
        {
            return WellbeingValidationResult.Invalid("PROHIBITED_PRIVATE_CONTENT", $"Prohibited privacy term '{priv}' is not permitted.");
        }

        return WellbeingValidationResult.Valid();
    }

    public List<ReportFinding> BuildDeterministicFindings(WellbeingReportData context)
    {
        var findings = new List<ReportFinding>();
        var idx = 1;

        var moodRecords = context.EvidenceRecords
            .Where(r => r.SourceType == EvidenceSourceType.MoodEntry)
            .Select(ToRef)
            .ToList();

        var journalRecords = context.EvidenceRecords
            .Where(r => r.SourceType == EvidenceSourceType.JournalEntry)
            .Select(ToRef)
            .ToList();

        var assessmentRecords = context.EvidenceRecords
            .Where(r => r.SourceType == EvidenceSourceType.Assessment)
            .Select(ToRef)
            .ToList();

        var activityRecords = context.EvidenceRecords
            .Where(r => r.SourceType == EvidenceSourceType.ExerciseSession)
            .Select(ToRef)
            .ToList();

        if (!context.DataCoverage.HasAnyData)
        {
            findings.Add(new ReportFinding
            {
                Id = $"finding-{idx++:000}",
                Category = FindingCategory.Coverage,
                Title = "No recent check-ins recorded",
                Observation = $"No mood check-ins, journal entries, assessments, or relaxation activities were recorded between {context.ReportingPeriod.StartDate:yyyy-MM-dd} and {context.ReportingPeriod.EndDate:yyyy-MM-dd}.",
                Evidence = [],
                Interpretation = "There is not enough recent information to identify a clear pattern.",
                EvidenceStrength = EvidenceStrength.Insufficient,
                Limitations =
                [
                    "Missing records indicate no activity was logged, not a negative wellbeing state.",
                    "At least 3 emotional records are needed before describing multi-day patterns."
                ],
                Recommendation = "Continue offering supportive, low-pressure opportunities to talk or check in when ready."
            });
            return findings;
        }

        if (moodRecords.Count > 0)
        {
            var worriedRefs = moodRecords.Where(r => r.Value.Equals("Worried", StringComparison.OrdinalIgnoreCase)).ToList();
            var lowRefs = moodRecords.Where(r => r.Value.Equals("Low", StringComparison.OrdinalIgnoreCase)).ToList();
            var strength = ComputeStrength(moodRecords.Count);

            if (worriedRefs.Count >= 2)
            {
                findings.Add(new ReportFinding
                {
                    Id = $"finding-{idx++:000}",
                    Category = FindingCategory.Mood,
                    Title = "Recurring worried check-ins",
                    Observation = $"Worried was recorded on {worriedRefs.Count} of {moodRecords.Count} mood check-ins during this period.",
                    Evidence = worriedRefs,
                    Interpretation = "There may have been recurring moments of worry during this period, though other moods may also have been present.",
                    EvidenceStrength = strength,
                    Limitations = ["The recorded mood check-ins do not establish the underlying cause."],
                    Recommendation = "Consider asking gently whether anything felt difficult or uncertain this week."
                });
            }
            else if (lowRefs.Count == 1 && moodRecords.Count == 1)
            {
                findings.Add(new ReportFinding
                {
                    Id = $"finding-{idx++:000}",
                    Category = FindingCategory.Mood,
                    Title = "Single low mood check-in",
                    Observation = $"One mood check-in was recorded as Low on {lowRefs[0].Date}.",
                    Evidence = lowRefs,
                    Interpretation = "An isolated Low check-in reflects a single moment rather than an established pattern.",
                    EvidenceStrength = EvidenceStrength.Insufficient,
                    Limitations =
                    [
                        "A single check-in cannot show how the child felt across the rest of the day or week.",
                        "The available record does not identify the cause."
                    ],
                    Recommendation = "Offer a calm, low-pressure check-in without assuming a broader concern."
                });
            }
            else
            {
                var breakdown = string.Join(", ", context.Mood.CategoryCounts.Select(kv => $"{kv.Value} {kv.Key}"));
                findings.Add(new ReportFinding
                {
                    Id = $"finding-{idx++:000}",
                    Category = FindingCategory.Mood,
                    Title = "Recorded mood check-ins",
                    Observation = $"{moodRecords.Count} mood check-in(s) were recorded ({breakdown}).",
                    Evidence = moodRecords,
                    Interpretation = context.DataCoverage.IsSufficientForPatterns
                        ? (context.Mood.TrendSummary ?? "Multiple mood categories were recorded across the period.")
                        : "These check-ins provide a snapshot of recorded moments, with limited data for broader patterns.",
                    EvidenceStrength = strength,
                    Limitations = ["Mood check-ins reflect brief self-reported moments and do not capture the entire day."],
                    Recommendation = "Keep everyday check-ins relaxed and open-ended so your child feels comfortable sharing."
                });
            }
        }

        if (journalRecords.Count > 0)
        {
            findings.Add(new ReportFinding
            {
                Id = $"finding-{idx++:000}",
                Category = FindingCategory.Journal,
                Title = "Journal reflection engagement",
                Observation = $"{journalRecords.Count} journal entry(ies) were recorded in this period.",
                Evidence = journalRecords,
                Interpretation = "Your child took time to write personal reflections during this period.",
                EvidenceStrength = ComputeStrength(journalRecords.Count),
                Limitations =
                [
                    "Raw journal text is kept private to respect the child's space.",
                    "AI-generated sentiment metadata is reflective only and not a clinical finding."
                ],
                Recommendation = "Thank your child for taking time to reflect and offer to listen if they want to share more."
            });
        }

        if (activityRecords.Count > 0)
        {
            var activityBreakdown = string.Join(", ", context.Activity.CategoryCounts.Select(kv => $"{kv.Key}: {kv.Value}"));
            findings.Add(new ReportFinding
            {
                Id = $"finding-{idx++:000}",
                Category = FindingCategory.Activity,
                Title = "Optional relaxation activities",
                Observation = $"{activityRecords.Count} relaxation activity session(s) were completed ({activityBreakdown}).",
                Evidence = activityRecords,
                Interpretation = "Your child chose to engage with optional calming activities during this period.",
                EvidenceStrength = ComputeStrength(activityRecords.Count),
                Limitations = ["Completing a relaxation activity shows participation, not clinical improvement."],
                Recommendation = "Acknowledge the effort your child made to try a relaxation activity."
            });
        }

        if (assessmentRecords.Count > 0)
        {
            findings.Add(new ReportFinding
            {
                Id = $"finding-{idx++:000}",
                Category = FindingCategory.Assessment,
                Title = "Completed wellbeing questionnaire",
                Observation = $"{assessmentRecords.Count} wellbeing questionnaire(s) were submitted in this period.",
                Evidence = assessmentRecords,
                Interpretation = $"Latest qualitative response pattern: {context.Assessment.LatestOverallPattern ?? "Submitted"}.",
                EvidenceStrength = ComputeStrength(assessmentRecords.Count),
                Limitations = ["Questionnaire responses are self-reported snapshots and not a clinical evaluation."],
                Recommendation = "Use the questionnaire themes as gentle conversation starters rather than a scorecard."
            });
        }

        return findings;
    }

    private static EvidenceReference ToRef(EvidenceRecordItem item) => new()
    {
        SourceType = item.SourceType,
        SourceId = item.SourceId,
        Date = item.Date,
        Value = item.Value
    };

    private static EvidenceStrength ComputeStrength(int count) => count switch
    {
        <= 1 => EvidenceStrength.Insufficient,
        2 => EvidenceStrength.Limited,
        <= 4 => EvidenceStrength.Moderate,
        _ => EvidenceStrength.Strong
    };

    private static bool HasContradictoryCount(ReportFinding f, WellbeingReportData context, out string? error)
    {
        error = null;
        var expectedMax = f.Category switch
        {
            FindingCategory.Mood => context.Mood.TotalCheckIns,
            FindingCategory.Journal => context.Journal.TotalEntries,
            FindingCategory.Assessment => context.Assessment.CompletedCount,
            FindingCategory.Activity => context.Activity.TotalCompletedSessions,
            _ => int.MaxValue
        };

        var match = Regex.Match(f.Observation, @"\b(\d+)\s+(mood|journal|assessment|relaxation|exercise)\b", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var claimedCount))
        {
            var kind = match.Groups[2].Value.ToLowerInvariant();
            var actualCount = kind switch
            {
                "mood" => context.Mood.TotalCheckIns,
                "journal" => context.Journal.TotalEntries,
                "assessment" => context.Assessment.CompletedCount,
                "relaxation" or "exercise" => context.Activity.TotalCompletedSessions,
                _ => expectedMax
            };

            if (claimedCount > actualCount)
            {
                error = $"Finding '{f.Id}' claims {claimedCount} {kind} record(s), but only {actualCount} exist in the reporting period.";
                return true;
            }
        }

        return false;
    }

    private static bool ContainsTerm(string text, string[] terms, out string? matched)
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

    private static string StripCodeFences(string raw)
    {
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = cleaned.IndexOf('\n');
            if (firstNewline >= 0) cleaned = cleaned[(firstNewline + 1)..];
            if (cleaned.EndsWith("```", StringComparison.Ordinal)) cleaned = cleaned[..^3];
            cleaned = cleaned.Trim();
        }
        return cleaned;
    }
}
