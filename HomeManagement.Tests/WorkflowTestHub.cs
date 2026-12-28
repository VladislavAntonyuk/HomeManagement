using System.Collections.Concurrent;
using HomeManagement.Application;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Application.Notifications;
using HomeManagement.Application.Workflows;
using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using DeviceAction = HomeManagement.Infrastructure.Database.Entities.DeviceAction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Silverback.Messaging.Publishing;

namespace HomeManagement.Tests;

/// <summary>
/// The workflow services of the hub over a temporary database, without a broker: every command to a device fails, and notifications only reach <see cref="Sender"/>.
/// </summary>
public sealed class WorkflowTestHub : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"home-management-tests-{Guid.NewGuid():N}.db");
    private ServiceProvider _services;

    private WorkflowTestHub() => _services = BuildServices();

    private ServiceProvider BuildServices()
    {
        ServiceCollection services = [];
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<TimeProvider>(Time);
        services.AddOptions<DevicePresenceOptions>();
        services.AddSingleton<IOptionsMonitor<WorkflowAutomationOptions>>(new FixedOptions(new WorkflowAutomationOptions
        {
            Enabled = true,
            CheckIntervalSeconds = 3600,
            TimeZoneId = "UTC"
        }));
        services.AddDbContextFactory<HomeManagementDbContext>(options => options
            .UseSqlite($"Data Source={_databasePath};Pooling=False", o => o.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTrackingWithIdentityResolution));
        services.AddScoped<IPublisher>(_ =>
        {
            Interlocked.Increment(ref _sentCommands);
            throw new InvalidOperationException("No broker");
        });
        services.AddSingleton<DeviceStateStore>();
        services.AddSingleton<DeviceRegistry>();
        services.AddSingleton<DeviceHub>();
        services.AddSingleton<DeviceActionExecutor>();
        services.AddSingleton<INotificationSender>(Sender);
        services.AddSingleton<NotificationDispatcher>();
        services.AddSingleton<WorkflowRunHistoryService>();
        services.AddSingleton<WorkflowRunner>();
        services.AddSingleton<WorkflowService>();
        services.AddSingleton<WorkflowTriggerService>();
        return services.BuildServiceProvider();
    }

    private int _sentCommands;

    public FakeTimeProvider Time { get; } = new(Now);

    public TestSender Sender { get; } = new();

    /// <summary>
    /// How many commands the hub tried to send to devices.
    /// </summary>
    public int SentCommands => Volatile.Read(ref _sentCommands);

    public DeviceStateStore Devices => _services.GetRequiredService<DeviceStateStore>();

    public WorkflowRunHistoryService History => _services.GetRequiredService<WorkflowRunHistoryService>();

    public WorkflowService Workflows => _services.GetRequiredService<WorkflowService>();

    public WorkflowTriggerService Triggers => _services.GetRequiredService<WorkflowTriggerService>();

    public static async Task<WorkflowTestHub> CreateAsync()
    {
        var hub = new WorkflowTestHub();
        await using var db = await hub.OpenDatabaseAsync();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        return hub;
    }

    /// <summary>
    /// Stops the hub and creates a new one over the same database. It does not know the devices until they report again, and its triggers are not started.
    /// </summary>
    public async Task RestartAsync()
    {
        await Triggers.StopAsync(TestContext.Current.CancellationToken);
        await _services.DisposeAsync();
        _services = BuildServices();
    }

    public Task<HomeManagementDbContext> OpenDatabaseAsync()
        => _services.GetRequiredService<IDbContextFactory<HomeManagementDbContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);

    public async Task<Workflow> AddWorkflowAsync(IList<WorkflowStep> steps, params IList<WorkflowTrigger> triggers)
    {
        foreach (var (index, step) in steps.Index())
        {
            step.Order = index;
        }

        foreach (var (index, trigger) in triggers.Index())
        {
            trigger.Order = index;
        }

        var workflow = new Workflow { Name = $"Workflow {Guid.NewGuid():N}", Steps = steps, Triggers = triggers };
        Assert.True((await Workflows.AddAsync(workflow, TestContext.Current.CancellationToken)).IsSuccess);
        return workflow;
    }

    /// <summary>
    /// Adds the device "Sensor" with the id "sensor" and one action whose command is "read".
    /// </summary>
    public async Task<DeviceAction> AddDeviceAsync(CommandType commandType = CommandType.Get)
    {
        await using var db = await OpenDatabaseAsync();
        var device = new Device
        {
            Name = "Sensor",
            DeviceId = "sensor",
            Actions = [new DeviceAction { Action = "Read", Command = "read", CommandType = commandType }]
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return device.Actions[0];
    }

    public async Task<List<WorkflowRun>> GetRunsAsync(Workflow workflow) => await History.ListAsync(workflow.Id, TestContext.Current.CancellationToken);

    /// <summary>
    /// Waits until the newest run of the workflow satisfies the condition.
    /// </summary>
    public async Task<WorkflowRun> WaitForRunAsync(Workflow workflow, Func<WorkflowRun, bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            if ((await History.ListAsync(workflow.Id, timeout.Token)).FirstOrDefault() is { } run && condition(run))
            {
                return run;
            }

            await Task.Delay(20, timeout.Token);
        }
    }

    public async Task<WorkflowTriggerState> GetStateAsync(Workflow workflow)
    {
        var state = await Triggers.GetStateAsync(workflow.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(state);
        return state;
    }

    /// <summary>
    /// Waits until the check loop leads to the state, e.g. after a device changed.
    /// </summary>
    public async Task WaitForReadinessAsync(Workflow workflow, WorkflowReadiness readiness)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while ((await GetStateAsync(workflow)).Readiness != readiness)
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Triggers.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
        foreach (var file in Directory.EnumerateFiles(Path.GetTempPath(), $"{Path.GetFileName(_databasePath)}*"))
        {
            File.Delete(file);
        }
    }

    private sealed class FixedOptions(WorkflowAutomationOptions options) : IOptionsMonitor<WorkflowAutomationOptions>
    {
        public WorkflowAutomationOptions CurrentValue => options;

        public WorkflowAutomationOptions Get(string? name) => options;

        public IDisposable? OnChange(Action<WorkflowAutomationOptions, string?> listener) => null;
    }
}

/// <summary>
/// A notification channel that keeps the messages, or does what a test tells it to.
/// </summary>
public sealed class TestSender : INotificationSender
{
    public ConcurrentQueue<string> Messages { get; } = [];

    /// <summary>
    /// What sending the message with this title does instead of succeeding.
    /// </summary>
    public Dictionary<string, Func<CancellationToken, Task<OperationResult>>> Handlers { get; } = [];

    public NotificationChannels Channel => NotificationChannels.Ntfy;

    public Task<OperationResult> SendAsync(string title, string message, CancellationToken token)
    {
        Messages.Enqueue(message);
        return Handlers.TryGetValue(title, out var handler) ? handler(token) : Task.FromResult(OperationResult.Success("Sent"));
    }
}
