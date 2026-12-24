using System.Text.Json;
using System.Text.Json.Nodes;
using HomeManagement.DeviceSdk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.MatterPlug.Tests;

public sealed class MatterPlugTests : IAsyncLifetime
{
    private const string On = """{"status":"on","voltage":230}""";
    private const string Off = """{"status":"off","voltage":230}""";

    private FakeMatterServer _server = null!;
    private ServiceProvider _services = null!;
    private MatterNode _node = null!;
    private MatterPlugHandler _handler = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _server = await FakeMatterServer.StartAsync();
        var options = Options.Create(new MatterOptions { ServerUrl = _server.Url, NodeId = 2 });
        _services = new ServiceCollection().BuildServiceProvider();
        _node = new MatterNode(options, TimeProvider.System, NullLogger<MatterNode>.Instance);
        var publisher = new DeviceTelemetryPublisher(
            _services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new DeviceAgentOptions { DeviceName = "Plug" }),
            NullLogger<DeviceTelemetryPublisher>.Instance);
        _handler = new MatterPlugHandler(_node, publisher, options, NullLogger<MatterPlugHandler>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _node.StopAsync(CancellationToken.None);
        _node.Dispose();
        await _services.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Theory]
    [InlineData(true, On)]
    [InlineData(false, Off)]
    public async Task Status_IsTheStateThePlugHasWhenTheAgentStarts(bool isOn, string expected)
    {
        _server.IsOn = isOn;

        await StartAsync();

        Assert.True(_handler.IsAvailable);
        Assert.Equal(expected, await _handler.ReadAsync("power", Token));
        Assert.Equal("192.168.50.13", _handler.GetAddress());
    }

    [Fact]
    public async Task Status_FollowsThePlugsButton()
    {
        await StartAsync();

        await _server.PushSwitchAsync(true);

        await WaitUntilAsync(async () => await _handler.ReadAsync("power", Token) == On);
    }

    [Fact]
    public async Task Status_IgnoresOtherDevices()
    {
        await StartAsync();

        await _server.PushSwitchAsync(true, nodeId: 3);
        await _server.PushSwitchAsync(false);

        await Task.Delay(200, Token);
        Assert.Equal(Off, await _handler.ReadAsync("power", Token));
    }

    [Fact]
    public async Task Commands_SwitchThePlug()
    {
        await StartAsync();

        var on = await _handler.ExecuteAsync("power/on", null, Token);
        var off = await _handler.ExecuteAsync("power/off", null, Token);

        Assert.True(on.IsSuccess);
        Assert.Equal("""{"status":"on"}""", on.Output);
        Assert.True(off.IsSuccess);
        Assert.Equal("""{"status":"off"}""", off.Output);
        Assert.Equal(
            ["""{"node_id":2,"endpoint_id":1,"cluster_id":6,"command_name":"On","payload":{}}""", """{"node_id":2,"endpoint_id":1,"cluster_id":6,"command_name":"Off","payload":{}}"""],
            _server.Commands.Select(x => x.ToJsonString()));
    }

    [Fact]
    public async Task Command_FailsWhenThePlugIgnoresIt()
    {
        _server.ObeysCommands = false;
        await StartAsync();

        var response = await _handler.ExecuteAsync("power/on", null, Token);

        Assert.False(response.IsSuccess);
        Assert.Contains("did not switch on", response.Output);
    }

    [Fact]
    public async Task Command_FailsWithTheReasonOfTheServer()
    {
        _server.CommandError = "UNSUPPORTED_COMMAND";
        await StartAsync();

        var exception = await Assert.ThrowsAsync<MatterException>(() => _handler.ExecuteAsync("power/on", null, Token));

        Assert.Equal("UNSUPPORTED_COMMAND", exception.Message);
    }

    [Fact]
    public async Task PlugWithoutPower_IsOffline_AndOnlineAgainWithItsNewState()
    {
        await StartAsync();

        await _server.PushNodeAsync(isAvailable: false);
        await WaitUntilAsync(() => Task.FromResult(!_handler.IsAvailable));
        Assert.Null(await _handler.ReadAsync("power", Token));
        await Assert.ThrowsAsync<MatterException>(() => _handler.ExecuteAsync("power/on", null, Token));
        Assert.Empty(_server.Commands);

        _server.IsOn = true;
        await _server.PushNodeAsync(isAvailable: true);
        await WaitUntilAsync(() => Task.FromResult(_handler.IsAvailable));
        Assert.Equal(On, await _handler.ReadAsync("power", Token));
    }

    [Fact]
    public async Task LostConnection_IsOffline_AndReconnects()
    {
        await StartAsync();
        List<bool> availability = [];
        _handler.AvailabilityChanged += () => availability.Add(_handler.IsAvailable);

        _server.IsOn = true;
        _server.DropConnection();

        await WaitUntilAsync(() => Task.FromResult(availability is [false, true]));
        Assert.Equal(On, await _handler.ReadAsync("power", Token));
    }

    [Fact]
    public async Task RemovedPlug_IsOffline()
    {
        await StartAsync();

        await _server.PushRemovedAsync();

        await WaitUntilAsync(() => Task.FromResult(!_handler.IsAvailable));
    }

    [Fact]
    public async Task UnknownPlug_IsOffline()
    {
        _server.NodeId = 7;

        await _node.StartAsync(Token);

        await WaitUntilAsync(() => Task.FromResult(!_handler.IsAvailable));
    }

    [Fact]
    public async Task Status_HasTheReadingsOfTheMeter()
    {
        _server.IsOn = true;
        _server.Readings["1/144/8"] = 1950432;
        _server.Readings["1/144/5"] = 7706;
        _server.Readings["1/144/4"] = 253100;
        _server.Diagnostics["1/145/1"] = JsonNode.Parse("""{"0":9964000,"2":0}""");
        await StartAsync();

        await WaitUntilAsync(async () => await _handler.ReadAsync("power", Token) == """{"status":"on","power":1950.4,"current":7.71,"voltage":253.1,"energy":9.964}""");

        await _server.PushReadingAsync("1/144/8", 0);
        await WaitUntilAsync(async () => (await _handler.ReadAsync("power", Token))!.Contains("\"power\":0,"));
    }

    [Theory]
    [InlineData(0.0, 1950.0, 10, true)]
    [InlineData(1950.0, 0.0, 10, true)]
    [InlineData(1950.0, 1900.0, 10, false)]
    [InlineData(1950.0, 1700.0, 10, true)]
    [InlineData(0.0, 5.0, 10, false)]
    [InlineData(0.0, 8.36, 0.05, true)]
    [InlineData(8.36, 8.03, 0.05, false)]
    [InlineData(null, 0.0, 10, true)]
    [InlineData(null, null, 10, false)]
    public void IsNewLoad_IgnoresTheSameLoadOnAnotherVoltage(double? before, double? now, double minChange, bool expected)
        => Assert.Equal(expected, MatterPlugHandler.IsNewLoad(before, now, minChange));

    [Fact]
    public async Task Energy_IsNeverTheOldValueTheServerKeeps()
    {
        _server.Readings["1/145/1"] = JsonNode.Parse("""{"0":9265000,"2":0}""");
        await StartAsync();
        Assert.DoesNotContain("energy", await _handler.ReadAsync("power", Token));

        // The server sends its copy again, e.g. when it reconnects to the plug, after the agent read the real value.
        _server.Diagnostics["1/145/1"] = JsonNode.Parse("""{"0":9964000,"2":0}""");
        await _node.StopAsync(Token);
        await _node.StartAsync(Token);
        await WaitUntilAsync(async () => (await _handler.ReadAsync("power", Token))!.Contains("9.964"));

        await _server.PushNodeAsync(isAvailable: true);
        await _server.PushSwitchAsync(true);
        await WaitUntilAsync(async () => (await _handler.ReadAsync("power", Token))!.StartsWith("""{"status":"on"""));
        Assert.Contains("9.964", await _handler.ReadAsync("power", Token));
    }

    [Fact]
    public async Task Metrics_AreReadFromThePlug_BecauseItDoesNotPushThem()
    {
        _server.Readings["0/51/2"] = 100;
        _server.Diagnostics["0/51/1"] = 49;
        _server.Diagnostics["0/51/2"] = 4409;
        _server.Diagnostics["0/54/4"] = -68;
        await StartAsync();

        await WaitUntilAsync(() => Task.FromResult(_handler.GetMetrics().Count == 3));
        Assert.Equal(
            new Dictionary<string, string> { ["UptimeSeconds"] = "4409", ["Rssi"] = "-68", ["RestartCount"] = "49" },
            _handler.GetMetrics());

        await _server.PushNodeAsync(isAvailable: false);
        await WaitUntilAsync(() => Task.FromResult(_handler.GetMetrics().Count == 0));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""[{"5":null},{"5":[]},{"5":["not base64"]},{"5":["AQI="]}]""")]
    public void Address_IsUnknown_WhenThePlugReportsNone(string interfaces)
    {
        using var document = JsonDocument.Parse(interfaces);

        Assert.Null(MatterNode.ReadIPv4Address(new Dictionary<string, JsonElement> { ["0/51/0"] = document.RootElement }));
    }

    private async Task StartAsync()
    {
        await _node.StartAsync(Token);
        await WaitUntilAsync(() => Task.FromResult(_node.Attributes.Count > 0));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}
