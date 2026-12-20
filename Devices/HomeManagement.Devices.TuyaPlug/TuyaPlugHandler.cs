using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.TuyaPlug;

/// <summary>
/// A Tuya smart plug on the local network: STATUS reads the outlet, ON and OFF switch it.
/// The status is JSON like the Wi-Fi lamp's, {"status":"on"} or {"status":"off"}.
/// The plug pushes every change, so STATUS is published as soon as the outlet switches, also with its button.
/// The device is online while the agent is connected to the plug, not while this agent runs.
/// </summary>
public sealed class TuyaPlugHandler : IDeviceHandler
{
    private const string PowerKey = "power";
    private const string OnKey = "power/on";
    private const string OffKey = "power/off";

    private const string On = "on";
    private const string Off = "off";

    // The plug reports the switch within a second.
    private static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromSeconds(5);

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("ON", CommandType.Post, OnKey),
        new("OFF", CommandType.Post, OffKey),
        new("STATUS", CommandType.Get, PowerKey)
    ];

    private readonly TuyaDevice _device;
    private readonly DeviceTelemetryPublisher _telemetryPublisher;
    private readonly ILogger<TuyaPlugHandler> _logger;
    private readonly string _switchDataPoint;
    private string? _publishedStatus;

    public TuyaPlugHandler(TuyaDevice device, DeviceTelemetryPublisher telemetryPublisher, IOptions<TuyaPlugOptions> plugOptions, ILogger<TuyaPlugHandler> logger)
    {
        _device = device;
        _telemetryPublisher = telemetryPublisher;
        _logger = logger;
        _switchDataPoint = plugOptions.Value.SwitchDataPoint.ToString(System.Globalization.CultureInfo.InvariantCulture);
        device.OnlineChanged += () => AvailabilityChanged?.Invoke();
        device.DataPointsChanged += PublishChangedStatus;
    }

    public event Action? AvailabilityChanged;

    public bool IsAvailable => _device.IsOnline;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    // The machine this agent runs on is not the plug.
    public string? GetAddress() => _device.Host;

    public IReadOnlyDictionary<string, string> GetMetrics() => FrozenDictionary<string, string>.Empty;

    public async Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token)
    {
        // DeviceAgent only sends commands of Post actions.
        var isOn = command == OnKey;
        if (!await _device.SetAsync(_switchDataPoint, isOn, ConfirmationTimeout, token))
        {
            return new CommandResponse(false, $"The plug did not switch {FormatPower(isOn)} within {ConfirmationTimeout.TotalSeconds} seconds.");
        }

        _logger.LogInformation("Switched the plug {State}.", FormatPower(isOn));
        return new CommandResponse(true, FormatStatus(isOn));
    }

    public Task<string?> ReadAsync(string key, CancellationToken token)
        => Task.FromResult(key == PowerKey && _device.IsOnline && IsOn(_device.DataPoints) is { } isOn ? FormatStatus(isOn) : null);

    // Publishes the status as soon as the plug reports a new one, e.g. after its button was pressed.
    private void PublishChangedStatus()
    {
        if (IsOn(_device.DataPoints) is not { } isOn)
        {
            _logger.LogWarning("The plug has no data point {DataPoint}. It has: {DataPoints}. Set Tuya:SwitchDataPoint to the one that switches the outlet.",
                _switchDataPoint, string.Join(", ", _device.DataPoints.Keys));
            return;
        }

        var status = FormatStatus(isOn);
        if (Interlocked.Exchange(ref _publishedStatus, status) != status)
        {
            _ = _telemetryPublisher.TryPublishAsync(PowerKey, status);
        }
    }

    private bool? IsOn(IReadOnlyDictionary<string, JsonElement> dataPoints)
        => dataPoints.TryGetValue(_switchDataPoint, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static string FormatPower(bool isOn) => isOn ? On : Off;

    private static string FormatStatus(bool isOn) => new JsonObject { ["status"] = FormatPower(isOn) }.ToJsonString();
}
