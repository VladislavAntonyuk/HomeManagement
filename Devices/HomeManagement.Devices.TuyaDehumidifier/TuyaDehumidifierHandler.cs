using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json.Nodes;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.TuyaDehumidifier;

/// <summary>
/// A Tuya dehumidifier controlled through the Tuya cloud, e.g. the Meaco Arete Two 12L.
/// STATUS reads it as JSON; POWER switches it, HUMIDITY sets the target humidity and MODE sets the mode, each with a parameter.
/// It uses the thing model API, because the standard instruction set of the dehumidifier category has no mode.
/// The device is online while the dehumidifier is connected to the Tuya cloud, not while this agent runs.
/// </summary>
public sealed class TuyaDehumidifierHandler(
    TuyaCloudClient client,
    DeviceTelemetryPublisher telemetryPublisher,
    IOptions<TuyaOptions> options,
    ILogger<TuyaDehumidifierHandler> logger) : IDeviceHandler
{
    private const string StatusKey = "status";
    private const string PowerKey = "power";
    private const string TargetKey = "target";
    private const string ModeKey = "mode";

    // Data points of the Tuya "cs" (dehumidifier) category.
    private const string SwitchCode = "switch";
    private const string TargetCode = "dehumidify_set_value";
    private const string HumidityCode = "humidity_indoor";
    private const string FaultCode = "fault";
    private const string ModeCode = "mode";

    // Range of dehumidify_set_value on the Arete Two.
    private const int MinTarget = 35;
    private const int MaxTarget = 70;
    private const int TargetStep = 5;

    // Bits of the fault bitmap, in the order of its labels.
    private static readonly string[] FaultLabels = ["tankfull", "defrost", "E1", "E2", "L2", "L3", "L4", "wet"];
    private const int TankFullBit = 0;
    private const int DefrostBit = 1;

    // Values of the mode data point, with the names of the Smart Life app, which STATUS reports and MODE takes.
    private static readonly IReadOnlyList<DehumidifierMode> Modes =
    [
        new("manual", "smartHumidity", "Smart humidity"),
        new("laundry", "laundry", "Laundry"),
        new("sleep", "night", "Night"),
        new("purify", "airPurifier", "Air purifier")
    ];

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

    private readonly Lock _stateLock = new();
    private DehumidifierState? _state;

    public event Action? AvailabilityChanged;

    // Known after the first read; until then the dehumidifier counts as connected, like a device that just came up.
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
            logger.LogInformation("The dehumidifier is {State} in the Tuya cloud.", value ? "online" : "offline");
            AvailabilityChanged?.Invoke();
        }
    } = true;

    public IReadOnlyList<DeviceAction> GetActions() => Actions;

    // The dehumidifier is reached through the Tuya cloud, so its local address is not known,
    // and the machine this agent runs on is not the dehumidifier.
    public string? GetAddress() => null;

    public IReadOnlyDictionary<string, string> GetMetrics() => FrozenDictionary<string, string>.Empty;

    public async Task<CommandResponse> ExecuteAsync(string command, string? value, CancellationToken token)
    {
        var (property, propertyValue, update, change) = ParseCommand(command, value!);
        await client.SetPropertiesAsync(options.Value.DeviceId, new JsonObject { [property] = propertyValue }, token);
        logger.LogInformation("Set {Property} of the dehumidifier to {Value}.", property, propertyValue);
        var state = UpdateState(update);
        if (state is null)
        {
            // Nothing was read yet, so only the change is known; the next read publishes the whole status.
            return new CommandResponse(true, new JsonObject { [change.Key] = change.Value }.ToJsonString());
        }

        // The cloud accepted the command, so publish the new state now instead of at the next telemetry interval,
        // when the dehumidifier may not have reported it to the cloud yet.
        var status = state.ToJson();
        await telemetryPublisher.TryPublishAsync(StatusKey, status, token);
        return new CommandResponse(true, status);
    }

    public async Task<string?> ReadAsync(string key, CancellationToken token)
    {
        if (key != StatusKey)
        {
            return null;
        }

        var device = await client.GetDeviceAsync(options.Value.DeviceId, token);
        IsAvailable = device.Online;
        if (!device.Online)
        {
            // The cloud keeps the last state of an offline device, which may be stale, so the last published one stays.
            return null;
        }

        // The device only says whether it is connected; its properties include the mode, which the standard status leaves out.
        var dataPoints = await client.GetPropertiesAsync(options.Value.DeviceId, token);
        DehumidifierState state = new(
            Read<bool>(dataPoints, SwitchCode),
            Read<string>(dataPoints, ModeCode),
            Read<int>(dataPoints, HumidityCode),
            Read<int>(dataPoints, TargetCode),
            Read<int>(dataPoints, FaultCode));

        lock (_stateLock)
        {
            _state = state;
        }

        return state.ToJson();
    }

    // DeviceAgent only sends commands of Post actions, with a value it checked against the parameter, so both are valid.
    private static (string Property, JsonNode Value, Func<DehumidifierState, DehumidifierState> Update, KeyValuePair<string, JsonNode?> Change) ParseCommand(string command, string value)
    {
        switch (command)
        {
            case TargetKey:
                var target = int.Parse(value, CultureInfo.InvariantCulture);
                return (TargetCode, target, x => x with { TargetHumidity = target }, new("targetHumidity", target));
            case ModeKey:
                var mode = Modes.First(x => x.Name == value).Value;
                return (ModeCode, mode, x => x with { Mode = mode }, new("mode", value));
            default:
                var isOn = value == ToggleParameter.On;
                return (SwitchCode, isOn, x => x with { IsOn = isOn }, new("status", FormatPower(isOn)));
        }
    }

    private static string FormatPower(bool isOn) => isOn ? "on" : "off";

    // A value the list does not know, e.g. of another model, is shown as the cloud has it.
    private static string FormatMode(string mode) => Modes.FirstOrDefault(x => x.Value == mode)?.Name ?? mode;

    private DehumidifierState? UpdateState(Func<DehumidifierState, DehumidifierState> update)
    {
        lock (_stateLock)
        {
            return _state = _state is null ? null : update(_state);
        }
    }

    private static T Read<T>(IReadOnlyList<TuyaDataPoint> dataPoints, string code)
    {
        var value = dataPoints.FirstOrDefault(x => x.Code == code)?.Value
            ?? throw new TuyaException($"The dehumidifier has no '{code}' data point. It has: {string.Join(", ", dataPoints.Select(x => x.Code))}.");
        return value.GetValue<T>();
    }

    /// <param name="Value">Value of the mode data point.</param>
    /// <param name="Name">Name in STATUS and the value of MODE.</param>
    /// <param name="Label">Shown to people.</param>
    private sealed record DehumidifierMode(string Value, string Name, string Label);

    private sealed record DehumidifierState(bool IsOn, string Mode, int Humidity, int TargetHumidity, int Faults)
    {
        /// <summary>
        /// E.g. {"status":"on","mode":"smartHumidity","humidity":72,"targetHumidity":55,"tankFull":false,"defrosting":false,"faults":""}.
        /// faults lists the other fault codes, e.g. "E1, L2", and is empty when there are none.
        /// </summary>
        public string ToJson() => new JsonObject
        {
            ["status"] = FormatPower(IsOn),
            ["mode"] = FormatMode(Mode),
            ["humidity"] = Humidity,
            ["targetHumidity"] = TargetHumidity,
            ["tankFull"] = HasFault(TankFullBit),
            ["defrosting"] = HasFault(DefrostBit),
            ["faults"] = string.Join(", ", FaultLabels.Where((_, bit) => bit is not TankFullBit and not DefrostBit && HasFault(bit)))
        }.ToJsonString();

        private bool HasFault(int bit) => (Faults & (1 << bit)) != 0;
    }
}
