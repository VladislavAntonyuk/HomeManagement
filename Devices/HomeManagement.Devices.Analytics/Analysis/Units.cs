namespace HomeManagement.Devices.Analytics.Analysis;

/// <summary>
/// The unit of a reading, guessed from its name, because devices send bare numbers.
/// Without units a small language model mixes up temperatures, humidity and battery levels.
/// </summary>
public static class Units
{
    public const string Celsius = "°C";
    public const string Percent = "%";
    public const string Watt = "W";
    public const string Volt = "V";

    // The first match wins: batteryPercent is a percentage, not a battery voltage.
    private static readonly (string Name, string Unit)[] ByName =
    [
        ("temperature", Celsius),
        ("humidity", Percent),
        ("percent", Percent),
        ("battery", Percent),
        ("power", Watt),
        ("voltage", Volt),
        ("current", "A")
    ];

    /// <param name="series">A series key, e.g. status.solar1.power; only its last part is looked at.</param>
    /// <returns>The unit, or an empty string when the name does not tell it.</returns>
    public static string Of(string series)
    {
        var name = LastPart(series);
        foreach (var (part, unit) in ByName)
        {
            if (name.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                return unit;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The last part of a series key, e.g. power for status.solar1.power.
    /// </summary>
    public static string LastPart(string series) => series[(series.LastIndexOf('.') + 1)..];
}
