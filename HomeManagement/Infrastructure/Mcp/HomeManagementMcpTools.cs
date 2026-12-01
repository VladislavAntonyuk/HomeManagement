using HomeManagement.Application;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Application.Workflows;
using HomeManagement.Shared;
using HomeManagement.Infrastructure.Api;
using HomeManagement.Shared.Api;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace HomeManagement.Infrastructure.Mcp;

public record McpDeviceAction(string Name, string CommandType);

/// <param name="Name">Metric name as the device reports it, e.g. UptimeSeconds.</param>
/// <param name="Value">Raw value.</param>
/// <param name="Label">Readable name, e.g. Uptime.</param>
/// <param name="DisplayValue">Readable value, e.g. 1 d 2 h.</param>
public record McpDeviceInfo(string? Address, IReadOnlyList<DeviceMetricDto> Metrics, DateTimeOffset UpdatedAtUtc);

/// <param name="Status">online, offline, not responding (reports online but stopped sending heartbeats) or unknown.</param>
/// <param name="LastSeenUtc">When the hub last received a message of the device.</param>
public record McpDevice(
    string Name,
    string DeviceId,
    string Status,
    DateTimeOffset? LastSeenUtc,
    string? Description,
    McpDeviceInfo? Info,
    IReadOnlyList<McpDeviceAction> Actions);

public record McpHomeDashboard(IReadOnlyList<McpDevice> Devices, IReadOnlyList<WorkflowDto> Workflows);

/// <param name="Message">Raw result, e.g. the JSON the device replied with.</param>
/// <param name="DisplayMessage">Readable result, e.g. the device JSON flattened to "key: value" lines.</param>
public record McpOperationResult(bool IsSuccess, string Message, string DisplayMessage)
{
    public McpOperationResult(bool isSuccess, string message)
        : this(isSuccess, message, DisplayFormatter.FormatActionResult(message))
    {
    }
}

[McpServerToolType]
public class HomeManagementMcpTools
{
    public const string DashboardUri = "ui://home-management/dashboard.html";

    [McpServerTool(UseStructuredContent = true, ReadOnly = true)]
    [McpAppUi(ResourceUri = DashboardUri)]
    [Description("Shows the home dashboard with devices and their actions, and workflows. The user can run actions and workflows from it.")]
    public static async Task<McpHomeDashboard> ShowHomeDashboard(
        DeviceService deviceService,
        WorkflowService workflowService,
        CancellationToken token)
    {
        return new McpHomeDashboard(
            await GetDevicesAsync(deviceService, token),
            await GetWorkflowsAsync(workflowService, token));
    }

    [McpServerTool(UseStructuredContent = true, ReadOnly = true)]
    [Description("Lists all devices with their status, when they were last seen, their info (address, uptime, signal and other metrics) and their actions")]
    public static Task<List<McpDevice>> ListDevices(DeviceService deviceService, CancellationToken token)
        => GetDevicesAsync(deviceService, token);

    [McpServerTool(UseStructuredContent = true)]
    [Description("Runs an action of a device, both found by name. A Post action sends a command to the device, so the user confirms it first; Get and Event actions return the last value without asking.")]
    public static async Task<McpOperationResult> RunAction(
        [Description("Device name")] string deviceName,
        [Description("Action name")] string action,
        McpServer server,
        DeviceService deviceService,
        CancellationToken token)
    {
        if ((await deviceService.ListAsync(new SearchRequest(deviceName, action), token)).FirstOrDefault() is not { } device)
        {
            return ToMcp(OperationResult.NotFound(string.Format(Strings.Device_NotFoundNamed, deviceName)));
        }

        if (device.Actions.FirstOrDefault() is not { } deviceAction)
        {
            return ToMcp(OperationResult.NotFound($"{string.Format(Strings.Action_NotFoundNamed, action)} on '{device.Name}'."));
        }

        // Get and Event actions only read the last value the device reported; any other action sends a command to it.
        var readsValue = deviceAction.CommandType is CommandType.Get or CommandType.Event;
        return ToMcp((readsValue ? null : await ConfirmAsync(server, $"Run action \"{deviceAction.Action}\" on device \"{device.Name}\"?", token))
            ?? await deviceService.RunActionAsync(device, deviceAction, token));
    }

    [McpServerTool(UseStructuredContent = true, ReadOnly = true)]
    [Description("Lists all workflows with their triggers")]
    public static Task<List<WorkflowDto>> ListWorkflows(WorkflowService workflowService, CancellationToken token)
        => GetWorkflowsAsync(workflowService, token);

    [McpServerTool(UseStructuredContent = true)]
    [Description("Runs a workflow by name now, regardless of its trigger conditions. The user confirms it first.")]
    public static async Task<McpOperationResult> RunWorkflow(
        [Description("Workflow name")] string name,
        McpServer server,
        WorkflowService workflowService,
        CancellationToken token)
        => ToMcp(await ConfirmAsync(server, $"Run workflow \"{name}\" now?", token)
            ?? await workflowService.RunAsync(name, token));

    [McpServerTool(UseStructuredContent = true, Idempotent = true)]
    [Description("Enables or disables a workflow by name. The user confirms it first.")]
    public static async Task<McpOperationResult> SetWorkflowEnabled(
        [Description("Workflow name")] string name,
        [Description("true to enable, false to disable")] bool enabled,
        McpServer server,
        WorkflowService workflowService,
        CancellationToken token)
        => ToMcp(await ConfirmAsync(server, $"{(enabled ? "Enable" : "Disable")} workflow \"{name}\"?", token)
            ?? await workflowService.SetEnabledAsync(name, enabled, token));

    private static McpOperationResult ToMcp(OperationResult result) => new(result.IsSuccess, result.Message);

    /// <summary>
    /// Asks the user through MCP elicitation before a command that changes the house runs.
    /// The confirmation comes from the client, not from the agent, so the agent cannot approve it by itself.
    /// </summary>
    /// <returns>null when the user confirmed; otherwise the result to return instead of running the command.</returns>
    private static async Task<OperationResult?> ConfirmAsync(McpServer server, string message, CancellationToken token)
    {
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return OperationResult.Failure(
                "Not run: this command needs the user's confirmation, and this MCP client cannot ask for it (no elicitation support).");
        }

        var result = await server.ElicitAsync(new ElicitRequestParams
        {
            Message = message,
            RequestedSchema = new ElicitRequestParams.RequestSchema()
        }, token);

        return result.IsAccepted
            ? null
            : OperationResult.Failure($"Not run: the user did not confirm ({result.Action}).");
    }

    private static async Task<List<McpDevice>> GetDevicesAsync(DeviceService deviceService, CancellationToken token)
        => (await deviceService.GetDevicesAsync(token))
            .Select(x => new McpDevice(
                x.Device.Name,
                x.Device.DeviceId,
                x.Presence.Status.DisplayName.ToLowerInvariant(),
                x.Presence.LastSeenUtc,
                x.Device.Description,
                x.Info is null || x.InfoReceivedAtUtc is null
                    ? null
                    : new McpDeviceInfo(
                        x.Address,
                        x.Metrics,
                        x.InfoReceivedAtUtc.Value),
                x.Device.Actions.Select(a => new McpDeviceAction(a.Action, a.CommandType.ToString())).ToList()))
            .ToList();

    private static async Task<List<WorkflowDto>> GetWorkflowsAsync(WorkflowService workflowService, CancellationToken token)
        => [.. (await workflowService.GetWorkflowsAsync(token)).Select(x => x.ToDto())];
}
