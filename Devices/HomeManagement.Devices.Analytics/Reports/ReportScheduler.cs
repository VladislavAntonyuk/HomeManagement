using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// Creates the report of the last 24 hours every day at <see cref="AnalyticsOptions.ReportTime"/>, or right after a start that missed it,
/// or again when it is requested, and deletes the old history once a day.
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

    // Holds at most one request.
    private readonly SemaphoreSlim _requests = new(0, 1);
    private readonly Lock _requestLock = new();

    private DateOnly? _cleanedOn;
    private DateTimeOffset _nextAttempt = DateTimeOffset.MinValue;

    /// <summary>
    /// Asks for the latest due report to be written again. It is written in the background, because the model takes longer than a command may;
    /// the current one is kept until the new one is ready.
    /// </summary>
    /// <returns>Why the report cannot be written, or null when it was requested.</returns>
    public async Task<string?> RequestAsync(CancellationToken token)
    {
        if (!llmOptions.Value.Enabled)
        {
            return "The language model is off (Llm:Enabled).";
        }

        if (!await analyzer.HasDataAsync(GetDueEndUtc(), token))
        {
            return "There is no history for the report yet.";
        }

        lock (_requestLock)
        {
            if (reports.IsGenerating || _requests.CurrentCount > 0)
            {
                return "The report is already being written.";
            }

            _requests.Release();
            return null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var isRequested = false;
        while (true)
        {
            try
            {
                if (isRequested)
                {
                    await reports.GenerateAsync(GetDueEndUtc(), stoppingToken);
                }
                else
                {
                    await CheckAsync(stoppingToken);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Failed to create the report; trying again in {Delay}.", RetryDelay);
                _nextAttempt = timeProvider.GetUtcNow() + RetryDelay;
            }

            // Until the next check is due or a report is requested; stopping throws.
            isRequested = await _requests.WaitAsync(CheckInterval, stoppingToken);
        }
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

        var endUtc = GetDueEndUtc();
        if (await reports.ExistsAsync(endUtc, token)
            // Before the module was installed there is nothing to report.
            || !await analyzer.HasDataAsync(endUtc, token))
        {
            return;
        }

        await reports.GenerateAsync(endUtc, token);
    }

    /// <summary>
    /// The end of the latest report that is due: after a long downtime the owner wants today's news, not a backlog.
    /// </summary>
    private DateTime GetDueEndUtc()
    {
        var localNow = analyzer.LocalNow;
        var today = DateOnly.FromDateTime(localNow);
        var dueDate = TimeOnly.FromDateTime(localNow) >= options.Value.ReportTime ? today : today.AddDays(-1);
        return analyzer.ToUtc(dueDate.ToDateTime(options.Value.ReportTime));
    }

    public override void Dispose()
    {
        _requests.Dispose();
        base.Dispose();
    }
}
