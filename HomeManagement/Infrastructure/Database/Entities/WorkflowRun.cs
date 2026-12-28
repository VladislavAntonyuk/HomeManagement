namespace HomeManagement.Infrastructure.Database.Entities;

/// <summary>
/// What started a run. The numbers are stored in the database, so they never change.
/// </summary>
public enum WorkflowRunSource
{
    Trigger = 0,
    WebUi = 1,
    Api = 2,
    Mcp = 3
}

/// <summary>
/// The numbers are stored in the database, so they never change.
/// </summary>
public enum WorkflowRunStatus
{
    Running = 0,
    Succeeded = 1,

    /// <summary>
    /// At least one step failed.
    /// </summary>
    Failed = 2,

    /// <summary>
    /// The run was cancelled, or the hub stopped, before the last step.
    /// </summary>
    Interrupted = 3
}

/// <summary>
/// The numbers are stored in the database, so they never change.
/// </summary>
public enum WorkflowRunStepStatus
{
    /// <summary>
    /// Waits for the steps before it. In a run that ended, the step never ran.
    /// </summary>
    NotRun = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,

    /// <summary>
    /// The run was cancelled, or the hub stopped, during the step.
    /// </summary>
    Interrupted = 4
}

/// <summary>
/// One run of a workflow, kept for the run history.
/// </summary>
public class WorkflowRun
{
    public int Id { get; init; }

    public int WorkflowId { get; init; }

    public DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>
    /// Null while it runs, and when the hub stopped during the run, because nobody knows when that was.
    /// </summary>
    public DateTimeOffset? EndedAtUtc { get; set; }

    public WorkflowRunStatus Status { get; set; }

    public WorkflowRunSource Source { get; init; }

    /// <summary>
    /// The trigger that started the run, the one the {Trigger.*} placeholders describe, or null when someone ran the workflow.
    /// </summary>
    public WorkflowTriggerSnapshot? Trigger { get; init; }

    /// <summary>
    /// The value the trigger read, e.g. "21.5".
    /// </summary>
    public string? TriggerValue { get; init; }

    public IList<WorkflowRunStep> Steps { get; init; } = [];
}

/// <summary>
/// A step of a run, also one that did not run.
/// </summary>
public class WorkflowRunStep
{
    public int Id { get; init; }

    public int WorkflowRunId { get; init; }

    public int Order { get; init; }

    public required WorkflowStepSnapshot Step { get; init; }

    public WorkflowRunStepStatus Status { get; set; }

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? EndedAtUtc { get; set; }

    /// <summary>
    /// What the device answered, or the notification text, shortened.
    /// </summary>
    public string? Result { get; set; }

    public string? Error { get; set; }
}
