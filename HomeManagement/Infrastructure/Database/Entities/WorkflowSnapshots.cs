using System.Text.Json.Serialization;
using HomeManagement.Application.Notifications;
using HomeManagement.Shared;

namespace HomeManagement.Infrastructure.Database.Entities;

/// <summary>
/// What a trigger was when it was read, without references to devices, so a run in the history does not change when the workflow or the device does.
/// It keeps the values and not a finished sentence, so everyone reads it in their own language.
/// The type names are stored, so they never change.
/// </summary>
[JsonDerivedType(typeof(DateTriggerSnapshot), "date")]
[JsonDerivedType(typeof(TimeTriggerSnapshot), "time")]
[JsonDerivedType(typeof(DeviceResultTriggerSnapshot), "deviceResult")]
[JsonDerivedType(typeof(DeviceStatusTriggerSnapshot), "deviceStatus")]
public closed record class WorkflowTriggerSnapshot
{
    public static WorkflowTriggerSnapshot Of(WorkflowTrigger trigger) => trigger switch
    {
        DateTrigger date => new DateTriggerSnapshot(date.Operator, date.Date, date.DateTo),
        TimeTrigger time => new TimeTriggerSnapshot(time.Operator, time.From, time.To),
        DeviceResultTrigger result => new DeviceResultTriggerSnapshot(
            result.DeviceAction.Device.Name, result.DeviceAction.Action, result.PropertyPath, result.Operator, result.ExpectedValue),
        DeviceStatusTrigger status => new DeviceStatusTriggerSnapshot(status.Device.Name, status.ExpectedStatus)
    };
}

public sealed record class DateTriggerSnapshot(WorkflowComparisonOperator Operator, DateOnly Date, DateOnly? DateTo) : WorkflowTriggerSnapshot;

public sealed record class TimeTriggerSnapshot(WorkflowComparisonOperator Operator, TimePoint From, TimePoint? To) : WorkflowTriggerSnapshot;

public sealed record class DeviceResultTriggerSnapshot(
    string Device,
    string Action,
    string PropertyPath,
    WorkflowComparisonOperator Operator,
    string ExpectedValue) : WorkflowTriggerSnapshot;

public sealed record class DeviceStatusTriggerSnapshot(string Device, DeviceStatus ExpectedStatus) : WorkflowTriggerSnapshot;

/// <summary>
/// What a step was when it was read, see <see cref="WorkflowTriggerSnapshot"/>.
/// </summary>
[JsonDerivedType(typeof(DeviceActionStepSnapshot), "deviceAction")]
[JsonDerivedType(typeof(DelayStepSnapshot), "delay")]
[JsonDerivedType(typeof(NotifyStepSnapshot), "notify")]
public closed record class WorkflowStepSnapshot
{
    public static WorkflowStepSnapshot Of(WorkflowStep step) => step switch
    {
        DeviceActionStep action => new DeviceActionStepSnapshot(
            action.DeviceAction.Device.Name, action.DeviceAction.Action, action.Value, action.DeviceAction.Parameter),
        DelayStep delay => new DelayStepSnapshot(delay.Delay),
        NotifyStep notify => new NotifyStepSnapshot(notify.Title, notify.Channels)
    };
}

/// <param name="Parameter">Says how people read the value, e.g. its unit.</param>
public sealed record class DeviceActionStepSnapshot(string Device, string Action, string? Value, ActionParameter? Parameter) : WorkflowStepSnapshot;

public sealed record class DelayStepSnapshot(TimeSpan Delay) : WorkflowStepSnapshot;

public sealed record class NotifyStepSnapshot(string Title, NotificationChannels Channels) : WorkflowStepSnapshot;
