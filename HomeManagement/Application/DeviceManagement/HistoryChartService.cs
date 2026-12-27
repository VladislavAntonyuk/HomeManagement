using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Application.DeviceManagement;

/// <summary>
/// A reading that can be added to the History page.
/// </summary>
/// <param name="Reading">See <see cref="HistoryReading.Reading"/>.</param>
/// <param name="Name">See <see cref="HistoryReading.Name"/>.</param>
public sealed record HistoryChartOption(Device Device, string Reading, string Name);

/// <summary>
/// The charts chosen for the History page. The readings themselves come from <see cref="HistoryService"/>.
/// </summary>
public sealed class HistoryChartService(IDbContextFactory<HomeManagementDbContext> dbContextFactory, HistoryService history)
{
    /// <summary>
    /// Raised when a chart is added, moved or deleted.
    /// </summary>
    public event Action? ChartsChanged;

    public async Task<List<HistoryChart>> ListAsync(CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        return await db.HistoryCharts
            .Include(x => x.Device)
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Id)
            .ToListAsync(token);
    }

    /// <returns>How many charts are deleted together with the device.</returns>
    public async Task<int> CountForDeviceAsync(int deviceId, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        return await db.HistoryCharts.CountAsync(x => x.DeviceId == deviceId, token);
    }

    /// <returns>The readings of all periods that have no chart yet, e.g. also one the device reported only last month.</returns>
    public async Task<List<HistoryChartOption>> GetOptionsAsync(CancellationToken token = default)
    {
        var keepers = await history.GetKeepersAsync(token);
        var readings = HistoryPeriod.All
            .Select(x => history.GetLatest(keepers, x))
            .OfType<DeviceTelemetry>()
            .SelectMany(x => history.Parse(x)?.Readings ?? [])
            .DistinctBy(x => (x.DeviceId, x.Reading));

        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var charts = (await db.HistoryCharts.Select(x => new { x.Device.DeviceId, x.Reading }).ToListAsync(token))
            .Select(x => (x.DeviceId, x.Reading))
            .ToHashSet();

        // The history of a deleted device stays until it is too old, but the hub does not show the device any more.
        var devices = await db.Devices.ToDictionaryAsync(x => x.DeviceId, token);
        return
        [
            .. readings
                .Where(x => devices.ContainsKey(x.DeviceId) && !charts.Contains((x.DeviceId, x.Reading)))
                .Select(x => new HistoryChartOption(devices[x.DeviceId], x.Reading, x.Name))
        ];
    }

    /// <summary>
    /// Adds the charts after the others of their device. One that is there already, e.g. added in another tab, stays as it is.
    /// </summary>
    public async Task<OperationResult> AddAsync(IReadOnlyCollection<HistoryChartOption> options, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var deviceIds = options.Select(x => x.Device.Id).Distinct().ToList();
        if (await db.Devices.CountAsync(x => deviceIds.Contains(x.Id), token) != deviceIds.Count)
        {
            return OperationResult.NotFound(Strings.History_DeviceGone);
        }

        var charts = await db.HistoryCharts.ToListAsync(token);
        var order = charts.Select(x => x.Order + 1).DefaultIfEmpty(0).Max();
        foreach (var option in options.Where(option => charts.All(x => x.DeviceId != option.Device.Id || x.Reading != option.Reading)))
        {
            db.HistoryCharts.Add(new HistoryChart { DeviceId = option.Device.Id, Reading = option.Reading, Name = option.Name, Order = order++ });
        }

        await db.SaveChangesAsync(token);
        ChartsChanged?.Invoke();
        return OperationResult.Success(options.Count == 1 ? Strings.History_ChartAdded : string.Format(Strings.History_ChartsAdded, options.Count));
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        if (await db.HistoryCharts.Where(x => x.Id == id).ExecuteDeleteAsync(token) == 0)
        {
            return OperationResult.NotFound(Strings.History_ChartNotFound);
        }

        ChartsChanged?.Invoke();
        return OperationResult.Success(Strings.History_ChartRemoved);
    }

    /// <summary>
    /// Moves the chart <paramref name="offset"/> places among the charts of its device, e.g. -1 to show it one place earlier.
    /// </summary>
    public async Task<OperationResult> MoveAsync(int id, int offset, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        var charts = await db.HistoryCharts
            .AsTracking()
            .Where(x => db.HistoryCharts.Any(moved => moved.Id == id && moved.DeviceId == x.DeviceId))
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Id)
            .ToListAsync(token);
        var index = charts.FindIndex(x => x.Id == id);
        if (index < 0)
        {
            return OperationResult.NotFound(Strings.History_ChartNotFound);
        }

        var chart = charts[index];
        charts.RemoveAt(index);
        charts.Insert(Math.Clamp(index + offset, 0, charts.Count), chart);
        foreach (var (order, item) in charts.Index())
        {
            item.Order = order;
        }

        await db.SaveChangesAsync(token);
        ChartsChanged?.Invoke();
        return OperationResult.Success(Strings.History_ChartMoved);
    }
}
