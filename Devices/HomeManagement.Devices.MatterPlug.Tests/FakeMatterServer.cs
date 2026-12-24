using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HomeManagement.Devices.MatterPlug.Tests;

/// <summary>
/// Speaks the WebSocket protocol of the Matter server for one plug, device 2, on a free local port.
/// </summary>
internal sealed class FakeMatterServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private WebSocket? _socket;

    private FakeMatterServer(WebApplication app) => _app = app;

    public string Url { get; private set; } = string.Empty;

    public bool IsAvailable { get; set; } = true;

    public bool IsOn { get; set; }

    public ulong NodeId { get; set; } = 2;

    /// <summary>
    /// Whether the plug acts on commands. It acknowledges them either way.
    /// </summary>
    public bool ObeysCommands { get; set; } = true;

    /// <summary>
    /// Attributes the plug has besides its switch, e.g. "1/144/4" for the voltage.
    /// </summary>
    public JsonObject Readings { get; } = new() { ["1/144/4"] = 230000 };

    /// <summary>
    /// What a read of the plug returns, which the server does not push.
    /// </summary>
    public JsonObject Diagnostics { get; } = [];

    public string? CommandError { get; set; }

    public List<JsonObject> Commands { get; } = [];

    public static async Task<FakeMatterServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var server = new FakeMatterServer(app);
        app.UseWebSockets();
        app.Map("/ws", server.HandleAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        server.Url = address.Replace("http://", "ws://") + "/ws";
        return server;
    }

    public Task PushSwitchAsync(bool isOn, ulong nodeId = 2)
    {
        IsOn = nodeId == NodeId ? isOn : IsOn;
        return SendAsync(new JsonObject { ["event"] = "attribute_updated", ["data"] = new JsonArray(nodeId, "1/6/0", isOn) });
    }

    public Task PushReadingAsync(string path, JsonNode value)
    {
        Readings[path] = value;
        return SendAsync(new JsonObject { ["event"] = "attribute_updated", ["data"] = new JsonArray(NodeId, path, value.DeepClone()) });
    }

    public Task PushNodeAsync(bool isAvailable)
    {
        IsAvailable = isAvailable;
        return SendAsync(new JsonObject { ["event"] = "node_updated", ["data"] = CreateNode() });
    }

    public Task PushRemovedAsync() => SendAsync(new JsonObject { ["event"] = "node_removed", ["data"] = NodeId });

    /// <summary>
    /// Drops the connection without closing it, like a server that crashed.
    /// </summary>
    public void DropConnection() => _socket?.Abort();

    public async ValueTask DisposeAsync()
    {
        DropConnection();
        await _app.DisposeAsync();
        _sendLock.Dispose();
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        _socket = socket;
        await SendAsync(new JsonObject { ["fabric_id"] = 1, ["schema_version"] = 15 });
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var received = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                await AnswerAsync(JsonNode.Parse(buffer.AsSpan(0, received.Count))!.AsObject());
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // The test dropped the connection.
        }
    }

    private async Task AnswerAsync(JsonObject request)
    {
        var id = request["message_id"]!.GetValue<string>();
        if (request["command"]!.GetValue<string>() == "start_listening")
        {
            await SendAsync(new JsonObject { ["message_id"] = id, ["result"] = new JsonArray(CreateNode()) });
            return;
        }

        if (request["command"]!.GetValue<string>() == "read_attribute")
        {
            var paths = request["args"]!["attribute_path"]!.AsArray().Select(x => x!.GetValue<string>());
            await SendAsync(new JsonObject { ["message_id"] = id, ["result"] = new JsonObject(paths.Where(Diagnostics.ContainsKey).Select(x => KeyValuePair.Create(x, Diagnostics[x]?.DeepClone()))) });
            return;
        }

        Commands.Add(request["args"]!.AsObject());
        if (CommandError is not null)
        {
            await SendAsync(new JsonObject { ["message_id"] = id, ["error_code"] = 1, ["details"] = CommandError });
            return;
        }

        await SendAsync(new JsonObject { ["message_id"] = id, ["result"] = null });
        if (ObeysCommands)
        {
            await PushSwitchAsync(request["args"]!["command_name"]!.GetValue<string>() == "On");
        }
    }

    // The interface is the one the MOES plug reports, at 192.168.50.13.
    private JsonObject CreateNode()
    {
        var attributes = Readings.DeepClone().AsObject();
        attributes["0/51/0"] = JsonNode.Parse("""[{"0":"r0","1":true,"4":"AAAAAAAA","5":["wKgyDQ=="],"6":["/oAAAAAAAAAi8bL//v/W5g=="],"7":1}]""");
        attributes["1/6/0"] = IsOn;
        return new JsonObject { ["node_id"] = NodeId, ["available"] = IsAvailable, ["attributes"] = attributes };
    }

    private async Task SendAsync(JsonObject message)
    {
        await _sendLock.WaitAsync();
        try
        {
            await _socket!.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
