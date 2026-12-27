using System.Text.Json;
using HomeManagement.Infrastructure.Database;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Application.DeviceManagement;

/// <summary>
/// The history of device readings. The hub does not keep it: a device with the Get actions of <see cref="HistoryPeriod"/>, the Analytics device,
/// publishes it, and the hub has the last value like that of any other action.
/// </summary>
public sealed class HistoryService(IDbContextFactory<HomeManagementDbContext> dbContextFactory, DeviceStateStore stateStore, ILogger<HistoryService> logger)
{
    /// <returns>The ids of the devices that publish the history of others.</returns>
    public async Task<IReadOnlyList<string>> GetKeepersAsync(CancellationToken token = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.Devices
            .Where(x => x.Actions.Any(a => a.CommandType == CommandType.Get && a.Command == HistoryPeriod.Day.Key))
            .Select(x => x.DeviceId)
            .ToListAsync(token);
    }

    /// <returns>The latest history of the period, not parsed yet, or null when none was published.</returns>
    public DeviceTelemetry? GetLatest(IEnumerable<string> keepers, HistoryPeriod period)
        => keepers.Select(x => stateStore.GetTelemetry(x, period.Key)).OfType<DeviceTelemetry>().MaxBy(x => x.ReceivedAtUtc);

    /// <returns>The history, or null when the device sent something else.</returns>
    public HistorySnapshot? Parse(DeviceTelemetry telemetry)
    {
        try
        {
            return JsonSerializer.Deserialize<HistorySnapshot>(telemetry.Payload, JsonSerializerOptions.Web) is { Readings: not null } snapshot ? snapshot : null;
        }
        catch (JsonException e)
        {
            logger.LogWarning(e, "The history is not in the expected format.");
            return null;
        }
    }
}
