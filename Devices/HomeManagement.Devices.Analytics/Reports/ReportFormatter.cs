using System.Globalization;
using System.Text;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Resources;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// Writes <see cref="DailyFacts"/> as plain text, one line per reading, in the current UI culture.
/// The same text is the data section of the report and the input of the language model.
/// </summary>
public static class ReportFormatter
{
    /// <summary>
    /// Telegram allows 4096 characters in a message, and the workflow adds its title.
    /// </summary>
    public const int MaxMessageLength = 3900;

    /// <summary>
    /// A local time of the reported period, e.g. 01.12 08:00.
    /// </summary>
    public static string FormatTime(DateTime local) => local.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);

    public static IReadOnlyList<string> FormatFacts(DailyFacts facts)
    {
        List<string> lines = [];
        if (facts.IsEmpty)
        {
            lines.Add(Strings.Report_NoData);
            return lines;
        }

        AddSection(lines, Strings.Section_Readings, facts.Series.Select(FormatSeries));
        AddSection(lines, Strings.Section_Events, facts.Events.Select(FormatEvent));
        AddSection(lines, Strings.Section_States, facts.States.Select(FormatState).OfType<string>());
        // A device back within a minute, e.g. after a restart, was not really offline.
        AddSection(lines, Strings.Section_Presence, facts.Presence.Where(x => x.Offline >= TimeSpan.FromMinutes(1)).Select(FormatPresence));
        return lines;
    }

    /// <summary>
    /// The message: the title and the report the model wrote from the facts.
    /// Without the model, e.g. when it is off or does not answer, as much of the facts as fits, so the day is not lost.
    /// </summary>
    /// <param name="from">Local start of the reported 24 hours.</param>
    /// <param name="to">Local end of the reported 24 hours.</param>
    public static string FormatMessage(DateTime from, DateTime to, string? analysis, string? analysisError, IReadOnlyList<string> facts)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Format(CultureInfo.CurrentCulture, Strings.Report_Title, FormatTime(from), FormatTime(to)));
        builder.AppendLine();
        if (!string.IsNullOrWhiteSpace(analysis))
        {
            builder.AppendLine(analysis.Trim());
            return builder.ToString().TrimEnd();
        }

        if (analysisError is not null)
        {
            builder.AppendLine(string.Format(CultureInfo.CurrentCulture, Strings.Report_NoAi, analysisError));
            builder.AppendLine();
        }

        builder.AppendLine(Strings.Report_Data);
        AppendLines(builder, facts, MaxMessageLength);
        return builder.ToString().TrimEnd();
    }

    /// <summary>
    /// Joins lines up to a length, so a small model's context or a Telegram message is not exceeded. The most important lines come first.
    /// </summary>
    public static string Join(IReadOnlyList<string> lines, int maxLength)
    {
        var builder = new StringBuilder();
        AppendLines(builder, lines, maxLength);
        return builder.ToString().TrimEnd();
    }

    public static string FormatNumber(double value)
    {
        var magnitude = Math.Abs(value);
        var digits = magnitude >= 100 ? 0 : magnitude >= 10 ? 1 : 2;
        var rounded = Math.Round(value, digits);
        // A small negative value would be shown as -0.
        return (rounded == 0 ? 0 : rounded).ToString("0.##", CultureInfo.CurrentCulture);
    }

    public static string FormatDuration(TimeSpan duration)
    {
        var minutes = (int)Math.Round(duration.TotalMinutes);
        return minutes >= 60
            ? string.Format(CultureInfo.CurrentCulture, Strings.Duration_HoursMinutes, minutes / 60, minutes % 60)
            : string.Format(CultureInfo.CurrentCulture, Strings.Duration_Minutes, minutes);
    }

    private static void AppendLines(StringBuilder builder, IReadOnlyList<string> lines, int maxLength)
    {
        foreach (var line in lines)
        {
            if (builder.Length + line.Length + Strings.Report_Truncated.Length + 2 * Environment.NewLine.Length > maxLength)
            {
                builder.AppendLine(Strings.Report_Truncated);
                return;
            }

            builder.AppendLine(line);
        }
    }

    private static void AddSection(List<string> lines, string title, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (list.Count == 0)
        {
            return;
        }

        lines.Add(title);
        lines.AddRange(list.Select(x => $"• {x}"));
    }

    private static string FormatSeries(SeriesFacts series)
    {
        List<string> parts =
        [
            string.Format(
                CultureInfo.CurrentCulture,
                Strings.Series_Line,
                series.Device,
                series.Name,
                FormatNumber(series.Average),
                FormatNumber(series.Min),
                FormatTime(series.MinAt),
                FormatNumber(series.Max),
                FormatTime(series.MaxAt))
        ];

        if (series.IsUnusual)
        {
            parts.Insert(0, Strings.Series_Unusual);
        }

        // The direction is written out, because a small model gets comparisons of negative numbers wrong.
        if (series.PreviousAverage is { } previous)
        {
            var (now, before) = (FormatNumber(series.Average), FormatNumber(previous));
            var direction = now == before ? Strings.Series_Same : series.Average > previous ? Strings.Series_Higher : Strings.Series_Lower;
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Series_Previous, before, direction));
        }

        // With fewer earlier days than are needed to call a value unusual, the usual value is just the previous 24 hours again.
        if (series.BaselineAverage is { } baseline && series.ZScore is not null)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Series_Baseline, FormatNumber(baseline)));
        }

        if (series.TrendPerDay is { } trend && Math.Abs(trend) >= 0.005)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Series_Trend, (trend > 0 ? "+" : string.Empty) + FormatNumber(trend)));
        }

        if (series.EnergyKwh is { } energy)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Series_Energy, FormatNumber(energy)));
        }

        if (series.Coverage < 0.9)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Series_Coverage, Math.Round(series.Coverage * 100)));
        }

        parts.AddRange(series.Deviations.Select(x => string.Format(
            CultureInfo.CurrentCulture,
            Strings.Series_Deviation,
            FormatTime(x.Hour),
            FormatNumber(x.Value),
            FormatNumber(x.Expected))));

        if (series.Forecast is { } forecast)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                Strings.Series_Forecast,
                FormatNumber(forecast.Average),
                FormatNumber(forecast.Min),
                FormatNumber(forecast.Max)));
        }

        return string.Join("; ", parts);
    }

    private static string FormatEvent(EventFacts events)
    {
        List<string> parts = [string.Format(CultureInfo.CurrentCulture, Strings.Event_Line, events.Device, events.Name, events.Count)];
        if (events.IsUnusual)
        {
            parts.Insert(0, Strings.Series_Unusual);
        }

        if (events.BaselinePerDay is { } baseline)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Event_Baseline, FormatNumber(baseline)));
        }

        if (events.PeakHour is { } hour)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Event_Peak, hour.ToString("00", CultureInfo.InvariantCulture)));
        }

        if (events.Values.Count > 0)
        {
            parts.Add(string.Join(", ", events.Values.Select(x => $"{x.Property}={x.Value} ×{x.Count}")));
        }

        return string.Join("; ", parts);
    }

    /// <summary>
    /// A value held for less than a minute, e.g. a reconnect, would read as "0 min"; a state left with one value only flickered, so it is left out.
    /// </summary>
    private static string? FormatState(StateFacts state)
    {
        var durations = state.Durations.Where(x => x.Duration >= TimeSpan.FromSeconds(30)).ToList();
        return durations.Count < 2
            ? null
            : string.Format(
                CultureInfo.CurrentCulture,
                Strings.State_Line,
                state.Device,
                state.Name,
                state.Changes,
                string.Join(", ", durations.Select(x => $"{x.Value} {FormatDuration(x.Duration)}")));
    }

    private static string FormatPresence(PresenceFacts presence)
    {
        if (presence.Offline >= TimeSpan.FromHours(23) && presence.Outages == 0)
        {
            return string.Format(CultureInfo.CurrentCulture, Strings.Presence_AllDay, presence.Device);
        }

        // A device that was already offline when the module first saw it had no outage it watched.
        var line = presence.Outages > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Presence_Line, presence.Device, FormatDuration(presence.Offline), presence.Outages)
            : string.Format(CultureInfo.CurrentCulture, Strings.Presence_Offline, presence.Device, FormatDuration(presence.Offline));
        return presence.OfflineAtEnd ? $"{line}; {Strings.Presence_StillOffline}" : line;
    }

    private static string FormatTime(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
