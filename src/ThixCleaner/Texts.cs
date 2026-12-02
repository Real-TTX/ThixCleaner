namespace ThixCleaner;

/// <summary>
/// The German words the pages show for the values of the models (one place, so every page says the same). A partial class: every area adds
/// its words in a file of its own (Texts.Clean.cs, Texts.History.cs …).
/// </summary>
internal static partial class Texts
{
    /// <summary>"1 Element", "12 Elemente" / "1 Datei", "3 Dateien" …</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{Ui.FormatCount(count)} {many}";

    /// <summary>"vor 3 Minuten" / "vor 2 Stunden" / "vor 5 Tagen" / "am 12.11.2025".</summary>
    public static string Ago(DateTimeOffset time)
    {
        var span = Core.Infrastructure.AppClock.UtcNow - time.ToUniversalTime();
        if (span.TotalSeconds < 60)
        {
            return "gerade eben";
        }

        if (span.TotalMinutes < 60)
        {
            return $"vor {(int)span.TotalMinutes} Min.";
        }

        if (span.TotalHours < 48)
        {
            return $"vor {(int)span.TotalHours} Std.";
        }

        return span.TotalDays < 60 ? $"vor {(int)span.TotalDays} Tagen" : $"am {time.ToLocalTime():dd.MM.yyyy}";
    }
}
