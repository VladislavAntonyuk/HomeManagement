using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace HomeManagement.Devices.Analytics.Tests;

public sealed class TelemetryRecorderTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 30, 10, 2, 0, DateTimeKind.Utc);

    // The database lives as long as this connection is open.
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private IDbContextFactory<AnalyticsDbContext> _factory = null!;
    private readonly FakeTimeProvider _time = new(Now);
    private TelemetryRecorder _recorder = null!;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<AnalyticsDbContext>().UseSqlite(_connection).Options);
        await using (var dbContext = await _factory.CreateDbContextAsync())
        {
            await dbContext.Database.MigrateAsync();
        }

        _recorder = new TelemetryRecorder(
            _factory,
            Options.Create(new AnalyticsOptions()),
            Options.Create(new DeviceAgentOptions { DeviceId = "analytics-module" }),
            _time,
            NullLogger<TelemetryRecorder>.Instance);
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Flush_SameBucketTwice_AddsToTheBucket()
    {
        _recorder.Record("outdoor", "status", """{"temperature":-4,"humidity":70}""", Now);
        _recorder.Record("outdoor", "status", """{"temperature":-2,"humidity":72}""", Now.AddMinutes(1));
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);
        _recorder.Record("outdoor", "status", """{"temperature":-6,"humidity":74}""", Now.AddMinutes(2));
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);

        await using var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var temperature = await dbContext.NumericBuckets.SingleAsync(x => x.Series == "status.temperature", TestContext.Current.CancellationToken);
        Assert.Equal(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc), temperature.StartUtc);
        Assert.Equal(DateTimeKind.Utc, temperature.StartUtc.Kind);
        Assert.Equal(3, temperature.Count);
        Assert.Equal(-4, temperature.Average);
        Assert.Equal(-6, temperature.Min);
        Assert.Equal(-2, temperature.Max);
        Assert.Equal(2, await dbContext.NumericBuckets.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Record_RepeatedState_IsRecordedOnce()
    {
        _recorder.Record("lamp", "lamp", """{"status":"off"}""", Now);
        _recorder.Record("lamp", "lamp", """{"status":"off"}""", Now.AddMinutes(1));
        _recorder.Record("lamp", "lamp", """{"status":"on"}""", Now.AddMinutes(2));
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);

        await using var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["off", "on"], await dbContext.StateChanges.OrderBy(x => x.AtUtc).Select(x => x.Value).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RecordTwin_Cleared_ForgetsTheDevice()
    {
        // The hub deletes a device by clearing its retained twin; its last status was offline.
        _recorder.RecordTwin("old-sensor", new DeviceTwin { Name = "Temperature And Humidity" });
        _recorder.RecordTwin("lamp", new DeviceTwin { Name = "Lamp" });
        _recorder.RecordStatus("old-sensor", false);
        _recorder.RecordStatus("lamp", false);
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);

        _recorder.RecordTwin("old-sensor", null);
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);

        await AssertOnlyLampIsKnownAsync();
    }

    [Fact]
    public async Task ForgetMissingDevices_NoTwinSinceTheStart_ForgetsTheDevice()
    {
        // Left in the database by a device that was deleted while the module was not running.
        await using (var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            dbContext.KnownDevices.Add(new KnownDevice { DeviceId = "old-sensor", Name = "Temperature And Humidity", Actions = "[]", UpdatedUtc = Now.AddDays(-9) });
            dbContext.PresenceChanges.Add(new PresenceChange { DeviceId = "old-sensor", IsOnline = false, AtUtc = Now.AddDays(-9) });
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Without a single twin the module is not connected, so nothing is known to be missing.
        await _recorder.ForgetMissingDevicesAsync(TestContext.Current.CancellationToken);
        await using (var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            Assert.Equal(1, await dbContext.KnownDevices.CountAsync(TestContext.Current.CancellationToken));
        }

        _recorder.RecordTwin("lamp", new DeviceTwin { Name = "Lamp" });
        _recorder.RecordStatus("lamp", false);
        // The other retained twins may still be on their way.
        await _recorder.ForgetMissingDevicesAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(1));
        await _recorder.ForgetMissingDevicesAsync(TestContext.Current.CancellationToken);
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);

        await AssertOnlyLampIsKnownAsync();
    }

    [Fact]
    public async Task WaitForTwins_RightAfterTheStart_ForgetsDeletedDevicesFirst()
    {
        await using (var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            dbContext.KnownDevices.Add(new KnownDevice { DeviceId = "old-sensor", Name = "Temperature And Humidity", Actions = "[]", UpdatedUtc = Now.AddDays(-9) });
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        _recorder.RecordTwin("lamp", new DeviceTwin { Name = "Lamp" });
        _recorder.RecordStatus("lamp", false);
        var waiting = _recorder.WaitForTwinsAsync(TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);

        _time.Advance(TimeSpan.FromSeconds(10));
        await waiting;
        await _recorder.FlushAsync(TestContext.Current.CancellationToken);

        await AssertOnlyLampIsKnownAsync();
    }

    private async Task AssertOnlyLampIsKnownAsync()
    {
        await using var dbContext = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["lamp"], await dbContext.KnownDevices.Select(x => x.DeviceId).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["lamp"], await dbContext.PresenceChanges.Select(x => x.DeviceId).ToListAsync(TestContext.Current.CancellationToken));
    }

    private sealed class TestDbContextFactory(DbContextOptions<AnalyticsDbContext> options) : IDbContextFactory<AnalyticsDbContext>
    {
        public AnalyticsDbContext CreateDbContext() => new(options);
    }
}
