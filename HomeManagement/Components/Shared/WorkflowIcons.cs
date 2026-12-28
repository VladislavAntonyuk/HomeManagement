using HomeManagement.Infrastructure.Database.Entities;
using MudBlazor;

namespace HomeManagement.Components.Shared;

/// <summary>
/// One icon per kind of trigger and step, so the workflow list and the editor look the same.
/// </summary>
public static class WorkflowIcons
{
    public const string Workflow = Icons.Material.Rounded.AccountTree;
    public const string Manual = Icons.Material.Rounded.TouchApp;
    public const string DateTrigger = Icons.Material.Rounded.Event;
    public const string TimeTrigger = Icons.Material.Rounded.Schedule;
    public const string DeviceValueTrigger = Icons.Material.Rounded.Sensors;
    public const string DeviceStatusTrigger = Icons.Material.Rounded.Power;
    public const string DeviceActionStep = Icons.Material.Rounded.PlayCircle;
    public const string DelayStep = Icons.Material.Rounded.HourglassEmpty;
    public const string NotifyStep = Icons.Material.Rounded.Notifications;
    public const string History = Icons.Material.Rounded.History;
    public const string Failed = Icons.Material.Rounded.Error;
    public const string Interrupted = Icons.Material.Rounded.Warning;

    public static string Of(WorkflowTriggerSnapshot trigger) => trigger switch
    {
        DateTriggerSnapshot => DateTrigger,
        TimeTriggerSnapshot => TimeTrigger,
        DeviceResultTriggerSnapshot => DeviceValueTrigger,
        DeviceStatusTriggerSnapshot => DeviceStatusTrigger
    };

    public static string Of(WorkflowStepSnapshot step) => step switch
    {
        DeviceActionStepSnapshot => DeviceActionStep,
        DelayStepSnapshot => DelayStep,
        NotifyStepSnapshot => NotifyStep
    };
}
