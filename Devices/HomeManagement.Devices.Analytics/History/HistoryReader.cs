using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.History;

/// <summary>
/// Builds the value of the History action: every numeric reading of the last day, in hourly points.
/// Readings are written once a minute, so the latest minute is not in it yet.
/// </summary>
public sealed class HistoryReader(IDbContextFactory<AnalyticsDbContext> dbContextFactory, IOptions<AnalyticsOptions> options, TimeProvider timeProvider)
{
    public static readonly TimeSpan SnapshotRange = TimeSpan.FromDays(1);

    public static readonly TimeSpan SnapshotResolution = TimeSpan.FromHours(1);

    /// <summary>
    /// How often the snapshot is rebuilt and published; the hub keeps the last one.
    /// </summary>
    public static readonly TimeSpan SnapshotInterval = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZoneId);
    private HistorySnapshot? _snapshot;

    /// <returns>A new snapshot, or null while the last one is younger than <see cref="SnapshotInterval"/>.</returns>
    public async Task<HistorySnapshot?> TryGetNewSnapshotAsync(CancellationToken token)
    {
        await _lock.WaitAsync(token);
        try
        {
            var now = timeProvider.GetUtcNow();
            if (_snapshot is { } last && now - last.ToUtc < SnapshotInterval)
            {
                return null;
            }

            _snapshot = await ReadSnapshotAsync(now, token);
            return _snapshot;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<HistorySnapshot> ReadSnapshotAsync(DateTimeOffset toUtc, CancellationToken token)
    {
        var fromUtc = toUtc - SnapshotRange;
        var from = fromUtc.UtcDateTime;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var buckets = await dbContext.NumericBuckets.Where(x => x.StartUtc >= from).ToListAsync(token);
        var names = new DeviceNames(await dbContext.KnownDevices.ToListAsync(token));

        List<HistoryReading> readings = [];
        foreach (var series in buckets.GroupBy(x => (x.DeviceId, x.Series)))
        {
            if (HistoryAggregator.Aggregate(series, fromUtc, SnapshotResolution, _zone) is not { } result)
            {
                continue;
            }

            var (device, name) = names.Series(series.Key.DeviceId, series.Key.Series);
            readings.Add(new HistoryReading(series.Key.DeviceId, device, series.Key.Series, name, result.Average, result.Min, result.MinAtUtc, result.Max, result.MaxAtUtc, result.Points));
        }

        return new HistorySnapshot(
            fromUtc,
            toUtc,
            (int)SnapshotResolution.TotalSeconds,
            [.. readings.OrderBy(x => x.Device, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }
}
