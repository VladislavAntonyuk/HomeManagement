using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.History;
using HomeManagement.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace HomeManagement.Devices.Analytics.Tests;

public sealed class HistoryAggregatorTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    private static readonly DateTimeOffset From = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PeriodStart_Day_StartsAtLocalMidnight()
    {
        // 23:30 UTC on November 29 is 01:30 on November 30 in Kyiv (UTC+2), so the day starts at 22:00 UTC.
        var start = HistoryAggregator.PeriodStart(new DateTime(2026, 11, 29, 23, 30, 0, DateTimeKind.Utc), TimeSpan.FromDays(1), Kyiv);

        Assert.Equal(new DateTime(2026, 11, 29, 22, 0, 0, DateTimeKind.Utc), start);
        Assert.Equal(DateTimeKind.Utc, start.Kind);
    }

    [Theory]
    // The clocks in Kyiv go back at 01:00 UTC on October 25 and forward at 01:00 UTC on March 29.
    [InlineData("2026-10-24T21:00:00Z", "2026-10-25T21:55:00Z", 24, "2026-10-24T21:00:00Z")]
    [InlineData("2026-03-28T22:00:00Z", "2026-03-29T20:55:00Z", 24, "2026-03-28T22:00:00Z")]
    [InlineData("2026-10-24T23:00:00Z", "2026-10-25T01:55:00Z", 2, "2026-10-24T23:00:00Z")]
    // The hour that happens twice stays two hours.
    [InlineData("2026-10-25T00:00:00Z", "2026-10-25T00:55:00Z", 1, "2026-10-25T00:00:00Z")]
    [InlineData("2026-10-25T01:00:00Z", "2026-10-25T01:55:00Z", 1, "2026-10-25T01:00:00Z")]
    public void PeriodStart_ClockChange_DoesNotSplitThePeriod(string first, string last, int hours, string expected)
    {
        var start = DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;

        Assert.All(
            [first, last],
            x => Assert.Equal(start, HistoryAggregator.PeriodStart(DateTimeOffset.Parse(x, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime, TimeSpan.FromHours(hours), Kyiv)));
    }

    [Fact]
    public void Aggregate_MergesBucketsWeightedByCount()
    {
        NumericBucket[] buckets =
        [
            Bucket(From.AddMinutes(5), count: 1, sum: 4, min: 4, max: 4),
            Bucket(From.AddMinutes(10), count: 3, sum: 30, min: 2, max: 20),
            Bucket(From.AddMinutes(65), count: 2, sum: 9, min: 4, max: 5)
        ];

        var result = HistoryAggregator.Aggregate(buckets, From, TimeSpan.FromHours(1), Kyiv);

        Assert.NotNull(result);
        Assert.Collection(
            result.Value.Points,
            first =>
            {
                Assert.Equal(From, first.StartUtc);
                Assert.Equal(8.5, first.Average);
                Assert.Equal(2, first.Min);
                Assert.Equal(20, first.Max);
                Assert.Equal(4, first.Count);
            },
            second =>
            {
                Assert.Equal(From.AddHours(1), second.StartUtc);
                Assert.Equal(4.5, second.Average);
                Assert.Equal(2, second.Count);
            });
        Assert.Equal(Math.Round(43.0 / 6, 3), result.Value.Average);
        Assert.Equal(2, result.Value.Min);
        Assert.Equal(20, result.Value.Max);
        // The 5 minutes of the peaks, not the start of their hour.
        Assert.Equal((From.AddMinutes(10), From.AddMinutes(10)), (result.Value.MinAtUtc, result.Value.MaxAtUtc));
    }

    [Fact]
    public void Aggregate_NoReadings_IsNull()
        => Assert.Null(HistoryAggregator.Aggregate([Bucket(From, 0, 0, 0, 0)], From, TimeSpan.FromHours(1), Kyiv));

    [Fact]
    public void Aggregate_SkipsPeriodsWithoutReadings()
    {
        NumericBucket[] buckets = [Bucket(From, 1, 3, 3, 3), Bucket(From.AddHours(3), 1, 5, 5, 5)];

        var result = HistoryAggregator.Aggregate(buckets, From, TimeSpan.FromHours(1), Kyiv);

        Assert.Equal([From, From.AddHours(3)], result!.Value.Points.Select(x => x.StartUtc));
    }

    [Fact]
    public void Aggregate_PeriodStartingBeforeTheRange_StartsAtTheRange()
    {
        var from = From.AddMinutes(40);

        var result = HistoryAggregator.Aggregate([Bucket(From.AddMinutes(45), 1, 3, 3, 3)], from, TimeSpan.FromHours(1), Kyiv);

        Assert.Equal(from, Assert.Single(result!.Value.Points).StartUtc);
    }

    internal static NumericBucket Bucket(DateTimeOffset start, int count, double sum, double min, double max, string deviceId = "fridge", string series = "temperature")
        => new() { DeviceId = deviceId, Series = series, StartUtc = start.UtcDateTime, Count = count, Sum = sum, Min = min, Max = max };
}

public sealed class HistoryReaderTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    // The database lives as long as this connection is open.
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private IDbContextFactory<AnalyticsDbContext> _factory = null!;
    private FakeTimeProvider _time = null!;
    private HistoryReader _reader = null!;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<AnalyticsDbContext>().UseSqlite(_connection).Options);
        await using (var dbContext = await _factory.CreateDbContextAsync())
        {
            await dbContext.Database.MigrateAsync();
            dbContext.KnownDevices.AddRange(
                new KnownDevice
                {
                    DeviceId = "fridge",
                    Name = "Fridge",
                    Actions = """[{"action":"Temperature","commandType":"Get","command":"temperature"}]""",
                    UpdatedUtc = Now.UtcDateTime
                },
                new KnownDevice { DeviceId = "bluetti", Name = "Bluetti", Actions = "[]", UpdatedUtc = Now.UtcDateTime });
            dbContext.NumericBuckets.AddRange(
                HistoryAggregatorTests.Bucket(Now.AddHours(-3), 1, 4, 4, 4),
                HistoryAggregatorTests.Bucket(Now.AddHours(-2), 2, 10, 4, 6),
                HistoryAggregatorTests.Bucket(Now.AddHours(-1), 1, 9, 9, 9),
                HistoryAggregatorTests.Bucket(Now.AddHours(-2), 1, 300, 300, 300, "bluetti", "status.solar1.power"),
                HistoryAggregatorTests.Bucket(Now.AddHours(-2), 1, 1, 1, 1, "unknown", "level"));
            await dbContext.SaveChangesAsync();
        }

        _time = new FakeTimeProvider(Now);
        _reader = new HistoryReader(_factory, Options.Create(new AnalyticsOptions()), _time);
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Snapshot_HasEveryReadingOfTheLastDayNamedByTwin()
    {
        var snapshot = await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Day, TestContext.Current.CancellationToken);

        Assert.NotNull(snapshot);
        Assert.Equal((Now.AddDays(-1), Now, 3600), (snapshot.FromUtc, snapshot.ToUtc, snapshot.ResolutionSeconds));
        Assert.Collection(
            snapshot.Readings,
            bluetti => Assert.Equal(("bluetti", "Bluetti", "status.solar1.power", "solar1.power", 300d), (bluetti.DeviceId, bluetti.Device, bluetti.Reading, bluetti.Name, bluetti.Max)),
            fridge =>
            {
                Assert.Equal(("fridge", "Fridge", "temperature", "Temperature"), (fridge.DeviceId, fridge.Device, fridge.Reading, fridge.Name));
                Assert.Equal([Now.AddHours(-3), Now.AddHours(-2), Now.AddHours(-1)], fridge.Points.Select(x => x.StartUtc));
                Assert.Equal((Math.Round(23.0 / 4, 3), 4d, 9d), (fridge.Average, fridge.Min, fridge.Max));
            },
            unknown => Assert.Equal(("unknown", "unknown", "level"), (unknown.DeviceId, unknown.Device, unknown.Name)));
    }

    [Fact]
    public async Task Snapshot_LeavesOutReadingsOlderThanADay()
    {
        await AddBucketAsync(HistoryAggregatorTests.Bucket(Now.AddDays(-2), 1, 1, 1, 1, "well", "level"));

        var snapshot = await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Day, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(snapshot!.Readings, x => x.DeviceId == "well");
    }

    [Fact]
    public async Task Snapshot_IsRebuiltOnlyAfterTheInterval()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.NotNull(await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Day, token));
        await AddBucketAsync(HistoryAggregatorTests.Bucket(Now, 1, 50, 50, 50, "well", "level"));

        _time.Advance(HistoryPeriod.Day.RefreshInterval - TimeSpan.FromSeconds(1));
        Assert.Null(await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Day, token));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Contains((await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Day, token))!.Readings, x => x.DeviceId == "well");
    }

    [Fact]
    public async Task Snapshot_Day_IsRebuiltEveryTenMinutesAndHasUnits()
    {
        var snapshot = await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Day, TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromMinutes(10), HistoryPeriod.Day.RefreshInterval);
        Assert.Equal(["W", "°C", null], snapshot!.Readings.Select(x => x.Unit));
    }

    [Fact]
    public async Task Snapshot_Periods_AreBuiltIndependently()
    {
        var token = TestContext.Current.CancellationToken;

        foreach (var period in HistoryPeriod.All)
        {
            var snapshot = await _reader.TryGetNewSnapshotAsync(period, token);
            Assert.Equal((Now - period.Range, (int)period.Resolution.TotalSeconds), (snapshot!.FromUtc, snapshot.ResolutionSeconds));
            Assert.Null(await _reader.TryGetNewSnapshotAsync(period, token));
        }
    }

    [Fact]
    public async Task Snapshot_LongPeriod_ReadsHoursAndKeepsTheExactTimeOfThePeaks()
    {
        var token = TestContext.Current.CancellationToken;
        var hour = Now.AddDays(-100);
        var later = Now.AddDays(-50);
        await using (var dbContext = await _factory.CreateDbContextAsync(token))
        {
            dbContext.NumericBuckets.AddRange(
                HistoryAggregatorTests.Bucket(hour, 1, 230, 230, 230, "grid", "status.voltage"),
                HistoryAggregatorTests.Bucket(hour.AddMinutes(35), 1, 190, 190, 190, "grid", "status.voltage"),
                HistoryAggregatorTests.Bucket(later.AddMinutes(20), 2, 500, 245, 255, "grid", "status.voltage"));
            dbContext.HourlyBuckets.AddRange(
                Hourly(hour, 2, 420, 190, 230),
                Hourly(later, 2, 500, 245, 255));
            await dbContext.SaveChangesAsync(token);
        }

        var snapshot = await _reader.TryGetNewSnapshotAsync(HistoryPeriod.HalfYear, token);

        var voltage = Assert.Single(snapshot!.Readings);
        Assert.Equal((230d, 190d, 255d), (voltage.Average, voltage.Min, voltage.Max));
        Assert.Equal((hour.AddMinutes(35), later.AddMinutes(20)), (voltage.MinAtUtc, voltage.MaxAtUtc));
        Assert.Equal([190d, 245d], voltage.Points.Select(x => x.Min));
        Assert.DoesNotContain((await _reader.TryGetNewSnapshotAsync(HistoryPeriod.Month, token))!.Readings, x => x.DeviceId == "grid");
    }

    private static HourlyBucket Hourly(DateTimeOffset start, int count, double sum, double min, double max)
        => new() { DeviceId = "grid", Series = "status.voltage", StartUtc = start.UtcDateTime, Count = count, Sum = sum, Min = min, Max = max };

    private async Task AddBucketAsync(NumericBucket bucket)
    {
        await using var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        dbContext.NumericBuckets.Add(bucket);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private sealed class TestDbContextFactory(DbContextOptions<AnalyticsDbContext> options) : IDbContextFactory<AnalyticsDbContext>
    {
        public AnalyticsDbContext CreateDbContext() => new(options);
    }
}
