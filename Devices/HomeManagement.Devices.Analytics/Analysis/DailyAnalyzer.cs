using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Analysis;

/// <summary>
/// Computes the <see cref="DailyFacts"/> of the 24 hours before a time: statistics, the comparison with the same 24 hours of the earlier days,
/// unusual values and the forecast of the next 24 hours.
/// The numbers are computed here rather than by the language model, which is small and would get them wrong.
/// </summary>
public sealed class DailyAnalyzer(IDbContextFactory<AnalyticsDbContext> dbContextFactory, IOptions<AnalyticsOptions> options, TimeProvider timeProvider)
{
    /// <summary>
    /// The length of a report and of each earlier period it is compared with.
    /// </summary>
    public static readonly TimeSpan Period = TimeSpan.FromDays(1);

    /// <summary>
    /// An average this many typical spreads away from the earlier periods is unusual.
    /// </summary>
    public const double UnusualZScore = 2.5;

    /// <summary>
    /// The highest or lowest reading of an hour this many typical spreads beyond the ones in the same hour of the earlier periods is a deviation.
    /// </summary>
    public const double DeviationScore = 4;

    /// <summary>
    /// Fewer earlier periods than this are not enough to call a value unusual or to forecast.
    /// </summary>
    public const int MinHistoryDays = 3;

    /// <summary>
    /// An earlier period with less data than this share of the reported one is not compared with.
    /// </summary>
    private const double MinComparableCoverage = 0.5;

    /// <summary>
    /// A reading with less data than this share of the 24 hours, e.g. a device that was offline most of the day, is not called unusual and gets no forecast:
    /// a few minutes say nothing about the day, e.g. 15 minutes of motion while someone walks past the camera.
    /// </summary>
    private const double MinAssessedCoverage = 0.25;

    private const int MaxDeviationsPerSeries = 2;

    private static readonly TimeSpan MinStateDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MinOfflineDuration = TimeSpan.FromMinutes(1);
    private const int MaxEventValues = 4;

    // Holt's double exponential smoothing: how fast the level and the trend follow the latest periods.
    private const double LevelSmoothing = 0.5;
    private const double TrendSmoothing = 0.3;

    private readonly TelemetryFlattener _flattener = new(options.Value.ExcludedProperties);
    private readonly string[] _reportExcludedProperties = options.Value.ReportExcludedProperties;

    public TimeZoneInfo TimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZoneId);

    public DateTime LocalNow => TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), TimeZone).DateTime;

    /// <summary>
    /// A local time as UTC. A time the clocks skip is moved forward to the first valid one.
    /// </summary>
    public DateTime ToUtc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (TimeZone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, TimeZone);
    }

    public async Task<bool> HasDataAsync(DateTime endUtc, CancellationToken token)
    {
        var startUtc = endUtc - Period;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.NumericBuckets.AnyAsync(x => x.StartUtc >= startUtc && x.StartUtc < endUtc, token)
               || await dbContext.StateChanges.AnyAsync(x => x.AtUtc >= startUtc && x.AtUtc < endUtc, token)
               || await dbContext.DeviceEvents.AnyAsync(x => x.AtUtc >= startUtc && x.AtUtc < endUtc, token);
    }

    /// <summary>
    /// The facts of the 24 hours before <paramref name="endUtc"/>.
    /// </summary>
    public async Task<DailyFacts> AnalyzeAsync(DateTime endUtc, CancellationToken token)
    {
        var baselineDays = Math.Max(1, options.Value.BaselineDays);
        var windowStartUtc = endUtc - (baselineDays + 1) * Period;
        var startUtc = endUtc - Period;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var buckets = await dbContext.NumericBuckets
            .Where(x => x.StartUtc >= windowStartUtc && x.StartUtc < endUtc)
            .ToListAsync(token);
        var statesBefore = await dbContext.StateChanges
            .Where(x => x.AtUtc < startUtc)
            .GroupBy(x => new { x.DeviceId, x.Series })
            .Select(g => g.OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).First())
            .ToListAsync(token);
        var states = await dbContext.StateChanges
            .Where(x => x.AtUtc >= startUtc && x.AtUtc < endUtc)
            .ToListAsync(token);
        var presenceBefore = await dbContext.PresenceChanges
            .Where(x => x.AtUtc < startUtc)
            .GroupBy(x => x.DeviceId)
            .Select(g => g.OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).First())
            .ToListAsync(token);
        var presence = await dbContext.PresenceChanges
            .Where(x => x.AtUtc >= startUtc && x.AtUtc < endUtc)
            .ToListAsync(token);
        var events = await dbContext.DeviceEvents
            .Where(x => x.AtUtc >= windowStartUtc && x.AtUtc < endUtc)
            .ToListAsync(token);
        var devices = await dbContext.KnownDevices.ToListAsync(token);

        return Analyze(new AnalysisInput(endUtc, TimeZone, baselineDays, buckets, statesBefore, states, presenceBefore, presence, events, devices), _flattener, _reportExcludedProperties);
    }

    /// <summary>
    /// The UTC range of a local day; it is 23 or 25 hours long when the clocks change.
    /// </summary>
    public static (DateTime StartUtc, DateTime EndUtc) DayRange(DateOnly date, TimeZoneInfo zone)
        => (MidnightUtc(date, zone), MidnightUtc(date.AddDays(1), zone));

    /// <param name="excludedProperties">Readings left out of the report; see <see cref="AnalyticsOptions.ReportExcludedProperties"/>.</param>
    internal static DailyFacts Analyze(AnalysisInput input, TelemetryFlattener flattener, IReadOnlyCollection<string> excludedProperties)
    {
        var names = new DeviceNames(input.Devices);
        var startUtc = input.EndUtc - Period;
        // Readings of a deleted device stay in the history until they are too old, but they are no news.
        input = input with
        {
            Buckets = [.. input.Buckets.Where(x => names.IsKnown(x.DeviceId))],
            States = [.. input.States.Where(x => names.IsKnown(x.DeviceId))],
            Events = [.. input.Events.Where(x => names.IsKnown(x.DeviceId))]
        };

        return new DailyFacts(
            TimeZoneInfo.ConvertTimeFromUtc(startUtc, input.Zone),
            TimeZoneInfo.ConvertTimeFromUtc(input.EndUtc, input.Zone),
            input.Buckets.Select(x => PeriodIndex(x.StartUtc, input.EndUtc)).Where(x => x > 0).Distinct().Count(),
            AnalyzeSeries(input, names, excludedProperties),
            AnalyzeStates(input, names, startUtc, input.EndUtc),
            AnalyzeEvents(input, names, flattener),
            AnalyzePresence(input, names, startUtc, input.EndUtc));
    }

    private static List<SeriesFacts> AnalyzeSeries(AnalysisInput input, DeviceNames names, IReadOnlyCollection<string> excludedProperties)
    {
        List<SeriesFacts> result = [];
        var expectedBuckets = Period / NumericBucket.Width;
        foreach (var series in input.Buckets.Where(x => !IsExcluded(x.Series, excludedProperties)).GroupBy(x => (x.DeviceId, x.Series)))
        {
            // 0 is the reported period, 1 the 24 hours before it, and so on.
            var periods = series
                .GroupBy(x => PeriodIndex(x.StartUtc, input.EndUtc))
                .ToDictionary(x => x.Key, x => DayStats.Of(x, input.Zone));
            if (!periods.TryGetValue(0, out var current)
                // A setting or a constant, e.g. a voltage that never changes, says nothing.
                || series.Min(x => x.Min) == series.Max(x => x.Max))
            {
                continue;
            }

            // Oldest first. A period only partly recorded, e.g. the one the module was installed in, would bend the usual values.
            var sequence = periods
                .Where(x => x.Key == 0 || x.Value.Buckets >= MinComparableCoverage * current.Buckets)
                .OrderByDescending(x => x.Key)
                .ToList();
            var history = sequence.Where(x => x.Key > 0).Select(x => x.Value).ToList();
            var typicalRange = history.Count > 0 ? history.Average(x => x.Max - x.Min) : current.Max - current.Min;

            double? baselineAverage = history.Count > 0 ? history.Average(x => x.Average) : null;
            var coverage = Math.Min(1, current.Buckets / expectedBuckets);
            var assessed = coverage >= MinAssessedCoverage;
            double? zScore = null;
            if (assessed && history.Count >= MinHistoryDays)
            {
                var spread = Spread(StandardDeviation(history.Select(x => x.Average)), typicalRange, baselineAverage!.Value);
                zScore = (current.Average - baselineAverage.Value) / spread;
            }

            var unit = Units.Of(series.Key.Series);
            // A flag, e.g. motion, has no meaningful minimum, maximum or hourly deviation, only the share of the time it was on.
            var isFlag = series.All(x => x.Min is 0 or 1 && x.Max is 0 or 1);
            var (deviceName, seriesName) = names.Series(series.Key.DeviceId, series.Key.Series);
            var facts = new SeriesFacts(
                deviceName,
                seriesName,
                unit,
                isFlag,
                Round(current.Average),
                Round(current.Min),
                current.MinAtLocal,
                Round(current.Max),
                current.MaxAtLocal,
                Round(coverage),
                periods.TryGetValue(1, out var previous) ? Round(previous.Average) : null,
                Round(baselineAverage),
                Round(zScore),
                assessed && unit == Units.Celsius ? Forecast(sequence.Select(x => x.Value).ToList()) : null,
                unit == Units.Watt && current.Average >= 0 ? Round(current.EnergyWh / 1000) : null,
                assessed && !isFlag ? FindDeviations(current, history, typicalRange, unit) : []);
            // A reading that stayed the same is news only when it usually does not, e.g. no solar power all day.
            if (current.Min != current.Max || facts.IsUnusual)
            {
                result.Add(facts);
            }
        }

        // The unusual readings first, so they survive when the report is shortened; then what a person asks first: temperatures and energy.
        return [.. result
            .OrderByDescending(x => x.IsUnusual)
            .ThenBy(x => x.Unit switch { Units.Celsius => 0, Units.Volt => 1, Units.Watt => 2, _ => 3 })
            .ThenByDescending(x => Math.Abs(x.ZScore ?? 0))
            .ThenBy(x => x.Device, StringComparer.CurrentCulture)
            .ThenBy(x => x.Name, StringComparer.CurrentCulture)];
    }

    /// <summary>
    /// Compares the highest and the lowest reading of every hour, not its average, which would hide a spike or a drop of a few minutes.
    /// </summary>
    private static List<Deviation> FindDeviations(DayStats day, List<DayStats> history, double typicalRange, string unit)
    {
        List<(Deviation Deviation, double Score)> deviations = [];
        foreach (var (hour, value) in day.Hours)
        {
            var sameHour = history.Where(x => x.Hours.ContainsKey(hour)).Select(x => x.Hours[hour]).ToList();
            if (sameHour.Count < MinHistoryDays)
            {
                continue;
            }

            // An appliance runs at another hour every day, so a power must also be beyond everything in the earlier periods.
            var peak = unit == Units.Watt && value.Max <= history.Max(x => x.Max) ? 0 : Score(value.Max, sameHour.Select(x => x.Max));
            var drop = unit == Units.Watt && value.Min >= history.Min(x => x.Min) ? 0 : -Score(value.Min, sameHour.Select(x => x.Min));
            if (Math.Max(peak, drop) >= DeviationScore)
            {
                // Only the larger one of an hour: on a much colder day both are far off, which is the same news twice.
                deviations.Add(peak >= drop
                    ? (new Deviation(TimeOnly.FromDateTime(value.MaxAtLocal), Round(value.Max), Round(sameHour.Average(x => x.Max)), true), peak)
                    : (new Deviation(TimeOnly.FromDateTime(value.MinAtLocal), Round(value.Min), Round(sameHour.Average(x => x.Min)), false), drop));
            }
        }

        return [.. deviations.OrderByDescending(x => x.Score).Take(MaxDeviationsPerSeries).Select(x => x.Deviation).OrderBy(x => x.Time)];

        double Score(double value, IEnumerable<double> usual)
        {
            var values = usual.ToList();
            var expected = values.Average();
            return (value - expected) / Spread(StandardDeviation(values), typicalRange, expected);
        }
    }

    /// <summary>
    /// The average of the next 24 hours by Holt's linear trend method, and the minimum and maximum as the usual distance from the average.
    /// </summary>
    private static SeriesForecast? Forecast(List<DayStats> days)
    {
        if (days.Count < MinHistoryDays)
        {
            return null;
        }

        var level = days[0].Average;
        var trend = days[1].Average - days[0].Average;
        foreach (var day in days.Skip(1))
        {
            var previousLevel = level;
            level = LevelSmoothing * day.Average + (1 - LevelSmoothing) * (level + trend);
            trend = TrendSmoothing * (level - previousLevel) + (1 - TrendSmoothing) * trend;
        }

        var average = level + trend;
        return new SeriesForecast(
            Round(average),
            Round(average + days.Average(x => x.Min - x.Average)),
            Round(average + days.Average(x => x.Max - x.Average)));
    }

    private static List<StateFacts> AnalyzeStates(AnalysisInput input, DeviceNames names, DateTime dayStartUtc, DateTime dayEndUtc)
    {
        var before = input.StatesBefore.ToDictionary(x => (x.DeviceId, x.Series), x => x.Value);
        List<StateFacts> result = [];
        foreach (var series in input.States.GroupBy(x => (x.DeviceId, x.Series)))
        {
            Dictionary<string, TimeSpan> durations = new(StringComparer.Ordinal);
            var current = before.GetValueOrDefault(series.Key);
            var since = dayStartUtc;
            foreach (var change in series.OrderBy(x => x.AtUtc).ThenBy(x => x.Id))
            {
                if (current is not null)
                {
                    durations[current] = durations.GetValueOrDefault(current) + (change.AtUtc - since);
                }

                (current, since) = (change.Value, change.AtUtc);
            }

            durations[current!] = durations.GetValueOrDefault(current!) + (dayEndUtc - since);

            // The first value the module sees of a state is not a change, e.g. right after it was installed.
            var changes = series.Count() - (before.ContainsKey(series.Key) ? 0 : 1);
            // A value held for a few minutes in total, e.g. a reconnect or a restart, says nothing;
            // a state left with one value only flickered.
            var lasting = durations.Where(x => x.Value >= MinStateDuration).ToList();
            if (changes == 0 || lasting.Count < 2)
            {
                continue;
            }

            var (deviceName, seriesName) = names.Series(series.Key.DeviceId, series.Key.Series);
            result.Add(new StateFacts(
                deviceName,
                seriesName,
                changes,
                [.. lasting.OrderByDescending(x => x.Value).Select(x => new StateDuration(x.Key, x.Value))]));
        }

        return [.. result.OrderBy(x => x.Device, StringComparer.CurrentCulture).ThenBy(x => x.Name, StringComparer.CurrentCulture)];
    }

    private static List<EventFacts> AnalyzeEvents(AnalysisInput input, DeviceNames names, TelemetryFlattener flattener)
    {
        // Earlier periods the module was recording in, so the time before it was installed does not lower the usual count.
        var recordingPeriods = input.Buckets
            .Select(x => PeriodIndex(x.StartUtc, input.EndUtc))
            .Concat(input.Events.Select(x => PeriodIndex(x.AtUtc, input.EndUtc)))
            .Where(x => x > 0)
            .ToHashSet();

        List<EventFacts> result = [];
        foreach (var key in input.Events.GroupBy(x => (x.DeviceId, x.Key)))
        {
            var today = key.Where(x => PeriodIndex(x.AtUtc, input.EndUtc) == 0).ToList();
            double? baselinePerDay = recordingPeriods.Count > 0
                ? (double)key.Count(x => recordingPeriods.Contains(PeriodIndex(x.AtUtc, input.EndUtc))) / recordingPeriods.Count
                : null;
            if (today.Count == 0 && baselinePerDay is not >= 1)
            {
                continue;
            }

            int? peakHour = today.Count == 0
                ? null
                : today.GroupBy(x => TimeZoneInfo.ConvertTimeFromUtc(x.AtUtc, input.Zone).Hour).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).First().Key;
            var values = today
                .SelectMany(x => flattener.GetEventProperties(x.Payload))
                .GroupBy(x => x)
                .Select(x => new EventValueCount(x.Key.Property, x.Key.Value, x.Count()))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Property, StringComparer.Ordinal)
                .ThenBy(x => x.Value, StringComparer.Ordinal)
                .Take(MaxEventValues)
                .ToList();

            result.Add(new EventFacts(names.Device(key.Key.DeviceId), names.Action(key.Key.DeviceId, key.Key.Key), today.Count, Round(baselinePerDay), peakHour, values));
        }

        return [.. result.OrderByDescending(x => x.IsUnusual).ThenByDescending(x => x.Count).ThenBy(x => x.Device, StringComparer.CurrentCulture)];
    }

    private static List<PresenceFacts> AnalyzePresence(AnalysisInput input, DeviceNames names, DateTime dayStartUtc, DateTime dayEndUtc)
    {
        var before = input.PresenceBefore.ToDictionary(x => x.DeviceId, x => x.IsOnline, StringComparer.Ordinal);
        var changes = input.Presence.ToLookup(x => x.DeviceId, StringComparer.Ordinal);

        List<PresenceFacts> result = [];
        foreach (var deviceId in before.Keys.Union(changes.Select(x => x.Key), StringComparer.Ordinal).Where(names.IsKnown))
        {
            bool? online = before.TryGetValue(deviceId, out var wasOnline) ? wasOnline : null;
            var since = dayStartUtc;
            var offline = TimeSpan.Zero;
            var outages = 0;
            foreach (var change in changes[deviceId].OrderBy(x => x.AtUtc).ThenBy(x => x.Id))
            {
                if (online == false)
                {
                    offline += change.AtUtc - since;
                }

                // A device first seen offline did not go offline while it was watched.
                if (!change.IsOnline && online == true)
                {
                    outages++;
                }

                (online, since) = (change.IsOnline, change.AtUtc);
            }

            if (online == false)
            {
                offline += dayEndUtc - since;
            }

            // A device back within a minute, e.g. after a restart, was not really offline.
            if (offline >= MinOfflineDuration)
            {
                result.Add(new PresenceFacts(names.Device(deviceId), offline, outages, online == false));
            }
        }

        return [.. result.OrderByDescending(x => x.Offline).ThenBy(x => x.Device, StringComparer.CurrentCulture)];
    }

    private static DateTime MidnightUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Where the clocks change at midnight, the day starts at the first valid time.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>
    /// Which 24-hour period before <paramref name="endUtc"/> a time is in: 0 for the last 24 hours, 1 for the 24 hours before them, and so on.
    /// </summary>
    private static int PeriodIndex(DateTime utc, DateTime endUtc) => (int)((endUtc - utc - TimeSpan.FromTicks(1)) / Period);

    /// <summary>
    /// Whether a series key ends with an excluded name, e.g. current for status.solar1.current and status.acInputCurrent, or solar1.voltage for status.solar1.voltage.
    /// </summary>
    private static bool IsExcluded(string series, IReadOnlyCollection<string> excludedProperties)
        => excludedProperties.Any(x => series.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A value with the precision a sensor has, e.g. 12.4 rather than 12.368867523845578, so the language model copies it as it is.
    /// </summary>
    internal static double Round(double value)
    {
        var magnitude = Math.Abs(value);
        var rounded = Math.Round(value, magnitude >= 100 ? 0 : magnitude >= 10 ? 1 : 2);
        // A small negative value would be -0.
        return rounded == 0 ? 0 : rounded;
    }

    private static double? Round(double? value) => value is { } x ? Round(x) : null;

    /// <summary>
    /// The typical spread of a reading. A few days of history can spread very little, so it is never smaller than a part of the daily range
    /// or of the value itself; otherwise sensor noise would look unusual.
    /// </summary>
    private static double Spread(double standardDeviation, double typicalRange, double mean)
        => Math.Max(Math.Max(standardDeviation, 0.1 * typicalRange), Math.Max(0.02 * Math.Abs(mean), 1e-6));

    private static double StandardDeviation(IEnumerable<double> values)
    {
        var list = values as IReadOnlyList<double> ?? [.. values];
        if (list.Count < 2)
        {
            return 0;
        }

        var mean = list.Average();
        return Math.Sqrt(list.Sum(x => (x - mean) * (x - mean)) / (list.Count - 1));
    }

    /// <param name="EndUtc">The end of the reported 24 hours.</param>
    internal sealed record AnalysisInput(
        DateTime EndUtc,
        TimeZoneInfo Zone,
        int BaselineDays,
        IReadOnlyList<NumericBucket> Buckets,
        IReadOnlyList<StateChange> StatesBefore,
        IReadOnlyList<StateChange> States,
        IReadOnlyList<PresenceChange> PresenceBefore,
        IReadOnlyList<PresenceChange> Presence,
        IReadOnlyList<DeviceEvent> Events,
        IReadOnlyList<KnownDevice> Devices);

    private sealed record DayStats(
        double Average,
        double Min,
        DateTime MinAtLocal,
        double Max,
        DateTime MaxAtLocal,
        int Buckets,
        double EnergyWh,
        IReadOnlyDictionary<int, Extremes> Hours)
    {
        public static DayStats Of(IEnumerable<NumericBucket> buckets, TimeZoneInfo zone)
        {
            var list = buckets.OrderBy(x => x.StartUtc).ToList();
            var extremes = Extremes.Of(list, zone);
            return new DayStats(
                list.Sum(x => x.Sum) / list.Sum(x => x.Count),
                extremes.Min,
                extremes.MinAtLocal,
                extremes.Max,
                extremes.MaxAtLocal,
                list.Count,
                // A power sensor reads a little below zero at night; that is noise, not energy.
                list.Sum(x => Math.Max(0, x.Average) * NumericBucket.Width.TotalHours),
                list.GroupBy(x => TimeZoneInfo.ConvertTimeFromUtc(x.StartUtc, zone).Hour)
                    .ToDictionary(x => x.Key, x => Extremes.Of([.. x], zone)));
        }
    }

    /// <summary>
    /// The lowest and the highest single reading and the start of the buckets they were in.
    /// </summary>
    private sealed record Extremes(double Min, DateTime MinAtLocal, double Max, DateTime MaxAtLocal)
    {
        public static Extremes Of(IReadOnlyCollection<NumericBucket> buckets, TimeZoneInfo zone)
        {
            var min = buckets.MinBy(x => x.Min)!;
            var max = buckets.MaxBy(x => x.Max)!;
            return new Extremes(
                min.Min,
                TimeZoneInfo.ConvertTimeFromUtc(min.StartUtc, zone),
                max.Max,
                TimeZoneInfo.ConvertTimeFromUtc(max.StartUtc, zone));
        }
    }
}
