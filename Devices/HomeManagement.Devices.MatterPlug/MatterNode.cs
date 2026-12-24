using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.MatterPlug;

/// <summary>
/// A Matter device on the local network, through the Matter server (github.com/matter-js/matterjs-server) that it is paired with.
/// It keeps one WebSocket connection to the server, which pushes every change of the device, and reconnects when the connection is lost.
/// Attributes are keyed by their path, endpoint/cluster/attribute, e.g. "1/6/0" for the switch of a plug.
/// </summary>
public sealed class MatterNode(IOptions<MatterOptions> options, TimeProvider timeProvider, ILogger<MatterNode> logger) : BackgroundService
{
    /// <summary>
    /// How many times the device started, from its General Diagnostics cluster.
    /// </summary>
    public const string RebootCountPath = "0/51/1";

    /// <summary>
    /// Seconds since the device started, from its General Diagnostics cluster.
    /// </summary>
    public const string UpTimePath = "0/51/2";

    /// <summary>
    /// Signal strength in dBm, from its Wi-Fi Network Diagnostics cluster.
    /// </summary>
    public const string RssiPath = "0/54/4";

    /// <summary>
    /// The total energy, from the Electrical Energy Measurement cluster of the endpoint.
    /// </summary>
    public static string GetEnergyPath(ushort endpoint) => $"{endpoint}/145/1";

    // The NetworkInterfaces attribute of the General Diagnostics cluster, and the number of its IPv4 addresses field.
    private const string NetworkInterfacesPath = "0/51/0";
    private const string IPv4AddressesField = "5";

    private const string ListenCommand = "start_listening";
    private const string ReadCommand = "read_attribute";

    // The state of the server's devices is tens of kilobytes; this only guards against an endless message.
    private const int MaxMessageLength = 16 * 1024 * 1024;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    // Finds a connection that is gone without being closed; both apply to WebSocket pings.
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KeepAliveTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);

    private readonly ulong _nodeId = options.Value.NodeId;

    // Devices do not push these when they change, and the server keeps the values it read when it connected to the device,
    // so the agent reads them itself and never takes them from the server's copy.
    private readonly string[] _polledPaths = [RebootCountPath, UpTimePath, RssiPath, GetEnergyPath(options.Value.Endpoint)];
    private FrozenDictionary<string, JsonElement> _attributes = FrozenDictionary<string, JsonElement>.Empty;
    private Connection? _connection;

    /// <summary>
    /// Raised when <see cref="IsOnline"/> changes.
    /// </summary>
    public event Action? OnlineChanged;

    /// <summary>
    /// Raised when the server reported attributes, changed or not.
    /// </summary>
    public event Action? AttributesChanged;

    /// <summary>
    /// Whether the server is connected and reaches the device. Until the first connection attempt ends it counts as online, like a device that just came up.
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
            logger.LogInformation("Matter device {NodeId} is {Status}.", _nodeId, value ? "online" : "offline");
            OnlineChanged?.Invoke();
        }
    } = true;

    /// <summary>
    /// The attributes the device reported last. They stay when it goes offline.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> Attributes => Volatile.Read(ref _attributes);

    /// <summary>
    /// The IPv4 address the device reported, or null when it is not known.
    /// </summary>
    public string? Address => ReadIPv4Address(Attributes);

    /// <summary>
    /// Runs a command of the device and waits until an attribute has the value it leads to.
    /// </summary>
    /// <returns>False when the device accepted the command but did not report the value within the timeout.</returns>
    /// <exception cref="MatterException">The device is offline or refused the command.</exception>
    public async Task<bool> InvokeAsync(ushort endpoint, uint cluster, string command, string attributePath, bool expected, TimeSpan timeout, CancellationToken token)
    {
        if (Volatile.Read(ref _connection) is not { } connection || !IsOnline)
        {
            throw new MatterException("The device is offline.");
        }

        await SendAsync(connection, "device_command", new JsonObject
        {
            ["node_id"] = _nodeId,
            ["endpoint_id"] = endpoint,
            ["cluster_id"] = cluster,
            ["command_name"] = command,
            ["payload"] = new JsonObject()
        }, token);

        return await WaitForAsync(x => x.TryGetValue(attributePath, out var value) && ReadBoolean(value) == expected, timeout, token);
    }

    internal static bool? ReadBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    internal static double? ReadNumber(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;

    internal static string? ReadIPv4Address(IReadOnlyDictionary<string, JsonElement> attributes)
    {
        if (!attributes.TryGetValue(NetworkInterfacesPath, out var interfaces) || interfaces.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var networkInterface in interfaces.EnumerateArray())
        {
            if (networkInterface.ValueKind != JsonValueKind.Object
                || !networkInterface.TryGetProperty(IPv4AddressesField, out var addresses)
                || addresses.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var address in addresses.EnumerateArray())
            {
                if (address.ValueKind == JsonValueKind.String && address.TryGetBytesFromBase64(out var bytes) && bytes.Length == 4)
                {
                    return new IPAddress(bytes).ToString();
                }
            }
        }

        return null;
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
                // A server that is off fails every attempt, so only the first failure after the device was online is a warning.
                var level = IsOnline ? LogLevel.Warning : LogLevel.Debug;
                logger.Log(level, "The Matter server at {ServerUrl} is not connected: {Reason} Retrying in {Delay}.", options.Value.ServerUrl, e.Message, retryDelay);
            }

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

    private async Task RunConnectionAsync(Action onConnected, CancellationToken token)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = KeepAliveInterval;
        socket.Options.KeepAliveTimeout = KeepAliveTimeout;
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connectTimeout.CancelAfter(ConnectTimeout);
            try
            {
                await socket.ConnectAsync(new Uri(options.Value.ServerUrl), connectTimeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new MatterException($"No answer within {ConnectTimeout.TotalSeconds} seconds.");
            }
        }

        using var connection = new Connection(socket);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receiving = ReceiveLoopAsync(connection, stopping.Token);
        var polling = Task.CompletedTask;
        try
        {
            // The server answers with all its devices, and pushes their changes from then on.
            var starting = StartAsync(connection, onConnected, stopping.Token);
            if (await Task.WhenAny(receiving, starting) == starting)
            {
                await starting;
                polling = PollAsync(connection, stopping.Token);
                await await Task.WhenAny(receiving, polling);
            }

            await receiving;
        }
        finally
        {
            Volatile.Write(ref _connection, null);
            await stopping.CancelAsync();
            connection.FailPending(new MatterException("The connection to the Matter server was lost."));
            await Task.WhenAll(receiving, polling).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task StartAsync(Connection connection, Action onConnected, CancellationToken token)
    {
        Volatile.Write(ref _connection, connection);
        await SendAsync(connection, ListenCommand, null, token);
        onConnected();
        logger.LogInformation("Connected to the Matter server at {ServerUrl}.", options.Value.ServerUrl);
    }

    private async Task PollAsync(Connection connection, CancellationToken token)
    {
        using var timer = new PeriodicTimer(PollInterval, timeProvider);
        do
        {
            if (!IsOnline)
            {
                continue;
            }

            try
            {
                await SendAsync(connection, ReadCommand, new JsonObject { ["node_id"] = _nodeId, ["attribute_path"] = new JsonArray([.. _polledPaths.Select(x => JsonValue.Create(x))]) }, token);
            }
            catch (MatterException e)
            {
                logger.LogDebug("Failed to read the attributes device {NodeId} does not push: {Reason}", _nodeId, e.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(token));
    }

    private async Task ReceiveLoopAsync(Connection connection, CancellationToken token)
    {
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        while (true)
        {
            buffer.ResetWrittenCount();
            ValueWebSocketReceiveResult received;
            do
            {
                received = await connection.Socket.ReceiveAsync(buffer.GetMemory(16 * 1024), token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    throw new MatterException("The server closed the connection.");
                }

                buffer.Advance(received.Count);
                if (buffer.WrittenCount > MaxMessageLength)
                {
                    throw new MatterException($"The server sent a message of more than {MaxMessageLength} bytes.");
                }
            }
            while (!received.EndOfMessage);

            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            HandleMessage(connection, document.RootElement);
        }
    }

    private void HandleMessage(Connection connection, JsonElement message)
    {
        if (message.TryGetProperty("event", out var name))
        {
            HandleEvent(name.GetString(), message.GetProperty("data"));
            return;
        }

        // The first message, the information about the server, has no id.
        if (!message.TryGetProperty("message_id", out var id) || id.GetString() is not { } messageId || !connection.Pending.TryRemove(messageId, out var pending))
        {
            return;
        }

        if (message.TryGetProperty("error_code", out var code))
        {
            var details = message.TryGetProperty("details", out var text) ? text.GetString() : null;
            pending.Answer.TrySetException(new MatterException(details is { Length: > 0 } ? details : $"The Matter server answered with error {code.GetRawText()}."));
            return;
        }

        var result = message.TryGetProperty("result", out var value) ? value.Clone() : default;

        // Applied here and not where the answer is awaited, so it cannot overwrite an event that comes right after it.
        if (pending.Command == ListenCommand && result.ValueKind == JsonValueKind.Array)
        {
            ApplyNodes(result);
        }
        else if (pending.Command == ReadCommand && result.ValueKind == JsonValueKind.Object)
        {
            ApplyAttributes(result.EnumerateObject().Select(x => KeyValuePair.Create(x.Name, x.Value)));
        }

        pending.Answer.TrySetResult(result);
    }

    private void HandleEvent(string? name, JsonElement data)
    {
        switch (name)
        {
            // [2, "1/6/0", true]
            case "attribute_updated" when IsOwnId(data[0]) && data[1].GetString() is { } path:
                ApplyAttributes([KeyValuePair.Create(path, data[2].Clone())]);
                break;
            case "node_added" or "node_updated" when IsOwnNode(data):
                ApplyNode(data);
                break;
            case "node_removed" when IsOwnId(data):
                logger.LogWarning("Device {NodeId} was removed from the Matter server.", _nodeId);
                IsOnline = false;
                break;
        }
    }

    // Only the receive loop changes the attributes, so nothing is lost between reading and replacing them.
    private void ApplyAttributes(IEnumerable<KeyValuePair<string, JsonElement>> changes)
    {
        var attributes = new Dictionary<string, JsonElement>(_attributes);
        foreach (var (path, value) in changes)
        {
            attributes[path] = value;
        }

        Volatile.Write(ref _attributes, attributes.ToFrozenDictionary());
        AttributesChanged?.Invoke();
    }

    private void ApplyNodes(JsonElement nodes)
    {
        foreach (var node in nodes.EnumerateArray())
        {
            if (IsOwnNode(node))
            {
                ApplyNode(node);
                return;
            }
        }

        logger.LogWarning("The Matter server has no device {NodeId}. It has: {NodeIds}. Pair the device, or set Matter:NodeId to its number.",
            _nodeId, string.Join(", ", nodes.EnumerateArray().Select(x => x.GetProperty("node_id").GetRawText())));
        IsOnline = false;
    }

    // The attributes come first, so a device that comes back online already has its current state.
    private void ApplyNode(JsonElement node)
    {
        var isAvailable = node.GetProperty("available").GetBoolean();
        var attributes = node.GetProperty("attributes").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        if (isAvailable && attributes.Count > 0)
        {
            foreach (var path in _polledPaths)
            {
                if (_attributes.TryGetValue(path, out var polled))
                {
                    attributes[path] = polled;
                }
                else
                {
                    attributes.Remove(path);
                }
            }

            Volatile.Write(ref _attributes, attributes.ToFrozenDictionary());
            AttributesChanged?.Invoke();
        }

        IsOnline = isAvailable;
    }

    private bool IsOwnNode(JsonElement node) => IsOwnId(node.GetProperty("node_id"));

    private bool IsOwnId(JsonElement id) => id.ValueKind == JsonValueKind.Number && id.TryGetUInt64(out var value) && value == _nodeId;

    private async Task<bool> WaitForAsync(Func<IReadOnlyDictionary<string, JsonElement>, bool> predicate, TimeSpan timeout, CancellationToken token)
    {
        var matched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (predicate(Attributes))
            {
                matched.TrySetResult();
            }
        }

        AttributesChanged += Check;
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
            AttributesChanged -= Check;
        }
    }

    private static async Task<JsonElement> SendAsync(Connection connection, string command, JsonObject? arguments, CancellationToken token)
    {
        var id = connection.NextMessageId();
        var pending = new PendingCommand(command, new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously));
        connection.Pending[id] = pending;
        try
        {
            var message = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["message_id"] = id, ["command"] = command, ["args"] = arguments ?? [] });

            // A WebSocket allows one send at a time.
            await connection.SendLock.WaitAsync(token);
            try
            {
                await connection.Socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, token);
            }
            finally
            {
                connection.SendLock.Release();
            }

            return await pending.Answer.Task.WaitAsync(token);
        }
        finally
        {
            connection.Pending.TryRemove(id, out _);
        }
    }

    private sealed record PendingCommand(string Command, TaskCompletionSource<JsonElement> Answer);

    private sealed class Connection(ClientWebSocket socket) : IDisposable
    {
        private int _lastMessageId;

        public ClientWebSocket Socket { get; } = socket;

        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public ConcurrentDictionary<string, PendingCommand> Pending { get; } = new();

        public string NextMessageId() => Interlocked.Increment(ref _lastMessageId).ToString(CultureInfo.InvariantCulture);

        public void FailPending(Exception exception)
        {
            foreach (var pending in Pending.Values)
            {
                pending.Answer.TrySetException(exception);
            }
        }

        public void Dispose() => SendLock.Dispose();
    }
}
