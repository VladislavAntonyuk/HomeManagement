using System.ComponentModel;
using System.Text.Json;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Infrastructure.Database;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace HomeManagement.Infrastructure.Mcp;

/// <param name="FromUtc">The start of the history the device keeps for the hub; null on error.</param>
/// <param name="ToUtc">When that history was built.</param>
/// <param name="ResolutionSeconds">The length of a point.</param>
/// <param name="Readings">The readings of the device as the device that keeps the history sent them.</param>
/// <param name="Error">Why there is no history, with the devices or readings that have one; null on success.</param>
public record McpDeviceHistory(DateTimeOffset? FromUtc, DateTimeOffset? ToUtc, int? ResolutionSeconds, IReadOnlyList<JsonElement> Readings, string? Error)
{
    public static McpDeviceHistory Failure(string error) => new(null, null, null, [], error);
}

/// <summary>
/// The history of device readings for AI agents.
/// The hub does not keep it: a device with a <see cref="HistoryKey"/> Get action, the Analytics device, publishes the last day of every reading,
/// and the tool picks a device's readings from the last value the hub received.
/// </summary>
[McpServerToolType]
public class DeviceHistoryMcpTools
{
    public const string HistoryKey = "history";

    [McpServerTool(UseStructuredContent = true, ReadOnly = true)]
    [Description("Returns the history of the last 24 hours of the numeric readings of a device, e.g. temperature, battery level or solar power: " +
                 "the average, lowest and highest single reading of each hour (oldest first, times in UTC) and of the whole day, with the time of the lowest and the highest one. " +
                 "Hours without readings, e.g. while the device was offline, are missing. " +
                 "When the device or reading has no history, the error lists the ones that have.")]
    public static async Task<McpDeviceHistory> GetDeviceHistory(
        [Description("Device name or id, e.g. Outdoor Temperature And Humidity")] string device,
        DeviceStateStore stateStore,
        IDbContextFactory<HomeManagementDbContext> dbContextFactory,
        CancellationToken token,
        [Description("Only this reading, e.g. temperature or status.temperature; all readings of the device by default")] string? reading = null)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var keepers = await dbContext.Devices
            .Where(x => x.Actions.Any(a => a.CommandType == CommandType.Get && a.Command == HistoryKey))
            .Select(x => x.DeviceId)
            .ToListAsync(token);
        if (keepers.Select(x => stateStore.GetTelemetry(x, HistoryKey)).OfType<DeviceTelemetry>().MaxBy(x => x.ReceivedAtUtc) is not { } telemetry)
        {
            return McpDeviceHistory.Failure("No history yet: no device with a History action has published it. Run the Analytics device.");
        }

        try
        {
            using var document = JsonDocument.Parse(telemetry.Payload);
            var root = document.RootElement;
            var all = root.GetProperty("readings").EnumerateArray().ToList();

            var ofDevice = all.Where(x => Matches(device, x, "deviceId", "device")).ToList();
            if (ofDevice.Count == 0)
            {
                return McpDeviceHistory.Failure(
                    $"No history of device '{device}'. Devices with history: {string.Join(", ", all.Select(x => Text(x, "device")).Distinct())}.");
            }

            var readings = reading is null ? ofDevice : ofDevice.Where(x => Matches(reading, x, "reading", "name")).ToList();
            if (readings.Count == 0)
            {
                return McpDeviceHistory.Failure(
                    $"No history of '{reading}' of '{Text(ofDevice[0], "device")}'. Its readings: {string.Join(", ", ofDevice.Select(x => Text(x, "reading")))}.");
            }

            return new McpDeviceHistory(
                root.GetProperty("fromUtc").GetDateTimeOffset(),
                root.GetProperty("toUtc").GetDateTimeOffset(),
                root.GetProperty("resolutionSeconds").GetInt32(),
                [.. readings.Select(x => x.Clone())],
                null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return McpDeviceHistory.Failure($"The history is not in the expected format: {e.Message}");
        }
    }

    private static bool Matches(string value, JsonElement reading, string idProperty, string nameProperty)
        => string.Equals(value.Trim(), Text(reading, idProperty), StringComparison.OrdinalIgnoreCase)
           || string.Equals(value.Trim(), Text(reading, nameProperty), StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
