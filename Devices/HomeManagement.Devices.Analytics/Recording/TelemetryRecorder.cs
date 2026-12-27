using System.Text.Json;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Silverback.Messaging.Configuration.Mqtt;
using Silverback.Messaging.Messages;

namespace HomeManagement.Devices.Analytics.Recording;

/// <summary>
/// Records the history of every device on the broker: numbers in <see cref="NumericBucket"/>s, changes of text states, events and presence.
/// Readings are collected in memory and written once a minute, so the SD card of the board is not written for every message.
/// </summary>
public sealed class TelemetryRecorder(
    IDbContextFactory<AnalyticsDbContext> dbContextFactory,
    IOptions<AnalyticsOptions> options,
    IOptions<DeviceAgentOptions> deviceOptions,
    TimeProvider timeProvider,
    ILogger<TelemetryRecorder> logger) : BackgroundService
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(1);

    // The broker sends all retained twins right after the connection.
    private static readonly TimeSpan TwinsTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TelemetryFlattener _flattener = new(options.Value.ExcludedProperties);
    private readonly HashSet<string> _excludedKeys = new(options.Value.ExcludedKeys, StringComparer.Ordinal);
    private readonly string _ownDeviceId = deviceOptions.Value.GetDeviceId();

    // What the recorder knows, so a retained message the broker sends again after a reconnect is not recorded as a change.
    private readonly Dictionary<(string DeviceId, string Series), string> _lastStates = [];
    private readonly Dictionary<string, bool> _online = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _eventKeys = new(StringComparer.Ordinal);

    // The devices with a twin on the broker since the start, and when the first one came.
    private readonly HashSet<string> _seenDevices = new(StringComparer.Ordinal);
    private DateTimeOffset? _firstTwinAt;
    private bool _forgotMissingDevices;

    // Not written yet.
    private Dictionary<(string DeviceId, string Series, DateTime StartUtc), BucketDelta> _buckets = [];
    private List<StateChange> _states = [];
    private List<DeviceEvent> _events = [];
    private List<PresenceChange> _presence = [];
    private Dictionary<string, KnownDevice> _devices = new(StringComparer.Ordinal);
    private HashSet<string> _forgottenDevices = new(StringComparer.Ordinal);

    public async Task OnTwinAsync(IInboundEnvelope<DeviceTwin> envelope)
    {
        await _loaded.Task;
        if (TryGetDevice(envelope, out var deviceId, out _))
        {
            RecordTwin(deviceId, envelope.Message);
        }
    }

    /// <param name="twin">Null when the retained twin was cleared, which is how the hub deletes a device.</param>
    internal void RecordTwin(string deviceId, DeviceTwin? twin)
    {
        lock (_sync)
        {
            if (twin is null)
            {
                Forget(deviceId);
                return;
            }

            if (string.IsNullOrWhiteSpace(twin.Name))
            {
                return;
            }

            _firstTwinAt ??= timeProvider.GetUtcNow();
            _seenDevices.Add(deviceId);
            _forgottenDevices.Remove(deviceId);
            _eventKeys[deviceId] = [.. twin.Actions.Where(x => x.CommandType == CommandType.Event).Select(x => x.Command)];
            _devices[deviceId] = new KnownDevice
            {
                DeviceId = deviceId,
                Name = twin.Name,
                Actions = JsonSerializer.Serialize(twin.Actions, DeviceActionsJson.Options),
                UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime
            };
        }
    }

    public async Task OnStatusAsync(IInboundEnvelope<StringMessage<RecordedStatusPayload>> envelope)
    {
        await _loaded.Task;
        if (!TryGetDevice(envelope, out var deviceId, out _))
        {
            return;
        }

        bool? isOnline = envelope.Message?.Content switch
        {
            DeviceTopics.Online => true,
            DeviceTopics.Offline => false,
            _ => null
        };
        if (isOnline is { } online)
        {
            RecordStatus(deviceId, online);
        }
    }

    internal void RecordStatus(string deviceId, bool online)
    {
        lock (_sync)
        {
            if (_online.TryGetValue(deviceId, out var current) && current == online)
            {
                return;
            }

            _online[deviceId] = online;
            _presence.Add(new PresenceChange { DeviceId = deviceId, IsOnline = online, AtUtc = timeProvider.GetUtcNow().UtcDateTime });
        }
    }

    public async Task OnTelemetryAsync(IInboundEnvelope<StringMessage<RecordedTelemetryPayload>> envelope)
    {
        await _loaded.Task;
        if (!TryGetDevice(envelope, out var deviceId, out var key)
            || string.IsNullOrEmpty(key)
            || _excludedKeys.Contains(key)
            || envelope.Message?.Content is not { Length: > 0 } payload)
        {
            return;
        }

        Record(deviceId, key, payload, timeProvider.GetUtcNow().UtcDateTime);
    }

    internal void Record(string deviceId, string key, string payload, DateTime nowUtc)
    {
        lock (_sync)
        {
            if (_eventKeys.TryGetValue(deviceId, out var eventKeys) && eventKeys.Contains(key))
            {
                _events.Add(new DeviceEvent
                {
                    DeviceId = deviceId,
                    Key = key,
                    Payload = payload.Length > DeviceEvent.MaxPayloadLength ? payload[..DeviceEvent.MaxPayloadLength] : payload,
                    AtUtc = nowUtc
                });
                return;
            }

            // The broker keeps the last value of an offline device and sends it again after every reconnect, so it is not a new reading.
            if (_online.TryGetValue(deviceId, out var online) && !online)
            {
                return;
            }

            var startUtc = NumericBucket.StartOf(nowUtc);
            foreach (var value in _flattener.Flatten(payload))
            {
                var series = value.Path.Length == 0 ? key : $"{key}.{value.Path}";
                if (series.Length > 200)
                {
                    continue;
                }

                if (value.Number is { } number)
                {
                    ref var delta = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_buckets, (deviceId, series, startUtc), out var exists);
                    delta = exists ? delta.Add(number) : BucketDelta.Of(number);
                }
                else if (value.State is { } state && (!_lastStates.TryGetValue((deviceId, series), out var last) || last != state))
                {
                    _lastStates[(deviceId, series)] = state;
                    _states.Add(new StateChange { DeviceId = deviceId, Series = series, Value = state, AtUtc = nowUtc });
                }
            }
        }
    }

    /// <summary>
    /// Waits, for a few seconds after a start, until the retained twins have come and the devices without one are forgotten.
    /// </summary>
    internal async Task WaitForTwinsAsync(CancellationToken token)
    {
        TimeSpan remaining;
        lock (_sync)
        {
            // Without a single twin the module is not connected, and there is nothing to wait for.
            if (_forgotMissingDevices || _firstTwinAt is not { } firstTwinAt)
            {
                return;
            }

            remaining = firstTwinAt + TwinsTimeout - timeProvider.GetUtcNow();
        }

        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, timeProvider, token);
        }

        await ForgetMissingDevicesAsync(token);
    }

    /// <summary>
    /// Forgets, once, the devices without a twin on the broker: they were deleted while the module was not running.
    /// Otherwise their last status, usually offline, would be in every report.
    /// </summary>
    internal async Task ForgetMissingDevicesAsync(CancellationToken token)
    {
        lock (_sync)
        {
            if (_forgotMissingDevices || _firstTwinAt is not { } firstTwinAt || timeProvider.GetUtcNow() - firstTwinAt < TwinsTimeout)
            {
                return;
            }
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        var known = await dbContext.KnownDevices.Select(x => x.DeviceId).ToListAsync(token);
        lock (_sync)
        {
            foreach (var deviceId in known.Where(x => !_seenDevices.Contains(x)))
            {
                logger.LogInformation("Forgetting '{DeviceId}': it has no twin on the broker any more.", deviceId);
                Forget(deviceId);
            }

            _forgotMissingDevices = true;
        }
    }

    /// <summary>
    /// The readings stay until they are too old, in case the device comes back; the report leaves out devices without a name.
    /// </summary>
    private void Forget(string deviceId)
    {
        _online.Remove(deviceId);
        _eventKeys.Remove(deviceId);
        _seenDevices.Remove(deviceId);
        _devices.Remove(deviceId);
        _presence.RemoveAll(x => x.DeviceId == deviceId);
        _forgottenDevices.Add(deviceId);
    }

    /// <summary>
    /// Writes what was recorded since the last call.
    /// </summary>
    public async Task FlushAsync(CancellationToken token)
    {
        await _flushLock.WaitAsync(token);
        try
        {
            Dictionary<(string DeviceId, string Series, DateTime StartUtc), BucketDelta> buckets;
            List<StateChange> states;
            List<DeviceEvent> events;
            List<PresenceChange> presence;
            Dictionary<string, KnownDevice> devices;
            HashSet<string> forgotten;
            lock (_sync)
            {
                (buckets, _buckets) = (_buckets, []);
                (states, _states) = (_states, []);
                (events, _events) = (_events, []);
                (presence, _presence) = (_presence, []);
                (devices, _devices) = (_devices, new Dictionary<string, KnownDevice>(StringComparer.Ordinal));
                (forgotten, _forgottenDevices) = (_forgottenDevices, new HashSet<string>(StringComparer.Ordinal));
            }

            if (buckets.Count + states.Count + events.Count + presence.Count + devices.Count + forgotten.Count == 0)
            {
                return;
            }

            try
            {
                await WriteAsync(buckets, states, events, presence, devices.Values, forgotten, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Failed to write the recorded telemetry; it is written with the next batch.");
                Restore(buckets, states, events, presence, devices, forgotten);
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await LoadAsync(stoppingToken);
        _loaded.SetResult();

        using var timer = new PeriodicTimer(FlushInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await TryForgetMissingDevicesAsync(stoppingToken);
            await FlushAsync(stoppingToken);
        }
    }

    private async Task TryForgetMissingDevicesAsync(CancellationToken token)
    {
        try
        {
            await ForgetMissingDevicesAsync(token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Failed to look for deleted devices; trying again in {Interval}.", FlushInterval);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (_loaded.Task.IsCompletedSuccessfully)
        {
            await FlushAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Reads the last known states, presence and event keys, so the first messages after a restart are compared with them.
    /// </summary>
    private async Task LoadAsync(CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);

        var lastStates = await dbContext.StateChanges
            .GroupBy(x => new { x.DeviceId, x.Series })
            .Select(g => g.OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).First())
            .ToListAsync(token);
        var lastPresence = await dbContext.PresenceChanges
            .GroupBy(x => x.DeviceId)
            .Select(g => g.OrderByDescending(x => x.AtUtc).ThenByDescending(x => x.Id).First())
            .ToListAsync(token);
        var devices = await dbContext.KnownDevices.ToListAsync(token);

        lock (_sync)
        {
            foreach (var state in lastStates)
            {
                _lastStates[(state.DeviceId, state.Series)] = state.Value;
            }

            foreach (var presence in lastPresence)
            {
                _online[presence.DeviceId] = presence.IsOnline;
            }

            foreach (var device in devices)
            {
                _eventKeys[device.DeviceId] = [.. DeviceActionsJson.Read(device.Actions).Where(x => x.CommandType == CommandType.Event).Select(x => x.Command)];
            }
        }

        logger.LogInformation("Loaded the last state of {DeviceCount} devices.", devices.Count);
    }

    private async Task WriteAsync(
        Dictionary<(string DeviceId, string Series, DateTime StartUtc), BucketDelta> buckets,
        List<StateChange> states,
        List<DeviceEvent> events,
        List<PresenceChange> presence,
        IEnumerable<KnownDevice> devices,
        HashSet<string> forgotten,
        CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(token);

        // A bucket written before a restart, or by the previous batch, is added to rather than replaced.
        foreach (var ((deviceId, series, startUtc), delta) in buckets)
        {
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                 INSERT INTO NumericBuckets (DeviceId, Series, StartUtc, Count, Sum, Min, Max)
                 VALUES ({deviceId}, {series}, {startUtc}, {delta.Count}, {delta.Sum}, {delta.Min}, {delta.Max})
                 ON CONFLICT (DeviceId, Series, StartUtc) DO UPDATE SET
                     Count = Count + excluded.Count,
                     Sum = Sum + excluded.Sum,
                     Min = min(Min, excluded.Min),
                     Max = max(Max, excluded.Max)
                 """,
                token);
        }

        foreach (var hour in buckets.GroupBy(x => (x.Key.DeviceId, x.Key.Series, StartUtc: HourlyBucket.StartOf(x.Key.StartUtc))))
        {
            var (deviceId, series, startUtc) = hour.Key;
            var delta = hour.Select(x => x.Value).Aggregate((total, next) => total.Merge(next));
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                 INSERT INTO HourlyBuckets (DeviceId, Series, StartUtc, Count, Sum, Min, Max)
                 VALUES ({deviceId}, {series}, {startUtc}, {delta.Count}, {delta.Sum}, {delta.Min}, {delta.Max})
                 ON CONFLICT (DeviceId, Series, StartUtc) DO UPDATE SET
                     Count = Count + excluded.Count,
                     Sum = Sum + excluded.Sum,
                     Min = min(Min, excluded.Min),
                     Max = max(Max, excluded.Max)
                 """,
                token);
        }

        if (forgotten.Count > 0)
        {
            // Before the new presence is added: the device may have been announced again since.
            await dbContext.KnownDevices.Where(x => forgotten.Contains(x.DeviceId)).ExecuteDeleteAsync(token);
            await dbContext.PresenceChanges.Where(x => forgotten.Contains(x.DeviceId)).ExecuteDeleteAsync(token);
        }

        dbContext.StateChanges.AddRange(states);
        dbContext.DeviceEvents.AddRange(events);
        dbContext.PresenceChanges.AddRange(presence);

        foreach (var device in devices)
        {
            if (await dbContext.KnownDevices.AsTracking().FirstOrDefaultAsync(x => x.DeviceId == device.DeviceId, token) is { } known)
            {
                known.Name = device.Name;
                known.Actions = device.Actions;
                known.UpdatedUtc = device.UpdatedUtc;
            }
            else
            {
                dbContext.KnownDevices.Add(device);
            }
        }

        await dbContext.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private void Restore(
        Dictionary<(string DeviceId, string Series, DateTime StartUtc), BucketDelta> buckets,
        List<StateChange> states,
        List<DeviceEvent> events,
        List<PresenceChange> presence,
        Dictionary<string, KnownDevice> devices,
        HashSet<string> forgotten)
    {
        lock (_sync)
        {
            // A device forgotten since is not brought back, and one announced since is not forgotten.
            foreach (var deviceId in _forgottenDevices)
            {
                devices.Remove(deviceId);
                presence.RemoveAll(x => x.DeviceId == deviceId);
            }

            _forgottenDevices.UnionWith(forgotten.Where(x => !_devices.ContainsKey(x)));

            foreach (var (key, delta) in buckets)
            {
                _buckets[key] = _buckets.TryGetValue(key, out var newer) ? delta.Merge(newer) : delta;
            }

            // New entities, because the failed context may have changed them.
            _states.InsertRange(0, states.Select(x => new StateChange { DeviceId = x.DeviceId, Series = x.Series, Value = x.Value, AtUtc = x.AtUtc }));
            _events.InsertRange(0, events.Select(x => new DeviceEvent { DeviceId = x.DeviceId, Key = x.Key, Payload = x.Payload, AtUtc = x.AtUtc }));
            _presence.InsertRange(0, presence.Select(x => new PresenceChange { DeviceId = x.DeviceId, IsOnline = x.IsOnline, AtUtc = x.AtUtc }));
            foreach (var (deviceId, device) in devices)
            {
                _devices.TryAdd(deviceId, device);
            }
        }
    }

    private bool TryGetDevice(IRawInboundEnvelope envelope, out string deviceId, out string? key)
    {
        deviceId = string.Empty;
        key = null;
        if (envelope.Endpoint is not MqttConsumerEndpoint endpoint
            || !DeviceTopics.TryParse(endpoint.Topic, out var parsedDeviceId, out _, out key)
            || parsedDeviceId == _ownDeviceId)
        {
            return false;
        }

        deviceId = parsedDeviceId;
        return true;
    }

    private readonly record struct BucketDelta(int Count, double Sum, double Min, double Max)
    {
        public static BucketDelta Of(double value) => new(1, value, value, value);

        public BucketDelta Add(double value) => new(Count + 1, Sum + value, Math.Min(Min, value), Math.Max(Max, value));

        public BucketDelta Merge(BucketDelta other) => new(Count + other.Count, Sum + other.Sum, Math.Min(Min, other.Min), Math.Max(Max, other.Max));
    }
}

/// <summary>
/// The actions of a twin as stored in <see cref="KnownDevice.Actions"/>.
/// </summary>
public static class DeviceActionsJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    public static IReadOnlyList<DeviceAction> Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<DeviceAction>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        DeviceProtocolJson.Configure(options);
        return options;
    }
}
