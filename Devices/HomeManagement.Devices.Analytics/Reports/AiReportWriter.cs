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

    public async Task<AiAnalysis> WriteAsync(DateOnly date, IReadOnlyList<string> facts, CancellationToken token)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return new AiAnalysis(null, null);
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System, BuildInstructions(date, settings.HomeDescription)),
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

    internal static string BuildInstructions(DateOnly date, string? homeDescription)
    {
        var next = ReportFormatter.FormatDate(date.AddDays(1));
        var instructions = $"""
            You are the analyst of a smart home. The user message lists facts about {ReportFormatter.FormatDate(date)}, computed from the history of the home's sensors and devices.
            Lines marked with ⚠ are unusual compared with the earlier days. "Forecast" values are the expected values for {next}.
            Write a short report for the owner in {Strings.Prompt_Language}, as plain text for a Telegram message:
            1. The day in two or three sentences: the main readings, e.g. temperatures, energy and events.
            2. What was unusual, and a possible reason. Skip this part when nothing was unusual.
            3. What to expect on {next}, with numbers from the forecasts.
            4. One to three practical recommendations, only when the facts support them.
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
