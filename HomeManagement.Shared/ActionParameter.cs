using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Serialization;

namespace HomeManagement.Shared;

/// <summary>
/// The value a <see cref="CommandType.Post"/> action takes, so one action replaces a button per value.
/// The value travels as text: the device and the hub both check it with <see cref="TryNormalize"/>.
/// The hierarchy is closed, so a switch over the kinds needs no default branch.
/// In JSON the "kind" property says which one it is, e.g. {"kind":"Number","min":35,"max":70,"step":5,"unit":"%"}.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ToggleParameter), "Toggle")]
[JsonDerivedType(typeof(NumberParameter), "Number")]
[JsonDerivedType(typeof(ChoiceParameter), "Choice")]
public closed record ActionParameter
{
    /// <summary>
    /// Key of the <see cref="CommandType.Get"/> telemetry that reports the current value, e.g. "status", or null when the device does not report it.
    /// </summary>
    public string? StateKey { get; init; }

    /// <summary>
    /// JSON path of the current value in the <see cref="StateKey"/> telemetry, e.g. "$.targetHumidity".
    /// </summary>
    public string? StatePath { get; init; }

    /// <summary>
    /// The normalized values the parameter takes, in order.
    /// </summary>
    public IEnumerable<string> Values() => this switch
    {
        ToggleParameter => [ToggleParameter.Off, ToggleParameter.On],
        NumberParameter number => number.Numbers(),
        ChoiceParameter choice => choice.Options.Select(x => x.Value)
    };

    /// <summary>
    /// Checks a value and brings it to the form the device receives.
    /// </summary>
    /// <param name="value">The value, e.g. picked by a person, read from a workflow or reported by the device.</param>
    /// <param name="normalized">The value to send.</param>
    /// <param name="error">Why the value is not valid.</param>
    public bool TryNormalize(string? value, [NotNullWhen(true)] out string? normalized, [NotNullWhen(false)] out string? error)
    {
        normalized = null;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            error = "A value is required.";
            return false;
        }

        error = this switch
        {
            ToggleParameter => ToggleParameter.TryNormalize(text, out normalized),
            NumberParameter number => number.TryNormalize(text, out normalized),
            ChoiceParameter choice => choice.TryNormalize(text, out normalized)
        };
        return error is null;
    }

    /// <summary>
    /// A valid value as people read it: on and off in the current language, the number with its unit, or the option label.
    /// </summary>
    public string FormatValue(string value) => this switch
    {
        ToggleParameter => value switch
        {
            ToggleParameter.On => Resources.SharedStrings.ParameterOn,
            ToggleParameter.Off => Resources.SharedStrings.ParameterOff,
            _ => value
        },
        NumberParameter number => number.Format(value),
        ChoiceParameter choice => choice.Options.FirstOrDefault(x => x.Value == value)?.Label ?? value
    };
}

/// <summary>
/// On or off, e.g. the power of a dehumidifier. The value is <see cref="On"/> or <see cref="Off"/>.
/// </summary>
public sealed record ToggleParameter : ActionParameter
{
    public const string On = "on";

    public const string Off = "off";

    /// <returns>Why the value is not valid, or null.</returns>
    internal static string? TryNormalize(string text, out string? normalized)
    {
        normalized = text.ToLowerInvariant() switch
        {
            On or "true" or "1" => On,
            Off or "false" or "0" => Off,
            _ => null
        };
        return normalized is null ? $"'{text}' is not on or off." : null;
    }
}

/// <summary>
/// A number from <see cref="Min"/> to <see cref="Max"/> in steps of <see cref="Step"/>, e.g. a target humidity.
/// </summary>
/// <param name="Unit">Shown after the value, e.g. "%".</param>
public sealed record NumberParameter(decimal Min, decimal Max, decimal Step, string? Unit = null) : ActionParameter
{
    /// <summary>
    /// The values from <see cref="Min"/> to <see cref="Max"/>, normalized.
    /// </summary>
    public IEnumerable<string> Numbers()
    {
        if (Step <= 0)
        {
            yield break;
        }

        for (var value = Min; value <= Max; value += Step)
        {
            yield return Normalize(value);
        }
    }

    public string Format(string value)
        => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? $"{number.ToString("0.##", CultureInfo.CurrentCulture)}{Unit}"
            : value;

    /// <returns>Why the value is not valid, or null.</returns>
    internal string? TryNormalize(string text, out string? normalized)
    {
        normalized = null;
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            return $"'{text}' is not a number.";
        }

        if (number < Min || number > Max)
        {
            return $"{Normalize(number)} is not from {Normalize(Min)} to {Normalize(Max)}.";
        }

        if (Step > 0 && (number - Min) % Step != 0)
        {
            return $"{Normalize(number)} is not a multiple of {Normalize(Step)} from {Normalize(Min)}.";
        }

        normalized = Normalize(number);
        return null;
    }

    private static string Normalize(decimal number) => number.ToString("0.############", CultureInfo.InvariantCulture);
}

/// <summary>
/// One of <see cref="Options"/>, e.g. a mode.
/// </summary>
public sealed record ChoiceParameter(IReadOnlyList<ActionOption> Options) : ActionParameter
{
    // A record compares a list by reference, so two parameters read from the same twin would differ.
    public bool Equals(ChoiceParameter? other)
        => other is not null && base.Equals(other) && Options.SequenceEqual(other.Options);

    public override int GetHashCode()
        => Options.Aggregate(base.GetHashCode(), HashCode.Combine);

    /// <returns>Why the value is not valid, or null.</returns>
    internal string? TryNormalize(string text, out string? normalized)
    {
        normalized = Options.FirstOrDefault(x => string.Equals(x.Value, text, StringComparison.OrdinalIgnoreCase))?.Value;
        return normalized is null ? $"'{text}' is not one of {string.Join(", ", Options.Select(x => x.Value))}." : null;
    }
}

/// <summary>
/// One value of a <see cref="ChoiceParameter"/>.
/// </summary>
/// <param name="Value">What the device receives and reports, e.g. "laundry".</param>
/// <param name="Label">Shown to people, e.g. "Laundry".</param>
public sealed record ActionOption(string Value, string Label);
