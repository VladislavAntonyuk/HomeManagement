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
    public void Parts_HaveOneFactEach_InTheOrderOfTheReport_WithUnits()
    {
        Assert.Equal(
            [
                "Frigate Detection was unusual. Frigate Detection happened 28 times, most of them after 14:00. The usual number is 0 a day. The most frequent values were label person (28 times).",
                "The lowest Outdoor temperature was -6.93 °C at 08:05 on 3 December, and the highest was -2.1 °C at 14:25 on 3 December, with an average of -3.41 °C. The forecast for the next 24 hours is from -3.32 °C to 2.6 °C, with an average of -0.28 °C.",
                "The lowest Power Detector voltage was 187 V at 18:40 on 3 December, and the highest was 246 V at 03:15 on 4 December, with an average of 228 V.",
                "The energy of Bluetti DC input power was 0.85 kWh. The highest Bluetti DC input power was 370 W at 09:55 on 3 December, and the lowest was 0 W at 15:25 on 3 December, with an average of 47.7 W. There was data for 50% of the 24 hours.",
                "Dehumidifier was offline for 3 h 10 min in 2 outages and online the rest of the time.",
                "Fridge and Boiler were offline for all 24 hours."
            ],
            FactsText.Parts(Facts).Select(x => Assert.Single(x.Lines)));
    }

    [Fact]
    public void Parts_NameTheDevice_AndAskOnlyForWhatTheFactHas()
        => Assert.Equal(
            [
                "That this is unusual for Frigate, how many times it happened and how many are usual.",
                "the lowest and the highest value with their times, the forecast of Outdoor temperature.",
                "the lowest and the highest value with their times of Power Detector voltage.",
                "the energy in kWh, the lowest and the highest value with their times of Bluetti DC input power.",
                "The same sentence, word for word. Name Dehumidifier.",
                "The same sentence, word for word. Name Fridge and Boiler."
            ],
            FactsText.Parts(Facts).Select(x => x.Topic));

    [Fact]
    public void Parts_OfOneDevice_StayTogether()
    {
        var output = Facts.Series.Single(x => x.Name == "dcInputPower") with
        {
            Name = "acOutputPower",
            Deviations = [new Deviation(new TimeOnly(20, 0), 1753, 18.4, true)]
        };
        var facts = Facts with
        {
            Series = [.. Facts.Series, output],
            Events = [],
            Presence = [.. Facts.Presence, new PresenceFacts("Bluetti", TimeSpan.FromHours(2), 1, false)]
        };

        // The unusual output is first, and the usual input and the outage follow it, before the temperature.
        var lines = FactsText.Parts(facts).Select(x => x.Lines[0]).ToList();
        Assert.StartsWith("Bluetti AC output power was unusual.", lines[0]);
        Assert.StartsWith("The energy of Bluetti DC input power", lines[1]);
        Assert.StartsWith("Bluetti was offline for 2 h", lines[2]);
        Assert.StartsWith("The lowest Outdoor temperature", lines[3]);
        Assert.DoesNotContain(lines.Skip(3), x => x.Contains("Bluetti"));
    }

    [Fact]
    public void Parts_QuietDay_HaveAllTheFactsInOne()
    {
        var quiet = Facts with { Series = [], Events = [], Presence = [] };

        Assert.Equal(FactsText.All(quiet), Assert.Single(FactsText.Parts(quiet)).Lines);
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
                "The lowest Outdoor temperature was -6.93 °C at 08:05 on 3 December, and the highest was -2.1 °C at 14:25 on 3 December, with an average of -3.41 °C. The forecast for the next 24 hours is from -3.32 °C to 2.6 °C, with an average of -0.28 °C.",
                "The lowest Outdoor humidity was 80.3% at 14:00 on 3 December, and the highest was 98.8% at 06:35 on 4 December, with an average of 91.5%.",
                "The energy of Bluetti DC input power was 0.85 kWh. The highest Bluetti DC input power was 370 W at 09:55 on 3 December, and the lowest was 0 W at 15:25 on 3 December, with an average of 47.7 W. There was data for 50% of the 24 hours.",
                "The lowest Power Detector voltage was 187 V at 18:40 on 3 December, and the highest was 246 V at 03:15 on 4 December, with an average of 228 V.",
                "The energy of Bluetti AC input power was 0 kWh. The lowest Bluetti AC input power was 0 W at 08:00 on 3 December, and the highest was 3 W at 09:00 on 3 December, with an average of 0 W.",
                "LiveCamera Get Motion was active 5% of the time.",
                "Frigate Detection was unusual. Frigate Detection happened 28 times, most of them after 14:00. The usual number is 0 a day. The most frequent values were label person (28 times).",
                "Doorbell Ring happened 2 times, most of them after 09:00. The usual number is 2 a day.",
                "Dehumidifier was offline for 3 h 10 min in 2 outages and online the rest of the time.",
                "Lamp was offline for 20 min in 1 outage and online the rest of the time.",
                "Fridge and Boiler were offline for all 24 hours.",
                "Bluetti charging changed 38 times: false for 18 h 9 min, true for 5 h 51 min."
            ],
            FactsText.All(Facts));

    [Fact]
    public async Task WriteAsync_ReturnsTheAnswersAsTheyAre_InOrder()
    {
        const string first = "  **28** people in the garden.\n- Fridge offline.  ";
        var client = new RecordingClient(Answer(first), Answer("Second."));

        var analysis = await Writer(client).WriteAsync([new ReportPart("one", ["a", "b"]), new ReportPart("two", ["c"])], CancellationToken.None);

        Assert.Equal(new AiAnalysis($"{first}\nSecond.", null), analysis);
        Assert.Equal(["a\nb", "c"], client.Messages.Where(x => x.Role == ChatRole.User).Select(x => x.Text));
    }

    [Fact]
    public async Task WriteAsync_OnePartFails_IsNotAReport()
    {
        var analysis = await Writer(new RecordingClient(Answer("First."), Answer(" "))).WriteAsync(FactsText.Parts(Facts), CancellationToken.None);

        Assert.Equal(new AiAnalysis(null, "empty answer"), analysis);
    }

    // On 23 December 2026 the model left out the outdoor temperature and called a lamp that was away for some hours offline like the others.
    [Fact]
    public async Task WriteAsync_AsksAboutOneFactAtATime_SoTheModelCannotMixThem()
    {
        var client = new RecordingClient("text");

        await Writer(client).WriteAsync(FactsText.Parts(Facts), CancellationToken.None);

        var requests = client.Messages.Chunk(2).Select(x => $"{x[0].Text}\n{x[1].Text}").ToList();
        Assert.All(requests, x => Assert.Single(new[] { "Outdoor", "Power Detector", "Bluetti", "Frigate", "Dehumidifier", "Fridge" }, x.Contains));
        Assert.Equal(6, requests.Count);
    }

    [Fact]
    public async Task WriteAsync_EmptyAnswer_IsAnError()
    {
        var analysis = await Writer(new RecordingClient(" ")).WriteAsync(FactsText.Parts(Facts), CancellationToken.None);

        Assert.Equal(new AiAnalysis(null, "empty answer"), analysis);
    }

    [Fact]
    public async Task WriteAsync_AnswerRepeatsUntilTheLimit_IsNotAReport()
    {
        var client = new RecordingClient(Loop, Loop);

        var analysis = await Writer(client).WriteAsync(FactsText.Parts(Facts), CancellationToken.None);

        Assert.Null(analysis.Text);
        Assert.Contains("did not end", analysis.Error);
    }

    [Fact]
    public async Task WriteAsync_AnswerRepeatsUntilTheLimit_AsksOnceMoreWithAHigherFrequencyPenalty()
    {
        var client = new RecordingClient(Loop, Answer("The report."));
        var options = new LlmOptions();

        var analysis = await Writer(client, options).WriteAsync([new ReportPart("one", ["a"])], CancellationToken.None);

        Assert.Equal(new AiAnalysis("The report.", null), analysis);
        Assert.Equal([options.FrequencyPenalty, options.RetryFrequencyPenalty], client.Options.Select(x => x.FrequencyPenalty!.Value));
    }

    [Fact]
    public void Parts_Deviations_TellThePeakAndTheDrop()
    {
        var series = Facts.Series.Single(x => x.Name == "voltage") with
        {
            Deviations = [new Deviation(new TimeOnly(3, 15), 246, 232, true), new Deviation(new TimeOnly(18, 40), 187, 225, false)]
        };

        var line = FactsText.Parts(Facts with { Series = [series] })[0].Lines[0];

        Assert.StartsWith("Power Detector voltage was unusual. The lowest Power Detector voltage was 187 V", line);
        Assert.Contains("The average was lower than in the previous 24 hours, 229 V.", line);
        Assert.EndsWith("At 03:15 there was a peak of 246 V, while the usual highest at that hour is 232 V. At 18:40 there was a drop to 187 V, while the usual lowest at that hour is 225 V.", line);
    }

    [Fact]
    public async Task WriteAsync_ModelOff_DoesNotAskIt()
    {
        var client = new RecordingClient("text");

        var analysis = await Writer(client, new LlmOptions { Enabled = false }).WriteAsync(FactsText.Parts(Facts), CancellationToken.None);

        Assert.Null(analysis.Text);
        Assert.Empty(client.Messages);
    }

    [Theory]
    [InlineData("en-US", "English")]
    [InlineData("uk-UA", "Ukrainian")]
    [InlineData("uk", "Ukrainian")]
    public void BuildInstructions_HasTheLanguageAndTheTopic(string culture, string language)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

        var instructions = AiReportWriter.BuildInstructions(new ReportPart("the topic", ["a"]), null);

        Assert.Contains($"in {language}.", instructions);
        Assert.Contains("Tell: the topic", instructions);
        // Told to write to the owner, the model wrote "The owner of the smart home reported that".
        Assert.DoesNotContain("owner", instructions);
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
            return Task.FromResult(answers[Math.Min(Options.Count, answers.Length) - 1]);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
