namespace HomeManagement.Shared;

/// <summary>
/// A period a device that keeps the history of others, e.g. the Analytics device, publishes as a <see cref="CommandType.Get"/> action.
/// The value of the action is a <see cref="HistorySnapshot"/>.
/// </summary>
/// <param name="Key">Key of the action, e.g. "history/week".</param>
/// <param name="Action">Display name of the action.</param>
/// <param name="Range">How far back the snapshot goes.</param>
/// <param name="Resolution">The length of a point.</param>
public sealed record HistoryPeriod(string Key, string Action, TimeSpan Range, TimeSpan Resolution)
{
    public static readonly HistoryPeriod Day = new("history", "History", TimeSpan.FromDays(1), TimeSpan.FromHours(1));

    public static readonly HistoryPeriod Week = new("history/week", "History Week", TimeSpan.FromDays(7), TimeSpan.FromHours(2));

    public static readonly HistoryPeriod Month = new("history/month", "History Month", TimeSpan.FromDays(30), TimeSpan.FromHours(8));

    public static readonly HistoryPeriod HalfYear = new("history/half-year", "History Half Year", TimeSpan.FromDays(180), TimeSpan.FromDays(1));

    /// <summary>
    /// All periods, shortest first.
    /// </summary>
    public static readonly IReadOnlyList<HistoryPeriod> All = [Day, Week, Month, HalfYear];

    /// <summary>
    /// How often the snapshot is rebuilt and published: the last point is never more than a sixth of its length behind.
    /// </summary>
    public TimeSpan RefreshInterval => Resolution / 6;

    /// <summary>
    /// The local end of the point that starts at <paramref name="localStart"/>.
    /// Points end at full multiples of <see cref="Resolution"/>, also the first one, which may start in the middle, e.g. 17:03 - 18:00.
    /// </summary>
    public DateTime GetPointEnd(DateTime localStart) => new(localStart.Ticks - localStart.Ticks % Resolution.Ticks + Resolution.Ticks, localStart.Kind);
}

/// <summary>
/// The history of every numeric reading in a <see cref="HistoryPeriod"/>.
/// </summary>
/// <param name="ResolutionSeconds">The length of a point.</param>
public sealed record HistorySnapshot(DateTimeOffset FromUtc, DateTimeOffset ToUtc, int ResolutionSeconds, IReadOnlyList<HistoryReading> Readings);

/// <summary>
/// The history of one reading in a <see cref="HistorySnapshot"/>.
/// </summary>
/// <param name="Device">The name of the device, from its twin.</param>
/// <param name="Reading">The telemetry key and the JSON path of the value in it, e.g. <c>status.temperature</c>, or the key alone when the whole value is the number.</param>
/// <param name="Name">A readable name: the JSON path, e.g. <c>temperature</c>, or the action name when the whole value is the number.</param>
/// <param name="Unit">The unit, e.g. "°C", or null when it is not known.</param>
/// <param name="Average">The average of all readings of the range; also for <paramref name="Min"/> and <paramref name="Max"/>.</param>
/// <param name="MinAtUtc">When the lowest single reading was, to 5 minutes; also for <paramref name="MaxAtUtc"/>.</param>
/// <param name="Points">The points, oldest first; periods without readings, e.g. while the device was offline, have none.</param>
public sealed record HistoryReading(
    string DeviceId,
    string Device,
    string Reading,
    string Name,
    string? Unit,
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
