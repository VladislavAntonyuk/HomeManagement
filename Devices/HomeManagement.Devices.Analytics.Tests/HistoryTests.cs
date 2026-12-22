using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.History;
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
        var snapshot = await _reader.TryGetNewSnapshotAsync(TestContext.Current.CancellationToken);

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

        var snapshot = await _reader.TryGetNewSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(snapshot!.Readings, x => x.DeviceId == "well");
    }

    [Fact]
    public async Task Snapshot_IsRebuiltOnlyAfterTheInterval()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.NotNull(await _reader.TryGetNewSnapshotAsync(token));
        await AddBucketAsync(HistoryAggregatorTests.Bucket(Now, 1, 50, 50, 50, "well", "level"));

        _time.Advance(HistoryReader.SnapshotInterval - TimeSpan.FromSeconds(1));
        Assert.Null(await _reader.TryGetNewSnapshotAsync(token));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Contains((await _reader.TryGetNewSnapshotAsync(token))!.Readings, x => x.DeviceId == "well");
    }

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
