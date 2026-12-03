using System.Globalization;

namespace ThixCleaner.Core.Machines;

/// <summary>The type of a value of the macOS preferences (<c>defaults</c>) that a tweak reads and writes.</summary>
public enum PreferenceKind
{
    Bool,
    Integer,
    Real,
    String,
}

/// <summary>
/// A value of the macOS preferences with its exact type – JSON-friendly, so a run's journal keeps what was there before (type and value) and the
/// way back writes exactly that again: a flag for Bool, a number for Integer, a real number for Real, a text for String. A key that holds
/// another type (an array, a dictionary, a date, data) has no <see cref="PreferenceValue"/>: a tweak never changes it.
/// </summary>
public sealed record PreferenceValue
{
    public PreferenceKind Kind { get; init; }

    public bool? Flag { get; init; }

    public long? Number { get; init; }

    public double? Real { get; init; }

    public string? Text { get; init; }

    public static PreferenceValue Bool(bool flag) => new() { Kind = PreferenceKind.Bool, Flag = flag };

    public static PreferenceValue Int(long number) => new() { Kind = PreferenceKind.Integer, Number = number };

    public static PreferenceValue Float(double real) => new() { Kind = PreferenceKind.Real, Real = real };

    public static PreferenceValue String(string text) => new() { Kind = PreferenceKind.String, Text = text };

    /// <summary>The data as text ("true", "2", "0.25", "png").</summary>
    public string DisplayData => Kind switch
    {
        PreferenceKind.Bool => Flag == true ? "true" : "false",
        PreferenceKind.Integer => (Number ?? 0).ToString(CultureInfo.InvariantCulture),
        PreferenceKind.Real => (Real ?? 0).ToString("0.0##############", CultureInfo.InvariantCulture),
        _ => Text ?? "",
    };

    /// <summary>The arguments of <c>defaults write</c> after domain and key: ["-bool", "true"], ["-int", "0"], ["-float", "0.25"], ["-string", "png"].</summary>
    public IReadOnlyList<string> WriteArguments => Kind switch
    {
        PreferenceKind.Bool => ["-bool", Flag == true ? "true" : "false"],
        PreferenceKind.Integer => ["-int", (Number ?? 0).ToString(CultureInfo.InvariantCulture)],
        PreferenceKind.Real => ["-float", (Real ?? 0).ToString("R", CultureInfo.InvariantCulture)],
        _ => ["-string", Text ?? ""],
    };

    /// <summary>A rough size for the backup's pre-check (bytes).</summary>
    public long ByteSize => Kind == PreferenceKind.String ? (Text?.Length ?? 0) * 2L + 2 : 8;

    /// <summary>A value of <see cref="Business.Plist"/>'s kinds (bool, long, double, string); null for any other.</summary>
    public static PreferenceValue? FromPlist(object? value) => value switch
    {
        bool flag => Bool(flag),
        long number => Int(number),
        int number => Int(number),
        double real => Float(real),
        string text => String(text),
        _ => null,
    };

    /// <summary>Whether two values hold exactly the same type and data (null: absent).</summary>
    public static bool SameData(PreferenceValue? first, PreferenceValue? second)
    {
        if (first is null || second is null)
        {
            return first is null && second is null;
        }

        return first.Kind == second.Kind
               && first.Flag == second.Flag
               && first.Number == second.Number
               && Nullable.Equals(first.Real, second.Real)
               && string.Equals(first.Text, second.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether two values mean the same to macOS: the same data, or the same number or truth in another type (true, 1, 1.0, "YES", "true" –
    /// older guides wrote <c>-string YES</c>). Only for telling the state; a revert compares with <see cref="SameData"/>.
    /// </summary>
    public static bool SameMeaning(PreferenceValue? first, PreferenceValue? second)
    {
        if (SameData(first, second))
        {
            return true;
        }

        if (first is null || second is null)
        {
            return false;
        }

        if (first.Kind == PreferenceKind.String && second.Kind == PreferenceKind.String)
        {
            return false;
        }

        // a real may come back with the precision of a 32-bit float (defaults write -float 0.2 → 0.20000000298…): that is the same number
        return NumberOf(first) is { } one && NumberOf(second) is { } other
               && Math.Abs(one - other) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(one), Math.Abs(other)));
    }

    /// <summary>The value as a number (a bool 1 / 0, a text that names a truth or a number); null when it is none.</summary>
    private static double? NumberOf(PreferenceValue value) => value.Kind switch
    {
        PreferenceKind.Bool => value.Flag == true ? 1 : 0,
        PreferenceKind.Integer => value.Number,
        PreferenceKind.Real => value.Real,
        _ => value.Text?.Trim().ToUpperInvariant() switch
        {
            "YES" or "TRUE" => 1,
            "NO" or "FALSE" => 0,
            { } text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        },
    };
}
