using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of "Speicher" and "Duplikate": the categories with their icons and colours, the criteria and the selection helpers.</summary>
internal static partial class Texts
{
    public static string Of(FileCategory category) => category switch
    {
        FileCategory.Pictures => T("Bilder", "Pictures"),
        FileCategory.Music => T("Musik", "Music"),
        FileCategory.Videos => T("Videos", "Videos"),
        FileCategory.Documents => T("Dokumente", "Documents"),
        FileCategory.Archives => T("Archive", "Archives"),
        FileCategory.Installers => T("Installationsdateien", "Installers"),
        FileCategory.Programs => T("Programme", "Programs"),
        _ => T("Sonstige", "Other"),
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
        whole <= 0 ? "–" : F("{0:0.0} %", "{0:0.0}%", 100.0 * part / whole);

    public static string Of(DuplicateCriteria criterion) => criterion switch
    {
        DuplicateCriteria.Name => T("Name", "Name"),
        DuplicateCriteria.Size => T("Größe", "Size"),
        DuplicateCriteria.Date => T("Änderungsdatum", "Date modified"),
        DuplicateCriteria.Content => T("Inhalt", "Content"),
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
            _ => F("{0} und {1}", "{0} and {1}", string.Join(", ", words.Take(words.Count - 1)), words[^1]),
        };
    }

    public static string Of(DuplicateKeep keep) => keep switch
    {
        DuplicateKeep.Newest => T("Alle außer der neuesten", "All except the newest"),
        DuplicateKeep.Oldest => T("Alle außer der ältesten", "All except the oldest"),
        _ => T("Alle außer im ersten Ordner", "All except in the first folder"),
    };

    /// <summary>What a removal did: "3 Dateien entfernt · 4,20 GB · in der Sicherung bis 7.12." (+ what was skipped).</summary>
    public static string DiskRemovalLine(FileRemovalResult result)
    {
        var parts = new List<string> { F("{0} entfernt", "{0} removed", Count(result.Removed, T("Element", "item"), T("Elemente", "items"))) };
        if (result.RemovedBytes > 0)
        {
            parts.Add(Ui.FormatSize(result.RemovedBytes));
        }

        parts.Add(result.Run.BackupExpiresAt is { } expiry && result.Run.BackedUpBytes > 0
            ? F("in der Sicherung bis {0}", "in the backup until {0}", Until(expiry))
            : T("ohne Sicherung", "without backup"));
        if (result.Skipped > 0)
        {
            parts.Add(F("{0} übersprungen", "{0} skipped", Count(result.Skipped, T("Element", "item"), T("Elemente", "items"))));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The words of a confirmation about the backup: what goes into it, what goes without, what does not fit.</summary>
    public static string DiskPlanLine(BackupPlan plan)
    {
        if (plan.IsFinal)
        {
            return T("Endgültig: nichts davon kommt in die Sicherung (Einstellung „Nichts sichern“).",
                "Permanent: none of it goes into the backup (setting “Back up nothing”).");
        }

        var days = Core.Business.SettingsService.Get().BackupRetentionDays;
        var line = F("{0} kommen zuerst in die Sicherung und lassen sich {1} Tage lang zurückholen (Verlauf).",
            "{0} go into the backup first and can be brought back for {1} days (History).", Ui.FormatSize(plan.BackupBytes), days);
        if (plan.DirectBytes > 0)
        {
            line += F(" {0} werden ohne Sicherung entfernt.", " {0} are removed without a backup.", Ui.FormatSize(plan.DirectBytes));
        }

        if (plan.ReleasedBytes > 0)
        {
            line += F(" Dafür werden {0} älterer Sicherungen freigegeben.", " To make room, {0} of older backups are released.", Ui.FormatSize(plan.ReleasedBytes));
        }

        return line;
    }
}
