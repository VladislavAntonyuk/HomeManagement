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
            new SeriesFacts("Power Detector", "voltage", "V", false, 228, 187, At(18, 40), 246, At(3, 15), 1, 229, 229, 0.5, null, null, []),
            new SeriesFacts("Bluetti", "acInputPower", "W", false, 0, 0, At(8, 0), 3, At(9, 0), 1, 0, 0, 0, null, 0, []),
            new SeriesFacts("LiveCamera", "Get Motion", "", true, 0.05, 0, At(8, 0), 1, At(8, 0), 1, 0.04, 0.04, 0.3, null, null, [])
        ],
        [new StateFacts("Bluetti", "charging", 38, [new StateDuration("false", TimeSpan.FromMinutes(1089)), new StateDuration("true", TimeSpan.FromMinutes(351))])],
        [
            new EventFacts("Frigate", "Detection", 28, 0, 14, [new EventValueCount("label", "person", 28)]),
            new EventFacts("Doorbell", "Ring", 2, 2, 9, [])
        ],
        [new PresenceFacts("Fridge", TimeSpan.FromHours(24), 0, true), new PresenceFacts("Boiler", TimeSpan.FromHours(24), 0, true), new PresenceFacts("Dehumidifier", TimeSpan.FromMinutes(190), 2, true), new PresenceFacts("Lamp", TimeSpan.FromMinutes(20), 1, false)]);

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
                "Outdoor › temperature: lowest -6.93 °C at 08:05 on 3 December, then highest -2.1 °C at 14:25 on 3 December, average -3.41 °C; forecast for the next 24 h: from -3.32 °C to 2.6 °C, average -0.28 °C",
                "Power Detector › voltage: lowest 187 V at 18:40 on 3 December, then highest 246 V at 03:15 on 4 December, average 228 V",
                "Bluetti › DC input power: energy 0.85 kWh; highest 370 W at 09:55 on 3 December, then lowest 0 W at 15:25 on 3 December, average 47.7 W; data for 50% of the 24 h",
                "Dehumidifier was offline for 3 h 10 min in 2 outages and online the rest of the time.",
                "Fridge and Boiler were offline the whole time."
            ],
            keyFacts.Lines);
        Assert.True(keyFacts is { HasUnusual: true, HasTemperature: true, HasOffline: true });
        Assert.Equal(["Power Detector"], keyFacts.VoltageDevices);
        Assert.Equal(["Bluetti DC input power"], keyFacts.EnergyReadings);
    }

    [Theory]
    [InlineData("dcInputPower", "DC input power")]
    [InlineData("solar1.power", "solar1 power")]
    [InlineData("temperature", "temperature")]
    [InlineData("co_percent", "co percent")]
    [InlineData("Get Motion", "Get Motion")]
    [InlineData("garden State › clipEvent", "garden State › clip event")]
    public void ReadableName_IsInWords(string name, string expected) => Assert.Equal(expected, FactsText.ReadableName(name));

    [Fact]
    public void All_HasEveryFact()
        => Assert.Equal(
            [
                "Outdoor › temperature: lowest -6.93 °C at 08:05 on 3 December, then highest -2.1 °C at 14:25 on 3 December, average -3.41 °C; forecast for the next 24 h: from -3.32 °C to 2.6 °C, average -0.28 °C",
                "Outdoor › humidity: lowest 80.3% at 14:00 on 3 December, then highest 98.8% at 06:35 on 4 December, average 91.5%",
                "Bluetti › DC input power: energy 0.85 kWh; highest 370 W at 09:55 on 3 December, then lowest 0 W at 15:25 on 3 December, average 47.7 W; data for 50% of the 24 h",
                "Power Detector › voltage: lowest 187 V at 18:40 on 3 December, then highest 246 V at 03:15 on 4 December, average 228 V",
                "Bluetti › AC input power: energy 0 kWh; lowest 0 W at 08:00 on 3 December, then highest 3 W at 09:00 on 3 December, average 0 W",
                "LiveCamera › Get Motion: active 5% of the time",
                "⚠ unusual; Frigate › Detection: 28 times; usually 0 a day; most at 14:00; label=person ×28",
                "Doorbell › Ring: 2 times; usually 2 a day; most at 09:00",
                "Dehumidifier was offline for 3 h 10 min in 2 outages and online the rest of the time.",
                "Lamp was offline for 20 min in 1 outage and online the rest of the time.",
                "Fridge and Boiler were offline the whole time.",
                "Bluetti › charging: 38 changes; false 18 h 9 min, true 5 h 51 min"
            ],
            FactsText.All(Facts));

    [Fact]
    public async Task WriteAsync_GivesTheLines_AndReturnsTheAnswerAsItIs()
    {
        const string answer = "  **28** people in the garden.\n- Fridge offline.  ";
        var client = new RecordingClient(answer);

        var analysis = await Writer(client).WriteAsync(From, To, new KeyFacts(["a", "b"], false, true, [], [], false), CancellationToken.None);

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
    public async Task WriteAsync_AnswerRepeatsUntilTheLimit_IsNotAReport()
    {
        var client = new RecordingClient(Loop, Loop);

        var analysis = await Writer(client).WriteAsync(From, To, FactsText.Key(Facts), CancellationToken.None);

        Assert.Null(analysis.Text);
        Assert.Contains("did not end", analysis.Error);
    }

    [Fact]
    public async Task WriteAsync_AnswerRepeatsUntilTheLimit_AsksOnceMoreWithAHigherFrequencyPenalty()
    {
        var client = new RecordingClient(Loop, Answer("The report."));
        var options = new LlmOptions();

        var analysis = await Writer(client, options).WriteAsync(From, To, FactsText.Key(Facts), CancellationToken.None);

        Assert.Equal(new AiAnalysis("The report.", null), analysis);
        Assert.Equal([options.FrequencyPenalty, options.RetryFrequencyPenalty], client.Options.Select(x => x.FrequencyPenalty!.Value));
    }

    [Fact]
    public void Key_Deviations_TellThePeakAndTheDrop()
    {
        var series = Facts.Series.Single(x => x.Name == "voltage") with
        {
            Deviations = [new Deviation(new TimeOnly(3, 15), 246, 232, true), new Deviation(new TimeOnly(18, 40), 187, 225, false)]
        };

        var line = FactsText.Key(Facts with { Series = [series] }).Lines[0];

        Assert.StartsWith("⚠ unusual; Power Detector › voltage: lowest 187 V", line);
        Assert.Contains("lower than the previous 24 h (229 V)", line);
        Assert.EndsWith("at 03:15 a peak of 246 V, usually up to 232 V at that hour; at 18:40 a drop to 187 V, usually down to 225 V at that hour", line);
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
        var instructions = AiReportWriter.BuildInstructions(From, To, new KeyFacts(["a"], false, true, [], [], true), null);

        Assert.Contains("1. The lowest and highest temperature", instructions);
        Assert.Contains("2. The offline devices: copy the lines", instructions);
        Assert.DoesNotContain("unusual", instructions);
        Assert.DoesNotContain("kWh", instructions);
        Assert.DoesNotContain("voltage", instructions);
    }

    [Fact]
    public void BuildInstructions_NamesTheDevicesWithVoltageAndEnergy()
    {
        var instructions = AiReportWriter.BuildInstructions(From, To, FactsText.Key(Facts), null);

        Assert.Contains("3. The lowest and highest voltage of Power Detector, with their times.", instructions);
        Assert.Contains("4. The energy in kWh and the highest power of each of these, by this name: Bluetti DC input power.", instructions);
        // Names of offline devices here made the model mix them up.
        Assert.DoesNotContain("Fridge", instructions);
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

    // What Qwen3.5-0.8B did on 22 December 2026: two sentences over and over until the token limit cut the last one.
    private static ChatResponse Loop => new(new ChatMessage(
        ChatRole.Assistant,
        string.Concat(Enumerable.Repeat("The outdoor area has no recorded energy usage. The indoor area has no recorded energy usage. ", 40)) + "The indoor area has"))
    {
        FinishReason = ChatFinishReason.Length
    };

    private static ChatResponse Answer(string text) => new(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = ChatFinishReason.Stop };

    private static AiReportWriter Writer(IChatClient client, LlmOptions? options = null)
        => new(client, Options.Create(options ?? new LlmOptions()), NullLogger<AiReportWriter>.Instance);

    private sealed class RecordingClient(params ChatResponse[] answers) : IChatClient
    {
        public RecordingClient(string answer) : this(Answer(answer))
        {
        }

        public List<ChatOptions> Options { get; } = [];

        public List<ChatMessage> Messages { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Messages.AddRange(messages);
            Options.Add(options!);
            return Task.FromResult(answers[Options.Count - 1]);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
