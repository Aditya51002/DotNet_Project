using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DotNet_Project.Services;

public interface IDailyWellbeingAnalysisService
{
    Task<DailyWellbeingReportResult?> GetOrGenerateDailyReportAsync(
        int childProfileId,
        DateOnly? reportDate = null,
        bool forceRegenerate = false,
        CancellationToken cancellationToken = default);

    Task<DailyWellbeingReportResult?> GetParentDailyReportAsync(
        string parentUserId,
        int childProfileId,
        DateOnly? reportDate = null,
        bool forceRegenerate = false,
        CancellationToken cancellationToken = default);

    Task MarkTodayReportStaleAsync(int childProfileId, CancellationToken cancellationToken = default);

    Task<List<ChildDailyReportHistoryItem>> GetChildHistoryAsync(
        int childProfileId,
        int take = 14,
        CancellationToken cancellationToken = default);

    Task<List<ParentDailySummaryHistoryItem>?> GetParentHistoryAsync(
        string parentUserId,
        int childProfileId,
        int take = 14,
        CancellationToken cancellationToken = default);
}

public class DailyWellbeingAnalysisService(
    ApplicationDbContext db,
    IWellbeingEvidenceService evidenceService,
    IGeminiAiService geminiAiService,
    IWellbeingReportValidator validator,
    IConfiguration configuration,
    ILogger<DailyWellbeingAnalysisService> logger,
    IWellbeingReportDataService? reportDataService = null,
    IAIReportValidationService? aiValidationService = null) : IDailyWellbeingAnalysisService
{
    private const string CurrentPromptVersion = "v1";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> GenerationLocks = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<DailyWellbeingReportResult?> GetParentDailyReportAsync(
        string parentUserId,
        int childProfileId,
        DateOnly? reportDate = null,
        bool forceRegenerate = false,
        CancellationToken cancellationToken = default)
    {
        var ownsChild = await db.ChildProfiles
            .AsNoTracking()
            .AnyAsync(c => c.Id == childProfileId && c.ParentUserId == parentUserId, cancellationToken);

        if (!ownsChild)
        {
            return null;
        }

        return await GetOrGenerateDailyReportAsync(childProfileId, reportDate, forceRegenerate, cancellationToken);
    }

    public async Task MarkTodayReportStaleAsync(int childProfileId, CancellationToken cancellationToken = default)
    {
        var today = GetTodayInKolkata();
        var existing = await db.DailyWellbeingReports
            .FirstOrDefaultAsync(r => r.ChildProfileId == childProfileId && r.ReportDate == today, cancellationToken);

        if (existing is not null &&
            existing.GenerationStatus != DailyReportStatuses.Stale &&
            existing.GenerationStatus != DailyReportStatuses.Generating)
        {
            existing.GenerationStatus = DailyReportStatuses.Stale;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<List<ChildDailyReportHistoryItem>> GetChildHistoryAsync(
        int childProfileId,
        int take = 14,
        CancellationToken cancellationToken = default)
    {
        var rows = await db.DailyWellbeingReports
            .AsNoTracking()
            .Where(r => r.ChildProfileId == childProfileId)
            .OrderByDescending(r => r.ReportDate)
            .Take(Math.Clamp(take, 1, 30))
            .Select(r => new { r.ReportDate, r.GenerationStatus, r.GeneratedAt, r.ChildReportJson })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new ChildDailyReportHistoryItem
        {
            ReportDate = r.ReportDate,
            GenerationStatus = r.GenerationStatus,
            GeneratedAt = r.GeneratedAt,
            Report = DeserializeOrDefault<ChildDailyReportDto>(r.ChildReportJson)
        }).ToList();
    }

    public async Task<List<ParentDailySummaryHistoryItem>?> GetParentHistoryAsync(
        string parentUserId,
        int childProfileId,
        int take = 14,
        CancellationToken cancellationToken = default)
    {
        var ownsChild = await db.ChildProfiles
            .AsNoTracking()
            .AnyAsync(c => c.Id == childProfileId && c.ParentUserId == parentUserId, cancellationToken);

        if (!ownsChild)
        {
            return null;
        }

        var rows = await db.DailyWellbeingReports
            .AsNoTracking()
            .Where(r => r.ChildProfileId == childProfileId)
            .OrderByDescending(r => r.ReportDate)
            .Take(Math.Clamp(take, 1, 30))
            .Select(r => new { r.ReportDate, r.GenerationStatus, r.GeneratedAt, r.ParentSummaryJson })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new ParentDailySummaryHistoryItem
        {
            ReportDate = r.ReportDate,
            GenerationStatus = r.GenerationStatus,
            GeneratedAt = r.GeneratedAt,
            Summary = DeserializeOrDefault<ParentDailySummaryDto>(r.ParentSummaryJson)
        }).ToList();
    }

    public async Task<DailyWellbeingReportResult?> GetOrGenerateDailyReportAsync(
        int childProfileId,
        DateOnly? reportDate = null,
        bool forceRegenerate = false,
        CancellationToken cancellationToken = default)
    {
        var child = await db.ChildProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == childProfileId, cancellationToken);

        if (child is null)
        {
            return null;
        }

        var targetDate = reportDate ?? GetTodayInKolkata();
        var lockKey = $"{childProfileId}:{targetDate:yyyy-MM-dd}";
        var gate = GenerationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));

        var sw = Stopwatch.StartNew();
        await gate.WaitAsync(cancellationToken);
        try
        {
            var existing = await db.DailyWellbeingReports
                .FirstOrDefaultAsync(r => r.ChildProfileId == childProfileId && r.ReportDate == targetDate, cancellationToken);

            if (existing is not null)
            {
                // DB-backed lease check if another app instance is actively generating
                if (existing.GenerationStatus == DailyReportStatuses.Generating &&
                    existing.LastAttemptedAt > DateTime.UtcNow.AddMinutes(-5))
                {
                    logger.LogInformation("ReportReused ReportType=Daily ChildProfileId={ChildProfileId} ReportDate={ReportDate} Status={Status}", childProfileId, targetDate, existing.GenerationStatus);
                    logger.LogInformation("ReportPersisted ReportType=Daily ChildProfileId={ChildProfileId} ReportDate={ReportDate} Status={Status} ElapsedMs={ElapsedMs}",
                childProfileId, targetDate, existing.GenerationStatus, sw.ElapsedMilliseconds);
            return MapToResult(existing);
                }

                if (!forceRegenerate && existing.GenerationStatus == DailyReportStatuses.Completed)
                {
                    logger.LogInformation("ReportReused ReportType=Daily ChildProfileId={ChildProfileId} ReportDate={ReportDate} Status={Status}", childProfileId, targetDate, existing.GenerationStatus);
                    logger.LogInformation("ReportPersisted ReportType=Daily ChildProfileId={ChildProfileId} ReportDate={ReportDate} Status={Status} ElapsedMs={ElapsedMs}",
                childProfileId, targetDate, existing.GenerationStatus, sw.ElapsedMilliseconds);
            return MapToResult(existing);
                }

                if (forceRegenerate && existing.GenerationStatus != DailyReportStatuses.Stale)
                {
                    var cooldownMinutes = configuration.GetValue<int?>("DailyWellbeing:RegenerationCooldownMinutes") ?? 5;
                    if (cooldownMinutes > 0)
                    {
                        var elapsed = DateTime.UtcNow - existing.LastAttemptedAt;
                        if (elapsed < TimeSpan.FromMinutes(cooldownMinutes))
                        {
                            var res = MapToResult(existing);
                            res.CooldownActive = true;
                            res.CooldownRemainingSeconds = (int)Math.Ceiling((TimeSpan.FromMinutes(cooldownMinutes) - elapsed).TotalSeconds);
                            return res;
                        }
                    }
                }
            }

            var istZone = WeeklyInsightService.GetKolkataTimeZone();
            var targetUtc = reportDate.HasValue
                ? TimeZoneInfo.ConvertTimeToUtc(targetDate.ToDateTime(new TimeOnly(12, 0)), istZone)
                : (DateTime?)null;

            var evidence = await evidenceService.BuildEvidenceSnapshotAsync(childProfileId, targetUtc, cancellationToken);
            if (evidence is null)
            {
                return null;
            }

            var parentSafeEvidence = ToParentSafeEvidence(evidence);
            var dataService = reportDataService ?? new WellbeingReportDataService(db);
            var validationSvc = aiValidationService ?? new AIReportValidationService();
            var reportData = await dataService.GetReportDataAsync(
                childProfileId,
                ReportingPeriod.ForRollingSevenDays(evidence.ReportingDate),
                cancellationToken);
            var modelName = configuration["Gemini:Model"]
                ?? Environment.GetEnvironmentVariable("GEMINI_MODEL")
                ?? "gemini-flash-lite-latest";

            ChildDailyReportDto childReport;
            ParentDailySummaryDto parentSummary;
            string status;
            string? errorCode = null;
            DateTime? generatedAt = null;

            if (evidence.TotalContextRecords == 0)
            {
                childReport = BuildFallbackChildReport(child.ChildName, evidence, insufficientData: true);
                parentSummary = BuildFallbackParentSummary(child.ChildName, parentSafeEvidence, insufficientData: true);
                if (reportData is not null)
                {
                    parentSummary.Findings = validationSvc.BuildDeterministicFindings(reportData);
                }
                status = DailyReportStatuses.InsufficientData;
                errorCode = "INSUFFICIENT_DATA";
            }
            else
            {
                var (sharedAnalysis, sharedError) = await GenerateAndValidateSharedAsync(evidence, child, cancellationToken);
                if (sharedAnalysis is null)
                {
                    childReport = BuildFallbackChildReport(child.ChildName, evidence, insufficientData: false);
                    parentSummary = BuildFallbackParentSummary(child.ChildName, parentSafeEvidence, insufficientData: false);
                    if (reportData is not null)
                    {
                        parentSummary.Findings = validationSvc.BuildDeterministicFindings(reportData);
                    }
                    status = DailyReportStatuses.Fallback;
                    errorCode = sharedError ?? "GEMINI_UNAVAILABLE";
                }
                else
                {
                    var (childResult, childError) = await GenerateAndValidateChildAsync(sharedAnalysis, evidence, child, cancellationToken);
                    var (parentResult, parentError) = await GenerateAndValidateParentAsync(sharedAnalysis, parentSafeEvidence, child, cancellationToken);

                    var childSucceeded = childResult is not null;
                    var parentSucceeded = parentResult is not null;

                    childReport = childResult ?? BuildFallbackChildReport(child.ChildName, evidence, insufficientData: false);
                    parentSummary = parentResult ?? BuildFallbackParentSummary(child.ChildName, parentSafeEvidence, insufficientData: false);

                    if (reportData is not null)
                    {
                        if (parentSummary.Findings.Count == 0 ||
                            !validationSvc.ValidateFindings(parentSummary.Findings, reportData, out var validatedFindings).IsValid)
                        {
                            parentSummary.Findings = validationSvc.BuildDeterministicFindings(reportData);
                        }
                        else
                        {
                            parentSummary.Findings = validatedFindings;
                        }
                    }

                    if (childSucceeded && parentSucceeded)
                    {
                        status = DailyReportStatuses.Completed;
                        generatedAt = DateTime.UtcNow;
                    }
                    else if (childSucceeded || parentSucceeded)
                    {
                        status = DailyReportStatuses.PartialFallback;
                        errorCode = childError ?? parentError ?? "PARTIAL_GENERATION_FAILURE";
                    }
                    else
                    {
                        status = DailyReportStatuses.Fallback;
                        errorCode = childError ?? parentError ?? "GENERATION_FAILED";
                    }
                }
            }

            // R5: Never overwrite a previously valid Completed report when forced regeneration fails
            if (existing is not null &&
                forceRegenerate &&
                existing.GenerationStatus == DailyReportStatuses.Completed &&
                status == DailyReportStatuses.Fallback)
            {
                logger.LogWarning("RegenerationPreservedExisting ReportType=Daily ChildProfileId={ChildProfileId} ReportDate={ReportDate} ErrorCode={ErrorCode} ElapsedMs={ElapsedMs}",
                    childProfileId, targetDate, errorCode, sw.ElapsedMilliseconds);
                var preserved = MapToResult(existing);
                preserved.ErrorCode = "REGENERATION_FAILED_PRESERVED";
                return preserved;
            }

            var nowUtc = DateTime.UtcNow;
            var childJson = JsonSerializer.Serialize(childReport);
            var parentJson = JsonSerializer.Serialize(parentSummary);
            var evidenceJson = JsonSerializer.Serialize(evidence);
            var coverageJson = JsonSerializer.Serialize(evidence.Coverage);

            if (existing is null)
            {
                existing = new DailyWellbeingReport
                {
                    ChildProfileId = childProfileId,
                    ReportDate = targetDate,
                    ChildReportJson = childJson,
                    ParentSummaryJson = parentJson,
                    EvidenceSnapshotJson = evidenceJson,
                    DataCoverageJson = coverageJson,
                    GenerationStatus = status,
                    GeneratedAt = generatedAt,
                    LastAttemptedAt = nowUtc,
                    PromptVersion = CurrentPromptVersion,
                    ModelName = modelName,
                    ErrorCode = errorCode
                };
                db.DailyWellbeingReports.Add(existing);
            }
            else
            {
                existing.ChildReportJson = childJson;
                existing.ParentSummaryJson = parentJson;
                existing.EvidenceSnapshotJson = evidenceJson;
                existing.DataCoverageJson = coverageJson;
                existing.GenerationStatus = status;
                existing.GeneratedAt = generatedAt;
                existing.LastAttemptedAt = nowUtc;
                existing.PromptVersion = CurrentPromptVersion;
                existing.ModelName = modelName;
                existing.ErrorCode = errorCode;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                logger.LogWarning(ex, "Concurrent upsert detected for DailyWellbeingReport ChildProfileId={ChildProfileId}, ReportDate={ReportDate}. Reloading existing record.", childProfileId, targetDate);
                db.ChangeTracker.Clear();
                existing = await db.DailyWellbeingReports
                    .FirstAsync(r => r.ChildProfileId == childProfileId && r.ReportDate == targetDate, cancellationToken);
            }

            logger.LogInformation("ReportPersisted ReportType=Daily ChildProfileId={ChildProfileId} ReportDate={ReportDate} Status={Status} ElapsedMs={ElapsedMs}",
                childProfileId, targetDate, existing.GenerationStatus, sw.ElapsedMilliseconds);
            return MapToResult(existing);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(SharedWellbeingAnalysisDto? Result, string? ErrorCode)> GenerateAndValidateSharedAsync(
        WellbeingEvidenceSnapshot evidence,
        ChildProfile child,
        CancellationToken cancellationToken)
    {
        var profileSummary = ChildProfilePolicy.BuildSummary(child);
        var age = profileSummary.CalculatedAge;
        var grade = profileSummary.IsAdultOrOutOfRange
            ? $"Adult/Demo Profile (Age {age})"
            : (string.IsNullOrWhiteSpace(child.GradeOrAgeGroup) ? $"Age {age}" : child.GradeOrAgeGroup);
        string? lastError = null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var candidate = await geminiAiService.GenerateSharedWellbeingAnalysisAsync(evidence, age, grade, cancellationToken);
            if (candidate is null)
            {
                lastError = "GEMINI_UNAVAILABLE";
                continue;
            }

            var validation = validator.ValidateSharedAnalysis(candidate, evidence);
            if (validation.IsValid)
            {
                return (candidate, null);
            }

            lastError = validation.ErrorCode;
            logger.LogWarning("Shared wellbeing analysis validation failed on attempt {Attempt}: {ErrorCode}", attempt + 1, validation.ErrorCode);
        }

        return (null, lastError);
    }

    private async Task<(ChildDailyReportDto? Result, string? ErrorCode)> GenerateAndValidateChildAsync(
        SharedWellbeingAnalysisDto sharedAnalysis,
        WellbeingEvidenceSnapshot evidence,
        ChildProfile child,
        CancellationToken cancellationToken)
    {
        var age = CalculateAge(child.DateOfBirth);
        string? lastError = null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var candidate = await geminiAiService.GenerateChildDailyReportAsync(sharedAnalysis, evidence, child.ChildName, age, cancellationToken);
            if (candidate is null)
            {
                lastError = "CHILD_GENERATION_FAILED";
                continue;
            }

            var validation = validator.ValidateChildReport(candidate, evidence);
            if (validation.IsValid)
            {
                candidate.IsFallback = false;
                return (candidate, null);
            }

            lastError = validation.ErrorCode;
            logger.LogWarning("Child daily report validation failed on attempt {Attempt}: {ErrorCode}", attempt + 1, validation.ErrorCode);
        }

        return (null, lastError);
    }

    private async Task<(ParentDailySummaryDto? Result, string? ErrorCode)> GenerateAndValidateParentAsync(
        SharedWellbeingAnalysisDto sharedAnalysis,
        ParentSafeWellbeingEvidenceDto parentSafeEvidence,
        ChildProfile child,
        CancellationToken cancellationToken)
    {
        var age = CalculateAge(child.DateOfBirth);
        string? lastError = null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var candidate = await geminiAiService.GenerateParentDailySummaryAsync(sharedAnalysis, parentSafeEvidence, child.ChildName, age, cancellationToken);
            if (candidate is null)
            {
                lastError = "PARENT_GENERATION_FAILED";
                continue;
            }

            var validation = validator.ValidateParentSummary(candidate, parentSafeEvidence);
            if (validation.IsValid)
            {
                candidate.IsFallback = false;
                return (candidate, null);
            }

            lastError = validation.ErrorCode;
            logger.LogWarning("Parent daily summary validation failed on attempt {Attempt}: {ErrorCode}", attempt + 1, validation.ErrorCode);
        }

        return (null, lastError);
    }

    private static DateOnly GetTodayInKolkata() => ReportingTimeZone.GetToday();

    private static int CalculateAge(DateOnly dob) => ChildProfilePolicy.CalculateAge(dob);

    private static ParentSafeWellbeingEvidenceDto ToParentSafeEvidence(WellbeingEvidenceSnapshot snapshot) => new()
    {
        ChildProfileId = snapshot.ChildProfileId,
        ReportingDate = snapshot.ReportingDate,
        ContextStartDate = snapshot.ContextStartDate,
        ContextEndDate = snapshot.ContextEndDate,
        IsSufficientForPatterns = snapshot.IsSufficientForPatterns,
        Coverage = snapshot.Coverage,
        MoodDistribution = snapshot.MoodDistribution,
        JournalSentimentDistribution = snapshot.JournalSentimentDistribution,
        EmotionIndicatorCounts = snapshot.EmotionIndicatorCounts,
        LatestAssessmentDomainSummary = snapshot.LatestAssessmentDomainSummary,
        LatestAssessmentPattern = snapshot.LatestAssessmentPattern,
        ActivityCompletionCounts = snapshot.ActivityCompletionCounts,
        Observations = snapshot.Observations,
        EvidenceRecords = snapshot.EvidenceRecords,
        MissingSources = snapshot.MissingSources
    };

    private static ChildDailyReportDto BuildFallbackChildReport(string childName, WellbeingEvidenceSnapshot evidence, bool insufficientData)
    {
        if (insufficientData)
        {
            return new ChildDailyReportDto
            {
                Greeting = $"Hi {childName},",
                ReflectionSummary = "There are not enough recent check-ins yet to build your daily reflection today.",
                StrengthsHighlighted = ["Taking time to check in whenever you feel ready is a great habit."],
                SuggestedNextSteps = ["Try a quick mood check-in or a 2-minute breathing exercise today."],
                EncouragingClosing = "You are doing great, and MindCare is here whenever you want to check in.",
                IsFallback = true
            };
        }

        return new ChildDailyReportDto
        {
            Greeting = $"Hi {childName},",
            ReflectionSummary = $"You have {evidence.TotalContextRecords} recent wellbeing check-in(s) over the past 7 days. Taking a moment to notice how you feel helps build healthy daily habits.",
            StrengthsHighlighted = ["Showing up for your daily check-ins and reflections."],
            SuggestedNextSteps = ["Take a short screen break or share one good moment from your day with someone you trust."],
            EncouragingClosing = "Keep taking things one small step at a time.",
            IsFallback = true
        };
    }

    private static ParentDailySummaryDto BuildFallbackParentSummary(string childName, ParentSafeWellbeingEvidenceDto evidence, bool insufficientData)
    {
        if (insufficientData)
        {
            return new ParentDailySummaryDto
            {
                Summary = $"Not enough recent check-in data is available for {childName} to generate a daily wellbeing summary yet.",
                ObservedPatterns = [],
                AreasForSupport = [],
                PracticalSupportIdeas = ["Invite a relaxed, low-pressure check-in when your child has free time."],
                DataLimitations = evidence.MissingSources.Count > 0 ? evidence.MissingSources : ["No records found in the 7-day context window."],
                ConfidenceLevel = "Low",
                IsFallback = true
            };
        }

        return new ParentDailySummaryDto
        {
            Summary = $"A live AI summary could not be generated right now for {childName}. Based on aggregated activity counts, {evidence.Observations.Count} factual source observation(s) were recorded in the 7-day window.",
            ObservedPatterns = evidence.IsSufficientForPatterns
                ? evidence.Observations.Where(o => o.IsPatternEligible).Select(o => o.Fact).Take(3).ToList()
                : [],
            AreasForSupport = [],
            PracticalSupportIdeas = ["Keep everyday routines steady and offer an open, calm space to talk."],
            DataLimitations = evidence.MissingSources.Count > 0 ? evidence.MissingSources : ["AI narrative generation fell back to structured factual summary."],
            ConfidenceLevel = "Low",
            IsFallback = true
        };
    }

    private static DailyWellbeingReportResult MapToResult(DailyWellbeingReport entity)
    {
        return new DailyWellbeingReportResult
        {
            ReportId = entity.Id,
            ChildProfileId = entity.ChildProfileId,
            ReportDate = entity.ReportDate,
            GenerationStatus = entity.GenerationStatus,
            GeneratedAt = entity.GeneratedAt,
            LastAttemptedAt = entity.LastAttemptedAt,
            PromptVersion = entity.PromptVersion,
            ModelName = entity.ModelName,
            ErrorCode = entity.ErrorCode,
            ChildReport = DeserializeOrDefault<ChildDailyReportDto>(entity.ChildReportJson),
            ParentSummary = DeserializeOrDefault<ParentDailySummaryDto>(entity.ParentSummaryJson),
            EvidenceSnapshot = DeserializeOrDefault<WellbeingEvidenceSnapshot>(entity.EvidenceSnapshotJson),
            DataCoverage = DeserializeOrDefault<List<DailyDataCoverage>>(entity.DataCoverageJson) ?? []
        };
    }

    private static T? DeserializeOrDefault<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
