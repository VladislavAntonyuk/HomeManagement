using HomeManagement.Devices.Analytics.Data;

namespace HomeManagement.Devices.Analytics.History;

/// <summary>
/// Turns the 5-minute buckets of a series into the points of a <see cref="HistoryReading"/>.
/// </summary>
public static class HistoryAggregator
{
    private const int Decimals = 3;

    /// <summary>
    /// Merges the buckets into points of <paramref name="resolution"/>, aligned to the local time of <paramref name="zone"/>,
    /// so an hour point starts at a full hour; buckets without readings are skipped.
    /// </summary>
    /// <returns>The points, oldest first, and the average, minimum and maximum of all of them; null when there are no readings.</returns>
    public static (double Average, double Min, double Max, IReadOnlyList<HistoryPoint> Points)? Aggregate(
        IEnumerable<NumericBucket> buckets,
        DateTimeOffset fromUtc,
        TimeSpan resolution,
        TimeZoneInfo zone)
    {
        List<HistoryPoint> points = [];
        double sum = 0;
        var count = 0;
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;

        foreach (var period in buckets.Where(x => x.Count > 0).GroupBy(x => PeriodStart(x.StartUtc, resolution, zone)).OrderBy(x => x.Key))
        {
            var periodSum = period.Sum(x => x.Sum);
            var periodCount = period.Sum(x => x.Count);
            var periodMin = period.Min(x => x.Min);
            var periodMax = period.Max(x => x.Max);
            // The first period may start before the range; its point starts at the range.
            var start = new DateTimeOffset(period.Key, TimeSpan.Zero);
            points.Add(new HistoryPoint(
                start < fromUtc ? fromUtc.ToUniversalTime() : start,
                Round(periodSum / periodCount),
                Round(periodMin),
                Round(periodMax),
                periodCount));

            sum += periodSum;
            count += periodCount;
            min = Math.Min(min, periodMin);
            max = Math.Max(max, periodMax);
        }

        return count == 0 ? null : (Round(sum / count), Round(min), Round(max), points);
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
        return new DateTime(localTicks - localTicks % resolution.Ticks - offset.Ticks, DateTimeKind.Utc);
    }

    private static double Round(double value) => Math.Round(value, Decimals);
}
