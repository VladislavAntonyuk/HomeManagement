using System.Globalization;
using System.Text.Json;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// The Daily Report event. <see cref="Id"/> differs for every report, so a workflow sees a report sent again as a new event.
/// </summary>
public sealed record DailyReportEvent(string Id, DateOnly Date, string Text, bool IsAiWritten);

/// <summary>
/// Creates the report of a day, keeps it, and publishes it as the Daily Report event, which a workflow sends to Telegram.
/// </summary>
public sealed class ReportService(
    TelemetryRecorder recorder,
    DailyAnalyzer analyzer,
    AiReportWriter aiWriter,
    DeviceTelemetryPublisher telemetryPublisher,
    IDbContextFactory<AnalyticsDbContext> dbContextFactory,
    IOptions<AnalyticsOptions> options,
    TimeProvider timeProvider,
    ILogger<ReportService> logger)
{
    public const string DailyReportKey = "daily-report";

    // The NPU runs one model at a time, and a second report of the same day would only replace the first.
    private readonly SemaphoreSlim _generating = new(1, 1);

    public bool IsGenerating => _generating.CurrentCount == 0;

    /// <summary>
    /// What the last run of the model returned: "ok", or the error.
    /// </summary>
    public string? LastAiResult { get; private set; }

    /// <summary>
    /// Creates and publishes the report of a day, replacing a report of the same day.
    /// </summary>
    /// <returns>False when another report is being created.</returns>
    public async Task<bool> TryGenerateAsync(DateOnly date, CancellationToken token)
    {
        if (!await _generating.WaitAsync(TimeSpan.Zero, token))
        {
            return false;
        }

        try
        {
            await GenerateAsync(date, token);
            return true;
        }
        finally
        {
            _generating.Release();
        }
    }

    /// <summary>
    /// Publishes the reports the broker did not get yet, e.g. because the module was disconnected when they were created.
    /// </summary>
    public async Task PublishPendingAsync(CancellationToken token)
    {
        if (!telemetryPublisher.IsConnected)
        {
            return;
        }

        // An old report that never went out is not news any more.
        var since = timeProvider.GetUtcNow().UtcDateTime.AddDays(-1);
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var pending = await dbContext.DailyReports.AsTracking()
            .Where(x => x.PublishedUtc == null && x.CreatedUtc >= since)
            .OrderBy(x => x.Date)
            .ToListAsync(token);
        foreach (var report in pending)
        {
            await PublishAsync(report, token);
        }

        await dbContext.SaveChangesAsync(token);
    }

    public async Task<DailyReport?> GetLatestAsync(CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.DailyReports.OrderByDescending(x => x.Date).FirstOrDefaultAsync(token);
    }

    public async Task<bool> ExistsAsync(DateOnly date, CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.DailyReports.AnyAsync(x => x.Date == date, token);
    }

    /// <summary>
    /// Deletes the history older than <see cref="AnalyticsOptions.RetentionDays"/>.
    /// </summary>
    public async Task DeleteOldHistoryAsync(CancellationToken token)
    {
        var before = timeProvider.GetUtcNow().UtcDateTime.AddDays(-Math.Max(options.Value.BaselineDays + 2, options.Value.RetentionDays));
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var deleted = await dbContext.NumericBuckets.Where(x => x.StartUtc < before).ExecuteDeleteAsync(token)
                      + await dbContext.StateChanges.Where(x => x.AtUtc < before).ExecuteDeleteAsync(token)
                      + await dbContext.DeviceEvents.Where(x => x.AtUtc < before).ExecuteDeleteAsync(token)
                      + await dbContext.PresenceChanges.Where(x => x.AtUtc < before).ExecuteDeleteAsync(token)
                      + await dbContext.DailyReports.Where(x => x.CreatedUtc < before).ExecuteDeleteAsync(token);
        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Count} records older than {Before:d}.", deleted, before);
        }
    }

    private async Task GenerateAsync(DateOnly date, CancellationToken token)
    {
        // The latest readings are still in memory.
        await recorder.FlushAsync(token);

        var culture = CultureInfo.GetCultureInfo(options.Value.Culture);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        logger.LogInformation("Creating the report of {Date}.", date);
        var facts = await analyzer.AnalyzeAsync(date, token);
        var lines = ReportFormatter.FormatFacts(facts);
        var analysis = facts.IsEmpty ? new AiAnalysis(null, null) : await aiWriter.WriteAsync(date, lines, token);
        LastAiResult = analysis.Text is not null ? "ok" : analysis.Error;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var report = await dbContext.DailyReports.AsTracking().FirstOrDefaultAsync(x => x.Date == date, token);
        if (report is null)
        {
            report = new DailyReport { Date = date, Text = string.Empty };
            dbContext.DailyReports.Add(report);
        }

        report.Text = ReportFormatter.FormatMessage(date, analysis.Text, analysis.Error, lines);
        report.IsAiWritten = analysis.Text is not null;
        report.CreatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        report.PublishedUtc = null;

        await PublishAsync(report, token);
        await dbContext.SaveChangesAsync(token);
        logger.LogInformation("The report of {Date} is ready ({Length} characters, AI: {IsAiWritten}).", date, report.Text.Length, report.IsAiWritten);
    }

    private async Task PublishAsync(DailyReport report, CancellationToken token)
    {
        var payload = JsonSerializer.Serialize(
            new DailyReportEvent(Guid.NewGuid().ToString("N"), report.Date, report.Text, report.IsAiWritten),
            JsonSerializerOptions.Web);
        if (await telemetryPublisher.TryPublishEventAsync(DailyReportKey, payload, token))
        {
            report.PublishedUtc = timeProvider.GetUtcNow().UtcDateTime;
        }
    }
}
