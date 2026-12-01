using System.Text.Json;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.History;
using HomeManagement.Devices.Analytics.Reports;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics;

/// <summary>
/// The analytics module as a device. It only offers values; workflows decide what to do with them.
/// Report is the latest report of the last 24 hours, as text, e.g. for a Notify step;
/// STATUS tells whether the model works; History is the last day of readings, which the hub keeps for its MCP tool.
/// </summary>
public sealed class AnalyticsDeviceHandler(ReportService reports, HistoryReader history, IOptions<LlmOptions> llmOptions) : IDeviceHandler
{
    private const string StatusKey = "status";
    private const string HistoryKey = "history";

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("Report", CommandType.Get, ReportService.ReportKey),
        new("STATUS", CommandType.Get, StatusKey),
        new("History", CommandType.Get, HistoryKey)
    ];

    // The report is published when it is created; afterwards only once per start, as the broker keeps it.
    private DateTime? _publishedReportCreatedUtc;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    public Task<CommandResponse> ExecuteAsync(string command, CancellationToken token)
        => Task.FromResult(new CommandResponse(false, $"Unknown command '{command}'."));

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
            case HistoryKey:
                // Rebuilt every few minutes; in between nothing is published and the hub keeps the last one.
                return await history.TryGetNewSnapshotAsync(token) is { } snapshot
                    ? JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web)
                    : null;
            case StatusKey:
                var latest = await reports.GetLatestAsync(token);
                return JsonSerializer.Serialize(
                    new
                    {
                        Generating = reports.IsGenerating,
                        LastReportEndUtc = latest?.EndUtc,
                        LastReportAiWritten = latest?.IsAiWritten,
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
                return null;
        }
    }
}
