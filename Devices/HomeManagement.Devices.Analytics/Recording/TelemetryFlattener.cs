using System.Globalization;
using System.Text.Json;

namespace HomeManagement.Devices.Analytics.Recording;

/// <summary>
/// A reading in a telemetry payload: a number, or a short text or true/false state.
/// </summary>
/// <param name="Path">The JSON path of the value, e.g. <c>solar1.power</c>; empty when the whole payload is the value.</param>
public readonly record struct TelemetryValue(string Path, double? Number, string? State);

/// <summary>
/// Splits a telemetry payload, which is any text or JSON, into the readings that can be recorded.
/// </summary>
public sealed class TelemetryFlattener(IEnumerable<string> excludedProperties)
{
    /// <summary>
    /// Longer texts are messages or ids, not states.
    /// </summary>
    public const int MaxStateLength = 24;

    private const int MaxDepth = 4;

    private readonly HashSet<string> _excludedProperties = new(excludedProperties, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<TelemetryValue> Flatten(string payload)
    {
        List<TelemetryValue> values = [];
        var text = payload.Trim();
        if (text.Length == 0)
        {
            return values;
        }

        if (text[0] is '{' or '[')
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                Add(values, document.RootElement, string.Empty, 0);
                return values;
            }
            catch (JsonException)
            {
                // Not JSON after all, so it is read as text.
            }
        }

        if (TryReadValue(text, string.Empty) is { } value)
        {
            values.Add(value);
        }

        return values;
    }

    /// <summary>
    /// Short text properties of an event, e.g. the camera and label of a detection, which the report counts.
    /// </summary>
    public IReadOnlyList<(string Property, string Value)> GetEventProperties(string payload)
    {
        List<(string, string)> properties = [];
        foreach (var value in Flatten(payload))
        {
            if (value.State is { } state && value.Path.Length > 0 && !bool.TryParse(state, out _))
            {
                properties.Add((value.Path, state));
            }
        }

        return properties;
    }

    private void Add(List<TelemetryValue> values, JsonElement element, string path, int depth)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object when depth < MaxDepth:
                foreach (var property in element.EnumerateObject())
                {
                    if (!IsExcluded(property.Name))
                    {
                        Add(values, property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}", depth + 1);
                    }
                }

                break;
            case JsonValueKind.Number when element.TryGetDouble(out var number) && double.IsFinite(number):
                values.Add(new TelemetryValue(path, number, null));
                break;
            case JsonValueKind.True or JsonValueKind.False:
                values.Add(new TelemetryValue(path, null, element.GetBoolean() ? bool.TrueString.ToLowerInvariant() : bool.FalseString.ToLowerInvariant()));
                break;
            case JsonValueKind.String when TryReadValue(element.GetString()!, path) is { } value:
                values.Add(value);
                break;
            // Arrays are lists, e.g. of detected objects, and null is no reading.
        }
    }

    private static TelemetryValue? TryReadValue(string text, string path)
    {
        text = text.Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            return new TelemetryValue(path, number, null);
        }

        if (text.Length is 0 or > MaxStateLength || text.Contains("://", StringComparison.Ordinal) || text.Contains('\n'))
        {
            return null;
        }

        return new TelemetryValue(path, null, text);
    }

    private bool IsExcluded(string name)
        => _excludedProperties.Contains(name) || IsIdOrLink(name, "id") || IsIdOrLink(name, "url");

    // "id", "eventId", "event_id" or "EVENT_ID", but not a word that only ends with the letters, e.g. "humid".
    private static bool IsIdOrLink(string name, string suffix)
        => name.Equals(suffix, StringComparison.OrdinalIgnoreCase)
           || (name.Length > suffix.Length
               && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
               && (name[^(suffix.Length + 1)] == '_' || char.IsUpper(name[^suffix.Length])));
}
