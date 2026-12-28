using HomeManagement.Application;
using HomeManagement.Application.Notifications;
using HomeManagement.Application.Workflows;
using HomeManagement.Infrastructure.Database.Entities;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Tests;

public sealed class WorkflowRunHistoryTests : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private WorkflowTestHub _hub = null!;

    public async ValueTask InitializeAsync() => _hub = await WorkflowTestHub.CreateAsync();

    public ValueTask DisposeAsync() => _hub.DisposeAsync();

    private static NotifyStep Notify(string title, string message = "Hello")
        => new() { Title = title, MessageTemplate = message, Channels = NotificationChannels.Ntfy };

    [Theory]
    [InlineData(WorkflowRunSource.WebUi)]
    [InlineData(WorkflowRunSource.Api)]
    [InlineData(WorkflowRunSource.Mcp)]
    public async Task Run_EveryStepSucceeds_RecordsTheRun(WorkflowRunSource source)
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First"), new DelayStep(), Notify("Second")]);
        _hub.Sender.Handlers["First"] = _ =>
        {
            _hub.Time.Advance(TimeSpan.FromSeconds(5));
            return Task.FromResult(OperationResult.Success("Sent"));
        };

        Assert.True((await _hub.Workflows.RunAsync(workflow.Id, source, Token)).IsSuccess);

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowRunStatus.Succeeded, run.Status);
        Assert.Equal(source, run.Source);
        Assert.Null(run.Trigger);
        Assert.Equal(WorkflowTestHub.Now, run.StartedAtUtc);
        Assert.Equal(WorkflowTestHub.Now.AddSeconds(5), run.EndedAtUtc);
        Assert.Equal([0, 1, 2], run.Steps.Select(x => x.Order));
        Assert.All(run.Steps, x => Assert.Equal(WorkflowRunStepStatus.Succeeded, x.Status));
        Assert.Equal(new NotifyStepSnapshot("First", NotificationChannels.Ntfy), run.Steps[0].Step);
        Assert.Equal(TimeSpan.FromSeconds(5), run.Steps[0].EndedAtUtc - run.Steps[0].StartedAtUtc);
        Assert.Contains("Hello", run.Steps[0].Result);

        await using var db = await _hub.OpenDatabaseAsync();
        Assert.Equal(WorkflowTestHub.Now, (await db.Workflows.SingleAsync(Token)).LastTriggeredAtUtc);
    }

    [Fact]
    public async Task Run_StepFails_RunsAndRecordsTheLaterSteps()
    {
        var action = await _hub.AddDeviceAsync(Shared.CommandType.Post);
        var workflow = await _hub.AddWorkflowAsync([new DeviceActionStep { DeviceActionId = action.Id }, Notify("Broken"), Notify("Later")]);
        _hub.Sender.Handlers["Broken"] = _ => Task.FromResult(OperationResult.Failure("No internet"));

        Assert.False((await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token)).IsSuccess);

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowRunStatus.Failed, run.Status);
        Assert.Equal([WorkflowRunStepStatus.Failed, WorkflowRunStepStatus.Failed, WorkflowRunStepStatus.Succeeded], run.Steps.Select(x => x.Status));
        Assert.Contains("Sensor", run.Steps[0].Error);
        Assert.Contains("No internet", run.Steps[1].Error);
        Assert.Contains("Hello", run.Steps[1].Result);
        Assert.Null(run.Steps[2].Error);
        Assert.Equal(2, _hub.Sender.Messages.Count);
    }

    [Fact]
    public async Task Run_StepThrows_RecordsTheErrorAndTheStepsThatNeverRan()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First"), Notify("Broken"), Notify("Never")]);
        _hub.Sender.Handlers["Broken"] = _ => throw new InvalidOperationException("Boom");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token));

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowRunStatus.Failed, run.Status);
        Assert.NotNull(run.EndedAtUtc);
        Assert.Equal([WorkflowRunStepStatus.Succeeded, WorkflowRunStepStatus.Failed, WorkflowRunStepStatus.NotRun], run.Steps.Select(x => x.Status));
        Assert.Equal("Boom", run.Steps[1].Error);
        Assert.Null(run.Steps[2].StartedAtUtc);
    }

    [Fact]
    public async Task Run_Cancelled_IsInterruptedAndKeepsNothingOpenDuringTheDelay()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First"), new DelayStep { Delay = TimeSpan.FromHours(1) }, Notify("Never")]);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.Api, cancellation.Token);

        var during = await _hub.WaitForRunAsync(workflow, x => x.Steps[1].Status == WorkflowRunStepStatus.Running);
        Assert.Equal(WorkflowRunStatus.Running, during.Status);
        Assert.Equal([WorkflowRunStepStatus.Succeeded, WorkflowRunStepStatus.Running, WorkflowRunStepStatus.NotRun], during.Steps.Select(x => x.Status));
        Assert.Null(during.EndedAtUtc);
        Assert.Equal(WorkflowRunStatus.Running, (await _hub.History.GetLatestAsync(Token))[workflow.Id].Status);

        // Another writer gets through at once, so the run holds no transaction.
        await using (var db = await _hub.OpenDatabaseAsync())
        {
            db.Database.SetCommandTimeout(1);
            await db.Database.ExecuteSqlAsync($"UPDATE Workflows SET Description = 'edited'", Token);
        }

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowRunStatus.Interrupted, run.Status);
        Assert.NotNull(run.EndedAtUtc);
        Assert.Equal([WorkflowRunStepStatus.Succeeded, WorkflowRunStepStatus.Interrupted, WorkflowRunStepStatus.NotRun], run.Steps.Select(x => x.Status));
    }

    [Fact]
    public async Task MarkInterrupted_OnlyChangesRunsThatWereRunning()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First")]);
        await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token);
        await using (var db = await _hub.OpenDatabaseAsync())
        {
            db.WorkflowRuns.Add(CreateRun(workflow, WorkflowRunStatus.Running, WorkflowRunStepStatus.Running, WorkflowRunStepStatus.NotRun));
            await db.SaveChangesAsync(Token);
        }

        await _hub.History.MarkInterruptedAsync(Token);

        var runs = await _hub.GetRunsAsync(workflow);
        Assert.Equal([WorkflowRunStatus.Interrupted, WorkflowRunStatus.Succeeded], runs.Select(x => x.Status));
        Assert.Null(runs[0].EndedAtUtc);
        Assert.Equal([WorkflowRunStepStatus.Interrupted, WorkflowRunStepStatus.NotRun], runs[0].Steps.Select(x => x.Status));
        Assert.Equal(WorkflowRunStepStatus.Succeeded, runs[1].Steps[0].Status);
    }

    [Fact]
    public async Task Run_KeepsTheNewestRunsOfEachWorkflow()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First")]);
        var other = await _hub.AddWorkflowAsync([Notify("Other")]);
        await _hub.Workflows.RunAsync(other.Id, WorkflowRunSource.WebUi, Token);
        int stillRunningId;
        await using (var db = await _hub.OpenDatabaseAsync())
        {
            var stillRunning = CreateRun(workflow, WorkflowRunStatus.Running, WorkflowRunStepStatus.Running);
            db.WorkflowRuns.Add(stillRunning);
            await db.SaveChangesAsync(Token);
            stillRunningId = stillRunning.Id;
        }

        for (var i = 0; i < WorkflowRunHistoryService.MaxRunsPerWorkflow + 3; i++)
        {
            await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token);
        }

        var runs = await _hub.GetRunsAsync(workflow);
        // The one that still runs is older than all of them and is kept until it ends.
        Assert.Equal(WorkflowRunHistoryService.MaxRunsPerWorkflow + 1, runs.Count);
        Assert.Equal(stillRunningId, runs[^1].Id);
        Assert.Equal(stillRunningId + 4, runs[^2].Id);
        Assert.Single(await _hub.GetRunsAsync(other));
        await using (var db = await _hub.OpenDatabaseAsync())
        {
            Assert.Equal(runs.Count + 1, await db.Set<WorkflowRunStep>().CountAsync(Token));
        }
    }

    [Fact]
    public async Task Delete_RemovesTheRunsOfTheWorkflow()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First")]);
        var other = await _hub.AddWorkflowAsync([Notify("Other")]);
        await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token);
        await _hub.Workflows.RunAsync(other.Id, WorkflowRunSource.WebUi, Token);

        Assert.True((await _hub.Workflows.DeleteAsync(workflow.Id, Token)).IsSuccess);

        Assert.Empty(await _hub.GetRunsAsync(workflow));
        Assert.Single(await _hub.GetRunsAsync(other));
        await using var db = await _hub.OpenDatabaseAsync();
        Assert.Equal(1, await db.Set<WorkflowRunStep>().CountAsync(Token));
    }

    [Fact]
    public async Task Delete_DuringTheRun_DoesNotStopIt()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("Deletes"), Notify("Later")]);
        _hub.Sender.Handlers["Deletes"] = async token => await _hub.Workflows.DeleteAsync(workflow.Id, token);

        Assert.True((await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token)).IsSuccess);

        Assert.Equal(2, _hub.Sender.Messages.Count);
        await using var db = await _hub.OpenDatabaseAsync();
        Assert.Equal(0, await db.WorkflowRuns.CountAsync(Token));
    }

    [Fact]
    public async Task Run_HistoryCannotBeWritten_StillRunsTheWorkflow()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First"), Notify("Second")]);
        await using (var db = await _hub.OpenDatabaseAsync())
        {
            await db.Database.ExecuteSqlAsync($"ALTER TABLE WorkflowRuns RENAME TO Hidden", Token);
        }

        Assert.True((await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token)).IsSuccess);
        await _hub.History.MarkInterruptedAsync(Token);

        Assert.Equal(2, _hub.Sender.Messages.Count);
    }

    [Fact]
    public async Task Run_HistoryFailsOnce_TheNextSaveRecordsEverything()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("First"), Notify("Second")]);
        await ExecuteAsync($"ALTER TABLE WorkflowRuns RENAME TO Hidden");
        _hub.Sender.Handlers["First"] = async _ =>
        {
            await ExecuteAsync($"ALTER TABLE Hidden RENAME TO WorkflowRuns");
            return OperationResult.Success("Sent");
        };

        await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token);

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal(WorkflowRunStatus.Succeeded, run.Status);
        Assert.All(run.Steps, x => Assert.Equal(WorkflowRunStepStatus.Succeeded, x.Status));

        async Task ExecuteAsync(FormattableString sql)
        {
            await using var db = await _hub.OpenDatabaseAsync();
            await db.Database.ExecuteSqlAsync(sql, Token);
        }
    }

    [Fact]
    public async Task Update_DoesNotChangeOldRuns()
    {
        var workflow = await _hub.AddWorkflowAsync([Notify("Old title"), new DelayStep()]);
        await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token);

        await _hub.Workflows.UpdateAsync(workflow.Id, new Workflow { Name = workflow.Name, Steps = [Notify("New title")] }, Token);

        var run = Assert.Single(await _hub.GetRunsAsync(workflow));
        Assert.Equal([new NotifyStepSnapshot("Old title", NotificationChannels.Ntfy), new DelayStepSnapshot(TimeSpan.Zero)], run.Steps.Select(x => x.Step));
    }

    [Fact]
    public async Task Run_LongMessage_IsSentWholeAndStoredShort()
    {
        var message = string.Join(' ', Enumerable.Repeat("word", 1000));
        var workflow = await _hub.AddWorkflowAsync([Notify("Report", message)]);

        await _hub.Workflows.RunAsync(workflow.Id, WorkflowRunSource.WebUi, Token);

        Assert.Equal(message, Assert.Single(_hub.Sender.Messages));
        var result = Assert.Single(await _hub.GetRunsAsync(workflow)).Steps[0].Result;
        Assert.Equal(WorkflowRunText.MaxLength, result!.Length);
        Assert.EndsWith("…", result);
    }

    private static WorkflowRun CreateRun(Workflow workflow, WorkflowRunStatus status, params WorkflowRunStepStatus[] steps) => new()
    {
        WorkflowId = workflow.Id,
        StartedAtUtc = WorkflowTestHub.Now,
        Status = status,
        Steps = [.. steps.Select((x, index) => new WorkflowRunStep { Order = index, Step = new DelayStepSnapshot(TimeSpan.FromHours(1)), Status = x })]
    };
}
