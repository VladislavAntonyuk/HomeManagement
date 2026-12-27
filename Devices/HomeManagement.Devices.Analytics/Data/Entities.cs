namespace HomeManagement.Devices.Analytics.Data;

// All times are UTC.

/// <summary>
/// The numeric readings of one series in a <see cref="Width"/> long period.
/// </summary>
public sealed class NumericBucket
{
    public static readonly TimeSpan Width = TimeSpan.FromMinutes(5);

    public long Id { get; set; }

    public required string DeviceId { get; set; }

    /// <summary>
    /// The telemetry key and the JSON path of the value in it, e.g. <c>status.temperature</c>.
    /// </summary>
    public required string Series { get; set; }

    public DateTime StartUtc { get; set; }

    public int Count { get; set; }

    public double Sum { get; set; }

    public double Min { get; set; }

    public double Max { get; set; }

    public double Average => Count == 0 ? 0 : Sum / Count;

    public static DateTime StartOf(DateTime utc) => new(utc.Ticks - utc.Ticks % Width.Ticks, DateTimeKind.Utc);
}

/// <summary>
/// The numeric readings of one series in a UTC hour: the sum of its <see cref="NumericBucket"/>s.
/// The history of weeks and months is read from these, because half a year of 5-minute buckets is millions of rows.
/// </summary>
public sealed class HourlyBucket
{
    public static readonly TimeSpan Width = TimeSpan.FromHours(1);

    public long Id { get; set; }

    public required string DeviceId { get; set; }

    /// <inheritdoc cref="NumericBucket.Series"/>
    public required string Series { get; set; }

    public DateTime StartUtc { get; set; }

    public int Count { get; set; }

    public double Sum { get; set; }

    public double Min { get; set; }

    public double Max { get; set; }

    public static DateTime StartOf(DateTime utc) => new(utc.Ticks - utc.Ticks % Width.Ticks, DateTimeKind.Utc);
}

/// <summary>
/// A text or true/false value of a series that changed, e.g. a lamp that went on.
/// </summary>
public sealed class StateChange
{
    public long Id { get; set; }

    public required string DeviceId { get; set; }

    public required string Series { get; set; }

    public required string Value { get; set; }

    public DateTime AtUtc { get; set; }
}

/// <summary>
/// An occurrence of an Event action, e.g. a detection.
/// </summary>
public sealed class DeviceEvent
{
    public const int MaxPayloadLength = 1000;

    public long Id { get; set; }

    public required string DeviceId { get; set; }

    public required string Key { get; set; }

    public required string Payload { get; set; }

    public DateTime AtUtc { get; set; }
}

/// <summary>
/// A device that went online or offline.
/// </summary>
public sealed class PresenceChange
{
    public long Id { get; set; }

    public required string DeviceId { get; set; }

    public bool IsOnline { get; set; }

    public DateTime AtUtc { get; set; }
}

/// <summary>
/// The name and actions of a device, from its twin, so the report shows names instead of topic keys.
/// </summary>
public sealed class KnownDevice
{
    public required string DeviceId { get; set; }

    public required string Name { get; set; }

    /// <summary>
    /// The actions of the twin as JSON.
    /// </summary>
    public required string Actions { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// A report of the 24 hours before <see cref="EndUtc"/>, which the Report action returns.
/// </summary>
public sealed class DailyReport
{
    public long Id { get; set; }

    /// <summary>
    /// The end of the 24 hours the report is about, e.g. today at the report time.
    /// </summary>
    public DateTime EndUtc { get; set; }

    /// <summary>
    /// The report as the language model wrote it.
    /// </summary>
    public required string Text { get; set; }

    public DateTime CreatedUtc { get; set; }
}
