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

public sealed class DailyReport
{
    public long Id { get; set; }

    /// <summary>
    /// The local day the report is about.
    /// </summary>
    public DateOnly Date { get; set; }

    public required string Text { get; set; }

    /// <summary>
    /// Whether the language model wrote the analysis, or the report has the facts only.
    /// </summary>
    public bool IsAiWritten { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>
    /// When the report was published as the Daily Report event; null while it waits for the broker.
    /// </summary>
    public DateTime? PublishedUtc { get; set; }
}
