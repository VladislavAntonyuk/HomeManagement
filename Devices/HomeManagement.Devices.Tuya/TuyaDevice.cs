using System.Collections.Frozen;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TuyaLan.Devices;
using TuyaLan.Protocol;

namespace HomeManagement.Devices.Tuya;

/// <summary>
/// A Tuya device on the local network, without the Tuya cloud.
/// It keeps one connection to the device, which pushes every change of its data points, and reconnects when the connection is lost.
/// TuyaLan does the protocol: frames, encryption and the session key; this manages the connection.
/// Data points are keyed by their number, e.g. "1" for the switch of a plug; the cloud's codes, e.g. switch_1, are not used locally.
/// </summary>
/// <remarks>
/// TuyaLan's own connection, TuyaLocalDevice, drops the pushes of protocol 3.5 devices in version 3.1.0, so it is not used.
/// </remarks>
public sealed class TuyaDevice(IOptions<TuyaOptions> options, TimeProvider timeProvider, ILogger<TuyaDevice> logger) : BackgroundService
{
    private const int Port = 6668;

    // Longer frames are not Tuya messages: their payloads are a few hundred bytes of JSON.
    private const int MaxFrameLength = 64 * 1024;

    // "3.x" and 12 more bytes in front of the payload of a push, which TuyaLan 3.1.0 leaves in.
    private const int VersionHeaderLength = 15;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    // The device answers every heartbeat, so a connection that stays silent for longer than a few of them is gone.
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);

    private readonly Lock _dataPointsLock = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private FrozenDictionary<string, JsonElement> _dataPoints = FrozenDictionary<string, JsonElement>.Empty;
    private Connection? _connection;

    /// <summary>
    /// Raised when <see cref="IsOnline"/> changes.
    /// </summary>
    public event Action? OnlineChanged;

    /// <summary>
    /// Raised when the device reported data points, changed or not.
    /// </summary>
    public event Action? DataPointsChanged;

    /// <summary>
    /// Whether the device is connected. Until the first connection attempt ends it counts as online, like a device that just came up.
    /// </summary>
    public bool IsOnline
    {
        get => Volatile.Read(ref field);
        private set
        {
            if (Volatile.Read(ref field) == value)
            {
                return;
            }

            Volatile.Write(ref field, value);
            OnlineChanged?.Invoke();
        }
    } = true;

    public string Host => options.Value.Host;

    /// <summary>
    /// The data points the device reported last, e.g. "1" = true. They stay when the device disconnects.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> DataPoints => Volatile.Read(ref _dataPoints);

    /// <summary>
    /// Sends a new value of a data point and waits until the device reports it.
    /// The device acknowledges every command, and acts on it or ignores it without saying so, e.g. the Arete Two in night mode.
    /// </summary>
    /// <returns>False when the device did not report the value within the timeout.</returns>
    public async Task<bool> SetAsync(string dataPoint, JsonNode value, TimeSpan timeout, CancellationToken token)
    {
        var connection = Volatile.Read(ref _connection) ?? throw new TuyaException($"The device at {Host} is not connected.");
        var expected = value.ToJsonString();

        // Listens before sending, because the device may report the value before it acknowledges the command.
        var reported = WaitForAsync(x => x.TryGetValue(dataPoint, out var current) && current.GetRawText() == expected, timeout, token);
        var dataPoints = new JsonObject { [dataPoint] = value.DeepClone() };
        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        if (connection.Session.Version is TuyaProtocolVersion.V33)
        {
            await SendAsync(connection, TuyaCommand.Control, new JsonObject { ["devId"] = options.Value.DeviceId, ["uid"] = options.Value.DeviceId, ["t"] = now.ToString(CultureInfo.InvariantCulture), ["dps"] = dataPoints }, token);
        }
        else
        {
            await SendAsync(connection, TuyaCommand.ControlNew, new JsonObject { ["protocol"] = 5, ["t"] = now, ["data"] = new JsonObject { ["dps"] = dataPoints } }, token);
        }

        return await reported;
    }

    /// <summary>
    /// Merges reported data points into <see cref="DataPoints"/>: devices push only the ones that changed.
    /// </summary>
    internal void ApplyDataPoints(IReadOnlyDictionary<string, JsonNode?> dataPoints)
    {
        if (dataPoints.Count == 0)
        {
            return;
        }

        lock (_dataPointsLock)
        {
            var merged = new Dictionary<string, JsonElement>(_dataPoints);
            foreach (var (key, value) in dataPoints)
            {
                merged[key] = JsonSerializer.SerializeToElement(value);
            }

            Volatile.Write(ref _dataPoints, merged.ToFrozenDictionary());
        }

        DataPointsChanged?.Invoke();
    }

    /// <summary>
    /// The data points in a decoded payload: {"dps":{"1":true}}, or {"protocol":4,"t":1797763017,"data":{"dps":{"1":true}}} from 3.4 and later,
    /// with the version header of a push, which TuyaLan 3.1.0 leaves in.
    /// </summary>
    internal static IReadOnlyDictionary<string, JsonNode?>? ReadDataPoints(byte[] payload)
    {
        var json = payload.Length > VersionHeaderLength && payload[0] == '3' && payload[1] == '.' ? payload[VersionHeaderLength..] : payload;
        if (json.Length == 0 || json[0] != '{')
        {
            return null;
        }

        try
        {
            var status = TuyaStatus.Parse(json);
            return status.HasData ? status.Dps : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = MinRetryDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunConnectionAsync(() => retryDelay = MinRetryDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                // A device that is off fails every attempt, so only the first failure after it was online is a warning.
                var level = IsOnline ? LogLevel.Warning : LogLevel.Debug;
                logger.Log(level, "The Tuya device at {Host} is not connected: {Reason} Retrying in {Delay}.", Host, e.Message, retryDelay);
            }

            Volatile.Write(ref _connection, null);
            IsOnline = false;

            try
            {
                await Task.Delay(retryDelay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }

    public override void Dispose()
    {
        _sendLock.Dispose();
        base.Dispose();
    }

    private async Task<bool> WaitForAsync(Func<IReadOnlyDictionary<string, JsonElement>, bool> predicate, TimeSpan timeout, CancellationToken token)
    {
        var matched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (predicate(DataPoints))
            {
                matched.TrySetResult();
            }
        }

        DataPointsChanged += Check;
        try
        {
            Check();
            await matched.Task.WaitAsync(timeout, timeProvider, token);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            DataPointsChanged -= Check;
        }
    }

    private async Task RunConnectionAsync(Action onConnected, CancellationToken token)
    {
        var settings = options.Value;
        using var client = new TcpClient { NoDelay = true };
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connectTimeout.CancelAfter(ConnectTimeout);
            try
            {
                await client.ConnectAsync(settings.Host, Port, connectTimeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TuyaException($"No answer on port {Port} within {ConnectTimeout.TotalSeconds} seconds.");
            }
        }

        var version = TuyaProtocolVersionExtensions.ParseLabel(settings.Version);
        Connection connection = new(
            new TuyaSession(version, Encoding.UTF8.GetBytes(settings.LocalKey))
            {
                // Every answer and push of the device starts with a return code; TuyaLan's guess misses it on 3.5.
                RetcodePolicy = version is TuyaProtocolVersion.V33 ? RetcodePolicy.Auto : RetcodePolicy.Always,
                HeaderMode = version is TuyaProtocolVersion.V33 ? VersionHeaderMode.Prepended : VersionHeaderMode.InsideCiphertext
            },
            client.GetStream());

        if (version.UsesSessionKey())
        {
            await NegotiateSessionKeyAsync(connection, token);
        }

        if (version is TuyaProtocolVersion.V33)
        {
            await SendAsync(connection, TuyaCommand.DpQuery, new JsonObject { ["gwId"] = settings.DeviceId, ["devId"] = settings.DeviceId, ["uid"] = settings.DeviceId, ["t"] = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) }, token);
        }
        else
        {
            await SendAsync(connection, TuyaCommand.DpQueryNew, new JsonObject(), token);
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receiving = ReceiveLoopAsync(connection, onConnected, stopping.Token);
        var heartbeats = SendHeartbeatsAsync(connection, stopping.Token);
        var ended = await Task.WhenAny(receiving, heartbeats);
        await stopping.CancelAsync();
        await Task.WhenAll(receiving, heartbeats).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // Rethrows why the connection ended; neither loop ends otherwise.
        await ended;
    }

    private static async Task NegotiateSessionKeyAsync(Connection connection, CancellationToken token)
    {
        // The device proves that it has the local key with an HMAC of our nonce and sends its own; we answer with an HMAC of its nonce.
        var session = connection.Session;
        var localNonce = TuyaSession.CreateNonce();
        await connection.Stream.WriteAsync(session.Encode(TuyaCommand.SessionKeyNegStart, localNonce), token);

        TuyaMessage response;
        try
        {
            response = await ReceiveAsync(connection, token);
        }
        catch (EndOfStreamException)
        {
            throw new TuyaException("The device closed the connection during the session key exchange. Check Tuya:LocalKey and Tuya:Version.");
        }

        var payload = response.Payload;
        if (response.Command != TuyaCommand.SessionKeyNegResp || payload.Length < 48 || !payload.AsSpan(16, 32).SequenceEqual(session.ComputeNonceHmac(localNonce)))
        {
            throw new TuyaException("The device did not confirm the local key. Check Tuya:LocalKey and Tuya:Version.");
        }

        var remoteNonce = payload[..16];
        await connection.Stream.WriteAsync(session.Encode(TuyaCommand.SessionKeyNegFinish, session.ComputeNonceHmac(remoteNonce)), token);
        session.SetSessionKey(session.DeriveSessionKey(localNonce, remoteNonce));
    }

    private async Task ReceiveLoopAsync(Connection connection, Action onConnected, CancellationToken token)
    {
        while (true)
        {
            TuyaMessage message;
            try
            {
                message = await ReceiveAsync(connection, token);
            }
            catch (EndOfStreamException)
            {
                throw new TuyaException("The device closed the connection.");
            }

            // The first answer, to the query, completes the connection.
            if (Volatile.Read(ref _connection) is null)
            {
                Volatile.Write(ref _connection, connection);
                onConnected();
                logger.LogInformation("Connected to the Tuya device at {Host} with protocol {Version}.", Host, options.Value.Version);
                IsOnline = true;
            }

            if (ReadDataPoints(message.Payload) is { } dataPoints)
            {
                ApplyDataPoints(dataPoints);
            }
            else if (message.ReturnCode is not (null or 0))
            {
                logger.LogWarning("The Tuya device at {Host} answered command {Command} with code {Code}: {Payload}", Host, message.Command, message.ReturnCode, message.PayloadText);
            }
        }
    }

    private async Task SendHeartbeatsAsync(Connection connection, CancellationToken token)
    {
        var deviceId = options.Value.DeviceId;
        using var timer = new PeriodicTimer(HeartbeatInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(token))
        {
            await SendAsync(connection, TuyaCommand.HeartBeat, new JsonObject { ["gwId"] = deviceId, ["devId"] = deviceId }, token);
        }
    }

    private async Task SendAsync(Connection connection, uint command, JsonObject payload, CancellationToken token)
    {
        // The heartbeat and commands share the stream, and the session numbers every frame.
        await _sendLock.WaitAsync(token);
        try
        {
            await connection.Stream.WriteAsync(connection.Session.Encode(command, Encoding.UTF8.GetBytes(payload.ToJsonString())), token);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static async Task<TuyaMessage> ReceiveAsync(Connection connection, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(ReceiveTimeout);
        try
        {
            while (true)
            {
                if (TuyaFrameCodec.TryReadFrame(connection.Received.AsSpan(0, connection.ReceivedLength), out var frame))
                {
                    var length = frame.Bytes.Length;
                    connection.Received.AsSpan(length, connection.ReceivedLength - length).CopyTo(connection.Received);
                    connection.ReceivedLength -= length;
                    return connection.Session.Decode(frame);
                }

                if (connection.ReceivedLength == connection.Received.Length)
                {
                    throw new TuyaException($"The device sent more than {MaxFrameLength} bytes that are not a Tuya message.");
                }

                var read = await connection.Stream.ReadAsync(connection.Received.AsMemory(connection.ReceivedLength), timeout.Token);
                if (read == 0)
                {
                    throw new EndOfStreamException();
                }

                connection.ReceivedLength += read;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TuyaException($"The device sent nothing for {ReceiveTimeout.TotalSeconds} seconds.");
        }
    }

    private sealed class Connection(TuyaSession session, Stream stream)
    {
        public TuyaSession Session { get; } = session;

        public Stream Stream { get; } = stream;

        // Bytes read from the stream that are not a whole frame yet.
        public byte[] Received { get; } = new byte[MaxFrameLength];

        public int ReceivedLength { get; set; }
    }
}
