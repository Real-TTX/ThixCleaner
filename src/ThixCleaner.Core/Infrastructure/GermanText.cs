using System.Globalization;

namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// The numbers of the business layer's own texts (the summary of a run, the messages of items, the protocol) in the culture of the process (German:
/// "12,3 KB", English: "12.3 KB"): the same as the UI's Ui.FormatSize / FormatCount, so a summary and a page read alike. The name stays from the
/// time the program spoke German only.
/// </summary>
public static class GermanText
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>The culture of the process (the program chooses its language at the start), as <see cref="CoreLanguage.F"/> formats.</summary>
    private static CultureInfo Culture => CultureInfo.DefaultThreadCurrentCulture ?? CultureInfo.CurrentCulture;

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
        return sign + value.ToString(format, Culture) + " " + units[unit];
    }

    /// <summary>"1.234" (English "1,234").</summary>
    public static string Count(long count) => count.ToString("N0", Culture);

    /// <summary>"1 Datei" / "12 Dateien".</summary>
    public static string Count(long count, string one, string many) => count == 1 ? $"1 {one}" : $"{Count(count)} {many}";

    /// <summary>"7.12." (a date of this year) or "7.12.2027"; English "Dec 7" or the culture's short date.</summary>
    public static string Date(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        return local.Year == AppClock.Now.Year ? local.ToString(T("d.M.", "MMM d"), Culture) : local.ToString(T("d.M.yyyy", "d"), Culture);
    }

    /// <summary>"30.11.2026 14:32:05" for a person (the export, the command line): the culture's date and time ("G").</summary>
    public static string Stamp(DateTimeOffset value) => value.ToLocalTime().ToString("G", Culture);

    /// <summary>
    /// "30.11.2026 14:32:05" at the start of a line of the protocol (log.txt of a backup): always this pattern – the protocol is data, and
    /// <see cref="Business.HistoryActions"/> finds the words of a line after it.
    /// </summary>
    public static string ProtocolStamp(DateTimeOffset value) => value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", German);

    /// <summary>
    /// A name in quotes, its own quotes nested as typography wants them: German „Bildschirmfotos im Ordner ‚Bilder‘ sichern“ – never
    /// „… „Bilder“ …“ –, English “Back up screenshots in the ‘Pictures’ folder”.
    /// </summary>
    public static string Quoted(string name) => CoreLanguage.IsGerman
        ? $"„{name.Replace('„', '‚').Replace('“', '‘')}“"
        : name.Contains('„')
            ? $"“{name.Replace('„', '‘').Replace('“', '’')}”"
            : $"“{name.Replace('“', '‘').Replace('”', '’')}”";
}
