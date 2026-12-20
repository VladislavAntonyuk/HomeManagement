using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Shared;

namespace HomeManagement.Devices.TuyaDehumidifier;

/// <summary>
/// A Tuya dehumidifier on the local network, e.g. the Meaco Arete Two 12L.
/// STATUS reads it as JSON; POWER switches it, HUMIDITY sets the target humidity and MODE sets the mode, each with a parameter.
/// The dehumidifier pushes every change, so STATUS is published as soon as it changes, also with its buttons.
/// The device is online while the agent is connected to the dehumidifier, not while this agent runs.
/// </summary>
public sealed class TuyaDehumidifierHandler : IDeviceHandler
{
    private const string StatusKey = "status";
    private const string PowerKey = "power";
    private const string TargetKey = "target";
    private const string ModeKey = "mode";

    // Data points of the Arete Two, with the codes of the Tuya "cs" (dehumidifier) category in the cloud.
    private const string SwitchDataPoint = "1"; // switch
    private const string TargetDataPoint = "2"; // dehumidify_set_value
    private const string ModeDataPoint = "4"; // mode
    private const string HumidityDataPoint = "16"; // humidity_indoor
    private const string FaultDataPoint = "19"; // fault

    // Range of the target humidity on the Arete Two.
    private const int MinTarget = 35;
    private const int MaxTarget = 70;
    private const int TargetStep = 5;

    // Bits of the fault bitmap, in the order of its labels.
    private static readonly string[] FaultLabels = ["tankfull", "defrost", "E1", "E2", "L2", "L3", "L4", "wet"];
    private const int TankFullBit = 0;
    private const int DefrostBit = 1;

    // Values of the mode data point, with the names of the Smart Life app, which STATUS reports and MODE takes.
    private const string NightMode = "sleep";
    private static readonly IReadOnlyList<DehumidifierMode> Modes =
    [
        new("manual", "smartHumidity", "Smart humidity"),
        new("laundry", "laundry", "Laundry"),
        new(NightMode, "night", "Night"),
        new("purify", "airPurifier", "Air purifier")
    ];

    // The Wi-Fi module of the dehumidifier accepts every command, whether or not the dehumidifier acts on it,
    // so a command is applied when the dehumidifier reports the new value, which it does within a second.
    private static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromSeconds(5);

    // Each parameter reads its current value from STATUS, so the controls show what the dehumidifier does.
    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("POWER", CommandType.Post, PowerKey) { Parameter = new ToggleParameter { StateKey = StatusKey, StatePath = "$.status" } },
        new("HUMIDITY", CommandType.Post, TargetKey)
        {
            Parameter = new NumberParameter(MinTarget, MaxTarget, TargetStep, "%") { StateKey = StatusKey, StatePath = "$.targetHumidity" }
        },
        new("MODE", CommandType.Post, ModeKey)
        {
            Parameter = new ChoiceParameter([.. Modes.Select(x => new ActionOption(x.Name, x.Label))]) { StateKey = StatusKey, StatePath = "$.mode" }
        },
        new("STATUS", CommandType.Get, StatusKey)
    ];

    private readonly TuyaDevice _device;
    private readonly DeviceTelemetryPublisher _telemetryPublisher;
    private readonly ILogger<TuyaDehumidifierHandler> _logger;
    private string? _publishedStatus;

    public TuyaDehumidifierHandler(TuyaDevice device, DeviceTelemetryPublisher telemetryPublisher, ILogger<TuyaDehumidifierHandler> logger)
    {
        _device = device;
        _telemetryPublisher = telemetryPublisher;
        _logger = logger;
        device.OnlineChanged += () => AvailabilityChanged?.Invoke();
        device.DataPointsChanged += PublishChangedStatus;
    }

    public event Action? AvailabilityChanged;

    public bool IsAvailable => _device.IsOnline;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    // The machine this agent runs on is not the dehumidifier.
    public string? GetAddress() => _device.Host;

    public IReadOnlyDictionary<string, string> GetMetrics() => FrozenDictionary<string, string>.Empty;

    public async Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token)
    {
        var (dataPoint, dataPointValue) = ParseCommand(command, value!);
        if (await _device.SetAsync(dataPoint, dataPointValue, ConfirmationTimeout, token))
        {
            _logger.LogInformation("Set data point {DataPoint} of the dehumidifier to {Value}.", dataPoint, dataPointValue);
            return new CommandResponse(true, ReadState(_device.DataPoints).ToJson());
        }

        var state = ReadState(_device.DataPoints);
        _logger.LogWarning("The dehumidifier did not apply data point {DataPoint} {Value}; it is {Power} in mode {Mode}.", dataPoint, dataPointValue, FormatPower(state.IsOn), state.Mode);
        var seconds = ConfirmationTimeout.TotalSeconds;
        return new CommandResponse(false, state switch
        {
            // In night mode the dehumidifier stays connected but neither acts on commands nor reports, until night mode is turned off on it.
            { Mode: NightMode } => $"The dehumidifier did not apply the change within {seconds} seconds: in night mode it ignores remote commands. Turn off night mode on the dehumidifier.",
            { IsOn: false } => $"The dehumidifier did not apply the change within {seconds} seconds: it is off. Turn it on first.",
            _ => $"The dehumidifier did not apply the change within {seconds} seconds."
        });
    }

    public Task<string?> ReadAsync(string key, CancellationToken token)
        => Task.FromResult(key == StatusKey && _device.IsOnline && _device.DataPoints.Count > 0 ? ReadState(_device.DataPoints).ToJson() : null);

    // Publishes the status as soon as the dehumidifier reports a change, e.g. of the humidity or after its buttons were pressed.
    private void PublishChangedStatus()
    {
        string status;
        try
        {
            status = ReadState(_device.DataPoints).ToJson();
        }
        catch (TuyaException e)
        {
            _logger.LogWarning("{Reason}", e.Message);
            return;
        }

        if (Interlocked.Exchange(ref _publishedStatus, status) != status)
        {
            _ = _telemetryPublisher.TryPublishAsync(StatusKey, status);
        }
    }

    private static DehumidifierState ReadState(IReadOnlyDictionary<string, JsonElement> dataPoints) => new(
        Read(dataPoints, SwitchDataPoint).GetBoolean(),
        Read(dataPoints, ModeDataPoint).GetString()!,
        Read(dataPoints, HumidityDataPoint).GetInt32(),
        Read(dataPoints, TargetDataPoint).GetInt32(),
        Read(dataPoints, FaultDataPoint).GetInt32());

    // DeviceAgent only sends commands of Post actions, with a value it checked against the parameter, so both are valid.
    private static (string DataPoint, JsonNode Value) ParseCommand(string command, string value) => command switch
    {
        TargetKey => (TargetDataPoint, int.Parse(value, CultureInfo.InvariantCulture)),
        ModeKey => (ModeDataPoint, Modes.First(x => x.Name == value).Value),
        _ => (SwitchDataPoint, value == ToggleParameter.On)
    };

    private static string FormatPower(bool isOn) => isOn ? "on" : "off";

    // A value the list does not know, e.g. of another model, is shown as the dehumidifier reports it.
    private static string FormatMode(string mode) => Modes.FirstOrDefault(x => x.Value == mode)?.Name ?? mode;

    private static JsonElement Read(IReadOnlyDictionary<string, JsonElement> dataPoints, string dataPoint)
        => dataPoints.TryGetValue(dataPoint, out var value)
            ? value
            : throw new TuyaException($"The dehumidifier has no data point {dataPoint}. It has: {string.Join(", ", dataPoints.Keys.Order(StringComparer.Ordinal))}.");

    /// <param name="Value">Value of the mode data point.</param>
    /// <param name="Name">Name in STATUS and the value of MODE.</param>
    /// <param name="Label">Shown to people.</param>
    private sealed record DehumidifierMode(string Value, string Name, string Label);

    private sealed record DehumidifierState(bool IsOn, string Mode, int Humidity, int TargetHumidity, int Faults)
    {
        /// <summary>
        /// E.g. {"status":"on","mode":"smartHumidity","humidity":72,"targetHumidity":55,"tankFull":false,"defrosting":false,"faults":""}.
        /// faults lists the other fault codes, e.g. "E1, L2", and is empty when there are none.
        /// humidity is left out in night mode, when the dehumidifier does not report it: its Wi-Fi module then has the 50 it starts with.
        /// </summary>
        public string ToJson()
        {
            JsonObject json = new()
            {
                ["status"] = FormatPower(IsOn),
                ["mode"] = FormatMode(Mode)
            };

            if (Mode != NightMode)
            {
                json["humidity"] = Humidity;
            }

            json["targetHumidity"] = TargetHumidity;
            json["tankFull"] = HasFault(TankFullBit);
            json["defrosting"] = HasFault(DefrostBit);
            json["faults"] = string.Join(", ", FaultLabels.Where((_, bit) => bit is not TankFullBit and not DefrostBit && HasFault(bit)));
            return json.ToJsonString();
        }

        private bool HasFault(int bit) => (Faults & (1 << bit)) != 0;
    }
}
