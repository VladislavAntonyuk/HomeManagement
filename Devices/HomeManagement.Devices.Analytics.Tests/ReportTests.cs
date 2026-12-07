using System.Globalization;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Reports;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Tests;

public sealed class ReportTests : IDisposable
{
    private static readonly DateTime From = new(2026, 12, 3, 8, 0, 0);
    private static readonly DateTime To = new(2026, 12, 4, 8, 0, 0);

    private static readonly DailyFacts Facts = new(
        From,
        To,
        7,
        [
            new SeriesFacts("Outdoor", "temperature", "°C", false, -3.41, -6.93, At(8, 5), -2.1, At(14, 25), 1, -6.17, -7.69, 0.5, new SeriesForecast(-0.28, -3.32, 2.6), null, []),
            new SeriesFacts("Outdoor", "humidity", "%", false, 91.5, 80.3, At(14, 0), 98.8, At(6, 35), 1, 89.7, 90, 0.5, null, null, []),
            new SeriesFacts("Bluetti", "dcInputPower", "W", false, 47.7, 0, At(15, 25), 370, At(9, 55), 0.5, 175, 90, -0.5, null, 0.85, []),
            new SeriesFacts("LiveCamera", "Get Motion", "", true, 0.05, 0, At(8, 0), 1, At(8, 0), 1, 0.04, 0.04, 0.3, null, null, [])
        ],
        [new StateFacts("Bluetti", "charging", 38, [new StateDuration("false", TimeSpan.FromMinutes(1089)), new StateDuration("true", TimeSpan.FromMinutes(351))])],
        [
            new EventFacts("Frigate", "Detection", 28, 0, 14, [new EventValueCount("label", "person", 28)]),
            new EventFacts("Doorbell", "Ring", 2, 2, 9, [])
        ],
        [new PresenceFacts("Fridge", TimeSpan.FromHours(24), 0, true), new PresenceFacts("Lamp", TimeSpan.FromMinutes(20), 1, false)]);

    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    /// <summary>
    /// A local time within the 24 hours from 08:00 on 3 December: one before 08:00 is on 4 December.
    /// </summary>
    private static DateTime At(int hour, int minute) => From.Date.AddDays(hour < From.Hour ? 1 : 0).AddHours(hour).AddMinutes(minute);

    public ReportTests()
    {
        // The facts are in English whatever the language of the report.
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("uk-UA");
    }

    public void Dispose() => CultureInfo.CurrentUICulture = _uiCulture;

    [Fact]
    public void Key_HasOnlyWhatTheReportTells_InItsOrder_WithUnits()
    {
        var keyFacts = FactsText.Key(Facts);

        Assert.Equal(
            [
                "⚠ unusual; Frigate › Detection: 28 times; usually 0 a day; most at 14:00; label=person ×28",
                "Outdoor › temperature: lowest -6.93 °C at 08:05 on 3 December, then highest -2.1 °C at 14:25 on 3 December, average -3.41 °C; higher than the previous 24 h (-6.17 °C); forecast for the next 24 h: from -3.32 °C to 2.6 °C, average -0.28 °C",
                "Bluetti › dcInputPower: highest 370 W at 09:55 on 3 December, then lowest 0 W at 15:25 on 3 December, average 47.7 W; lower than the previous 24 h (175 W); energy 0.85 kWh; data for 50% of the 24 h",
                "Fridge: offline the whole time"
            ],
            keyFacts.Lines);
        Assert.True(keyFacts is { HasUnusual: true, HasTemperature: true, HasEnergy: true, HasOffline: true });
    }

    [Fact]
    public void All_HasEveryFact()
        => Assert.Equal(
            [
                "Outdoor › temperature: lowest -6.93 °C at 08:05 on 3 December, then highest -2.1 °C at 14:25 on 3 December, average -3.41 °C; higher than the previous 24 h (-6.17 °C); forecast for the next 24 h: from -3.32 °C to 2.6 °C, average -0.28 °C",
                "Outdoor › humidity: lowest 80.3% at 14:00 on 3 December, then highest 98.8% at 06:35 on 4 December, average 91.5%; higher than the previous 24 h (89.7%)",
                "Bluetti › dcInputPower: highest 370 W at 09:55 on 3 December, then lowest 0 W at 15:25 on 3 December, average 47.7 W; lower than the previous 24 h (175 W); energy 0.85 kWh; data for 50% of the 24 h",
                "LiveCamera › Get Motion: active 5% of the time; higher than the previous 24 h (4%)",
                "⚠ unusual; Frigate › Detection: 28 times; usually 0 a day; most at 14:00; label=person ×28",
                "Doorbell › Ring: 2 times; usually 2 a day; most at 09:00",
                "Fridge: offline the whole time",
                "Lamp: offline 20 min, outages 1",
                "Bluetti › charging: 38 changes; false 18 h 9 min, true 5 h 51 min"
            ],
            FactsText.All(Facts));

    [Fact]
    public async Task WriteAsync_GivesTheLines_AndReturnsTheAnswerAsItIs()
    {
        const string answer = "  **28** people in the garden.\n- Fridge offline.  ";
        var client = new RecordingClient(answer);

        var analysis = await Writer(client).WriteAsync(From, To, new KeyFacts(["a", "b"], false, true, false, false), CancellationToken.None);

        Assert.Equal(new AiAnalysis(answer, null), analysis);
        Assert.Equal("• a\n• b", client.Messages[1].Text);
    }

    [Fact]
    public async Task WriteAsync_EmptyAnswer_IsAnError()
    {
        var analysis = await Writer(new RecordingClient(" ")).WriteAsync(From, To, FactsText.Key(Facts), CancellationToken.None);

        Assert.Equal(new AiAnalysis(null, "empty answer"), analysis);
    }

    [Fact]
    public async Task WriteAsync_ModelOff_DoesNotAskIt()
    {
        var client = new RecordingClient("text");

        var analysis = await Writer(client, new LlmOptions { Enabled = false }).WriteAsync(From, To, FactsText.Key(Facts), CancellationToken.None);

        Assert.Null(analysis.Text);
        Assert.Empty(client.Messages);
    }

    [Fact]
    public void BuildInstructions_AsksOnlyForWhatTheFactsHave()
    {
        var instructions = AiReportWriter.BuildInstructions(From, To, new KeyFacts(["a"], false, true, false, true), null);

        Assert.Contains("1. The lowest and highest temperature", instructions);
        Assert.Contains("2. The offline devices", instructions);
        Assert.DoesNotContain("unusual", instructions);
        Assert.DoesNotContain("kWh", instructions);
    }

    [Theory]
    [InlineData("en-US", "English")]
    [InlineData("uk-UA", "Ukrainian")]
    [InlineData("uk", "Ukrainian")]
    public void BuildInstructions_HasTheLanguageAndThePeriod(string culture, string language)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

        var instructions = AiReportWriter.BuildInstructions(From, To, FactsText.Key(Facts), null);

        Assert.Contains($"in {language}.", instructions);
        Assert.Contains("from 3 December 08:00 to 4 December 08:00", instructions);
    }

    private static AiReportWriter Writer(IChatClient client, LlmOptions? options = null)
        => new(client, Options.Create(options ?? new LlmOptions()), NullLogger<AiReportWriter>.Instance);

    private sealed class RecordingClient(string answer) : IChatClient
    {
        public List<ChatMessage> Messages { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Messages.AddRange(messages);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
