using System.Text.Json;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Shared;

namespace HomeManagement.Devices.Analytics.Tests;

public class DailyAnalyzerTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    private static readonly DateOnly Day = new(2026, 11, 30);
    private static readonly TelemetryFlattener Flattener = new([]);
    private static readonly HashSet<string> NotExcluded = [];

    private static readonly KnownDevice Outdoor = Device("outdoor", "Outdoor", new DeviceAction("STATUS", CommandType.Get, "status"));
    private static readonly KnownDevice Frigate = Device(
        "frigate-module",
        "Frigate",
        new DeviceAction("Detection", CommandType.Event, "detection"),
        new DeviceAction("garden State", CommandType.Get, "cameras/garden"));

    private static readonly KnownDevice[] OtherDevices = [Device("fridge", "fridge"), Device("camera", "camera"), Device("lamp", "lamp"), Device("bluetti", "bluetti"), Device("detector", "detector")];

    [Fact]
    public void Analyze_DayLikeTheEarlierOnes_IsNotUnusualAndHasForecast()
    {
        // A daily cycle of 0..10 degrees that gets 1 degree colder every day.
        var buckets = Enumerable.Range(0, 8)
            .SelectMany(d => DayOf(Day.AddDays(d - 7), hour => 5 - 5 * Math.Cos(hour / 24.0 * 2 * Math.PI) - (d - 7)))
            .ToList();

        var facts = Analyze(buckets);

        var series = Assert.Single(facts.Series);
        Assert.Equal("Outdoor", series.Device);
        Assert.Equal("temperature", series.Name);
        Assert.Equal("°C", series.Unit);
        Assert.False(series.IsUnusual);
        Assert.Equal(5, series.Average, 1);
        Assert.Equal(0, series.Min, 1);
        Assert.Equal(new DateTime(2026, 11, 30, 0, 0, 0), series.MinAt);
        Assert.Equal(new DateTime(2026, 11, 30, 12, 0, 0), series.MaxAt);
        Assert.Equal(6, series.PreviousAverage!.Value, 1);
        Assert.Equal(1, series.Coverage, 2);
        Assert.Equal(7, facts.BaselineDays);

        var forecast = series.Forecast!;
        Assert.Equal(4, forecast.Average, 1);
        Assert.Equal(-1, forecast.Min, 1);
        Assert.Equal(9, forecast.Max, 1);
    }

    [Fact]
    public void Analyze_ColdDayAndHourlySpike_IsUnusual()
    {
        var buckets = Enumerable.Range(0, 7)
            .SelectMany(d => DayOf(Day.AddDays(d - 7), hour => 5 + Math.Sin(hour) + d * 0.1))
            .Concat(DayOf(Day, hour => hour == 14 ? 30 : -5 + Math.Sin(hour)))
            .ToList();

        var series = Assert.Single(Analyze(buckets).Series);

        Assert.True(series.ZScore < -DailyAnalyzer.UnusualZScore);
        Assert.True(series.IsUnusual);
        Assert.Contains(series.Deviations, x => x.Time == new TimeOnly(14, 0) && x.Value == 30 && x.IsHigh);
    }

    [Fact]
    public void Analyze_ShortVoltageDropAndSurge_AreReportedAsMeasured()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var buckets = Enumerable.Range(0, 8)
            .SelectMany(d => DayOf(Day.AddDays(d - 7), hour => 228 + hour % 5, series: "status.voltage", deviceId: "detector"))
            .ToList();
        // One reading of the 30 in 5 minutes each, which hardly changes the average.
        SetExtremes(buckets.Single(x => x.StartUtc == start.AddHours(18).AddMinutes(40)), min: 180, max: 231);
        SetExtremes(buckets.Single(x => x.StartUtc == start.AddHours(3).AddMinutes(15)), min: 231, max: 262);

        var series = Assert.Single(Analyze(buckets).Series);

        Assert.Equal((180d, new DateTime(2026, 11, 30, 18, 40, 0)), (series.Min, series.MinAt));
        Assert.Equal((262d, new DateTime(2026, 11, 30, 3, 15, 0)), (series.Max, series.MaxAt));
        Assert.True(series.IsUnusual);
        Assert.Equal(
            [new Deviation(new TimeOnly(3, 15), 262, 231, true), new Deviation(new TimeOnly(18, 40), 180, 231, false)],
            series.Deviations);

        static void SetExtremes(NumericBucket bucket, double min, double max)
        {
            bucket.Count = 30;
            bucket.Sum = 28 * 231 + min + max;
            (bucket.Min, bucket.Max) = (min, max);
        }
    }

    [Theory]
    [InlineData(2000, false)]
    [InlineData(4000, true)]
    public void Analyze_PowerPeakAtAnotherHour_IsUnusualOnlyAboveTheEarlierPeaks(double power, bool isUnusual)
    {
        // A kettle at 08:00 every day, and today at 15:00.
        var buckets = Enumerable.Range(1, 7)
            .SelectMany(d => DayOf(Day.AddDays(-d), hour => hour == 8 ? 2000 : 0, series: "status.acOutputPower", deviceId: "bluetti"))
            .Concat(DayOf(Day, hour => hour == 15 ? power : 0, series: "status.acOutputPower", deviceId: "bluetti"))
            .ToList();

        Assert.Equal(isUnusual, Assert.Single(Analyze(buckets).Series).Deviations.Count > 0);
    }

    [Fact]
    public void Analyze_DefaultOptions_ReportTheGridVoltageOnly()
    {
        string[] keys = ["status.voltage", "status.acInputVoltage", "status.acOutputVoltage", "status.solar1.voltage", "status.solar2.voltage", "status.solar1.current", "status.solar1.power", "status.solar2.power", "status.energy"];
        var buckets = keys.SelectMany(x => DayOf(Day, hour => 220 + hour, series: x, deviceId: "bluetti")).ToList();

        var series = DailyAnalyzer.Analyze(Input(buckets), Flattener, new AnalyticsOptions().ReportExcludedProperties).Series;

        Assert.Equal(["acInputVoltage", "voltage"], series.Select(x => x.Name).Order());
    }

    [Fact]
    public void Analyze_EndsAtAnyTime_ReportsTheLast24Hours()
    {
        // Every day is 0 before noon and 10 after it, until 10:00 today.
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var endUtc = start.AddHours(10);
        var buckets = Enumerable.Range(1, 7)
            .SelectMany(d => DayOf(Day.AddDays(-d), hour => hour < 12 ? 0 : 10))
            .Concat(DayOf(Day, hour => hour < 12 ? 0 : 10).Where(x => x.StartUtc < endUtc))
            .ToList();

        var facts = DailyAnalyzer.Analyze(Input(buckets) with { EndUtc = endUtc }, Flattener, NotExcluded);

        Assert.Equal(new DateTime(2026, 11, 29, 10, 0, 0), facts.From);
        Assert.Equal(new DateTime(2026, 11, 30, 10, 0, 0), facts.To);
        var series = Assert.Single(facts.Series);
        // From 10:00 to 12:00 and from 00:00 to 10:00 it is 0, from 12:00 to 24:00 it is 10.
        Assert.Equal(5, series.Average, 3);
        Assert.Equal(5, series.BaselineAverage!.Value, 3);
        Assert.False(series.IsUnusual);
        Assert.Equal(1, series.Coverage, 2);
        Assert.Equal(5, series.Forecast!.Average, 1);
    }

    [Fact]
    public void Analyze_FirstSeenStatesAndUnknownDevices_AreNotReported()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var input = Input(
            [],
            // The module saw these for the first time today: a value, not a change.
            states: [State("bluetti", "status.model", "AP300", start.AddHours(19)), State("lamp", "lamp.status", "off", start.AddHours(19))],
            // A status without a twin, and a device that was offline when the module first saw it.
            presence: [Presence("frigate", false, start.AddHours(19)), Presence("fridge", false, start.AddHours(19))]);

        var facts = DailyAnalyzer.Analyze(input, Flattener, NotExcluded);

        Assert.Empty(facts.States);
        Assert.Equal([new PresenceFacts("fridge", TimeSpan.FromHours(5), 0, true)], facts.Presence);
    }

    [Fact]
    public void Analyze_DeletedDevice_IsNotReported()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var input = Input(
            [.. DayOf(Day, hour => hour, deviceId: "deleted")],
            statesBefore: [State("deleted", "status", "off", start.AddDays(-1))],
            states: [State("deleted", "status", "on", start.AddHours(9))],
            presenceBefore: [Presence("deleted", false, start.AddDays(-1))]);

        Assert.True(DailyAnalyzer.Analyze(input, Flattener, NotExcluded).IsEmpty);
    }

    [Fact]
    public void Analyze_PartsOfADevice_AreNamedByTheirAction()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var input = Input(
            [],
            statesBefore: [State("frigate-module", "cameras/garden.clip", "false", start.AddDays(-1))],
            states: [State("frigate-module", "cameras/garden.clip", "true", start.AddHours(9))]);

        var state = Assert.Single(DailyAnalyzer.Analyze(input, Flattener, NotExcluded).States);

        Assert.Equal("garden State › clip", state.Name);
    }

    [Fact]
    public void Analyze_ConstantReading_IsSkipped()
    {
        var buckets = Enumerable.Range(0, 3).SelectMany(d => DayOf(Day.AddDays(-d), _ => 229.4)).ToList();

        Assert.Empty(Analyze(buckets).Series);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(500, true)]
    public void Analyze_UnchangedToday_IsReportedOnlyWhenItUsuallyChanges(double usualPower, bool isReported)
    {
        // One short use a week ago, or solar power every day but today.
        var buckets = Enumerable.Range(0, 8)
            .SelectMany(d => DayOf(Day.AddDays(-d), hour => d == 0 || hour is < 8 or >= 18 ? 0 : usualPower, series: "status.dcInputPower", deviceId: "bluetti"))
            .ToList();
        buckets.First(x => x.StartUtc < DailyAnalyzer.DayRange(Day.AddDays(-6), Kyiv).StartUtc).Max = 600;

        Assert.Equal(isReported, Analyze(buckets).Series.Count == 1);
    }

    [Fact]
    public void Analyze_Power_ReturnsEnergyOfTheDay()
    {
        var buckets = DayOf(Day, hour => hour is >= 8 and < 18 ? 500 : 0, series: "status.solar1.power", deviceId: "bluetti").ToList();

        var series = Assert.Single(Analyze(buckets).Series);

        Assert.Equal(5, series.EnergyKwh!.Value, 3);
        Assert.Equal("W", series.Unit);
        Assert.Null(series.Forecast);
    }

    [Fact]
    public void Analyze_TechnicalAndFlagReadings_AreLeftOutOrMarked()
    {
        // A week of history, which is enough for a forecast of a temperature, but not of a power or a flag.
        var buckets = Enumerable.Range(0, 8)
            .SelectMany(d => DayOf(Day.AddDays(d - 7), hour => hour is >= 8 and < 18 ? 500 : 0, series: "status.solar1.power", deviceId: "bluetti")
                .Concat(DayOf(Day.AddDays(d - 7), hour => hour is >= 8 and < 18 ? 40 : 0, series: "status.solar1.voltage", deviceId: "bluetti"))
                .Concat(DayOf(Day.AddDays(d - 7), hour => hour is >= 8 and < 18 ? 230 : 0, series: "status.acOutputVoltage", deviceId: "bluetti"))
                .Concat(DayOf(Day.AddDays(d - 7), hour => hour == 14 ? 1 : 0, series: "motion", deviceId: "camera")))
            .ToList();

        var series = DailyAnalyzer.Analyze(Input(buckets), Flattener, new HashSet<string>(["voltage"], StringComparer.OrdinalIgnoreCase)).Series;

        Assert.Equal(["motion", "solar1.power"], series.Select(x => x.Name).Order());
        var power = series.Single(x => x.Name == "solar1.power");
        Assert.False(power.IsFlag);
        Assert.Null(power.Forecast);
        var motion = series.Single(x => x.Name == "motion");
        Assert.True(motion.IsFlag);
        Assert.Equal(0.04, motion.Average);
        Assert.Empty(motion.Deviations);
        Assert.Null(motion.Forecast);
    }

    [Fact]
    public void Analyze_PresenceAndStates_ReturnsDurations()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var input = Input(
            [],
            statesBefore: [State("lamp", "lamp.status", "off", start.AddDays(-1))],
            states: [State("lamp", "lamp.status", "on", start.AddHours(18)), State("lamp", "lamp.status", "off", start.AddHours(23))],
            presenceBefore: [Presence("fridge", true, start.AddDays(-2)), Presence("camera", false, start.AddDays(-3))],
            presence: [Presence("fridge", false, start.AddHours(1)), Presence("fridge", true, start.AddHours(3)), Presence("fridge", false, start.AddHours(22))]);

        var facts = DailyAnalyzer.Analyze(input, Flattener, NotExcluded);

        var state = Assert.Single(facts.States);
        Assert.Equal(2, state.Changes);
        Assert.Equal([new StateDuration("off", TimeSpan.FromHours(19)), new StateDuration("on", TimeSpan.FromHours(5))], state.Durations);

        Assert.Equal(
            [
                new PresenceFacts("camera", TimeSpan.FromHours(24), 0, true),
                new PresenceFacts("fridge", TimeSpan.FromHours(4), 2, true)
            ],
            facts.Presence);
    }

    [Fact]
    public void Analyze_FewMinutesOfData_IsNotUnusualAndHasNoForecast()
    {
        // A week of rare motion, then a camera that sent only 15 minutes of motion before it went offline.
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var buckets = Enumerable.Range(1, 7)
            .SelectMany(d => DayOf(Day.AddDays(-d), hour => hour == 14 ? 1 : 0, series: "motion", deviceId: "camera"))
            .Concat(DayOf(Day, _ => 1, series: "motion", deviceId: "camera").Where(x => x.StartUtc >= start.AddHours(18) && x.StartUtc < start.AddHours(18).AddMinutes(15)))
            .Concat(Enumerable.Range(0, 8).SelectMany(d => DayOf(Day.AddDays(d - 7), hour => d == 7 && hour >= 18 ? 19 : -3)))
            .Where(x => x.DeviceId == "camera" || x.StartUtc < start || x.StartUtc >= start.AddHours(18))
            .ToList();

        // One of the six motion readings is 0: a reading that never changes is left out anyway.
        var first = buckets.Single(x => x.DeviceId == "camera" && x.StartUtc == start.AddHours(18));
        (first.Min, first.Sum) = (0, 1);

        var series = Analyze(buckets).Series;

        var motion = series.Single(x => x.Name == "motion");
        Assert.Equal(0.83, motion.Average);
        Assert.False(motion.IsUnusual);
        Assert.Null(motion.ZScore);
        // The outdoor sensor brought indoors at 18:00 has a quarter of the day: still assessed, so its jump is unusual.
        var temperature = series.Single(x => x.Name == "temperature");
        Assert.True(temperature.IsUnusual);
        Assert.NotNull(temperature.Forecast);
    }

    [Fact]
    public void Analyze_RestartsAndReconnects_AreNotReported()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        var input = Input(
            [],
            statesBefore: [State("lamp", "lamp.connected", "true", start.AddDays(-1))],
            // Disconnected for two minutes only.
            states: [State("lamp", "lamp.connected", "false", start.AddHours(10)), State("lamp", "lamp.connected", "true", start.AddHours(10).AddMinutes(2))],
            presenceBefore: [Presence("fridge", true, start.AddDays(-1))],
            // Back after 30 seconds.
            presence: [Presence("fridge", false, start.AddHours(3)), Presence("fridge", true, start.AddHours(3).AddSeconds(30))]);

        var facts = DailyAnalyzer.Analyze(input, Flattener, NotExcluded);

        Assert.Empty(facts.States);
        Assert.Empty(facts.Presence);
    }

    [Theory]
    [InlineData(12.368867523845578, 12.4)]
    [InlineData(-6.927109, -6.93)]
    [InlineData(1202.4, 1202)]
    [InlineData(-0.001, 0)]
    public void Round_KeepsThePrecisionOfASensor(double value, double expected)
        => Assert.Equal(expected, DailyAnalyzer.Round(value));

    [Fact]
    public void Analyze_Events_CountsThemAgainstTheRecordingDays()
    {
        var (start, _) = DailyAnalyzer.DayRange(Day, Kyiv);
        // The module recorded on two earlier days, with one detection in total.
        var buckets = DayOf(Day.AddDays(-1), _ => 1).Concat(DayOf(Day.AddDays(-2), _ => 2)).ToList();
        List<DeviceEvent> events =
        [
            Detection(start.AddDays(-1).AddHours(10), "garden", "person"),
            Detection(start.AddHours(21), "garden", "person"),
            Detection(start.AddHours(21).AddMinutes(5), "garden", "cat"),
            Detection(start.AddHours(9), "yard", "person")
        ];

        var facts = DailyAnalyzer.Analyze(Input(buckets, events: events), Flattener, NotExcluded);

        var detections = Assert.Single(facts.Events);
        Assert.Equal("Frigate", detections.Device);
        Assert.Equal("Detection", detections.Name);
        Assert.Equal(3, detections.Count);
        Assert.Equal(0.5, detections.BaselinePerDay);
        Assert.Equal(21, detections.PeakHour);
        Assert.Equal(new EventValueCount("camera", "garden", 2), detections.Values[0]);
        Assert.Equal(new EventValueCount("label", "person", 2), detections.Values[1]);
    }

    [Fact]
    public void DayRange_ClocksGoBack_DayIs25HoursLong()
    {
        var (start, end) = DailyAnalyzer.DayRange(new DateOnly(2026, 10, 25), Kyiv);

        Assert.Equal(TimeSpan.FromHours(25), end - start);
        Assert.Equal(new DateTime(2026, 10, 24, 21, 0, 0, DateTimeKind.Utc), start);
    }

    private static DailyFacts Analyze(List<NumericBucket> buckets) => DailyAnalyzer.Analyze(Input(buckets), Flattener, NotExcluded);

    private static DailyAnalyzer.AnalysisInput Input(
        List<NumericBucket> buckets,
        List<StateChange>? statesBefore = null,
        List<StateChange>? states = null,
        List<PresenceChange>? presenceBefore = null,
        List<PresenceChange>? presence = null,
        List<DeviceEvent>? events = null)
        => new(DailyAnalyzer.DayRange(Day, Kyiv).EndUtc, Kyiv, 7, buckets, statesBefore ?? [], states ?? [], presenceBefore ?? [], presence ?? [], events ?? [], [Outdoor, Frigate, .. OtherDevices]);

    /// <summary>
    /// A full day of 5-minute buckets whose value depends on the local hour.
    /// </summary>
    private static IEnumerable<NumericBucket> DayOf(DateOnly date, Func<int, double> valueAtHour, string series = "status.temperature", string deviceId = "outdoor")
    {
        var (start, end) = DailyAnalyzer.DayRange(date, Kyiv);
        for (var time = start; time < end; time += NumericBucket.Width)
        {
            var value = valueAtHour(TimeZoneInfo.ConvertTimeFromUtc(time, Kyiv).Hour);
            yield return new NumericBucket { DeviceId = deviceId, Series = series, StartUtc = time, Count = 2, Sum = 2 * value, Min = value, Max = value };
        }
    }

    private static StateChange State(string deviceId, string series, string value, DateTime atUtc)
        => new() { DeviceId = deviceId, Series = series, Value = value, AtUtc = atUtc };

    private static PresenceChange Presence(string deviceId, bool isOnline, DateTime atUtc)
        => new() { DeviceId = deviceId, IsOnline = isOnline, AtUtc = atUtc };

    private static DeviceEvent Detection(DateTime atUtc, string camera, string label)
        => new()
        {
            DeviceId = "frigate-module",
            Key = "detection",
            AtUtc = atUtc,
            Payload = JsonSerializer.Serialize(new { id = Guid.NewGuid().ToString(), camera, label, score = 0.9 })
        };

    private static KnownDevice Device(string deviceId, string name, params DeviceAction[] actions)
        => new() { DeviceId = deviceId, Name = name, Actions = JsonSerializer.Serialize(actions, DeviceActionsJson.Options) };
}
