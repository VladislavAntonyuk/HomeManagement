using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.History;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Devices.Analytics.Reports;
using HomeManagement.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace HomeManagement.Devices.Analytics.Tests;

public sealed class RegenerateReportTests : IAsyncLifetime
{
    // 12:00 in Kyiv, so the latest report ends at 04:00, 02:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTime DueEndUtc = new(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);

    // The database lives as long as this connection is open.
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly WaitingClient _client = new();
    private readonly LlmOptions _llmOptions = new();
    private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
    private IDbContextFactory<AnalyticsDbContext> _factory = null!;
    private ReportService _reports = null!;
    private ReportScheduler _scheduler = null!;
    private AnalyticsDeviceHandler _handler = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<AnalyticsDbContext>().UseSqlite(_connection).Options);
        await using (var dbContext = await _factory.CreateDbContextAsync())
        {
            await dbContext.Database.MigrateAsync();
            dbContext.NumericBuckets.Add(HistoryAggregatorTests.Bucket(DueEndUtc.AddHours(-3), 1, 4, 4, 4));
            dbContext.NumericBuckets.Add(HistoryAggregatorTests.Bucket(DueEndUtc.AddHours(-2), 1, 6, 6, 6));
            dbContext.DailyReports.Add(new DailyReport { EndUtc = DueEndUtc, Text = "old", CreatedUtc = DueEndUtc });
            await dbContext.SaveChangesAsync();
        }

        var time = new FakeTimeProvider(Now);
        var options = Options.Create(new AnalyticsOptions());
        var llmOptions = Options.Create(_llmOptions);
        var deviceOptions = Options.Create(new DeviceAgentOptions { DeviceId = "analytics-module" });
        var publisher = new DeviceTelemetryPublisher(_services.GetRequiredService<IServiceScopeFactory>(), deviceOptions, NullLogger<DeviceTelemetryPublisher>.Instance);
        var recorder = new TelemetryRecorder(_factory, options, deviceOptions, time, NullLogger<TelemetryRecorder>.Instance);
        var analyzer = new DailyAnalyzer(_factory, options, time);
        var writer = new AiReportWriter(_client, llmOptions, NullLogger<AiReportWriter>.Instance);
        _reports = new ReportService(recorder, analyzer, writer, publisher, _factory, options, time, NullLogger<ReportService>.Instance);
        _scheduler = new ReportScheduler(_reports, analyzer, publisher, options, llmOptions, time, NullLogger<ReportScheduler>.Instance);
        _handler = new AnalyticsDeviceHandler(_reports, _scheduler, new HistoryReader(_factory, options, time), llmOptions);
        await _scheduler.StartAsync(CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await _scheduler.StopAsync(CancellationToken.None);
        _scheduler.Dispose();
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public void Actions_HaveTheCommand()
        => Assert.Contains(_handler.GetActions(), x => x is { CommandType: CommandType.Post, Command: AnalyticsDeviceHandler.RegenerateKey });

    [Fact]
    public async Task Regenerate_AnswersRightAway_AndReplacesTheReportWhenItIsReady()
    {
        Assert.True((await RegenerateAsync()).IsSuccess);
        await _client.Asked.WaitAsync(TimeSpan.FromSeconds(10), Token);

        // The model is still writing: the old report stays, and a second request is refused.
        Assert.Equal("old", (await _reports.GetLatestAsync(Token))!.Text);
        Assert.False((await RegenerateAsync()).IsSuccess);

        _client.Answer.SetResult("new");
        await WaitUntilWrittenAsync();

        await using var dbContext = await _factory.CreateDbContextAsync(Token);
        var report = Assert.Single(await dbContext.DailyReports.ToListAsync(Token));
        Assert.Equal(("new", DueEndUtc), (report.Text, report.EndUtc));
    }

    [Fact]
    public async Task Regenerate_ModelFails_KeepsTheReport_AndCanBeRepeated()
    {
        Assert.True((await RegenerateAsync()).IsSuccess);
        await _client.Asked.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _client.Answer.SetException(new InvalidOperationException("no model"));
        await WaitUntilWrittenAsync();

        Assert.Equal("old", (await _reports.GetLatestAsync(Token))!.Text);
        Assert.Equal("no model", _reports.LastAiResult);
        Assert.True((await RegenerateAsync()).IsSuccess);
    }

    [Fact]
    public async Task Regenerate_ModelOffOrNoHistory_IsRefused()
    {
        _llmOptions.Enabled = false;
        Assert.Contains("off", (await RegenerateAsync()).Output);

        _llmOptions.Enabled = true;
        await using var dbContext = await _factory.CreateDbContextAsync(Token);
        await dbContext.NumericBuckets.ExecuteDeleteAsync(Token);
        Assert.Contains("no history", (await RegenerateAsync()).Output);
        Assert.False(_client.Asked.IsCompleted);
    }

    private Task<CommandResponse> RegenerateAsync() => _handler.ExecuteAsync(AnalyticsDeviceHandler.RegenerateKey, null, Token);

    private async Task WaitUntilWrittenAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (_reports.IsGenerating)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>
    /// A model that answers when the test lets it.
    /// </summary>
    private sealed class WaitingClient : IChatClient
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Asked => _asked.Task;

        public TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            _asked.TrySetResult();
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, await Answer.Task.WaitAsync(cancellationToken)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<AnalyticsDbContext> options) : IDbContextFactory<AnalyticsDbContext>
    {
        public AnalyticsDbContext CreateDbContext() => new(options);
    }
}
