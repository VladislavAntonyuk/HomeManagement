using HomeManagement.Application;
using HomeManagement.Application.Dashboard;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Application.Workflows;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;

namespace HomeManagement.Infrastructure.Api;

/// <summary>
/// One mapping from the hub's model to the shared contracts, used by the REST API and the MCP tools.
/// </summary>
public static class ApiMappings
{
    extension(DeviceOverview overview)
    {
        public DeviceDto ToDto() => new(
            overview.Device.Id,
            overview.Device.Name,
            overview.Device.DeviceId,
            overview.Device.Description,
            overview.Presence.Status,
            overview.Presence.LastSeenUtc,
            overview.Address,
            overview.Metrics,
            [.. overview.Device.Actions.Select(x => new DeviceActionDto(x.Id, x.Action, x.CommandType, x.Parameter, overview.ActionValues.GetValueOrDefault(x.Id)))]);

        /// <summary>
        /// The address the device reported, or null when it did not report one.
        /// </summary>
        public string? Address => string.IsNullOrEmpty(overview.Info?.Address) ? null : overview.Info.Address;
    }

    extension(DashboardWidget widget)
    {
        public DashboardWidgetDto ToDto(DashboardWidgetValue value) => new(
            widget.Id,
            DashboardWidgetService.GetTitle(widget),
            widget.DeviceAction.DeviceId,
            widget.DeviceAction.Device.Name,
            widget.DeviceActionId,
            widget.DeviceAction.Action,
            widget.DeviceAction.CommandType,
            value.Presence.Status,
            value.Output,
            [.. value.Properties.Select(x => new DashboardWidgetPropertyDto(x.Property.Path, x.Property.Label, x.Property.Unit, x.Value))],
            value.IsError,
            value.UpdatedAtUtc,
            value.Message,
            widget.DeviceAction.Parameter,
            value.ParameterValue);
    }

    extension(Workflow workflow)
    {
        public WorkflowDto ToDto() => new(
            workflow.Id,
            workflow.Name,
            workflow.Description,
            workflow.IsEnabled,
            workflow.RepeatWhileMatched,
            WorkflowFormatter.FormatTrigger(workflow),
            workflow.Steps.Count,
            workflow.LastTriggeredAtUtc);
    }

    extension(OperationResult result)
    {
        public OperationResultDto ToDto() => new(result.Message);
    }
}
