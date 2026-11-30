using DotNet_Project.Data;
using DotNet_Project.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNet_Project.Services;

public class DailyWellbeingBackgroundService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DailyWellbeingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var enabled = configuration.GetValue<bool?>("DailyWellbeing:Enabled") ?? true;
        if (!enabled)
        {
            logger.LogInformation("DailyWellbeingBackgroundService is disabled by configuration.");
            return;
        }

        var pollMinutes = Math.Clamp(configuration.GetValue<int?>("DailyWellbeing:WorkerPollIntervalMinutes") ?? 15, 1, 120);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "DailyWellbeingBackgroundService iteration failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(pollMinutes), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default, DateTime? utcNowOverride = null)
    {
        var istZone = WeeklyInsightService.GetKolkataTimeZone();
        var utcNow = utcNowOverride ?? DateTime.UtcNow;
        var istNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), istZone);
        var todayIst = DateOnly.FromDateTime(istNow);

        var executionTimeStr = configuration["DailyWellbeing:ExecutionTimeIst"] ?? "20:00";
        if (!TimeOnly.TryParse(executionTimeStr, out var executionTime))
        {
            executionTime = new TimeOnly(20, 0);
        }

        if (TimeOnly.FromDateTime(istNow) < executionTime)
        {
            return 0;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var analysisService = scope.ServiceProvider.GetRequiredService<IDailyWellbeingAnalysisService>();

        var completedChildIds = await db.DailyWellbeingReports
            .AsNoTracking()
            .Where(r => r.ReportDate == todayIst && r.GenerationStatus == DailyReportStatuses.Completed)
            .Select(r => r.ChildProfileId)
            .ToListAsync(cancellationToken);

        var eligibleChildIds = await db.ChildProfiles
            .AsNoTracking()
            .Where(c => !completedChildIds.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        var processed = 0;
        foreach (var childId in eligibleChildIds)
        {
            if (cancellationToken.IsCancellationRequested) break;

            try
            {
                await analysisService.GetOrGenerateDailyReportAsync(childId, todayIst, forceRegenerate: false, cancellationToken);
                processed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Failed to generate scheduled daily wellbeing report for child {ChildProfileId}.", childId);
            }
        }

        return processed;
    }
}
