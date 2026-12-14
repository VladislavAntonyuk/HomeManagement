using System.Text.Json.Serialization;

namespace HomeManagement.Infrastructure.Mqtt;

/// <summary>
/// Command request sent to a device. Its payload is a <see cref="Shared.CommandRequest"/>: {"value":"55"}, or {} for an action without a parameter.
/// The topic, response topic and correlation data come from the other properties.
/// </summary>
public sealed record DeviceCommandRequest(
    [property: JsonIgnore] string DeviceId,
    [property: JsonIgnore] string Command,
    [property: JsonIgnore] string RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Value);

/// <summary>
/// Discriminator of the string payload of a device status topic.
/// </summary>
public sealed class InboundStatusPayload
{
    private InboundStatusPayload()
    {
    }
}

/// <summary>
/// Discriminator of the string payload of a device telemetry topic.
/// </summary>
public sealed class InboundTelemetryPayload
{
    private InboundTelemetryPayload()
    {
    }
}

/// <summary>
/// Discriminator of an empty retained message that removes the retained message of a topic.
/// </summary>
public sealed class RetainedMessageClear
{
    private RetainedMessageClear()
    {
    }
}
