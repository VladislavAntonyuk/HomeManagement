using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Application.DeviceManagement;

/// <summary>
/// Keeps devices and their actions in the database in sync with the twins devices publish.
/// </summary>
public sealed class DeviceRegistry(
    IDbContextFactory<HomeManagementDbContext> dbContextFactory,
    ILogger<DeviceRegistry> logger)
{
    public async Task RegisterAsync(string deviceId, DeviceTwin twin, CancellationToken token = default)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var device = await dbContext.Devices.AsTracking()
                         .Include(x => x.Actions)
                         .FirstOrDefaultAsync(x => x.DeviceId == deviceId, token)
                     ?? await AdoptLegacyDeviceAsync(dbContext, deviceId, twin.Name, token);

        if (device is null)
        {
            device = new Device
            {
                Name = await GetUniqueNameAsync(dbContext, twin.Name, deviceId, token),
                DeviceId = deviceId
            };
            dbContext.Devices.Add(device);
            logger.LogInformation("Registered device '{Name}' ({DeviceId}).", device.Name, deviceId);
        }

        await SyncActionsAsync(dbContext, device, twin.Actions, token);
        await dbContext.SaveChangesAsync(token);
    }

    /// <summary>
    /// Devices added before MQTT had their HTTP address as id. They are matched by name so their workflows keep working.
    /// </summary>
    private async Task<Device?> AdoptLegacyDeviceAsync(HomeManagementDbContext dbContext, string deviceId, string name, CancellationToken token)
    {
        var device = await dbContext.Devices.AsTracking()
            .Include(x => x.Actions)
            .FirstOrDefaultAsync(x => x.Name == name && x.DeviceId.Contains("://"), token);
        if (device is not null)
        {
            logger.LogInformation("Device '{Name}' moved from '{Address}' to MQTT id '{DeviceId}'.", name, device.DeviceId, deviceId);
            device.DeviceId = deviceId;
        }

        return device;
    }

    private static async Task<string> GetUniqueNameAsync(HomeManagementDbContext dbContext, string name, string deviceId, CancellationToken token)
    {
        return await dbContext.Devices.AnyAsync(x => x.Name == name, token)
            ? $"{name} ({deviceId})"
            : name;
    }

    private async Task SyncActionsAsync(HomeManagementDbContext dbContext, Device device, IEnumerable<Shared.DeviceAction> twinActions, CancellationToken token)
    {
        var reported = twinActions
            .DistinctBy(x => x.Command, StringComparer.Ordinal)
            .ToDictionary(x => x.Command, StringComparer.Ordinal);

        foreach (var (command, action) in reported)
        {
            var existing = device.Actions.FirstOrDefault(x => x.Command == command);
            if (existing is null)
            {
                device.Actions.Add(new Infrastructure.Database.Entities.DeviceAction
                {
                    Action = action.Action,
                    Command = command,
                    CommandType = action.CommandType,
                    Parameter = action.Parameter
                });
                continue;
            }

            existing.Action = action.Action;
            existing.CommandType = action.CommandType;
            existing.Parameter = action.Parameter;
        }

        var removed = device.Actions.Where(x => !reported.ContainsKey(x.Command)).ToList();
        if (removed.Count == 0)
        {
            return;
        }

        // The steps and widgets of moved actions are not saved yet, so they are left out of the usages below.
        var movedIds = await MoveToParameterActionsAsync(dbContext, device, removed, token);

        var removedIds = removed.Where(x => x.Id != 0).Select(x => x.Id).ToList();
        var notMovedIds = removedIds.Except(movedIds).ToList();
        var usedIds = await dbContext.Set<DeviceActionStep>()
            .Where(x => notMovedIds.Contains(x.DeviceActionId))
            .Select(x => x.DeviceActionId)
            .Concat(dbContext.Set<DeviceResultTrigger>()
                .Where(x => removedIds.Contains(x.DeviceActionId))
                .Select(x => x.DeviceActionId))
            .Concat(dbContext.DashboardWidgets
                .Where(x => notMovedIds.Contains(x.DeviceActionId))
                .Select(x => x.DeviceActionId))
            .ToHashSetAsync(token);

        foreach (var action in removed)
        {
            if (usedIds.Contains(action.Id))
            {
                logger.LogWarning("Device '{Name}' no longer reports action '{Action}', but it is kept because workflows or dashboard widgets use it.", device.Name, action.Action);
                continue;
            }

            device.Actions.Remove(action);
        }
    }

    /// <summary>
    /// A device that replaces a button per value with one action that takes a parameter, e.g. "target/55" with "target",
    /// keeps the workflow steps and dashboard widgets of the old actions: they move to the new action with the value of the old key.
    /// Only a key whose last segment is a valid value of the new action moves, so nothing changes meaning.
    /// </summary>
    /// <returns>The ids of the old actions whose steps and widgets moved.</returns>
    private async Task<IReadOnlyCollection<int>> MoveToParameterActionsAsync(
        HomeManagementDbContext dbContext,
        Device device,
        IReadOnlyList<Infrastructure.Database.Entities.DeviceAction> removed,
        CancellationToken token)
    {
        var moves = new Dictionary<int, (Infrastructure.Database.Entities.DeviceAction Target, string Value)>();
        foreach (var action in removed.Where(x => x.Id != 0 && x.CommandType == Shared.CommandType.Post))
        {
            var separator = action.Command.LastIndexOf('/');
            if (separator <= 0
                || device.Actions.FirstOrDefault(x => x.Command == action.Command[..separator]) is not { Parameter: { } parameter, CommandType: Shared.CommandType.Post } target
                || !parameter.TryNormalize(action.Command[(separator + 1)..], out var value, out _))
            {
                continue;
            }

            moves[action.Id] = (target, value);
        }

        if (moves.Count == 0)
        {
            return [];
        }

        var ids = moves.Keys.ToList();
        var steps = await dbContext.Set<DeviceActionStep>().AsTracking()
            .Where(x => ids.Contains(x.DeviceActionId))
            .ToListAsync(token);
        foreach (var step in steps)
        {
            var (target, value) = moves[step.DeviceActionId];
            step.DeviceAction = target;
            step.Value = value;
        }

        // A widget runs its action without a value, so a widget of an old action becomes one of the new action, which shows a control.
        // Two old actions of one widget each, e.g. ON and OFF, become one widget: the first keeps its title and place.
        var widgets = await dbContext.DashboardWidgets.AsTracking()
            .Where(x => ids.Contains(x.DeviceActionId))
            .OrderBy(x => x.Order)
            .ToListAsync(token);
        var targets = await dbContext.DashboardWidgets
            .Where(x => x.DeviceAction.DeviceId == device.Id)
            .Select(x => x.DeviceActionId)
            .ToHashSetAsync(token);
        var widgetTargets = new HashSet<Infrastructure.Database.Entities.DeviceAction>(
            device.Actions.Where(x => x.Id != 0 && targets.Contains(x.Id)),
            ReferenceEqualityComparer.Instance);
        foreach (var widget in widgets)
        {
            var (target, _) = moves[widget.DeviceActionId];
            if (!widgetTargets.Add(target))
            {
                dbContext.DashboardWidgets.Remove(widget);
                continue;
            }

            widget.DeviceAction = target;
        }

        // The moved steps and widgets still have the key of the old action until the change tracker sees the new navigation,
        // and removing the old action would then sever them.
        dbContext.ChangeTracker.DetectChanges();

        logger.LogInformation(
            "Device '{Name}' moved {Steps} workflow steps and {Widgets} dashboard widgets to actions with a parameter.",
            device.Name, steps.Count, widgets.Count);
        return moves.Keys;
    }
}
