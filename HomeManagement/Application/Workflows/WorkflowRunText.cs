using System.Text.RegularExpressions;
using HomeManagement.Shared.Api;

namespace HomeManagement.Application.Workflows;

/// <summary>
/// Prepares device answers, notifications and errors for the run history, which must stay small.
/// </summary>
public static partial class WorkflowRunText
{
    public const int MaxLength = 1000;

    public const string RemovedData = "[data]";

    /// <summary>
    /// Removes images and other base64 data, and shortens the text to <see cref="MaxLength"/>.
    /// Long JSON becomes "key: value" lines first, because JSON that is cut in the middle cannot be formatted later.
    /// </summary>
    public static string? Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = Base64Data().Replace(text, RemovedData);
        if (text.Length > MaxLength)
        {
            text = DisplayFormatter.FormatJson(text);
        }

        if (text.Length <= MaxLength)
        {
            return text;
        }

        // Never half of an emoji.
        var length = MaxLength - 1;
        return $"{text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)]}…";
    }

    /// <summary>
    /// A data URI, or a run of base64 characters no word or address is as long as. JSON may escape "+" and "/".
    /// </summary>
    [GeneratedRegex(@"data:[\w/+.-]+;base64,(?:[A-Za-z0-9+/=\s]|\\u002[Bb]|\\/|\\r|\\n)+|(?:[A-Za-z0-9+/=]|\\u002[Bb]|\\/){200,}")]
    private static partial Regex Base64Data();
}
