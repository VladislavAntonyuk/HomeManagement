using System.Globalization;
using HomeManagement.Devices.Analytics.Analysis;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// The report the language model wrote, or why there is none.
/// </summary>
public sealed record AiAnalysis(string? Text, string? Error);

/// <summary>
/// Gives the local language model the facts of a day, see <see cref="FactsText"/>; its answer is the whole report, as it is.
/// It runs offline, e.g. on the NPU of the board.
/// </summary>
public sealed class AiReportWriter(IChatClient chatClient, IOptions<LlmOptions> options, ILogger<AiReportWriter> logger)
{
    private const int MaxErrorLength = 200;

    /// <param name="from">Local start of the reported 24 hours.</param>
    /// <param name="to">Local end of the reported 24 hours.</param>
    public async Task<AiAnalysis> WriteAsync(DateTime from, DateTime to, KeyFacts facts, CancellationToken token)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return new AiAnalysis(null, "the model is off");
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System, BuildInstructions(from, to, facts, settings.HomeDescription)),
            new(ChatRole.User, $"{string.Join("\n", facts.Lines.Select(x => $"• {x}"))}\n\n{settings.PromptSuffix}".TrimEnd())
        ];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, settings.TimeoutMinutes)));
        try
        {
            var started = TimeProvider.System.GetTimestamp();
            var response = await chatClient.GetResponseAsync(
                messages,
                new ChatOptions
                {
                    Temperature = settings.Temperature,
                    TopK = settings.TopK,
                    TopP = settings.TopP,
                    PresencePenalty = settings.PresencePenalty,
                    FrequencyPenalty = settings.FrequencyPenalty,
                    MaxOutputTokens = settings.MaxOutputTokens
                },
                timeout.Token);

            // The answer is the report as the model wrote it.
            var text = response.Text;
            logger.LogInformation(
                "The model wrote {Length} characters in {Elapsed}. Tokens: {InputTokens} in, {OutputTokens} out.",
                text.Length,
                TimeProvider.System.GetElapsedTime(started),
                response.Usage?.InputTokenCount,
                response.Usage?.OutputTokenCount);

            return string.IsNullOrWhiteSpace(text) ? new AiAnalysis(null, "empty answer") : new AiAnalysis(text, null);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            logger.LogWarning("The model did not answer within {Minutes} minutes.", settings.TimeoutMinutes);
            return new AiAnalysis(null, $"no answer within {settings.TimeoutMinutes} min");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The model at {Endpoint} failed.", settings.Endpoint);
            var message = e.Message.ReplaceLineEndings(" ");
            return new AiAnalysis(null, message.Length > MaxErrorLength ? $"{message[..MaxErrorLength]}…" : message);
        }
    }

    internal static string BuildInstructions(DateTime from, DateTime to, KeyFacts facts, string? homeDescription)
    {
        // Only what the facts have: a small model asked for something that is not there, e.g. what is unusual on a usual day, makes it up.
        string?[] topics =
        [
            facts.HasUnusual ? "What is unusual (the lines marked unusual), in your own words with its numbers." : null,
            facts.HasTemperature ? "The lowest and highest temperature of each place, and the forecast if there is one." : null,
            facts.HasEnergy ? "The energy in kWh." : null,
            facts.HasOffline ? "The offline devices, by name, in one sentence." : null
        ];
        var cover = string.Join("\n", topics.OfType<string>().Select((x, i) => $"{i + 1}. {x}"));
        if (cover.Length == 0)
        {
            cover = "What happened, the most important first.";
        }

        var culture = CultureInfo.CurrentUICulture;
        var language = (culture.IsNeutralCulture || culture.Parent == CultureInfo.InvariantCulture ? culture : culture.Parent).EnglishName;
        // The month as a word: a small model read 05.12 as the time 05:12.
        var period = $"{from.ToString("d MMMM HH:mm", CultureInfo.InvariantCulture)} to {to.ToString("d MMMM HH:mm", CultureInfo.InvariantCulture)}";

        // Short, concrete rules: a model of about a billion parameters follows them better than explanations,
        // and it invents comparisons, trends and causes unless it is told plainly not to.
        var instructions = $"""
            You write a short daily report of a smart home for its owner, in {language}.
            The user message lists facts about the 24 hours from {period}, one per line, as "device › reading: values".
            The device name says where a reading is from, e.g. Outdoor or Indoor.

            Write one paragraph of 3 to 5 short sentences of plain text. No headings, lists, Markdown, greeting or closing line.
            Cover, in this order:
            {cover}

            Rules:
            - Copy every number exactly as written, with the unit written next to it, from the line of the device you name.
            - Never calculate or compare numbers yourself. Say "higher" or "lower" only where a line says so.
            - Never guess reasons, give advice or add anything that is not in the facts.
            """;

        return string.IsNullOrWhiteSpace(homeDescription) ? instructions : $"{instructions}\nAbout the home: {homeDescription.Trim()}";
    }
}
