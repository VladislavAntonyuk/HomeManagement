using HomeManagement.Shared;

namespace HomeManagement.DeviceSdk;

/// <summary>
/// What a device can do. <see cref="DeviceAgent"/> handles the protocol: twin, status, heartbeat, telemetry and command responses.
/// </summary>
public interface IDeviceHandler
{
    /// <summary>
    /// Raised when <see cref="GetActions"/> changes, so the twin is published again. Devices with fixed actions do not implement it.
    /// </summary>
    event Action? ActionsChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Raised when <see cref="IsAvailable"/> changes, so the status is published again. Devices that run their own agent do not implement it.
    /// </summary>
    event Action? AvailabilityChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Whether the hardware of the device can be reached, published as its online or offline status while the agent is connected.
    /// A device that runs its own agent is always available: it is offline when the agent disconnects.
    /// A device that bridges to hardware elsewhere, e.g. through a cloud, returns whether that hardware is connected,
    /// because the agent stays connected when the hardware loses power.
    /// </summary>
    bool IsAvailable => true;

    /// <summary>
    /// Actions of the device.
    /// </summary>
    IReadOnlyList<DeviceAction> GetActions();

    /// <summary>
    /// Runs a <see cref="CommandType.Post"/> action.
    /// </summary>
    /// <param name="command">Key of the action.</param>
    /// <param name="value">
    /// The value of the <see cref="DeviceAction.Parameter"/>, already checked and normalized by <see cref="ActionParameter.TryNormalize"/>,
    /// or null for an action without a parameter.
    /// </param>
    Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token);

    /// <summary>
    /// Reads the value of a <see cref="CommandType.Get"/> action. Called every telemetry interval; null publishes nothing.
    /// </summary>
    Task<string?> ReadAsync(string key, CancellationToken token);

    /// <summary>
    /// Completes when <see cref="GetActions"/> is known, e.g. after the device read its configuration.
    /// The agent waits for it, for a limited time, before it announces the twin, so the hub does not drop actions that are only late.
    /// </summary>
    Task WaitUntilReadyAsync(CancellationToken token) => Task.CompletedTask;

    /// <summary>
    /// Address published in the device info: the machine the device runs on by default.
    /// A device that bridges to hardware elsewhere, e.g. through a cloud, returns the address of that hardware, or null when it is not known.
    /// </summary>
    string? GetAddress() => HostInfo.LocalIpAddress;

    /// <summary>
    /// Metrics published in the device info: those of the machine the device runs on by default.
    /// A device that bridges to hardware elsewhere returns the metrics of that hardware instead.
    /// </summary>
    IReadOnlyDictionary<string, string> GetMetrics() => DeviceMetrics.GetDefault();
}
