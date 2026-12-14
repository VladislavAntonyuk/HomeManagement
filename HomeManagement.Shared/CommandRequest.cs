using System.Text.Json;

namespace HomeManagement.Shared;

/// <summary>
/// JSON payload of a command request, e.g. {"value":"55"}, or {} for an action without a <see cref="DeviceAction.Parameter"/>.
/// The topic says which action runs; MQTT v5 properties carry the response topic and correlation data.
/// </summary>
/// <param name="Value">The value of the <see cref="DeviceAction.Parameter"/> as text, or null.</param>
public sealed record CommandRequest(string? Value)
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    /// <summary>
    /// Reads a payload. An empty or invalid one has no value, like the requests of hubs that sent none.
    /// </summary>
    public static CommandRequest Parse(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return new CommandRequest((string?)null);
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetValue(document.RootElement, out var value))
            {
                return new CommandRequest((string?)null);
            }

            // A device may get a number or a boolean from a hand-written request; the parameter reads it as text.
            return new CommandRequest(value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                _ => null
            });
        }
        catch (JsonException)
        {
            return new CommandRequest((string?)null);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    private static bool TryGetValue(JsonElement root, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, "value", StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        DeviceProtocolJson.Configure(options);
        return options;
    }
}
