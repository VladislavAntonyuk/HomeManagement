using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Tuya.Tests;

public sealed class TuyaDeviceTests
{
    private readonly TuyaDevice _device = new(Options.Create(new TuyaOptions { Host = "192.168.50.10" }), TimeProvider.System, NullLogger<TuyaDevice>.Instance);

    [Fact]
    public void ApplyDataPoints_MergesPushedOnes()
    {
        _device.ApplyDataPoints(new Dictionary<string, JsonNode?> { ["1"] = true, ["2"] = 55, ["4"] = "sleep" });
        _device.ApplyDataPoints(new Dictionary<string, JsonNode?> { ["2"] = 60 });

        Assert.True(_device.DataPoints["1"].GetBoolean());
        Assert.Equal(60, _device.DataPoints["2"].GetInt32());
        Assert.Equal("sleep", _device.DataPoints["4"].GetString());
    }

    [Fact]
    public void ApplyDataPoints_RaisesDataPointsChanged_OnlyWithDataPoints()
    {
        var raised = 0;
        _device.DataPointsChanged += () => raised++;

        _device.ApplyDataPoints(new Dictionary<string, JsonNode?>());
        _device.ApplyDataPoints(new Dictionary<string, JsonNode?> { ["16"] = 52 });

        Assert.Equal(1, raised);
    }

    [Theory]
    [InlineData("""{"dps":{"1":true,"2":55}}""")]
    [InlineData("""{"protocol":4,"t":1797763017,"data":{"dps":{"1":true,"2":55}}}""")]
    public void ReadDataPoints_ReadsBothShapes(string json)
    {
        var dataPoints = TuyaDevice.ReadDataPoints(Encoding.UTF8.GetBytes(json));

        Assert.NotNull(dataPoints);
        Assert.True(dataPoints["1"]!.GetValue<bool>());
        Assert.Equal(55, dataPoints["2"]!.GetValue<int>());
    }

    [Fact]
    public void ReadDataPoints_SkipsTheVersionHeaderOfAPush()
    {
        // A push of the Meaco Arete Two as TuyaLan 3.1.0 decodes it: "3.5" and 12 more header bytes, two of them not zero, then the JSON.
        byte[] payload = [.. "3.5"u8, 0, 0, 0, 0, 0, 0, 0x8F, 0xA2, 0, 0, 0, 1, .. """{"protocol":4,"t":1797778404,"data":{"dps":{"2":55},"type":"query"}}"""u8];

        var dataPoints = TuyaDevice.ReadDataPoints(payload);

        Assert.NotNull(dataPoints);
        Assert.Equal(55, dataPoints["2"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("json obj data unvalid")]
    [InlineData("""{"devId":"bf0"}""")]
    public void ReadDataPoints_WithoutDataPoints_ReturnsNull(string payload)
        => Assert.Null(TuyaDevice.ReadDataPoints(Encoding.UTF8.GetBytes(payload)));
}
