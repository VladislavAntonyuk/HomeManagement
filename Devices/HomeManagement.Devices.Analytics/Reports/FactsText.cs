using System.Globalization;
using HomeManagement.Devices.Analytics.Analysis;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// The facts the language model gets, one line each, never the report itself: the report is the model's answer as it is.
/// Every number has its unit and every value its label, e.g. lowest -6.93 °C, because a small model takes a bare number for whatever it expects,
/// e.g. a humidity of 98.8 for a temperature. The lines are in English, which small models read best; the model writes in the report's language.
/// </summary>
public static class FactsText
{
    /// <summary>
    /// The facts the report is about, in the order it tells them: what is unusual, temperatures with the forecast, energy, offline devices.
    /// A model of about a billion parameters retells its input from top to bottom rather than choosing from it, so it gets only these.
    /// </summary>
    public static KeyFacts Key(DailyFacts facts)
    {
        var unusual = facts.Series.Where(x => x.IsUnusual).Select(Series)
            .Concat(facts.Events.Where(x => x.IsUnusual).Select(Event))
            .ToList();
        var usual = facts.Series.Where(x => !x.IsUnusual).ToList();
        var temperatures = usual.Where(x => x.Unit == Units.Celsius).Select(Series).ToList();
        var energy = usual.Where(x => x.EnergyKwh is not null).Select(Series).ToList();
        // A device offline for a few minutes, e.g. a restart, is not worth a sentence.
        var offline = facts.Presence.Where(x => x.Offline >= TimeSpan.FromHours(1) || x.OfflineAtEnd).Select(Presence).ToList();
        return new KeyFacts(
            [.. unusual.Concat(temperatures).Concat(energy).Concat(offline)],
            unusual.Count > 0,
            temperatures.Count > 0,
            energy.Count > 0,
            offline.Count > 0);
    }

    /// <summary>
    /// All the facts, for a quiet day without key facts, e.g. when only states changed.
    /// </summary>
    public static IReadOnlyList<string> All(DailyFacts facts)
        =>
        [
            .. facts.Series.Select(Series),
            .. facts.Events.Select(Event),
            .. facts.Presence.Select(Presence),
            .. facts.States.Select(State)
        ];

    /// <summary>
    /// A number with its unit, e.g. -3.41 °C or 47.1%.
    /// </summary>
    public static string Value(double value, string unit)
    {
        var number = value.ToString(CultureInfo.InvariantCulture);
        return unit.Length == 0 ? number : unit == Units.Percent ? $"{number}%" : $"{number} {unit}";
    }

    private static string Series(SeriesFacts series)
    {
        // A flag's average is the share of the time it was on, e.g. motion; its minimum and maximum are always 0 and 1.
        var unit = series.IsFlag ? Units.Percent : series.Unit;
        string Format(double value) => Value(series.IsFlag ? DailyAnalyzer.Round(value * 100) : value, unit);

        List<string> parts =
        [
            series.IsFlag
                ? $"{series.Device} › {series.Name}: active {Format(series.Average)} of the time"
                : $"{series.Device} › {series.Name}: {Extremes(series, Format)}, average {Format(series.Average)}"
        ];

        if (series.IsUnusual)
        {
            parts.Insert(0, "⚠ unusual");
        }

        // The direction is written out, because a small model gets comparisons of negative numbers wrong.
        if (series.PreviousAverage is { } previous)
        {
            var direction = series.Average == previous ? "the same as" : series.Average > previous ? "higher than" : "lower than";
            parts.Add($"{direction} the previous 24 h ({Format(previous)})");
        }

        // Only to explain why a reading is unusual; otherwise the model compares it with the average on its own.
        if (series.IsUnusual && series.BaselineAverage is { } baseline && series.ZScore is not null)
        {
            parts.Add($"usually {Format(baseline)}");
        }

        if (series.EnergyKwh is { } energy)
        {
            parts.Add($"energy {Value(energy, "kWh")}");
        }

        if (series.Coverage < 0.9)
        {
            parts.Add($"data for {Math.Round(series.Coverage * 100)}% of the 24 h");
        }

        parts.AddRange(series.Deviations.Select(x => $"at {Time(x.Hour)} {Format(x.Value)} instead of ~{Format(x.Expected)}"));

        if (series.Forecast is { } forecast)
        {
            parts.Add($"forecast for the next 24 h: from {Format(forecast.Min)} to {Format(forecast.Max)}, average {Format(forecast.Average)}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>
    /// The lowest and the highest value in the order they happened, with their dates, e.g. highest 7.08 °C at 20:00 on 6 December, then lowest -16.3 °C at 03:45 on 7 December.
    /// The 24 hours span two days, so a time alone is ambiguous, and a small model tells the values in the order they are written.
    /// </summary>
    private static string Extremes(SeriesFacts series, Func<double, string> format)
    {
        var lowest = $"lowest {format(series.Min)} at {When(series.MinAt)}";
        var highest = $"highest {format(series.Max)} at {When(series.MaxAt)}";
        return series.MaxAt < series.MinAt ? $"{highest}, then {lowest}" : $"{lowest}, then {highest}";
    }

    private static string When(DateTime local) => local.ToString("HH:mm 'on' d MMMM", CultureInfo.InvariantCulture);

    private static string Event(EventFacts events)
    {
        List<string> parts = [$"{events.Device} › {events.Name}: {events.Count} times"];
        if (events.IsUnusual)
        {
            parts.Insert(0, "⚠ unusual");
        }

        if (events.BaselinePerDay is { } baseline)
        {
            parts.Add($"usually {Value(baseline, string.Empty)} a day");
        }

        if (events.PeakHour is { } hour)
        {
            parts.Add($"most at {hour:00}:00");
        }

        if (events.Values.Count > 0)
        {
            parts.Add(string.Join(", ", events.Values.Select(x => $"{x.Property}={x.Value} ×{x.Count}")));
        }

        return string.Join("; ", parts);
    }

    private static string State(StateFacts state)
        => $"{state.Device} › {state.Name}: {state.Changes} changes; {string.Join(", ", state.Durations.Select(x => $"{x.Value} {Duration(x.Duration)}"))}";

    private static string Presence(PresenceFacts presence)
    {
        if (presence.Offline >= TimeSpan.FromHours(23) && presence.Outages == 0)
        {
            return $"{presence.Device}: offline the whole time";
        }

        // A device that was already offline when the module first saw it had no outage it watched.
        var line = presence.Outages > 0
            ? $"{presence.Device}: offline {Duration(presence.Offline)}, outages {presence.Outages}"
            : $"{presence.Device}: offline {Duration(presence.Offline)}";
        return presence.OfflineAtEnd ? $"{line}; still offline" : line;
    }

    private static string Duration(TimeSpan duration)
    {
        var minutes = (int)Math.Round(duration.TotalMinutes);
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min";
    }

    private static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
