using System.Globalization;

namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// The German numbers of the business layer's own texts (the summary of a run, the messages of items, the protocol): the same as the UI's
/// Ui.FormatSize / FormatCount, so a summary and a page read alike.
/// </summary>
public static class GermanText
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>"0 B", "512 B", "12,3 KB", "4,56 MB", "123 GB" (1 KB = 1024 B).</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = Math.Abs(bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var sign = bytes < 0 ? "−" : "";
        if (unit == 0)
        {
            return $"{sign}{value:0} B";
        }

        var format = value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00";
        return sign + value.ToString(format, German) + " " + units[unit];
    }

    /// <summary>"1.234".</summary>
    public static string Count(long count) => count.ToString("N0", German);

    /// <summary>"1 Datei" / "12 Dateien".</summary>
    public static string Count(long count, string one, string many) => count == 1 ? $"1 {one}" : $"{Count(count)} {many}";

    /// <summary>"7.12." (a date of this year) or "7.12.2027".</summary>
    public static string Date(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        return local.Year == AppClock.Now.Year ? local.ToString("d.M.", German) : local.ToString("d.M.yyyy", German);
    }

    /// <summary>"30.11.2026 14:32:05" (the protocol).</summary>
    public static string Stamp(DateTimeOffset value) => value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", German);

    /// <summary>
    /// A name in German quotes, its own quotes nested as German typography wants them: „Bildschirmfotos im Ordner ‚Bilder‘ sichern“ – never
    /// „… „Bilder“ …“.
    /// </summary>
    public static string Quoted(string name) => $"„{name.Replace('„', '‚').Replace('“', '‘')}“";
}
