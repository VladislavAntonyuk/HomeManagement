using System.Globalization;
using System.Text.RegularExpressions;
using HomeManagement.Devices.Analytics.Resources;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports;

/// <summary>
/// The analysis of the language model, or why there is none.
/// </summary>
public sealed record AiAnalysis(string? Text, string? Error);

/// <summary>
/// Asks the local language model to explain the facts of a day and the forecast. It runs offline, e.g. on the NPU of the board.
/// </summary>
public sealed partial class AiReportWriter(IChatClient chatClient, IOptions<LlmOptions> options, ILogger<AiReportWriter> logger)
{
    /// <summary>
    /// Small models have a context of a few thousand tokens, and Cyrillic takes about a token for every two or three characters.
    /// </summary>
    private const int MaxFactsLength = 5000;

    private const int MaxErrorLength = 200;

    /// <param name="from">Local start of the reported 24 hours.</param>
    /// <param name="to">Local end of the reported 24 hours.</param>
    public async Task<AiAnalysis> WriteAsync(DateTime from, DateTime to, IReadOnlyList<string> facts, CancellationToken token)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return new AiAnalysis(null, null);
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System, BuildInstructions(from, to, settings.HomeDescription)),
            new(ChatRole.User, $"{ReportFormatter.Join(facts, MaxFactsLength)}\n\n{settings.PromptSuffix}".TrimEnd())
        ];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, settings.TimeoutMinutes)));
        try
        {
            var started = TimeProvider.System.GetTimestamp();
            var response = await chatClient.GetResponseAsync(
                messages,
                new ChatOptions { Temperature = settings.Temperature, MaxOutputTokens = settings.MaxOutputTokens },
                timeout.Token);

            var text = Clean(response.Text);
            logger.LogInformation(
                "The model wrote {Length} characters in {Elapsed}. Tokens: {InputTokens} in, {OutputTokens} out.",
                text.Length,
                TimeProvider.System.GetElapsedTime(started),
                response.Usage?.InputTokenCount,
                response.Usage?.OutputTokenCount);

            return text.Length == 0 ? new AiAnalysis(null, "empty answer") : new AiAnalysis(text, null);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            logger.LogWarning("The model did not answer within {Minutes} minutes.", settings.TimeoutMinutes);
            return new AiAnalysis(null, $"no answer within {settings.TimeoutMinutes} min");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The model at {Endpoint} failed.", settings.Endpoint);
            // The details are in the log; the report only says what went wrong.
            var message = e.Message.ReplaceLineEndings(" ");
            return new AiAnalysis(null, message.Length > MaxErrorLength ? $"{message[..MaxErrorLength]}…" : message);
        }
    }

    internal static string BuildInstructions(DateTime from, DateTime to, string? homeDescription)
    {
        // Short, concrete rules: a model of under a billion parameters follows them better than explanations,
        // and it invents comparisons, trends and causes unless it is told plainly not to.
        var instructions = $"""
            You summarize one day of a smart home for its owner, in {Strings.Prompt_Language}.
            The user message lists facts about the 24 hours from {ReportFormatter.FormatTime(from)} to {ReportFormatter.FormatTime(to)}, one per line, as "device › reading: values".

            Write 3 to 5 short sentences of plain text, in one paragraph. No headings, no lists, no Markdown, no greeting, no closing line.
            Say only what matters to a person, in this order, and leave out what the facts do not have:
            - the lowest and highest outdoor and indoor temperature;
            - the energy in kWh;
            - every line that starts with ⚠, as it is written;
            - devices that are "offline the whole time" or "still offline";
            - the forecast, only if a line contains the word "forecast".

            Rules:
            - Copy numbers exactly from the facts, with their unit: °C for temperature, % for humidity and battery, kWh for energy.
            - Never calculate, estimate or compare anything yourself. Say "higher" or "lower" only where a line says "now higher" or "now lower".
            - Never guess reasons, never give advice, never mention a month, a trend or the next hour.
            - Do not mention voltage, current, timeRemaining, analog values or devices offline for less than an hour.
            - The message already has a title with the date, so do not repeat the date.
            """;

        return string.IsNullOrWhiteSpace(homeDescription) ? instructions : $"{instructions}\nAbout the home: {homeDescription.Trim()}";
    }

    /// <summary>
    /// Removes the reasoning of a thinking model and the Markdown a model may add anyway.
    /// </summary>
    internal static string Clean(string text)
    {
        text = ThinkBlock().Replace(text, string.Empty);
        // A reasoning block cut by the output limit has no end tag.
        var unclosed = text.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (unclosed >= 0)
        {
            text = text[..unclosed];
        }

        text = MarkdownEmphasis().Replace(text, "$1");
        text = MarkdownHeading().Replace(text, string.Empty);
        text = MarkdownBullet().Replace(text, string.Empty);
        return text.Trim();
    }

    [GeneratedRegex(@"^[ \t]*[*\-•][ \t]+", RegexOptions.Multiline)]
    private static partial Regex MarkdownBullet();

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex MarkdownEmphasis();

    [GeneratedRegex(@"^#{1,6}\s*", RegexOptions.Multiline)]
    private static partial Regex MarkdownHeading();
}
