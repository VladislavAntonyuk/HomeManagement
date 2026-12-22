using System.Globalization;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// Creates the report of the 24 hours before a time and keeps it.
/// The Report action returns the latest one; the module never sends it anywhere, a workflow does.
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
    public const string ReportKey = "report";

    // The NPU runs one model at a time.
    private readonly SemaphoreSlim _generating = new(1, 1);

    public bool IsGenerating => _generating.CurrentCount == 0;

    /// <summary>
    /// What the last run of the model returned: "ok", or the error.
    /// </summary>
    public string? LastAiResult { get; private set; }

    public async Task<DailyReport?> GetLatestAsync(CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.DailyReports.OrderByDescending(x => x.EndUtc).FirstOrDefaultAsync(token);
    }

    public async Task<bool> ExistsAsync(DateTime endUtc, CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.DailyReports.AnyAsync(x => x.EndUtc == endUtc, token);
    }

    /// <summary>
    /// Creates the report of the 24 hours before <paramref name="endUtc"/>, keeps it and publishes it as the value of the Report action.
    /// </summary>
    public async Task GenerateAsync(DateTime endUtc, CancellationToken token)
    {
        await _generating.WaitAsync(token);
        try
        {
            // Right after a start, deleted devices are still in the database.
            await recorder.WaitForTwinsAsync(token);

            // The latest readings are still in memory.
            await recorder.FlushAsync(token);

            var culture = CultureInfo.GetCultureInfo(options.Value.Culture);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            logger.LogInformation("Creating the report of the 24 hours before {End:u}.", endUtc);
            var facts = await analyzer.AnalyzeAsync(endUtc, token);
            // A quiet day, e.g. only states changed, has no key facts; then the model gets all of them.
            var keyFacts = FactsText.Key(facts);
            var analysis = await aiWriter.WriteAsync(
                facts.From,
                facts.To,
                keyFacts.Lines.Count > 0 ? keyFacts : new KeyFacts(FactsText.All(facts), false, false, [], [], false),
                token);
            LastAiResult = analysis.Text is not null ? "ok" : analysis.Error;
            // The report is only what the model writes; without it there is none, and the scheduler tries again later.
            if (analysis.Text is null)
            {
                throw new InvalidOperationException($"The model wrote no report: {analysis.Error}");
            }

            var report = new DailyReport
            {
                EndUtc = endUtc,
                Text = analysis.Text,
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            };

            await using (var dbContext = await dbContextFactory.CreateDbContextAsync(token))
            {
                await dbContext.DailyReports.Where(x => x.EndUtc == endUtc).ExecuteDeleteAsync(token);
                dbContext.DailyReports.Add(report);
                await dbContext.SaveChangesAsync(token);
            }

            // Right away rather than at the next telemetry interval; a workflow reads it from the hub.
            await telemetryPublisher.TryPublishAsync(ReportKey, report.Text, token);
            logger.LogInformation("The report is ready ({Length} characters).", report.Text.Length);
        }
        finally
        {
            _generating.Release();
        }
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
}
