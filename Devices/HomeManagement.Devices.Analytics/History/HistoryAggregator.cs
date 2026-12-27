using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Shared;

namespace HomeManagement.Devices.Analytics.History;

/// <summary>
/// Turns the 5-minute or hourly buckets of a series into the points of a <see cref="HistoryReading"/>.
/// </summary>
public static class HistoryAggregator
{
    private const int Decimals = 3;

    /// <summary>
    /// Merges the buckets into points of <paramref name="resolution"/>, aligned to the local time of <paramref name="zone"/>,
    /// so an hour point starts at a full hour; buckets without readings are skipped.
    /// </summary>
    /// <returns>The points, oldest first, and the average, minimum and maximum of all of them, with the start of the buckets of the last two; null when there are no readings.</returns>
    public static (double Average, double Min, DateTimeOffset MinAtUtc, double Max, DateTimeOffset MaxAtUtc, IReadOnlyList<HistoryPoint> Points)? Aggregate(
        IEnumerable<NumericBucket> buckets,
        DateTimeOffset fromUtc,
        TimeSpan resolution,
        TimeZoneInfo zone)
    {
        List<HistoryPoint> points = [];
        double sum = 0;
        var count = 0;
        var withReadings = buckets.Where(x => x.Count > 0).ToList();
        if (withReadings.Count == 0)
        {
            return null;
        }

        foreach (var period in withReadings.GroupBy(x => PeriodStart(x.StartUtc, resolution, zone)).OrderBy(x => x.Key))
        {
            var periodSum = period.Sum(x => x.Sum);
            var periodCount = period.Sum(x => x.Count);
            // The first period may start before the range; its point starts at the range.
            var start = new DateTimeOffset(period.Key, TimeSpan.Zero);
            points.Add(new HistoryPoint(
                start < fromUtc ? fromUtc.ToUniversalTime() : start,
                Round(periodSum / periodCount),
                Round(period.Min(x => x.Min)),
                Round(period.Max(x => x.Max)),
                periodCount));

            sum += periodSum;
            count += periodCount;
        }

        var min = withReadings.MinBy(x => x.Min)!;
        var max = withReadings.MaxBy(x => x.Max)!;
        return (Round(sum / count), Round(min.Min), StartOf(min), Round(max.Max), StartOf(max), points);

        // A bucket that starts before the range counts from the start of the range, like its point.
        DateTimeOffset StartOf(NumericBucket bucket)
        {
            var start = new DateTimeOffset(bucket.StartUtc, TimeSpan.Zero);
            return start < fromUtc ? fromUtc.ToUniversalTime() : start;
        }
    }

    /// <summary>
    /// The UTC start of the period of <paramref name="resolution"/> that a bucket belongs to, counted in local time.
    /// </summary>
    public static DateTime PeriodStart(DateTime startUtc, TimeSpan resolution, TimeZoneInfo zone)
    {
        if (resolution <= NumericBucket.Width)
        {
            return startUtc;
        }

        var offset = zone.GetUtcOffset(startUtc);
        var localTicks = startUtc.Ticks + offset.Ticks;
        var localStart = new DateTime(localTicks - localTicks % resolution.Ticks);
        if (resolution > TimeSpan.FromHours(1))
        {
            // The clocks may have changed since the start of the period, e.g. at night on a day in October.
            // An hour never needs this, and the one that happens twice would become one.
            offset = zone.GetUtcOffset(localStart);
        }

        return DateTime.SpecifyKind(localStart - offset, DateTimeKind.Utc);
    }

    private static double Round(double value) => Math.Round(value, Decimals);
}
