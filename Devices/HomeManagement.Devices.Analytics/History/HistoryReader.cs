using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.History;

/// <summary>
/// Builds the values of the History actions: every numeric reading of a <see cref="HistoryPeriod"/>.
/// Readings are written once a minute, so the latest minute is not in it yet.
/// </summary>
public sealed class HistoryReader(IDbContextFactory<AnalyticsDbContext> dbContextFactory, IOptions<AnalyticsOptions> options, TimeProvider timeProvider)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZoneId);
    private readonly Dictionary<HistoryPeriod, DateTimeOffset> _builtUtc = [];

    /// <returns>A new snapshot, or null while the last one is younger than <see cref="HistoryPeriod.RefreshInterval"/>.</returns>
    public async Task<HistorySnapshot?> TryGetNewSnapshotAsync(HistoryPeriod period, CancellationToken token)
    {
        await _lock.WaitAsync(token);
        try
        {
            var now = timeProvider.GetUtcNow();
            if (_builtUtc.TryGetValue(period, out var last) && now - last < period.RefreshInterval)
            {
                return null;
            }

            var snapshot = await ReadSnapshotAsync(period, now, token);
            _builtUtc[period] = now;
            return snapshot;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<HistorySnapshot> ReadSnapshotAsync(HistoryPeriod period, DateTimeOffset toUtc, CancellationToken token)
    {
        var fromUtc = toUtc - period.Range;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var names = new DeviceNames(await dbContext.KnownDevices.ToListAsync(token));

        // A day is read from the 5-minute buckets, a longer period from the hourly ones.
        var isHourly = period.Range > HistoryPeriod.Day.Range;
        List<HistoryReading> readings = [];
        await foreach (var series in ReadSeriesAsync(dbContext, fromUtc.UtcDateTime, isHourly, token))
        {
            if (HistoryAggregator.Aggregate(series, fromUtc, period.Resolution, _zone) is not { } result)
            {
                continue;
            }

            var (deviceId, key) = (series[0].DeviceId, series[0].Series);
            var (device, name) = names.Series(deviceId, key);
            var unit = Units.Of(key);
            readings.Add(new HistoryReading(
                deviceId, device, key, name, unit.Length == 0 ? null : unit, result.Average, result.Min, result.MinAtUtc, result.Max, result.MaxAtUtc, result.Points));
        }

        if (isHourly)
        {
            for (var i = 0; i < readings.Count; i++)
            {
                readings[i] = await WithExactTimesAsync(dbContext, readings[i], token);
            }
        }

        return new HistorySnapshot(
            fromUtc,
            toUtc,
            (int)period.Resolution.TotalSeconds,
            [.. readings.OrderBy(x => x.Device, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }

    /// <summary>
    /// Reads the buckets one series at a time, so half a year of all devices is never in memory at once.
    /// </summary>
    private static async IAsyncEnumerable<List<NumericBucket>> ReadSeriesAsync(
        AnalyticsDbContext dbContext,
        DateTime from,
        bool isHourly,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var buckets = isHourly
            ? dbContext.HourlyBuckets
                .Where(x => x.StartUtc >= from)
                .OrderBy(x => x.DeviceId).ThenBy(x => x.Series).ThenBy(x => x.StartUtc)
                .Select(x => new NumericBucket { DeviceId = x.DeviceId, Series = x.Series, StartUtc = x.StartUtc, Count = x.Count, Sum = x.Sum, Min = x.Min, Max = x.Max })
            : dbContext.NumericBuckets
                .Where(x => x.StartUtc >= from)
                .OrderBy(x => x.DeviceId).ThenBy(x => x.Series).ThenBy(x => x.StartUtc);

        List<NumericBucket> series = [];
        await foreach (var bucket in buckets.AsAsyncEnumerable().WithCancellation(token))
        {
            if (series.Count > 0 && (series[0].DeviceId != bucket.DeviceId || series[0].Series != bucket.Series))
            {
                yield return series;
                series = [];
            }

            series.Add(bucket);
        }

        if (series.Count > 0)
        {
            yield return series;
        }
    }

    /// <summary>
    /// The hourly buckets only tell the hour of the lowest and the highest reading; the 5-minute buckets of that hour tell the rest.
    /// </summary>
    private static async Task<HistoryReading> WithExactTimesAsync(AnalyticsDbContext dbContext, HistoryReading reading, CancellationToken token)
    {
        var minAt = await InHour(reading.MinAtUtc).OrderBy(x => x.Min).ThenBy(x => x.StartUtc).Select(x => (DateTime?)x.StartUtc).FirstOrDefaultAsync(token);
        var maxAt = await InHour(reading.MaxAtUtc).OrderByDescending(x => x.Max).ThenBy(x => x.StartUtc).Select(x => (DateTime?)x.StartUtc).FirstOrDefaultAsync(token);
        return reading with
        {
            MinAtUtc = minAt is { } min ? new DateTimeOffset(min, TimeSpan.Zero) : reading.MinAtUtc,
            MaxAtUtc = maxAt is { } max ? new DateTimeOffset(max, TimeSpan.Zero) : reading.MaxAtUtc
        };

        IQueryable<NumericBucket> InHour(DateTimeOffset hourUtc)
        {
            var start = hourUtc.UtcDateTime;
            var end = start + HourlyBucket.Width;
            return dbContext.NumericBuckets.Where(x => x.DeviceId == reading.DeviceId && x.Series == reading.Reading && x.StartUtc >= start && x.StartUtc < end);
        }
    }
}
