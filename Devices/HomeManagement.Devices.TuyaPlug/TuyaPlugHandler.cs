using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.TuyaPlug;

/// <summary>
/// A Tuya smart plug controlled through the Tuya cloud: STATUS reads the outlet, ON and OFF switch it.
/// The status is JSON like the Wi-Fi lamp's, {"status":"on"} or {"status":"off"}.
/// The device is online while the plug is connected to the Tuya cloud, not while this agent runs.
/// </summary>
public sealed class TuyaPlugHandler(
    TuyaCloudClient client,
    DeviceTelemetryPublisher telemetryPublisher,
    IOptions<TuyaOptions> options,
    IOptions<TuyaPlugOptions> plugOptions,
    ILogger<TuyaPlugHandler> logger) : IDeviceHandler
{
    private const string PowerKey = "power";
    private const string OnKey = "power/on";
    private const string OffKey = "power/off";

    private const string On = "on";
    private const string Off = "off";

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("ON", CommandType.Post, OnKey),
        new("OFF", CommandType.Post, OffKey),
        new("STATUS", CommandType.Get, PowerKey)
    ];

    public event Action? AvailabilityChanged;

    // Known after the first read; until then the plug counts as connected, like a device that just came up.
    public bool IsAvailable
    {
        get => Volatile.Read(ref field);
        private set
        {
            if (Volatile.Read(ref field) == value)
            {
                return;
            }

            Volatile.Write(ref field, value);
            logger.LogInformation("The plug is {State} in the Tuya cloud.", value ? "online" : "offline");
            AvailabilityChanged?.Invoke();
        }
    } = true;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    // The plug is reached through the Tuya cloud, so its local address is not known,
    // and the machine this agent runs on is not the plug.
    public string? GetAddress() => null;

    public IReadOnlyDictionary<string, string> GetMetrics() => FrozenDictionary<string, string>.Empty;

    public async Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token)
    {
        // DeviceAgent only sends commands of Post actions.
        var isOn = command == OnKey;
        await client.SendCommandAsync(options.Value.DeviceId, plugOptions.Value.SwitchCode, JsonValue.Create(isOn), token);
        logger.LogInformation("Switched the plug {State}.", isOn ? On : Off);

        // The cloud accepted the command, so publish the new state now instead of at the next telemetry interval,
        // when the plug may not have reported it to the cloud yet.
        var status = FormatStatus(isOn ? On : Off);
        await telemetryPublisher.TryPublishAsync(PowerKey, status, token);
        return new CommandResponse(true, status);
    }

    public async Task<string?> ReadAsync(string key, CancellationToken token)
    {
        if (key != PowerKey)
        {
            return null;
        }

        var device = await client.GetDeviceAsync(options.Value.DeviceId, token);
        IsAvailable = device.Online;
        if (!device.Online)
        {
            // The cloud keeps the last state of an offline plug, which may be stale, so the last published one stays.
            return null;
        }

        var switchCode = plugOptions.Value.SwitchCode;
        var dataPoint = device.Status?.FirstOrDefault(x => x.Code == switchCode)
            ?? throw new TuyaException($"The plug has no '{switchCode}' data point. It has: {string.Join(", ", device.Status?.Select(x => x.Code) ?? [])}. Set Tuya:SwitchCode to the one that switches the outlet.");

        return FormatStatus(dataPoint.Value?.GetValueKind() == JsonValueKind.True ? On : Off);
    }

    private static string FormatStatus(string status) => new JsonObject { ["status"] = status }.ToJsonString();
}
