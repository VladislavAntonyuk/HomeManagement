using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// Creates the report of the last 24 hours every day at <see cref="AnalyticsOptions.ReportTime"/>, or right after a start that missed it,
/// and deletes the old history once a day.
/// </summary>
public sealed class ReportScheduler(
    ReportService reports,
    DailyAnalyzer analyzer,
    DeviceTelemetryPublisher telemetryPublisher,
    IOptions<AnalyticsOptions> options,
    IOptions<LlmOptions> llmOptions,
    TimeProvider timeProvider,
    ILogger<ReportScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(15);

    private DateOnly? _cleanedOn;
    private DateTimeOffset _nextAttempt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckInterval, timeProvider);
        do
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Failed to create the report; trying again in {Delay}.", RetryDelay);
                _nextAttempt = timeProvider.GetUtcNow() + RetryDelay;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CheckAsync(CancellationToken token)
    {
        var localNow = analyzer.LocalNow;
        var today = DateOnly.FromDateTime(localNow);

        if (_cleanedOn != today)
        {
            await reports.DeleteOldHistoryAsync(token);
            _cleanedOn = today;
        }

        // The report is what the model writes, so without the model there is none; the history is still recorded.
        // Right after a start the twins with the device names have not arrived yet, and a report could not be published.
        if (!llmOptions.Value.Enabled || !telemetryPublisher.IsConnected || timeProvider.GetUtcNow() < _nextAttempt)
        {
            return;
        }

        // Only the latest report that is due: after a long downtime the owner wants today's news, not a backlog.
        var dueDate = TimeOnly.FromDateTime(localNow) >= options.Value.ReportTime ? today : today.AddDays(-1);
        var endUtc = analyzer.ToUtc(dueDate.ToDateTime(options.Value.ReportTime));
        if (await reports.ExistsAsync(endUtc, token)
            // Before the module was installed there is nothing to report.
            || !await analyzer.HasDataAsync(endUtc, token))
        {
            return;
        }

        await reports.GenerateAsync(endUtc, token);
    }
}
