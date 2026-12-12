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
/// STATUS reads it as JSON, ON and OFF switch it, HUMIDITY n% sets the target humidity.
/// The device is online while the dehumidifier is connected to the Tuya cloud, not while this agent runs.
/// </summary>
public sealed class TuyaDehumidifierHandler(
    TuyaCloudClient client,
    DeviceTelemetryPublisher telemetryPublisher,
    IOptions<TuyaOptions> options,
    ILogger<TuyaDehumidifierHandler> logger) : IDeviceHandler
{
    private const string StatusKey = "status";
    private const string OnKey = "power/on";
    private const string OffKey = "power/off";
    private const string TargetKeyPrefix = "target/";

    // Data points of the Tuya "cs" (dehumidifier) category.
    private const string SwitchCode = "switch";
    private const string TargetCode = "dehumidify_set_value";
    private const string HumidityCode = "humidity_indoor";
    private const string FaultCode = "fault";

    // Range of dehumidify_set_value on the Arete Two.
    private const int MinTarget = 35;
    private const int MaxTarget = 70;
    private const int TargetStep = 5;

    // Bits of the fault bitmap, in the order of its labels.
    private static readonly string[] FaultLabels = ["tankfull", "defrost", "E1", "E2", "L2", "L3", "L4", "wet"];
    private const int TankFullBit = 0;
    private const int DefrostBit = 1;

    private static readonly IReadOnlyList<DeviceAction> Actions =
    [
        new("ON", CommandType.Post, OnKey),
        new("OFF", CommandType.Post, OffKey),
        .. Enumerable.Range(0, ((MaxTarget - MinTarget) / TargetStep) + 1)
            .Select(i => MinTarget + (i * TargetStep))
            .Select(target => new DeviceAction($"HUMIDITY {target}%", CommandType.Post, TargetKeyPrefix + target.ToString(CultureInfo.InvariantCulture))),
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

    public async Task<CommandResponse> ExecuteAsync(string command, CancellationToken token)
    {
        // DeviceAgent only sends commands of Post actions, so the command is one of the keys above.
        var deviceId = options.Value.DeviceId;
        DehumidifierState? state;
        JsonObject change;
        if (command.StartsWith(TargetKeyPrefix, StringComparison.Ordinal))
        {
            var target = int.Parse(command[TargetKeyPrefix.Length..], CultureInfo.InvariantCulture);
            await client.SendCommandAsync(deviceId, TargetCode, JsonValue.Create(target), token);
            logger.LogInformation("Set the target humidity to {Target}%.", target);
            state = UpdateState(x => x with { TargetHumidity = target });
            change = new JsonObject { ["targetHumidity"] = target };
        }
        else
        {
            var isOn = command == OnKey;
            await client.SendCommandAsync(deviceId, SwitchCode, JsonValue.Create(isOn), token);
            logger.LogInformation("Switched the dehumidifier {State}.", isOn ? "on" : "off");
            state = UpdateState(x => x with { IsOn = isOn });
            change = new JsonObject { ["status"] = isOn ? "on" : "off" };
        }

        if (state is null)
        {
            // Nothing was read yet, so only the change is known; the next read publishes the whole status.
            return new CommandResponse(true, change.ToJsonString());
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

        var dataPoints = device.Status ?? [];
        DehumidifierState state = new(
            Read<bool>(dataPoints, SwitchCode),
            Read<int>(dataPoints, HumidityCode),
            Read<int>(dataPoints, TargetCode),
            Read<int>(dataPoints, FaultCode));

        lock (_stateLock)
        {
            _state = state;
        }

        return state.ToJson();
    }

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

    private sealed record DehumidifierState(bool IsOn, int Humidity, int TargetHumidity, int Faults)
    {
        /// <summary>
        /// E.g. {"status":"on","humidity":72,"targetHumidity":55,"tankFull":false,"defrosting":false,"faults":""}.
        /// faults lists the other fault codes, e.g. "E1, L2", and is empty when there are none.
        /// </summary>
        public string ToJson() => new JsonObject
        {
            ["status"] = IsOn ? "on" : "off",
            ["humidity"] = Humidity,
            ["targetHumidity"] = TargetHumidity,
            ["tankFull"] = HasFault(TankFullBit),
            ["defrosting"] = HasFault(DefrostBit),
            ["faults"] = string.Join(", ", FaultLabels.Where((_, bit) => bit is not TankFullBit and not DefrostBit && HasFault(bit)))
        }.ToJsonString();

        private bool HasFault(int bit) => (Faults & (1 << bit)) != 0;
    }
}
