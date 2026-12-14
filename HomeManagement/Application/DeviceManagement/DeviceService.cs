using System.Linq.Expressions;
using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;
using Microsoft.EntityFrameworkCore;
using DeviceInfo = HomeManagement.Shared.DeviceInfo;
using DeviceTopics = HomeManagement.Shared.DeviceTopics;

namespace HomeManagement.Application.DeviceManagement;

/// <param name="ActionValues">The current values of the actions with a parameter, by action id, for those the device reports.</param>
public sealed record DeviceOverview(
    Device Device,
    DevicePresence Presence,
    DeviceInfo? Info,
    DateTimeOffset? InfoReceivedAtUtc,
    IReadOnlyList<DeviceMetricDto> Metrics,
    IReadOnlyDictionary<int, string> ActionValues);

public sealed record DeviceStatusSummary(int Total, int Online, int Offline, int NotResponding);

public sealed class DeviceService(
    IDbContextFactory<HomeManagementDbContext> dbContextFactory,
    DeviceStateStore stateStore,
    DeviceActionExecutor actionExecutor,
    DeviceHub deviceHub)
{
    /// <summary>
    /// The registered devices with their actions, without their live state.
    /// </summary>
    public async Task<List<Device>> ListAsync(SearchRequest request, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var devices = db.Devices.AsQueryable();
        if (request.DeviceName is { } deviceName)
        {
            devices = devices.Where(x => x.Name == deviceName);
        }

        var actionName = request.ActionName;
        return await devices
            .Include(x => x.Actions
                .Where(a => actionName == null || a.Action == actionName)
                .OrderBy(a => a.Action))
            .OrderBy(x => x.Name)
            .ToListAsync(token);
    }

    public async Task<List<DeviceOverview>> GetDevicesAsync(CancellationToken token = default)
        => [.. (await ListAsync(new SearchRequest(), token)).Select(GetOverview)];

    /// <summary>
    /// The device with its current presence and info. Cheap: the live state is in memory.
    /// </summary>
    public DeviceOverview GetOverview(Device device)
    {
        var info = stateStore.GetInfo(device.DeviceId);
        return new DeviceOverview(
            device,
            stateStore.GetPresence(device.DeviceId),
            info,
            info is null ? null : stateStore.GetTelemetry(device.DeviceId, DeviceTopics.InfoKey)?.ReceivedAtUtc,
            info is null ? [] : DisplayFormatter.FormatMetrics(info),
            device.Actions
                .Select(x => (x.Id, Value: actionExecutor.GetCurrentValue(device, x)))
                .Where(x => x.Value is not null)
                .ToDictionary(x => x.Id, x => x.Value!));
    }

    /// <inheritdoc cref="DeviceActionExecutor.GetCurrentValue"/>
    public string? GetCurrentValue(Device device, DeviceAction action) => actionExecutor.GetCurrentValue(device, action);

    public async Task<DeviceStatusSummary> GetStatusSummaryAsync(CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var deviceIds = await db.Devices.Select(x => x.DeviceId).ToListAsync(token);
        var counts = deviceIds.CountBy(x => stateStore.GetPresence(x).Status).ToDictionary();

        return new DeviceStatusSummary(
            deviceIds.Count,
            counts.GetValueOrDefault(DevicePresenceStatus.Online),
            counts.GetValueOrDefault(DevicePresenceStatus.Offline),
            counts.GetValueOrDefault(DevicePresenceStatus.NotResponding));
    }

    /// <param name="value">The value of the action parameter, or null for an action without one.</param>
    public Task<OperationResult> RunActionAsync(int deviceId, int actionId, string? value = null, CancellationToken token = default)
        => RunActionAsync(x => x.Id == deviceId, x => x.Id == actionId, value, Strings.Device_NotFound, Strings.Action_NotFound, token);

    /// <summary>
    /// Runs an action of a device the caller already loaded, e.g. with <see cref="ListAsync"/>.
    /// </summary>
    public async Task<OperationResult> RunActionAsync(Device device, DeviceAction action, string? value = null, CancellationToken token = default)
    {
        var result = await actionExecutor.ExecuteAsync(device, action, value, token);
        return result switch
        {
            ActionSucceeded => OperationResult.Success(result.Message),
            ActionDeviceOffline or ActionValueMissing => OperationResult.Unavailable(result.Message),
            ActionInvalidValue => OperationResult.Invalid(result.Message),
            ActionFailed => OperationResult.Failure(result.Message)
        };
    }

    public async Task<OperationResult> UpdateAsync(int id, string name, string? description, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var device = await db.Devices.AsTracking().FirstOrDefaultAsync(x => x.Id == id, token);
        if (device is null)
        {
            return OperationResult.NotFound(Strings.Device_NotFound);
        }

        name = name.Trim();
        if (await db.Devices.AnyAsync(x => x.Id != id && x.Name == name, token))
        {
            return OperationResult.Failure(string.Format(Strings.Device_NameTaken, name));
        }

        device.Name = name;
        device.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        await db.SaveChangesAsync(token);
        return OperationResult.Success(string.Format(Strings.Device_Updated, device.Name));
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var device = await db.Devices.AsTracking().Include(x => x.Actions).FirstOrDefaultAsync(x => x.Id == id, token);
        if (device is null)
        {
            return OperationResult.NotFound(Strings.Device_NotFound);
        }

        var usages = await GetWorkflowUsagesAsync(db, device, token);
        if (usages.Count > 0)
        {
            return OperationResult.Failure(string.Format(Strings.Device_UsedByWorkflows, device.Name, string.Join(", ", usages)));
        }

        db.Devices.Remove(device);
        await db.SaveChangesAsync(token);
        await deviceHub.ForgetDeviceAsync(device.DeviceId, token);
        // Its dashboard widgets were removed with it.
        stateStore.NotifyDevicesChanged();
        return OperationResult.Success(string.Format(Strings.Device_Deleted, device.Name));
    }

    public async Task<List<string>> GetWorkflowUsagesAsync(int id, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var device = await db.Devices.Include(x => x.Actions).FirstOrDefaultAsync(x => x.Id == id, token);
        return device is null ? [] : await GetWorkflowUsagesAsync(db, device, token);
    }

    private static async Task<List<string>> GetWorkflowUsagesAsync(HomeManagementDbContext db, Device device, CancellationToken token)
    {
        var actionIds = device.Actions.Select(x => x.Id).ToList();
        return await db.Workflows
            .Where(w => w.Steps.OfType<DeviceActionStep>().Any(s => actionIds.Contains(s.DeviceActionId))
                        || w.Triggers.OfType<DeviceResultTrigger>().Any(t => actionIds.Contains(t.DeviceActionId))
                        || w.Triggers.OfType<DeviceStatusTrigger>().Any(t => t.DeviceId == device.Id))
            .Select(w => w.Name)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(token);
    }

    private async Task<OperationResult> RunActionAsync(
        Expression<Func<Device, bool>> devicePredicate,
        Func<DeviceAction, bool> actionPredicate,
        string? value,
        string deviceNotFound,
        string actionNotFound,
        CancellationToken token)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var device = await db.Devices.Include(x => x.Actions).FirstOrDefaultAsync(devicePredicate, token);
        if (device is null)
        {
            return OperationResult.NotFound(deviceNotFound);
        }

        if (device.Actions.FirstOrDefault(actionPredicate) is not { } action)
        {
            return OperationResult.NotFound($"{actionNotFound} on '{device.Name}'.");
        }

        return await RunActionAsync(device, action, value, token);
    }
}
