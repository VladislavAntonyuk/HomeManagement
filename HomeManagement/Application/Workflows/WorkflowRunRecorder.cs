using HomeManagement.Infrastructure.Database.Entities;

namespace HomeManagement.Application.Workflows;

/// <summary>
/// Records one run. Its methods never throw because of the history.
/// </summary>
/// <param name="save">Saves the run and all its steps.</param>
public sealed class WorkflowRunRecorder(WorkflowRun run, Func<WorkflowRun, Task> save, TimeProvider timeProvider)
{
    public Task StartStepAsync(int index)
    {
        var step = run.Steps[index];
        step.Status = WorkflowRunStepStatus.Running;
        step.StartedAtUtc = timeProvider.GetUtcNow();
        return save(run);
    }

    /// <summary>
    /// It is saved together with the start of the next step, or the end of the run, which follow at once.
    /// </summary>
    public void EndStep(int index, StepOutcome outcome)
    {
        var step = run.Steps[index];
        step.EndedAtUtc = timeProvider.GetUtcNow();
        switch (outcome)
        {
            case StepSucceeded succeeded:
                step.Status = WorkflowRunStepStatus.Succeeded;
                step.Result = WorkflowRunText.Shorten(succeeded.Values.GetValueOrDefault("Message"));
                break;
            case StepFailed failed:
                step.Status = WorkflowRunStepStatus.Failed;
                step.Error = WorkflowRunText.Shorten(failed.Error);
                // The error of a device action already has its answer; a notification that was not sent is worth keeping.
                step.Result = step.Step is NotifyStepSnapshot ? WorkflowRunText.Shorten(failed.Values.GetValueOrDefault("Message")) : null;
                break;
        }
    }

    /// <summary>
    /// Ends a run that got to its last step.
    /// </summary>
    public Task CompleteAsync()
        => EndAsync(run.Steps.Any(x => x.Status == WorkflowRunStepStatus.Failed) ? WorkflowRunStatus.Failed : WorkflowRunStatus.Succeeded);

    /// <summary>
    /// Ends a run that was cancelled.
    /// </summary>
    public Task InterruptAsync()
    {
        EndRunningStep(WorkflowRunStepStatus.Interrupted, null);
        return EndAsync(WorkflowRunStatus.Interrupted);
    }

    /// <summary>
    /// Ends a run whose step threw.
    /// </summary>
    public Task FailAsync(Exception exception)
    {
        EndRunningStep(WorkflowRunStepStatus.Failed, exception.Message);
        return EndAsync(WorkflowRunStatus.Failed);
    }

    private void EndRunningStep(WorkflowRunStepStatus status, string? error)
    {
        if (run.Steps.FirstOrDefault(x => x.Status == WorkflowRunStepStatus.Running) is { } step)
        {
            step.Status = status;
            step.Error = WorkflowRunText.Shorten(error);
            step.EndedAtUtc = timeProvider.GetUtcNow();
        }
    }

    private Task EndAsync(WorkflowRunStatus status)
    {
        run.Status = status;
        run.EndedAtUtc = timeProvider.GetUtcNow();
        return save(run);
    }
}
