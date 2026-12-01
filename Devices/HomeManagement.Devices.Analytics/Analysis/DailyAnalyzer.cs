using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Analysis;

/// <summary>
/// Computes the <see cref="DailyFacts"/> of a day: statistics, the comparison with the earlier days, unusual values and the forecast of the next day.
/// The numbers are computed here rather than by the language model, which is small and would get them wrong.
/// </summary>
public sealed class DailyAnalyzer(IDbContextFactory<AnalyticsDbContext> dbContextFactory, IOptions<AnalyticsOptions> options, TimeProvider timeProvider)
{
    /// <summary>
    /// A daily average this many typical spreads away from the earlier days is unusual.
    /// </summary>
    public const double UnusualZScore = 2.5;

    /// <summary>
    /// An hour this many typical spreads away from the same hour of the earlier days is a deviation.
    /// </summary>
    public const double DeviationScore = 4;

    /// <summary>
    /// Fewer earlier days than this are not enough to call a value unusual or to forecast.
    /// </summary>
    public const int MinHistoryDays = 3;

    private const int MaxDeviationsPerSeries = 2;
    private const int MaxEventValues = 4;

    // Holt's double exponential smoothing: how fast the level and the trend follow the latest days.
    private const double LevelSmoothing = 0.5;
    private const double TrendSmoothing = 0.3;

    private readonly TelemetryFlattener _flattener = new(options.Value.ExcludedProperties);

    public TimeZoneInfo TimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZoneId);

    public DateTime LocalNow => TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), TimeZone).DateTime;

    public async Task<bool> HasDataAsync(DateOnly date, CancellationToken token)
    {
        var (startUtc, endUtc) = DayRange(date, TimeZone);
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.NumericBuckets.AnyAsync(x => x.StartUtc >= startUtc && x.StartUtc < endUtc, token)
               || await dbContext.StateChanges.AnyAsync(x => x.AtUtc >= startUtc && x.AtUtc < endUtc, token)
               || await dbContext.DeviceEvents.AnyAsync(x => x.AtUtc >= startUtc && x.AtUtc < endUtc, token);
    }

    public async Task<DailyFacts> AnalyzeAsync(DateOnly date, CancellationToken token)
    {
        var baselineDays = Math.Max(1, options.Value.BaselineDays);
        var (windowStartUtc, _) = DayRange(date.AddDays(-baselineDays), TimeZone);
        var (dayStartUtc, dayEndUtc) = DayRange(date, TimeZone);

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var buckets = await dbContext.NumericBuckets
            .Where(x => x.StartUtc >= windowStartUtc && x.StartUtc < dayEndUtc)
            .ToListAsync(token);
        var statesBefore = await dbContext.StateChanges
            .Where(x => x.AtUtc < dayStartUtc)
            .GroupBy(x => new { x.DeviceId, x.Series })
            .Select(g => g.OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).First())
            .ToListAsync(token);
        var states = await dbContext.StateChanges
            .Where(x => x.AtUtc >= dayStartUtc && x.AtUtc < dayEndUtc)
            .ToListAsync(token);
        var presenceBefore = await dbContext.PresenceChanges
            .Where(x => x.AtUtc < dayStartUtc)
            .GroupBy(x => x.DeviceId)
            .Select(g => g.OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).First())
            .ToListAsync(token);
        var presence = await dbContext.PresenceChanges
            .Where(x => x.AtUtc >= dayStartUtc && x.AtUtc < dayEndUtc)
            .ToListAsync(token);
        var events = await dbContext.DeviceEvents
            .Where(x => x.AtUtc >= windowStartUtc && x.AtUtc < dayEndUtc)
            .ToListAsync(token);
        var devices = await dbContext.KnownDevices.ToListAsync(token);

        return Analyze(new AnalysisInput(date, TimeZone, baselineDays, buckets, statesBefore, states, presenceBefore, presence, events, devices), _flattener);
    }

    /// <summary>
    /// The UTC range of a local day; it is 23 or 25 hours long when the clocks change.
    /// </summary>
    public static (DateTime StartUtc, DateTime EndUtc) DayRange(DateOnly date, TimeZoneInfo zone)
        => (MidnightUtc(date, zone), MidnightUtc(date.AddDays(1), zone));

    internal static DailyFacts Analyze(AnalysisInput input, TelemetryFlattener flattener)
    {
        var names = new DeviceNames(input.Devices);
        var (dayStartUtc, dayEndUtc) = DayRange(input.Date, input.Zone);

        return new DailyFacts(
            input.Date,
            input.Buckets.Select(x => LocalDate(x.StartUtc, input.Zone)).Where(x => x < input.Date).Distinct().Count(),
            AnalyzeSeries(input, names, dayEndUtc - dayStartUtc),
            AnalyzeStates(input, names, dayStartUtc, dayEndUtc),
            AnalyzeEvents(input, names, flattener),
            AnalyzePresence(input, names, dayStartUtc, dayEndUtc));
    }

    private static List<SeriesFacts> AnalyzeSeries(AnalysisInput input, DeviceNames names, TimeSpan dayLength)
    {
        List<SeriesFacts> result = [];
        var expectedBuckets = dayLength / NumericBucket.Width;
        foreach (var series in input.Buckets.GroupBy(x => (x.DeviceId, x.Series)))
        {
            var days = series
                .GroupBy(x => LocalDate(x.StartUtc, input.Zone))
                .ToDictionary(x => x.Key, x => DayStats.Of(x, input.Zone));
            if (!days.TryGetValue(input.Date, out var day)
                // A setting or a constant, e.g. a voltage that never changes, says nothing.
                || series.Min(x => x.Min) == series.Max(x => x.Max))
            {
                continue;
            }

            var history = days.Where(x => x.Key < input.Date).OrderBy(x => x.Key).Select(x => x.Value).ToList();
            var typicalRange = history.Count > 0 ? history.Average(x => x.Max - x.Min) : day.Max - day.Min;

            double? baselineAverage = history.Count > 0 ? history.Average(x => x.Average) : null;
            double? zScore = null;
            if (history.Count >= MinHistoryDays)
            {
                var spread = Spread(StandardDeviation(history.Select(x => x.Average)), typicalRange, baselineAverage!.Value);
                zScore = (day.Average - baselineAverage.Value) / spread;
            }

            var sequence = days.Where(x => x.Key <= input.Date).OrderBy(x => x.Key).ToList();
            double? trend = sequence.Count >= MinHistoryDays
                ? Slope(sequence.Select(x => ((double)(x.Key.DayNumber - input.Date.DayNumber), x.Value.Average)).ToList())
                : null;

            var (deviceName, seriesName) = names.Series(series.Key.DeviceId, series.Key.Series);
            result.Add(new SeriesFacts(
                deviceName,
                seriesName,
                day.Average,
                day.Min,
                TimeOnly.FromDateTime(day.MinAtLocal),
                day.Max,
                TimeOnly.FromDateTime(day.MaxAtLocal),
                Math.Min(1, day.Buckets / expectedBuckets),
                days.TryGetValue(input.Date.AddDays(-1), out var previous) ? previous.Average : null,
                baselineAverage,
                zScore,
                trend,
                Forecast(input.Date.AddDays(1), sequence.Select(x => x.Value).ToList()),
                IsPower(series.Key.Series) && day.Average >= 0 ? day.EnergyWh / 1000 : null,
                FindDeviations(day, history, typicalRange)));
        }

        // The unusual readings first, so they survive when the report is shortened.
        return [.. result
            .OrderByDescending(x => x.IsUnusual)
            .ThenByDescending(x => Math.Abs(x.ZScore ?? 0))
            .ThenBy(x => x.Device, StringComparer.CurrentCulture)
            .ThenBy(x => x.Name, StringComparer.CurrentCulture)];
    }

    private static List<Deviation> FindDeviations(DayStats day, List<DayStats> history, double typicalRange)
    {
        List<(Deviation Deviation, double Score)> deviations = [];
        foreach (var (hour, value) in day.HourlyAverages)
        {
            var sameHour = history.Where(x => x.HourlyAverages.ContainsKey(hour)).Select(x => x.HourlyAverages[hour]).ToList();
            if (sameHour.Count < MinHistoryDays)
            {
                continue;
            }

            var expected = sameHour.Average();
            var score = Math.Abs(value - expected) / Spread(StandardDeviation(sameHour), typicalRange, expected);
            if (score >= DeviationScore)
            {
                deviations.Add((new Deviation(new TimeOnly(hour, 0), value, expected), score));
            }
        }

        return [.. deviations.OrderByDescending(x => x.Score).Take(MaxDeviationsPerSeries).Select(x => x.Deviation).OrderBy(x => x.Hour)];
    }

    /// <summary>
    /// The next daily average by Holt's linear trend method, and the minimum and maximum as the usual distance from the average.
    /// </summary>
    private static SeriesForecast? Forecast(DateOnly date, List<DayStats> days)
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
            date,
            average,
            average + days.Average(x => x.Min - x.Average),
            average + days.Average(x => x.Max - x.Average));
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

            var (deviceName, seriesName) = names.Series(series.Key.DeviceId, series.Key.Series);
            result.Add(new StateFacts(
                deviceName,
                seriesName,
                series.Count(),
                [.. durations.Where(x => x.Value > TimeSpan.Zero).OrderByDescending(x => x.Value).Select(x => new StateDuration(x.Key, x.Value))]));
        }

        return [.. result.OrderBy(x => x.Device, StringComparer.CurrentCulture).ThenBy(x => x.Name, StringComparer.CurrentCulture)];
    }

    private static List<EventFacts> AnalyzeEvents(AnalysisInput input, DeviceNames names, TelemetryFlattener flattener)
    {
        // Days the module was recording, so the days before it was installed do not lower the usual count.
        var recordingDays = input.Buckets
            .Select(x => LocalDate(x.StartUtc, input.Zone))
            .Concat(input.Events.Select(x => LocalDate(x.AtUtc, input.Zone)))
            .Where(x => x < input.Date)
            .ToHashSet();

        List<EventFacts> result = [];
        foreach (var key in input.Events.GroupBy(x => (x.DeviceId, x.Key)))
        {
            var today = key.Where(x => LocalDate(x.AtUtc, input.Zone) == input.Date).ToList();
            double? baselinePerDay = recordingDays.Count > 0
                ? (double)key.Count(x => recordingDays.Contains(LocalDate(x.AtUtc, input.Zone))) / recordingDays.Count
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

            result.Add(new EventFacts(names.Device(key.Key.DeviceId), names.Action(key.Key.DeviceId, key.Key.Key), today.Count, baselinePerDay, peakHour, values));
        }

        return [.. result.OrderByDescending(x => x.IsUnusual).ThenByDescending(x => x.Count).ThenBy(x => x.Device, StringComparer.CurrentCulture)];
    }

    private static List<PresenceFacts> AnalyzePresence(AnalysisInput input, DeviceNames names, DateTime dayStartUtc, DateTime dayEndUtc)
    {
        var before = input.PresenceBefore.ToDictionary(x => x.DeviceId, x => x.IsOnline, StringComparer.Ordinal);
        var changes = input.Presence.ToLookup(x => x.DeviceId, StringComparer.Ordinal);

        List<PresenceFacts> result = [];
        foreach (var deviceId in before.Keys.Union(changes.Select(x => x.Key), StringComparer.Ordinal))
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

                if (!change.IsOnline && online != false)
                {
                    outages++;
                }

                (online, since) = (change.IsOnline, change.AtUtc);
            }

            if (online == false)
            {
                offline += dayEndUtc - since;
            }

            if (offline > TimeSpan.Zero)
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

    private static DateOnly LocalDate(DateTime utc, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));

    private static bool IsPower(string series)
        => series[(series.LastIndexOf('.') + 1)..].Contains("power", StringComparison.OrdinalIgnoreCase);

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

    private static double Slope(IReadOnlyList<(double X, double Y)> points)
    {
        var meanX = points.Average(x => x.X);
        var meanY = points.Average(x => x.Y);
        var denominator = points.Sum(p => (p.X - meanX) * (p.X - meanX));
        return denominator == 0 ? 0 : points.Sum(p => (p.X - meanX) * (p.Y - meanY)) / denominator;
    }

    internal sealed record AnalysisInput(
        DateOnly Date,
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
        IReadOnlyDictionary<int, double> HourlyAverages)
    {
        public static DayStats Of(IEnumerable<NumericBucket> buckets, TimeZoneInfo zone)
        {
            var list = buckets.OrderBy(x => x.StartUtc).ToList();
            var min = list.MinBy(x => x.Min)!;
            var max = list.MaxBy(x => x.Max)!;
            return new DayStats(
                list.Sum(x => x.Sum) / list.Sum(x => x.Count),
                min.Min,
                TimeZoneInfo.ConvertTimeFromUtc(min.StartUtc, zone),
                max.Max,
                TimeZoneInfo.ConvertTimeFromUtc(max.StartUtc, zone),
                list.Count,
                // A power sensor reads a little below zero at night; that is noise, not energy.
                list.Sum(x => Math.Max(0, x.Average) * NumericBucket.Width.TotalHours),
                list.GroupBy(x => TimeZoneInfo.ConvertTimeFromUtc(x.StartUtc, zone).Hour)
                    .ToDictionary(x => x.Key, x => x.Sum(b => b.Sum) / x.Sum(b => b.Count)));
        }
    }

    /// <summary>
    /// Names of devices and actions from their twins, so the report does not show topic keys.
    /// </summary>
    private sealed class DeviceNames(IEnumerable<KnownDevice> devices)
    {
        private readonly Dictionary<string, (string Name, IReadOnlyList<DeviceAction> Actions)> _devices =
            devices.ToDictionary(x => x.DeviceId, x => (x.Name, DeviceActionsJson.Read(x.Actions)), StringComparer.Ordinal);

        public string Device(string deviceId) => _devices.TryGetValue(deviceId, out var device) ? device.Name : deviceId;

        public string Action(string deviceId, string key)
            => _devices.TryGetValue(deviceId, out var device) && device.Actions.FirstOrDefault(x => x.Command == key) is { } action ? action.Action : key;

        /// <summary>
        /// A value in JSON is named by its path, e.g. solar1.power; a whole value by its action, e.g. Get Motion.
        /// </summary>
        public (string Device, string Name) Series(string deviceId, string series)
        {
            var dot = series.IndexOf('.');
            return (Device(deviceId), dot < 0 ? Action(deviceId, series) : series[(dot + 1)..]);
        }
    }
}
