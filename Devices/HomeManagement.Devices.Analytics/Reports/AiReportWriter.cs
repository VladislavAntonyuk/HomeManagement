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
        var instructions = $"""
            You are the analyst of a smart home. The user message lists facts about the 24 hours from {ReportFormatter.FormatTime(from)} to {ReportFormatter.FormatTime(to)},
            computed from the history of the home's sensors and devices and compared with the same 24 hours of the earlier days.
            Lines marked with ⚠ are unusual compared with the earlier days. "Forecast" values are the expected values for the next 24 hours.
            Write a short report for the owner in {Strings.Prompt_Language}, as plain text for a Telegram message:
            1. The 24 hours in two or three sentences: the main readings, e.g. temperatures, energy and events.
            2. What was unusual, and a possible reason. Skip this part when nothing was unusual.
            3. What to expect in the next 24 hours, with numbers from the lines that have a forecast. When no line has a forecast, skip this part: there is not enough history yet.
            4. One to three practical recommendations, only when a fact clearly calls for an action, e.g. an unusual reading or a device offline for long. Otherwise skip this part.
            Start right with the summary: the message already has a title with the date, so do not repeat the date or the time.
            Each fact line is "device › reading: values"; keep each value with its own reading and unit (°C for temperature, % for humidity and battery, W for power, V for voltage).
            Mention offline devices only when they were offline for a long time.
            Use only the numbers and devices in the facts; never invent values. Round numbers. Do not use Markdown, tables or headings. At most 1200 characters.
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
        return text.Trim();
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex MarkdownEmphasis();

    [GeneratedRegex(@"^#{1,6}\s*", RegexOptions.Multiline)]
    private static partial Regex MarkdownHeading();
}
