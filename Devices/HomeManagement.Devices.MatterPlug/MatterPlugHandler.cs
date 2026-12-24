using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using HomeManagement.DeviceSdk;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.MatterPlug;

/// <summary>
/// A Matter smart plug on the local network: STATUS reads the outlet, ON and OFF switch it.
/// The status is JSON like the Wi-Fi lamp's, {"status":"on"}, with the readings of the plug's meter.
/// The plug pushes every change, so STATUS is published as soon as the outlet switches, also with its button, or its load starts or stops.
/// The device is online while the Matter server reaches the plug, not while this agent runs.
/// </summary>
public sealed class MatterPlugHandler : IDeviceHandler
{
    private const string PowerKey = "power";
    private const string OnKey = "power/on";
    private const string OffKey = "power/off";

    private const string On = "on";
    private const string Off = "off";

    // The On/Off cluster, whose attribute 0 is the state of the outlet.
    private const uint OnOffCluster = 6;

    // The Electrical Power Measurement cluster. Matter measures in thousandths: mV, mA, mW and mWh.
    private const uint PowerCluster = 144;

    // A load that changed by less is the same load on a slightly different voltage.
    private const double MinPowerChange = 10;
    private const double MinCurrentChange = 0.05;
    private const double MinChangeShare = 0.1;

    // The plug reports the switch within a second.
    private static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromSeconds(5);

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("ON", CommandType.Post, OnKey),
        new("OFF", CommandType.Post, OffKey),
        new("STATUS", CommandType.Get, PowerKey)
    ];

    private readonly MatterNode _node;
    private readonly DeviceTelemetryPublisher _telemetryPublisher;
    private readonly ILogger<MatterPlugHandler> _logger;
    private readonly ushort _endpoint;
    private readonly string _onOffPath;
    private readonly string _voltagePath;
    private readonly string _currentPath;
    private readonly string _powerPath;
    private readonly string _energyPath;
    private (bool IsOn, double? Power, double? Current)? _published;
    private bool _isMissingOutletLogged;

    public MatterPlugHandler(MatterNode node, DeviceTelemetryPublisher telemetryPublisher, IOptions<MatterOptions> options, ILogger<MatterPlugHandler> logger)
    {
        _node = node;
        _telemetryPublisher = telemetryPublisher;
        _logger = logger;
        _endpoint = options.Value.Endpoint;
        _onOffPath = $"{_endpoint}/{OnOffCluster}/0";
        _voltagePath = $"{_endpoint}/{PowerCluster}/4";
        _currentPath = $"{_endpoint}/{PowerCluster}/5";
        _powerPath = $"{_endpoint}/{PowerCluster}/8";
        _energyPath = MatterNode.GetEnergyPath(_endpoint);
        node.OnlineChanged += () => AvailabilityChanged?.Invoke();
        node.AttributesChanged += PublishChangedStatus;
    }

    public event Action? AvailabilityChanged;

    public bool IsAvailable => _node.IsOnline;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    // The machine this agent runs on is not the plug.
    public string? GetAddress() => _node.Address;

    public IReadOnlyDictionary<string, string> GetMetrics()
    {
        if (!_node.IsOnline)
        {
            return FrozenDictionary<string, string>.Empty;
        }

        Dictionary<string, string> metrics = [];
        Add("UptimeSeconds", MatterNode.UpTimePath);
        Add("Rssi", MatterNode.RssiPath);
        Add("RestartCount", MatterNode.RebootCountPath);
        return metrics;

        void Add(string name, string path)
        {
            if (ReadNumber(path) is { } value)
            {
                metrics[name] = value.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    public async Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token)
    {
        // DeviceAgent only sends commands of Post actions.
        var isOn = command == OnKey;
        if (!await _node.InvokeAsync(_endpoint, OnOffCluster, isOn ? "On" : "Off", _onOffPath, isOn, ConfirmationTimeout, token))
        {
            return new CommandResponse(false, $"The plug did not switch {FormatPower(isOn)} within {ConfirmationTimeout.TotalSeconds} seconds.");
        }

        _logger.LogInformation("Switched the plug {State}.", FormatPower(isOn));

        // Without the readings: the meter follows the switch seconds later.
        return new CommandResponse(true, new JsonObject { ["status"] = FormatPower(isOn) }.ToJsonString());
    }

    public Task<string?> ReadAsync(string key, CancellationToken token)
        => Task.FromResult(key == PowerKey && _node.IsOnline && IsOn() is { } isOn ? FormatStatus(isOn) : null);

    // Publishes the status as soon as the outlet switched, e.g. with its button, or the load started or stopped, e.g. the boiler finished heating.
    // The plug reports the current some time after the power, so each of them publishes; otherwise a heating boiler would show 0 A until the next telemetry interval.
    // It reports its voltage every few seconds, which waits for that interval.
    private void PublishChangedStatus()
    {
        if (IsOn() is not { } isOn)
        {
            // The plug reports other attributes, e.g. its voltage, every few seconds.
            if (!Interlocked.Exchange(ref _isMissingOutletLogged, true))
            {
                _logger.LogWarning("The device has no outlet on endpoint {Endpoint}. Set Matter:Endpoint to the one with the On/Off cluster.", _endpoint);
            }

            return;
        }

        var power = ReadPower();
        var current = ReadCurrent();
        if (_published is { } published
            && published.IsOn == isOn
            && !IsNewLoad(published.Power, power, MinPowerChange)
            && !IsNewLoad(published.Current, current, MinCurrentChange))
        {
            return;
        }

        _published = (isOn, power, current);
        _ = _telemetryPublisher.TryPublishAsync(PowerKey, FormatStatus(isOn));
    }

    internal static bool IsNewLoad(double? before, double? now, double minChange)
        => before is { } x && now is { } y ? Math.Abs(y - x) >= Math.Max(minChange, MinChangeShare * Math.Max(x, y)) : before != now;

    private bool? IsOn() => _node.Attributes.TryGetValue(_onOffPath, out var value) ? MatterNode.ReadBoolean(value) : null;

    private static string FormatPower(bool isOn) => isOn ? On : Off;

    private double? ReadNumber(string path) => _node.Attributes.TryGetValue(path, out var value) ? MatterNode.ReadNumber(value) : null;

    private double? ReadPower() => ReadNumber(_powerPath) / 1000;

    private double? ReadCurrent() => ReadNumber(_currentPath) / 1000;

    // The total since the meter was last reset: {"0": 9265000, ...}.
    private double? ReadEnergy()
        => _node.Attributes.TryGetValue(_energyPath, out var total) && total.ValueKind == JsonValueKind.Object && total.TryGetProperty("0", out var energy)
            ? MatterNode.ReadNumber(energy) / 1_000_000
            : null;

    // Readings a plug does not have are left out.
    private string FormatStatus(bool isOn)
    {
        var status = new JsonObject { ["status"] = FormatPower(isOn) };
        Add("power", ReadPower(), 1);
        Add("current", ReadCurrent(), 2);
        Add("voltage", ReadNumber(_voltagePath) / 1000, 1);
        Add("energy", ReadEnergy(), 3);
        return status.ToJsonString();

        void Add(string name, double? value, int digits)
        {
            if (value is { } number)
            {
                status[name] = Math.Round(number, digits);
            }
        }
    }
}
