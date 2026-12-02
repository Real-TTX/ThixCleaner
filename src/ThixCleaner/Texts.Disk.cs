using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of "Speicher" and "Duplikate": the categories with their icons and colours, the criteria and the selection helpers.</summary>
internal static partial class Texts
{
    public static string Of(FileCategory category) => category switch
    {
        FileCategory.Pictures => "Bilder",
        FileCategory.Music => "Musik",
        FileCategory.Videos => "Videos",
        FileCategory.Documents => "Dokumente",
        FileCategory.Archives => "Archive",
        FileCategory.Installers => "Installationsdateien",
        FileCategory.Programs => "Programme",
        _ => "Sonstige",
    };

    /// <summary>The icon of a category (MatDesktop's sprite).</summary>
    public static string IconOf(FileCategory category) => category switch
    {
        FileCategory.Pictures => "image",
        FileCategory.Music => "activity",
        FileCategory.Videos => "tv",
        FileCategory.Documents => "file-text",
        FileCategory.Archives => "archive",
        FileCategory.Installers => "download",
        FileCategory.Programs => "apps",
        _ => "file",
    };

    /// <summary>The palette index of a category (DataColors): every category its own hue; "Sonstige" has none (-1: the theme's quiet grey).</summary>
    public static int ColorOf(FileCategory category) => category switch
    {
        FileCategory.Pictures => 0,
        FileCategory.Music => 4,
        FileCategory.Videos => 6,
        FileCategory.Documents => 2,
        FileCategory.Archives => 3,
        FileCategory.Installers => 1,
        FileCategory.Programs => 5,
        _ => -1,
    };

    /// <summary>"15,2 %", "7,0 %", "0,3 %" – one decimal, so a column of shares lines up.</summary>
    public static string Share(long part, long whole) =>
        whole <= 0 ? "–" : (100.0 * part / whole).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " %";

    public static string Of(DuplicateCriteria criterion) => criterion switch
    {
        DuplicateCriteria.Name => "Name",
        DuplicateCriteria.Size => "Größe",
        DuplicateCriteria.Date => "Änderungsdatum",
        DuplicateCriteria.Content => "Inhalt",
        _ => "",
    };

    /// <summary>"Größe und Inhalt", "Name, Größe und Datum".</summary>
    public static string Describe(DuplicateCriteria criteria)
    {
        var words = new[] { DuplicateCriteria.Name, DuplicateCriteria.Size, DuplicateCriteria.Date, DuplicateCriteria.Content }
            .Where(criterion => criteria.HasFlag(criterion))
            .Select(Of)
            .ToList();
        return words.Count switch
        {
            0 => "–",
            1 => words[0],
            _ => $"{string.Join(", ", words.Take(words.Count - 1))} und {words[^1]}",
        };
    }

    public static string Of(DuplicateKeep keep) => keep switch
    {
        DuplicateKeep.Newest => "Alle außer der neuesten",
        DuplicateKeep.Oldest => "Alle außer der ältesten",
        _ => "Alle außer im ersten Ordner",
    };

    /// <summary>What a removal did: "3 Dateien entfernt · 4,20 GB · in der Sicherung bis 7.12." (+ what was skipped).</summary>
    public static string DiskRemovalLine(FileRemovalResult result)
    {
        var parts = new List<string> { $"{Count(result.Removed, "Element", "Elemente")} entfernt" };
        if (result.RemovedBytes > 0)
        {
            parts.Add(Ui.FormatSize(result.RemovedBytes));
        }

        parts.Add(result.Run.BackupExpiresAt is { } expiry && result.Run.BackedUpBytes > 0
            ? $"in der Sicherung bis {expiry.ToLocalTime():d.M.}"
            : "ohne Sicherung");
        if (result.Skipped > 0)
        {
            parts.Add($"{Count(result.Skipped, "Element", "Elemente")} übersprungen");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The words of a confirmation about the backup: what goes into it, what goes without, what does not fit.</summary>
    public static string DiskPlanLine(BackupPlan plan)
    {
        if (plan.IsFinal)
        {
            return "Endgültig: nichts davon kommt in die Sicherung (Einstellung „Nichts sichern“).";
        }

        var days = Core.Business.SettingsService.Get().BackupRetentionDays;
        var line = $"{Ui.FormatSize(plan.BackupBytes)} kommen zuerst in die Sicherung und lassen sich {days} Tage lang zurückholen (Verlauf).";
        if (plan.DirectBytes > 0)
        {
            line += $" {Ui.FormatSize(plan.DirectBytes)} werden ohne Sicherung entfernt.";
        }

        if (plan.ReleasedBytes > 0)
        {
            line += $" Dafür werden {Ui.FormatSize(plan.ReleasedBytes)} älterer Sicherungen freigegeben.";
        }

        return line;
    }
}
