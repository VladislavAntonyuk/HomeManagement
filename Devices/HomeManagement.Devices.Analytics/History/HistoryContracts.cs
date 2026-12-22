namespace HomeManagement.Devices.Analytics.History;

/// <summary>
/// The value of the History action: every reading of the last day, so the hub can answer an AI agent without asking the module.
/// </summary>
/// <param name="ResolutionSeconds">The length of a point.</param>
public sealed record HistorySnapshot(DateTimeOffset FromUtc, DateTimeOffset ToUtc, int ResolutionSeconds, IReadOnlyList<HistoryReading> Readings);

/// <summary>
/// The history of one reading in a <see cref="HistorySnapshot"/>.
/// </summary>
/// <param name="Device">The name of the device, from its twin.</param>
/// <param name="Reading">The telemetry key and the JSON path of the value in it, e.g. <c>status.temperature</c>, or the key alone when the whole value is the number.</param>
/// <param name="Name">A readable name: the JSON path, e.g. <c>temperature</c>, or the action name when the whole value is the number.</param>
/// <param name="Average">The average of all readings of the range; also for <paramref name="Min"/> and <paramref name="Max"/>.</param>
/// <param name="MinAtUtc">When the lowest single reading was, to 5 minutes; also for <paramref name="MaxAtUtc"/>.</param>
/// <param name="Points">The points, oldest first; periods without readings, e.g. while the device was offline, have none.</param>
public sealed record HistoryReading(
    string DeviceId,
    string Device,
    string Reading,
    string Name,
    double Average,
    double Min,
    DateTimeOffset MinAtUtc,
    double Max,
    DateTimeOffset MaxAtUtc,
    IReadOnlyList<HistoryPoint> Points);

/// <summary>
/// The readings of a series in one period.
/// </summary>
/// <param name="StartUtc">The start of the period.</param>
/// <param name="Count">How many readings the device reported in the period.</param>
public sealed record HistoryPoint(DateTimeOffset StartUtc, double Average, double Min, double Max, int Count);
