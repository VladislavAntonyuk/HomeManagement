using HomeManagement.Application;
using HomeManagement.Application.Notifications;
using HomeManagement.Application.Workflows;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using DeviceAction = HomeManagement.Infrastructure.Database.Entities.DeviceAction;

namespace HomeManagement.Tests;

public sealed class WorkflowTriggerStateTests : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private WorkflowTestHub _hub = null!;

    public async ValueTask InitializeAsync() => _hub = await WorkflowTestHub.CreateAsync();

    public ValueTask DisposeAsync() => _hub.DisposeAsync();

    private static WorkflowStep Notify() => new NotifyStep { Title = "Alert", MessageTemplate = "{Trigger.Current}", Channels = NotificationChannels.Ntfy };

    private static DeviceResultTrigger Above(DeviceAction action, string expected) => new()
    {
        DeviceActionId = action.Id,
        PropertyPath = "$.temperature",
        Operator = WorkflowComparisonOperator.GreaterThan,
        ExpectedValue = expected,
        ValueType = WorkflowTriggerValueType.Number
    };

    private void Report(string temperature)
    {
        _hub.Devices.SetStatus("sensor", true);
        _hub.Devices.SetTelemetry("sensor", "read", $$"""{"temperature":{{temperature}}}""");
    }

    [Fact]
    public async Task ManualAndDisabledWorkflows_SaySo()
    {
        var manual = await _hub.AddWorkflowAsync([Notify()]);
        Assert.Equal(WorkflowReadiness.Manual, (await _hub.GetStateAsync(manual)).Readiness);

        var action = await _hub.AddDeviceAsync();
        Report("25");
        var disabled = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));
        await _hub.Workflows.SetEnabledAsync(disabled.Id, false, Token);
        var state = await _hub.GetStateAsync(disabled);
        Assert.Equal(WorkflowReadiness.Disabled, state.Readiness);
        Assert.Equal(WorkflowTriggerMatch.Matched, Assert.Single(state.Triggers).Match);

        Assert.Null(await _hub.Triggers.GetStateAsync(12345, Token));
    }

    [Fact]
    public async Task DeviceValue_ShowsWhatTheTriggerComparesAndRunsOncePerMatch()
    {
        var action = await _hub.AddDeviceAsync();
        var workflow = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));

        var state = await _hub.GetStateAsync(workflow);
        Assert.Equal(WorkflowReadiness.Unknown, state.Readiness);
        var check = Assert.Single(state.Triggers);
        Assert.Equal(WorkflowTriggerMatch.Unknown, check.Match);
        Assert.NotNull(check.Problem);

        Report("15");
        check = Assert.Single((await _hub.GetStateAsync(workflow)).Triggers);
        Assert.Equal((WorkflowTriggerMatch.NotMatched, "15"), (check.Match, check.CurrentValue));

        await _hub.Triggers.StartAsync(Token);
        Report("25");
        var run = await _hub.WaitForRunAsync(workflow, x => x.Status == WorkflowRunStatus.Succeeded);
        Assert.Equal(WorkflowRunSource.Trigger, run.Source);
        Assert.Equal(new DeviceResultTriggerSnapshot("Sensor", "Read", "$.temperature", WorkflowComparisonOperator.GreaterThan, "20"), run.Trigger);
        Assert.Equal("25", run.TriggerValue);
        Assert.Contains("25", run.Steps[0].Result);

        await _hub.WaitForReadinessAsync(workflow, WorkflowReadiness.WaitsForEnd);
        Report("10");
        await _hub.WaitForReadinessAsync(workflow, WorkflowReadiness.NotMatched);
        Assert.Single(await _hub.GetRunsAsync(workflow));
    }

    [Fact]
    public async Task HubRestart_DoesNotRepeatTheRunWhileTheValueStillMatches()
    {
        var action = await _hub.AddDeviceAsync();
        var workflow = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));
        Report("25");
        await _hub.Triggers.StartAsync(Token);
        await _hub.WaitForRunAsync(workflow, x => x.Status == WorkflowRunStatus.Succeeded);

        await _hub.RestartAsync();
        // The first check runs before the device has reported.
        var firstCheck = await _hub.AddWorkflowAsync([Notify()], new DateTrigger { Operator = WorkflowComparisonOperator.GreaterThan, Date = new DateOnly(2026, 1, 1) });
        await _hub.Triggers.StartAsync(Token);
        await _hub.WaitForRunAsync(firstCheck, x => x.Status == WorkflowRunStatus.Succeeded);
        var state = await _hub.GetStateAsync(workflow);

        await ReportAndCheckAsync(action, "25");
        Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowReadiness.Unknown, state.Readiness);

        await RunsAgainAfterTheValueStoppedMatchingAsync(workflow);
    }

    [Fact]
    public async Task DeviceThatWasOffline_DoesNotRepeatTheRunWhileTheValueStillMatches()
    {
        var action = await _hub.AddDeviceAsync();
        var workflow = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));
        Report("25");
        await _hub.Triggers.StartAsync(Token);
        await _hub.WaitForRunAsync(workflow, x => x.Status == WorkflowRunStatus.Succeeded);

        var offline = await _hub.AddWorkflowAsync([Notify()], new DeviceStatusTrigger { DeviceId = action.DeviceId, ExpectedStatus = DeviceStatus.Offline });
        await ReportAndCheckAsync(action, "26");
        _hub.Devices.SetStatus("sensor", false);
        await _hub.WaitForRunAsync(offline, x => x.Status == WorkflowRunStatus.Succeeded);

        await ReportAndCheckAsync(action, "25");
        Assert.Single(await _hub.GetRunsAsync(workflow));

        await RunsAgainAfterTheValueStoppedMatchingAsync(workflow);
    }

    /// <summary>
    /// Reports a value above 20 and waits until the triggers were checked with it: a new workflow with the same trigger runs then.
    /// </summary>
    private async Task ReportAndCheckAsync(DeviceAction action, string temperature)
    {
        var check = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));
        Report(temperature);
        await _hub.WaitForRunAsync(check, x => x.Status == WorkflowRunStatus.Succeeded);
    }

    private async Task RunsAgainAfterTheValueStoppedMatchingAsync(Workflow workflow)
    {
        Report("10");
        while (true)
        {
            await using var db = await _hub.OpenDatabaseAsync();
            if ((await db.Workflows.SingleAsync(x => x.Id == workflow.Id, Token)).WasMatched == false)
            {
                break;
            }

            await Task.Delay(20, Token);
        }

        var firstRun = Assert.Single(await _hub.GetRunsAsync(workflow));
        Report("30");
        await _hub.WaitForRunAsync(workflow, x => x.Id != firstRun.Id && x.Status == WorkflowRunStatus.Succeeded);
        Assert.Equal(2, (await _hub.GetRunsAsync(workflow)).Count);
    }

    [Fact]
    public async Task WhileATriggeredRunIsGoing_TriggersAreShownAsPaused()
    {
        var action = await _hub.AddDeviceAsync();
        var finish = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _hub.Sender.Handlers["Alert"] = token => finish.Task.WaitAsync(token);
        var workflow = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));
        Report("25");
        await _hub.Triggers.StartAsync(Token);

        await _hub.WaitForReadinessAsync(workflow, WorkflowReadiness.Running);
        finish.SetResult(OperationResult.Success("Sent"));
        await _hub.WaitForReadinessAsync(workflow, WorkflowReadiness.WaitsForEnd);
    }

    [Fact]
    public async Task Stop_InterruptsAndRecordsTheTriggeredRun()
    {
        var action = await _hub.AddDeviceAsync();
        var workflow = await _hub.AddWorkflowAsync([new DelayStep { Delay = TimeSpan.FromHours(1) }, Notify()], Above(action, "20"));
        Report("25");
        await _hub.Triggers.StartAsync(Token);
        await _hub.WaitForRunAsync(workflow, x => x.Steps[0].Status == WorkflowRunStepStatus.Running);

        await _hub.Triggers.StopAsync(Token);

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowRunStatus.Interrupted, run.Status);
        Assert.Equal([WorkflowRunStepStatus.Interrupted, WorkflowRunStepStatus.NotRun], run.Steps.Select(x => x.Status));
    }

    [Fact]
    public async Task ShowingADeviceStatusTrigger_DoesNotUseUpTheChange()
    {
        var action = await _hub.AddDeviceAsync();
        var workflow = await _hub.AddWorkflowAsync([Notify()], new DeviceStatusTrigger { DeviceId = action.DeviceId, ExpectedStatus = DeviceStatus.Offline });
        var state = await _hub.GetStateAsync(workflow);
        Assert.Equal((WorkflowReadiness.Unknown, WorkflowTriggerMatch.Unknown), (state.Readiness, state.Triggers[0].Match));

        await _hub.Triggers.StartAsync(Token);
        _hub.Devices.SetStatus("sensor", true);
        await WaitForHadStatusAsync(false);
        await _hub.Triggers.StopAsync(Token);

        // Nobody checks now, so only showing the state could use up the change.
        _hub.Devices.SetStatus("sensor", false);
        for (var i = 0; i < 3; i++)
        {
            state = await _hub.GetStateAsync(workflow);
            Assert.Equal((WorkflowReadiness.Due, WorkflowTriggerMatch.Matched), (state.Readiness, state.Triggers[0].Match));
        }

        await WaitForHadStatusAsync(false);
        await _hub.Triggers.StartAsync(Token);
        var run = await _hub.WaitForRunAsync(workflow, x => x.Status == WorkflowRunStatus.Succeeded);
        Assert.Equal(new DeviceStatusTriggerSnapshot("Sensor", DeviceStatus.Offline), run.Trigger);
        await _hub.WaitForReadinessAsync(workflow, WorkflowReadiness.WaitsForNextEvent);
        Assert.Equal(WorkflowTriggerMatch.Handled, (await _hub.GetStateAsync(workflow)).Triggers[0].Match);

        async Task WaitForHadStatusAsync(bool expected)
        {
            while (true)
            {
                await using var db = await _hub.OpenDatabaseAsync();
                if ((await db.Set<DeviceStatusTrigger>().SingleAsync(Token)).HadStatus == expected)
                {
                    return;
                }

                await Task.Delay(20, Token);
            }
        }
    }

    [Fact]
    public async Task ShowingAnEventTrigger_DoesNotUseUpTheEvent()
    {
        var action = await _hub.AddDeviceAsync(CommandType.Event);
        var workflow = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));
        await _hub.Triggers.StartAsync(Token);
        await _hub.Triggers.StopAsync(Token);
        _hub.Time.Advance(TimeSpan.FromSeconds(1));
        Report("25");

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(WorkflowReadiness.Due, (await _hub.GetStateAsync(workflow)).Readiness);
        }
    }

    [Fact]
    public async Task ShowingAnAtTimeTrigger_DoesNotUseUpTheDay()
    {
        var at = TimeOnly.FromDateTime(WorkflowTestHub.Now.UtcDateTime);
        var workflow = await _hub.AddWorkflowAsync([Notify()], new TimeTrigger
        {
            Operator = WorkflowComparisonOperator.Equal,
            From = new TimePoint(WorkflowTimeReference.Fixed, at, 0)
        });

        Assert.Equal(WorkflowReadiness.Due, (await _hub.GetStateAsync(workflow)).Readiness);
        await _hub.Triggers.StartAsync(Token);
        await _hub.WaitForRunAsync(workflow, x => x.Status == WorkflowRunStatus.Succeeded);
        await _hub.WaitForReadinessAsync(workflow, WorkflowReadiness.WaitsForNextEvent);

        _hub.Time.Advance(TimeSpan.FromHours(5));
        Assert.Equal(WorkflowReadiness.NotMatched, (await _hub.GetStateAsync(workflow)).Readiness);
    }

    [Fact]
    public async Task ShowingATriggerThatReadsACommand_DoesNotSendIt()
    {
        var action = await _hub.AddDeviceAsync(CommandType.Post);
        _hub.Devices.SetStatus("sensor", true);
        var workflow = await _hub.AddWorkflowAsync([Notify()], Above(action, "20"));

        Assert.Equal(WorkflowTriggerMatch.Unknown, (await _hub.GetStateAsync(workflow)).Triggers[0].Match);
        _hub.Devices.SetCommandOutput("sensor", "read", new CommandResponse(true, """{"temperature":25}"""));
        var check = (await _hub.GetStateAsync(workflow)).Triggers[0];

        Assert.Equal((WorkflowTriggerMatch.Matched, "25"), (check.Match, check.CurrentValue));
        Assert.Equal(0, _hub.SentCommands);
    }

    [Fact]
    public async Task ShowingTheState_ChangesNothingInTheDatabase()
    {
        var action = await _hub.AddDeviceAsync();
        Report("25");
        var workflow = await _hub.AddWorkflowAsync(
            [Notify()],
            Above(action, "20"),
            new DeviceStatusTrigger { DeviceId = action.DeviceId, ExpectedStatus = DeviceStatus.Online },
            new TimeTrigger { Operator = WorkflowComparisonOperator.Equal, From = new TimePoint(WorkflowTimeReference.Fixed, TimeOnly.FromDateTime(WorkflowTestHub.Now.UtcDateTime), 0) });

        await _hub.GetStateAsync(workflow);

        await using var db = await _hub.OpenDatabaseAsync();
        var stored = await db.Workflows.Include(x => x.Triggers).SingleAsync(Token);
        Assert.Null(stored.WasMatched);
        Assert.Null(stored.LastTriggeredAtUtc);
        Assert.Null(stored.Triggers.OfType<DeviceResultTrigger>().Single().WasMatched);
        Assert.Null(stored.Triggers.OfType<DeviceStatusTrigger>().Single().HadStatus);
        Assert.Null(stored.Triggers.OfType<TimeTrigger>().Single().LastMatchedDate);
        Assert.Empty(await _hub.GetRunsAsync(workflow));
    }
}
