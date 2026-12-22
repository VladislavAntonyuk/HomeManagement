namespace HomeManagement.Devices.Analytics.Analysis;

/// <summary>
/// What happened in the home in the 24 hours from <see cref="From"/> to <see cref="To"/>, computed from the recorded history.
/// The language model only explains these numbers.
/// </summary>
/// <param name="From">Local start of the 24 hours.</param>
/// <param name="To">Local end of the 24 hours.</param>
/// <param name="BaselineDays">How many earlier 24-hour periods with data the period is compared with.</param>
public sealed record DailyFacts(
    DateTime From,
    DateTime To,
    int BaselineDays,
    IReadOnlyList<SeriesFacts> Series,
    IReadOnlyList<StateFacts> States,
    IReadOnlyList<EventFacts> Events,
    IReadOnlyList<PresenceFacts> Presence)
{
    public bool IsEmpty => Series.Count + States.Count + Events.Count + Presence.Count == 0;
}

/// <summary>
/// A numeric reading, e.g. a temperature or a power.
/// </summary>
/// <param name="Unit">The unit of the values, e.g. °C; empty when unknown. See <see cref="Units"/>.</param>
/// <param name="IsFlag">The reading is only ever 0 or 1, e.g. motion; its average is the share of the time it was 1.</param>
/// <param name="MinAt">Local time of the lowest value, with its date: the 24 hours span two days.</param>
/// <param name="MaxAt">Local time of the highest value, with its date.</param>
/// <param name="Coverage">Share of the 24 hours the reading was received in, from 0 to 1.</param>
/// <param name="PreviousAverage">The average of the 24 hours before.</param>
/// <param name="ZScore">How unusual the average is compared with the earlier periods, in their typical spread; null without enough history.</param>
/// <param name="Forecast">Only for temperatures: the average of a week says little about tomorrow's power or motion, which follow the sun and the people.</param>
/// <param name="EnergyKwh">Energy of a power reading in watts over the covered part of the 24 hours.</param>
public sealed record SeriesFacts(
    string Device,
    string Name,
    string Unit,
    bool IsFlag,
    double Average,
    double Min,
    DateTime MinAt,
    double Max,
    DateTime MaxAt,
    double Coverage,
    double? PreviousAverage,
    double? BaselineAverage,
    double? ZScore,
    SeriesForecast? Forecast,
    double? EnergyKwh,
    IReadOnlyList<Deviation> Deviations)
{
    public bool IsUnusual => ZScore is { } z && Math.Abs(z) >= DailyAnalyzer.UnusualZScore || Deviations.Count > 0;
}

/// <summary>
/// The expected values of the next 24 hours.
/// </summary>
public sealed record SeriesForecast(double Average, double Min, double Max);

/// <summary>
/// A peak or a drop far from the ones in the same hour of the earlier periods.
/// </summary>
/// <param name="Time">Local time of the value, to 5 minutes.</param>
/// <param name="Value">The highest or lowest single reading, not an average.</param>
/// <param name="Expected">The usual highest or lowest reading of that hour.</param>
/// <param name="IsHigh">A peak; otherwise a drop.</param>
public sealed record Deviation(TimeOnly Time, double Value, double Expected, bool IsHigh);

/// <summary>
/// A text state that changed during the 24 hours, e.g. a lamp, with how long it had each value.
/// </summary>
public sealed record StateFacts(string Device, string Name, int Changes, IReadOnlyList<StateDuration> Durations);

public sealed record StateDuration(string Value, TimeSpan Duration);

/// <summary>
/// Occurrences of an Event action, e.g. detections.
/// </summary>
/// <param name="BaselinePerDay">Average count of the earlier 24-hour periods the module was recording in; null without history.</param>
/// <param name="Values">The most frequent short values of the events, e.g. camera=garden.</param>
/// <param name="PeakHour">The local hour most events happened in; null when there were none.</param>
public sealed record EventFacts(string Device, string Name, int Count, double? BaselinePerDay, int? PeakHour, IReadOnlyList<EventValueCount> Values)
{
    /// <summary>
    /// Many more events than usual, e.g. a burst of detections, or none when there are usually several.
    /// </summary>
    public bool IsUnusual => BaselinePerDay is { } baseline
                             && ((Count >= 3 * baseline && Count >= baseline + 5) || (Count == 0 && baseline >= 3));
}

public sealed record EventValueCount(string Property, string Value, int Count);

/// <summary>
/// A device that was offline for a part of the day.
/// </summary>
public sealed record PresenceFacts(string Device, TimeSpan Offline, int Outages, bool OfflineAtEnd)
{
    public bool IsWholeTime => Offline >= DailyAnalyzer.Period - TimeSpan.FromMinutes(1);
}

/// <summary>
/// The lines the language model writes the report from, and which kinds of them there are, so its instructions ask only for what is there.
/// </summary>
/// <param name="VoltageDevices">The devices with a voltage line.</param>
/// <param name="EnergyReadings">The readings with an energy line, with their devices, e.g. Bluetti DC input power.</param>
public sealed record KeyFacts(
    IReadOnlyList<string> Lines,
    bool HasUnusual,
    bool HasTemperature,
    IReadOnlyList<string> VoltageDevices,
    IReadOnlyList<string> EnergyReadings,
    bool HasOffline);
