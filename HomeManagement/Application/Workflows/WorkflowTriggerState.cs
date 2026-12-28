using HomeManagement.Infrastructure.Database.Entities;

namespace HomeManagement.Application.Workflows;

/// <summary>
/// Why a workflow does or does not run now.
/// </summary>
public enum WorkflowReadiness
{
    /// <summary>
    /// It has no triggers, so it only runs when someone runs it.
    /// </summary>
    Manual,

    Disabled,

    /// <summary>
    /// The hub does not check triggers at all, see <see cref="WorkflowAutomationOptions.Enabled"/>.
    /// </summary>
    AutomationOff,

    /// <summary>
    /// A trigger started it and it still runs. Its triggers are not checked until it ends.
    /// </summary>
    Running,

    /// <summary>
    /// The result depends on a device status or value the hub does not know, e.g. right after it started or while the device is offline.
    /// </summary>
    Unknown,

    NotMatched,

    /// <summary>
    /// Everything matches, except that an event, e.g. a device going offline, was handled already.
    /// </summary>
    WaitsForNextEvent,

    /// <summary>
    /// The triggers match since an earlier check, so they must stop matching before it runs again.
    /// </summary>
    WaitsForEnd,

    /// <summary>
    /// The triggers match, and it runs at every regular check while they do.
    /// </summary>
    Repeats,

    /// <summary>
    /// The triggers match, and it runs at the next check.
    /// </summary>
    Due
}

public enum WorkflowTriggerMatch
{
    /// <summary>
    /// There is no value to compare, e.g. the device is offline or did not report it yet.
    /// </summary>
    Unknown,

    NotMatched,

    Matched,

    /// <summary>
    /// The value matches, but the trigger is an event and an earlier check handled it.
    /// </summary>
    Handled
}

/// <param name="CurrentValue">The value the trigger compares, or null when there is none.</param>
/// <param name="Problem">Why there is no value, or null when there is one.</param>
public sealed record WorkflowTriggerCheck(WorkflowTriggerSnapshot Trigger, WorkflowTriggerMatch Match, string? CurrentValue, string? Problem);

public sealed record WorkflowTriggerState(
    WorkflowReadiness Readiness,
    WorkflowConditionOperator ConditionOperator,
    IReadOnlyList<WorkflowTriggerCheck> Triggers);
