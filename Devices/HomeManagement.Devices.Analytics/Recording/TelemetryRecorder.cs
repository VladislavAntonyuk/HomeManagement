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

    // Not written yet.
    private Dictionary<(string DeviceId, string Series, DateTime StartUtc), BucketDelta> _buckets = [];
    private List<StateChange> _states = [];
    private List<DeviceEvent> _events = [];
    private List<PresenceChange> _presence = [];
    private Dictionary<string, KnownDevice> _devices = new(StringComparer.Ordinal);

    public async Task OnTwinAsync(IInboundEnvelope<DeviceTwin> envelope)
    {
        await _loaded.Task;
        if (!TryGetDevice(envelope, out var deviceId, out _) || envelope.Message is not { } twin || string.IsNullOrWhiteSpace(twin.Name))
        {
            return;
        }

        lock (_sync)
        {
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
        if (isOnline is not { } online)
        {
            return;
        }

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
            lock (_sync)
            {
                (buckets, _buckets) = (_buckets, []);
                (states, _states) = (_states, []);
                (events, _events) = (_events, []);
                (presence, _presence) = (_presence, []);
                (devices, _devices) = (_devices, new Dictionary<string, KnownDevice>(StringComparer.Ordinal));
            }

            if (buckets.Count + states.Count + events.Count + presence.Count + devices.Count == 0)
            {
                return;
            }

            try
            {
                await WriteAsync(buckets, states, events, presence, devices.Values, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Failed to write the recorded telemetry; it is written with the next batch.");
                Restore(buckets, states, events, presence, devices);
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
            await FlushAsync(stoppingToken);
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
        Dictionary<string, KnownDevice> devices)
    {
        lock (_sync)
        {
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
