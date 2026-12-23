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
/// Asks the local language model for each part of the report, see <see cref="FactsText.Parts"/>; its answers, one after another, are the whole report, as they are.
/// It runs offline, e.g. on the NPU of the board.
/// </summary>
public sealed class AiReportWriter(IChatClient chatClient, IOptions<LlmOptions> options, ILogger<AiReportWriter> logger)
{
    private const int MaxErrorLength = 200;

    public async Task<AiAnalysis> WriteAsync(IReadOnlyList<ReportPart> parts, CancellationToken token)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return new AiAnalysis(null, "the model is off");
        }

        // For the whole report.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, settings.TimeoutMinutes)));
        try
        {
            List<string> texts = [];
            foreach (var part in parts)
            {
                var analysis = await WritePartAsync(part, settings, timeout.Token);
                // A report without one of its parts would hide what happened, e.g. that a device is offline.
                if (analysis.Text is null)
                {
                    return analysis;
                }

                texts.Add(analysis.Text);
            }

            return new AiAnalysis(string.Join("\n", texts), null);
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

    private async Task<AiAnalysis> WritePartAsync(ReportPart part, LlmOptions settings, CancellationToken token)
    {
        var facts = string.Join("\n", part.Lines);
        List<ChatMessage> messages =
        [
            new(ChatRole.System, BuildInstructions(part, settings.HomeDescription)),
            new(ChatRole.User, $"{facts}\n\n{settings.PromptSuffix}".TrimEnd())
        ];

        // With TopK 1 the same prompt gives the same answer, so the second attempt needs another penalty.
        foreach (var frequencyPenalty in (float[])[settings.FrequencyPenalty, settings.RetryFrequencyPenalty])
        {
            var response = await AskAsync(messages, settings, frequencyPenalty, token);

            // So a bad report can be explained from the journal.
            logger.LogInformation("The facts:\n{Facts}\nThe answer:\n{Text}", facts, response.Text);
            if (response.FinishReason != ChatFinishReason.Length)
            {
                return string.IsNullOrWhiteSpace(response.Text) ? new AiAnalysis(null, "empty answer") : new AiAnalysis(response.Text, null);
            }

            // A part is a sentence or two, far below the limit, so the model was repeating itself.
            logger.LogWarning(
                "The answer did not end within {MaxOutputTokens} tokens with a frequency penalty of {FrequencyPenalty}.",
                settings.MaxOutputTokens,
                frequencyPenalty);
        }

        return new AiAnalysis(null, $"the answer did not end within {settings.MaxOutputTokens} tokens");
    }

    private async Task<ChatResponse> AskAsync(List<ChatMessage> messages, LlmOptions settings, float frequencyPenalty, CancellationToken token)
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
                FrequencyPenalty = frequencyPenalty,
                MaxOutputTokens = settings.MaxOutputTokens
            },
            token);

        logger.LogInformation(
            "The model wrote {Length} characters in {Elapsed}. Tokens: {InputTokens} in, {OutputTokens} out.",
            response.Text.Length,
            TimeProvider.System.GetElapsedTime(started),
            response.Usage?.InputTokenCount,
            response.Usage?.OutputTokenCount);
        return response;
    }

    internal static string BuildInstructions(ReportPart part, string? homeDescription)
    {
        var culture = CultureInfo.CurrentUICulture;
        var language = (culture.IsNeutralCulture || culture.Parent == CultureInfo.InvariantCulture ? culture : culture.Parent).EnglishName;
        var length = part.Lines.Count == 1 ? "1 to 3 short sentences" : "3 to 5 short sentences";

        // Short, concrete rules: a model of about a billion parameters follows them better than explanations,
        // and it invents comparisons, trends and causes unless it is told plainly not to.
        // Nobody is mentioned: told to write to the owner of the home, it wrote that the owner reported the fact.
        var instructions = $"""
            You write about the last 24 hours in a home, in {language}. The user message has the facts.

            Write {length} of plain text. No introduction, headings, lists, Markdown, greeting or closing line.
            Tell: {part.Topic}

            Rules:
            - Copy every number, time and date exactly as written, with its unit.
            - Never calculate or compare numbers yourself. Say "higher" or "lower" only where the fact says so.
            - Say everything once.
            - Never guess reasons, give advice or add anything that is not in the user message.
            """;

        return string.IsNullOrWhiteSpace(homeDescription) ? instructions : $"{instructions}\nAbout the home: {homeDescription.Trim()}";
    }
}
