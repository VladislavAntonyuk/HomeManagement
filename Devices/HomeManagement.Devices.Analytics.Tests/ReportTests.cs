using System.Globalization;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Reports;

namespace HomeManagement.Devices.Analytics.Tests;

public sealed class ReportTests : IDisposable
{
    private static readonly DateTime From = new(2026, 11, 30, 8, 0, 0);
    private static readonly DateTime To = new(2026, 12, 1, 8, 0, 0);

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    public ReportTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("uk-UA");
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }

    [Fact]
    public void FormatFacts_Ukrainian_WritesReadableLines()
    {
        var facts = new DailyFacts(
            From,
            To,
            7,
            [
                new SeriesFacts(
                    "Outdoor", "temperature", -3.456, -6.1, new TimeOnly(5, 10), 1.2, new TimeOnly(14, 5), 1, -1, -0.5, -3, -0.4,
                    new SeriesForecast(-3.6, -6.5, 0.8), null, [new Deviation(new TimeOnly(14, 0), 1.2, -2)])
            ],
            [],
            [new EventFacts("Frigate", "Detection", 3, 1.5, 21, [new EventValueCount("label", "person", 2)])],
            [new PresenceFacts("Fridge", TimeSpan.FromMinutes(125), 2, false)]);

        var lines = ReportFormatter.FormatFacts(facts);

        Assert.Equal(
            [
                "Показники:",
                "• ⚠ незвично; Outdoor › temperature: сер. -3,46, мін -6,1 о 05:10, макс 1,2 о 14:05; попередні 24 год -1; зазвичай -0,5; тренд -0,4/день; о 14:00 1,2 замість ~-2; прогноз на наступні 24 год: -3,6 (-6,5…0,8)",
                "Події:",
                "• Frigate › Detection: 3; зазвичай 1,5/день; найбільше о 21:00; label=person ×2",
                "Пристрої офлайн:",
                "• Fridge: офлайн 2 год 5 хв, відключень 2"
            ],
            lines);
    }

    [Fact]
    public void FormatMessage_LongData_FitsTelegram()
    {
        var facts = Enumerable.Range(0, 200).Select(x => $"• line {x} {new string('x', 80)}").ToList();

        var message = ReportFormatter.FormatMessage(From, To, "Аналіз.", null, facts);

        Assert.True(message.Length <= ReportFormatter.MaxMessageLength);
        Assert.StartsWith("📊 Звіт по дому, 30.11 08:00 – 01.12 08:00", message);
        Assert.EndsWith("…та інше", message);
    }

    [Fact]
    public void FormatMessage_WithoutAnalysis_SaysWhy()
    {
        var message = ReportFormatter.FormatMessage(From, To, null, "connection refused", ["• a"]);

        Assert.Contains("Аналіз ШІ недоступний: connection refused", message);
    }

    [Theory]
    [InlineData("<think>\nreasoning\n</think>\n\n**День** був теплим.", "День був теплим.")]
    [InlineData("## Підсумок\nТепло.", "Підсумок\nТепло.")]
    [InlineData("Тепло.<think>cut by the limit", "Тепло.")]
    public void Clean_RemovesReasoningAndMarkdown(string answer, string expected)
        => Assert.Equal(expected, AiReportWriter.Clean(answer));
}
