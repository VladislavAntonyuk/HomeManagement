using HomeManagement.Devices.Analytics.Recording;

namespace HomeManagement.Devices.Analytics.Tests;

public class TelemetryFlattenerTests
{
    private readonly TelemetryFlattener _flattener = new(["serialNumber", "protocol"]);

    [Fact]
    public void Flatten_NestedJson_ReturnsNumbersAndStatesByPath()
    {
        var values = _flattener.Flatten(
            """{"polling":true,"model":"AP300","serialNumber":"2521000370862","protocol":2,"batteryPercent":65,"solar1":{"power":291,"voltage":46.8}}""");

        Assert.Equal(
            [
                new TelemetryValue("polling", null, "true"),
                new TelemetryValue("model", null, "AP300"),
                new TelemetryValue("batteryPercent", 65, null),
                new TelemetryValue("solar1.power", 291, null),
                new TelemetryValue("solar1.voltage", 46.8, null)
            ],
            values);
    }

    [Theory]
    [InlineData("0", 0d)]
    [InlineData(" -4.46 ", -4.46d)]
    public void Flatten_PlainNumber_ReturnsNumberWithoutPath(string payload, double expected)
        => Assert.Equal([new TelemetryValue(string.Empty, expected, null)], _flattener.Flatten(payload));

    [Fact]
    public void Flatten_IdsLinksAndLongTexts_AreSkipped()
    {
        var values = _flattener.Flatten(
            """{"id":"1","clipEventId":"x","snapshotUrl":"http://a/b","event_id":"y","humid":51,"note":"a text that is much too long to be a state of a device","list":[1,2]}""");

        Assert.Equal([new TelemetryValue("humid", 51, null)], values);
    }

    [Theory]
    [InlineData("Температура: -50.00 °C | Вологість: 0 %")]
    [InlineData("a message that is not a state")]
    public void Flatten_Message_ReturnsNothing(string payload)
        => Assert.Empty(_flattener.Flatten(payload));

    [Fact]
    public void Flatten_LongPlainText_ReturnsNothing()
        => Assert.Empty(_flattener.Flatten("Температура: -50.00 °C | Вологість: 0 % | Тиск: невідомо"));

    [Fact]
    public void GetEventProperties_Detection_ReturnsShortTexts()
    {
        var properties = _flattener.GetEventProperties(
            """{"id":"1700000000.1-abc","camera":"garden","label":"person","score":0.91,"snapshotUrl":"http://cameras/api/events/1/snapshot.jpg"}""");

        Assert.Equal([("camera", "garden"), ("label", "person")], properties);
    }
}
