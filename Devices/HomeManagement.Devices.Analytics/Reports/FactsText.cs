using System.Globalization;
using System.Text.RegularExpressions;
using HomeManagement.Devices.Analytics.Analysis;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// The facts the language model gets, one line each, never the report itself: the report is the model's answer as it is.
/// They are full sentences, because a small model often copies them instead of writing its own. Every number has its unit and every value its label,
/// because the model takes a bare number for whatever it expects, e.g. a humidity of 98.8 for a temperature.
/// The lines are in English, which small models read best; the model writes in the report's language.
/// </summary>
public static partial class FactsText
{
    /// <summary>
    /// The parts of the report in its order: what is unusual, temperatures with the forecast, voltage, energy, offline devices.
    /// The parts of one device stay together, where its first one is.
    /// Each has one fact, because a model of about a billion parameters mixes up several: it dropped the place of a temperature
    /// and called a device that was away for some hours offline like the ones that were offline the whole time.
    /// </summary>
    public static IReadOnlyList<ReportPart> Parts(DailyFacts facts)
    {
        var usual = facts.Series.Where(x => !x.IsUnusual).ToList();
        // A device offline for a few minutes, e.g. a restart, is not worth a sentence.
        var offline = facts.Presence.Where(x => x.Offline >= TimeSpan.FromHours(1) || x.OfflineAtEnd).ToList();
        (string Device, ReportPart Part)[] parts =
        [
            .. facts.Series.Where(x => x.IsUnusual).Select(SeriesPart),
            .. facts.Events.Where(x => x.IsUnusual).Select(x => (x.Device, new ReportPart($"That this is unusual for {x.Device}, how many times it happened and how many are usual.", [Event(x)]))),
            .. usual.Where(x => x.Unit == Units.Celsius).Select(SeriesPart),
            .. usual.Where(x => x.Unit == Units.Volt).Select(SeriesPart),
            // An input or output that was not used says nothing.
            .. usual.Where(x => x.EnergyKwh > 0).Select(SeriesPart),
            .. Presence(offline).Select(x => (x.Devices, new ReportPart($"The same sentence, word for word. Name {x.Devices}.", [x.Sentence])))
        ];

        // A quiet day, e.g. only states changed; then the model gets all the facts.
        return parts.Length > 0 ? [.. parts.GroupBy(x => x.Device).SelectMany(x => x).Select(x => x.Part)] : [new ReportPart("What happened, the most important first.", All(facts))];
    }

    /// <summary>
    /// Asks only for what the line has: a small model asked for something that is not there makes it up.
    /// </summary>
    private static (string Device, ReportPart Part) SeriesPart(SeriesFacts series)
    {
        string?[] topics =
        [
            series.IsUnusual ? "what is unusual" : null,
            series.EnergyKwh > 0 ? "the energy in kWh" : null,
            series.IsFlag ? "how much of the time it was active" : "the lowest and the highest value with their times",
            series.Forecast is not null ? "the forecast" : null
        ];
        return (series.Device, new ReportPart($"{string.Join(", ", topics.OfType<string>())} of {FullName(series)}.", [Series(series)]));
    }

    /// <summary>
    /// All the facts, for a quiet day without key facts, e.g. when only states changed.
    /// </summary>
    public static IReadOnlyList<string> All(DailyFacts facts)
        =>
        [
            .. facts.Series.Select(Series),
            .. facts.Events.Select(Event),
            .. Presence(facts.Presence).Select(x => x.Sentence),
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

    /// <summary>
    /// A JSON path in words, e.g. DC input power for dcInputPower or solar1 power for solar1.power; the model drops names that are no words.
    /// The name of an action, e.g. Get Motion, is already in words.
    /// </summary>
    internal static string ReadableName(string name)
        => string.Join(" › ", name.Split(" › ").Select(part => part.Contains(' ')
            ? part
            : string.Join(' ', WordStart().Replace(part, " ").Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries).Select(Word))));

    private static string Word(string word) => word.ToLowerInvariant() switch
    {
        "ac" => "AC",
        "dc" => "DC",
        var lower => lower
    };

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordStart();

    private static string FullName(SeriesFacts series) => $"{series.Device} {ReadableName(series.Name)}";

    private static string Series(SeriesFacts series)
    {
        // A flag's average is the share of the time it was on, e.g. motion; its minimum and maximum are always 0 and 1.
        var unit = series.IsFlag ? Units.Percent : series.Unit;
        string Format(double value) => Value(series.IsFlag ? DailyAnalyzer.Round(value * 100) : value, unit);

        var name = FullName(series);
        List<string> sentences = [];
        if (series.IsUnusual)
        {
            sentences.Add($"{name} was unusual.");
        }

        // Before the lowest and highest power, because the model skipped it at the end.
        if (series.EnergyKwh is { } energy)
        {
            sentences.Add($"The energy of {name} was {Value(energy, "kWh")}.");
        }

        sentences.Add(series.IsFlag ? $"{name} was active {Format(series.Average)} of the time." : Extremes(series, name, Format));

        // The direction is written out, because a small model gets comparisons of negative numbers wrong.
        // Only for an unusual reading: on a usual day the model took the earlier average for another value of this one.
        if (series.IsUnusual && series.PreviousAverage is { } previous)
        {
            var direction = series.Average == previous ? "the same as" : series.Average > previous ? "higher than" : "lower than";
            sentences.Add($"The average was {direction} in the previous 24 hours, {Format(previous)}.");
        }

        // Only to explain why a reading is unusual; otherwise the model compares it with the average on its own.
        if (series.IsUnusual && series.BaselineAverage is { } baseline && series.ZScore is not null)
        {
            sentences.Add($"The usual average is {Format(baseline)}.");
        }

        if (series.Coverage < 0.9)
        {
            sentences.Add($"There was data for {Math.Round(series.Coverage * 100)}% of the 24 hours.");
        }

        sentences.AddRange(series.Deviations.Select(x => x.IsHigh
            ? $"At {Time(x.Time)} there was a peak of {Format(x.Value)}, while the usual highest at that hour is {Format(x.Expected)}."
            : $"At {Time(x.Time)} there was a drop to {Format(x.Value)}, while the usual lowest at that hour is {Format(x.Expected)}."));

        if (series.Forecast is { } forecast)
        {
            sentences.Add($"The forecast for the next 24 hours is from {Format(forecast.Min)} to {Format(forecast.Max)}, with an average of {Format(forecast.Average)}.");
        }

        return string.Join(" ", sentences);
    }

    /// <summary>
    /// The lowest and the highest value in the order they happened, with their dates.
    /// The 24 hours span two days, so a time alone is ambiguous, and a small model tells the values in the order they are written.
    /// </summary>
    private static string Extremes(SeriesFacts series, string name, Func<double, string> format)
    {
        var lowest = (Label: "lowest", Value: $"{format(series.Min)} at {When(series.MinAt)}");
        var highest = (Label: "highest", Value: $"{format(series.Max)} at {When(series.MaxAt)}");
        var (first, second) = series.MaxAt < series.MinAt ? (highest, lowest) : (lowest, highest);
        return $"The {first.Label} {name} was {first.Value}, and the {second.Label} was {second.Value}, with an average of {format(series.Average)}.";
    }

    private static string When(DateTime local) => local.ToString("HH:mm 'on' d MMMM", CultureInfo.InvariantCulture);

    private static string Event(EventFacts events)
    {
        var name = $"{events.Device} {events.Name}";
        List<string> sentences = [];
        if (events.IsUnusual)
        {
            sentences.Add($"{name} was unusual.");
        }

        var peak = events.PeakHour is { } hour ? $", most of them after {hour:00}:00" : string.Empty;
        sentences.Add($"{name} happened {Times(events.Count)}{peak}.");
        if (events.BaselinePerDay is { } baseline)
        {
            sentences.Add($"The usual number is {Value(baseline, string.Empty)} a day.");
        }

        if (events.Values.Count > 0)
        {
            sentences.Add($"The most frequent values were {string.Join(", ", events.Values.Select(x => $"{x.Property} {x.Value} ({Times(x.Count)})"))}.");
        }

        return string.Join(" ", sentences);
    }

    private static string Times(int count) => count == 1 ? "1 time" : $"{count} times";

    private static string State(StateFacts state)
        => $"{state.Device} {ReadableName(state.Name)} changed {Times(state.Changes)}: {string.Join(", ", state.Durations.Select(x => $"{x.Value} for {Duration(x.Duration)}"))}.";

    /// <summary>
    /// A sentence for each device offline for a part of the time, then one for all devices offline the whole time.
    /// They are finished sentences to copy, and their devices are named in the instructions too: without that, the model wrote that the entire system was offline.
    /// </summary>
    private static IEnumerable<(string Devices, string Sentence)> Presence(IReadOnlyList<PresenceFacts> presence)
    {
        foreach (var device in presence.Where(x => !x.IsWholeTime))
        {
            // A device that was already offline when the module first saw it had no outage it watched.
            // Whether it was still offline at the end is left out: the report is read, or written again, hours later.
            var outages = device.Outages > 0 ? $" in {device.Outages} {(device.Outages == 1 ? "outage" : "outages")}" : string.Empty;
            yield return (device.Device, $"{device.Device} was offline for {Duration(device.Offline)}{outages} and online the rest of the time.");
        }

        var wholeTime = presence.Where(x => x.IsWholeTime).Select(x => x.Device).ToList();
        if (wholeTime.Count > 0)
        {
            var devices = wholeTime.Count == 1 ? wholeTime[0] : $"{string.Join(", ", wholeTime[..^1])} and {wholeTime[^1]}";
            yield return (devices, $"{devices} {(wholeTime.Count == 1 ? "was" : "were")} offline for all 24 hours.");
        }
    }

    private static string Duration(TimeSpan duration)
    {
        var minutes = (int)Math.Round(duration.TotalMinutes);
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min";
    }

    private static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
