using System.Text.Json;

namespace HomeManagement.Shared;

/// <summary>
/// JSON of the device protocol: twins, device info and command responses use camelCase names and are read case-insensitively.
/// The "kind" of an <see cref="ActionParameter"/> may come anywhere in its object.
/// </summary>
public static class DeviceProtocolJson
{
    /// <summary>
    /// Configures the serializer of an MQTT endpoint.
    /// </summary>
    public static void Configure(JsonSerializerOptions options)
    {
        options.PropertyNameCaseInsensitive = true;
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;

        // A device written by hand, e.g. firmware, may put the "kind" of an action parameter after its other properties.
        options.AllowOutOfOrderMetadataProperties = true;
    }
}
