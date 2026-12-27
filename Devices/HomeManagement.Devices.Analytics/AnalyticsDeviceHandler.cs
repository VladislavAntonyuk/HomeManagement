using System.Text.Json;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.History;
using HomeManagement.Devices.Analytics.Reports;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics;

/// <summary>
/// The analytics module as a device. It only offers values; workflows decide what to do with them.
/// Report is the latest report of the last 24 hours, as text, e.g. for a Notify step; Regenerate Report writes it again;
/// STATUS tells whether the model works; the History actions are the readings of the last day, week, month and half a year, which the hub keeps for its History page and MCP tool.
/// </summary>
public sealed class AnalyticsDeviceHandler(ReportService reports, ReportScheduler scheduler, HistoryReader history, IOptions<LlmOptions> llmOptions) : IDeviceHandler
{
    internal const string RegenerateKey = "report/regenerate";
    private const string StatusKey = "status";

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("Report", CommandType.Get, ReportService.ReportKey),
        new("Regenerate Report", CommandType.Post, RegenerateKey),
        new("STATUS", CommandType.Get, StatusKey),
        .. HistoryPeriod.All.Select(x => new DeviceAction(x.Action, CommandType.Get, x.Key))
    ];

    // The report is published when it is created; afterwards only once per start, as the broker keeps it.
    private DateTime? _publishedReportCreatedUtc;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    public async Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token)
    {
        if (command != RegenerateKey)
        {
            return new CommandResponse(false, $"Unknown command '{command}'.");
        }

        return await scheduler.RequestAsync(token) is { } error
            ? new CommandResponse(false, error)
            : new CommandResponse(true, "The report is being written; it takes a few minutes.");
    }

    public async Task<string?> ReadAsync(string key, CancellationToken token)
    {
        switch (key)
        {
            case ReportService.ReportKey:
                if (await reports.GetLatestAsync(token) is not { } report || report.CreatedUtc == _publishedReportCreatedUtc)
                {
                    return null;
                }

                _publishedReportCreatedUtc = report.CreatedUtc;
                return report.Text;
            case StatusKey:
                var latest = await reports.GetLatestAsync(token);
                return JsonSerializer.Serialize(
                    new
                    {
                        Generating = reports.IsGenerating,
                        LastReportEndUtc = latest?.EndUtc,
                        Model = llmOptions.Value switch
                        {
                            { Enabled: false } => null,
                            { Provider: LlmProvider.Rkllm } settings => settings.ModelPath,
                            var settings => settings.Model
                        },
                        LastAiResult = reports.LastAiResult
                    },
                    JsonSerializerOptions.Web);
            default:
                // Rebuilt from time to time; in between nothing is published and the hub keeps the last one.
                return HistoryPeriod.All.FirstOrDefault(x => x.Key == key) is { } period
                       && await history.TryGetNewSnapshotAsync(period, token) is { } snapshot
                    ? JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web)
                    : null;
        }
    }
}
