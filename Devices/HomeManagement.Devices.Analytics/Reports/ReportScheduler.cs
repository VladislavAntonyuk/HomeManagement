using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// Creates the report of the previous day at <see cref="AnalyticsOptions.ReportTime"/>, or right after a start that missed it,
/// and deletes the old history once a day.
/// </summary>
public sealed class ReportScheduler(
    ReportService reports,
    DailyAnalyzer analyzer,
    DeviceTelemetryPublisher telemetryPublisher,
    IOptions<AnalyticsOptions> options,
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
                logger.LogError(e, "Failed to create or publish the daily report; trying again in {Delay}.", RetryDelay);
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

        // Disconnected, the report could not go out, and right after a start the twins with the device names have not arrived yet.
        if (!telemetryPublisher.IsConnected)
        {
            return;
        }

        await reports.PublishPendingAsync(token);

        if (timeProvider.GetUtcNow() < _nextAttempt)
        {
            return;
        }

        // Only the latest day that is due: after a long downtime the owner wants today's news, not a backlog.
        var due = TimeOnly.FromDateTime(localNow) >= options.Value.ReportTime ? today.AddDays(-1) : today.AddDays(-2);
        if (await reports.ExistsAsync(due, token)
            // Before the module was installed there is nothing to report.
            || !await analyzer.HasDataAsync(due, token))
        {
            return;
        }

        // False while a report asked for with the Send Report command is being created; the next check sees it.
        await reports.TryGenerateAsync(due, token);
    }
}
