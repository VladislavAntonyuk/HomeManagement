using System.Globalization;
using System.Text.Json;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Reports;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics;

/// <summary>
/// The analytics module as a device: the Daily Report event, which a workflow sends to Telegram,
/// a command that creates the report of yesterday now, and its status.
/// </summary>
public sealed class AnalyticsDeviceHandler(
    ReportService reports,
    DailyAnalyzer analyzer,
    IOptions<LlmOptions> llmOptions,
    IHostApplicationLifetime lifetime,
    ILogger<AnalyticsDeviceHandler> logger) : IDeviceHandler
{
    private const string StatusKey = "status";
    private const string SendReportKey = "report/send";

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("Daily Report", CommandType.Event, ReportService.DailyReportKey),
        new("STATUS", CommandType.Get, StatusKey),
        new("Send Report", CommandType.Post, SendReportKey)
    ];

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    public Task<CommandResponse> ExecuteAsync(string command, CancellationToken token)
    {
        // DeviceAgent only sends commands of Post actions.
        if (reports.IsGenerating)
        {
            return Task.FromResult(new CommandResponse(false, "A report is being created already."));
        }

        // The model takes minutes, longer than a command may run, so the report arrives later as the Daily Report event.
        var date = DateOnly.FromDateTime(analyzer.LocalNow).AddDays(-1);
        _ = Task.Run(async () =>
        {
            try
            {
                await reports.TryGenerateAsync(date, lifetime.ApplicationStopping);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Failed to create the report of {Date}.", date);
            }
        }, CancellationToken.None);

        return Task.FromResult(new CommandResponse(true, $"Creating the report of {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}; it arrives as the Daily Report event."));
    }

    public async Task<string?> ReadAsync(string key, CancellationToken token)
    {
        if (key != StatusKey)
        {
            return null;
        }

        var latest = await reports.GetLatestAsync(token);
        return JsonSerializer.Serialize(
            new
            {
                Generating = reports.IsGenerating,
                LastReportDate = latest?.Date,
                LastReportAiWritten = latest?.IsAiWritten,
                LastReportPublished = latest?.PublishedUtc is not null,
                Model = llmOptions.Value switch
                {
                    { Enabled: false } => null,
                    { Provider: LlmProvider.Rkllm } settings => settings.ModelPath,
                    var settings => settings.Model
                },
                LastAiResult = reports.LastAiResult
            },
            JsonSerializerOptions.Web);
    }
}
