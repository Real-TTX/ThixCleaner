using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of "Reinigung" and "Übersicht": findings, their state, the confirmation, the result, the health check.</summary>
internal static partial class Texts
{
    /// <summary>"Google Chrome – Cache", "Windows – Temporäre Dateien".</summary>
    public static string Title(CleanerDefinition cleaner) => $"{cleaner.Group} – {cleaner.Name}";

    /// <summary>The amount of a finding: "1,24 GB", "240 Cookies", "412 Einträge", "–" (could not be read), "" (a command).</summary>
    public static string Amount(ScanFinding finding)
    {
        if (finding.IsCommand)
        {
            return "";
        }

        if (finding.Cleaner.Action == CleanerAction.BrowserCookies)
        {
            return finding.Entries > 0 || !finding.HasUnreadable ? Count(finding.Entries, T("Cookie", "cookie"), T("Cookies", "cookies")) : "–";
        }

        if (finding.Cleaner.Action == CleanerAction.BrowserHistory)
        {
            return finding.Entries > 0 || !finding.HasUnreadable ? Count(finding.Entries, T("Eintrag", "entry"), T("Einträge", "entries")) : "–";
        }

        return finding.Bytes == 0 && finding.HasUnreadable ? "–" : Ui.FormatSize(finding.Bytes);
    }

    /// <summary>The amount of a place: "1,24 GB", "240 Cookies (12 behalten)", "–".</summary>
    public static string Amount(ScanFinding finding, ScanLocation location) => location.Kind switch
    {
        ScanLocationKind.Database when location.Unreadable && location.Entries == 0 => "–",
        ScanLocationKind.Database => finding.Cleaner.Action == CleanerAction.BrowserCookies
            ? Count(location.Entries, T("Cookie", "cookie"), T("Cookies", "cookies"))
            : Count(location.Entries, T("Eintrag", "entry"), T("Einträge", "entries")),
        ScanLocationKind.Command => "",
        _ => location.Bytes == 0 && location.Unreadable ? "–" : Ui.FormatSize(location.Bytes),
    };

    /// <summary>The files of a place: "1.234 Dateien", "12 behalten" (cookies), "".</summary>
    public static string FilesOf(ScanFinding finding, ScanLocation location) => location.Kind switch
    {
        ScanLocationKind.Database => location.Kept > 0 ? F("{0} behalten", "{0} kept", Ui.FormatCount(location.Kept)) : "",
        ScanLocationKind.Command => "",
        _ => location.Files > 0 ? Count(location.Files, T("Datei", "file"), T("Dateien", "files")) : "",
    };

    /// <summary>The state of a finding in words (never colour alone).</summary>
    public static string StateOf(ScanFinding finding) => finding.State switch
    {
        FindingState.Blocked => F("{0} läuft", "{0} is running", finding.Cleaner.Group),
        FindingState.NeedsAdmin => T("Administratorrechte", "Administrator rights"),
        FindingState.NoAccess => Core.Machines.Machine.IsMacOS ? T("Festplattenvollzugriff fehlt", "No Full Disk Access") : T("Nicht lesbar", "Unreadable"),
        FindingState.Empty => T("Nichts gefunden", "Nothing found"),
        _ => finding.IsCommand ? T("Wird geleert", "Will be emptied") : finding.Cleaner.Revertibility == Revertibility.None ? T("Endgültig", "Permanent") : T("Bereit", "Ready"),
    };

    /// <summary>The colour of the state's dot (the word says it too).</summary>
    public static string ColorOf(ScanFinding finding) => finding.State switch
    {
        FindingState.Blocked or FindingState.NoAccess => "Mat.Warning",
        FindingState.NeedsAdmin => "Mat.Info",
        FindingState.Empty => "Mat.TextFaint",
        _ => finding.Cleaner.Revertibility == Revertibility.None ? "Mat.Danger" : "Mat.Success",
    };

    /// <summary>Why a finding is not cleaned or how it will be (the line under the group).</summary>
    public static string NoteOf(ScanFinding finding) => finding.State switch
    {
        FindingState.Blocked => F("{0} läuft – wird übersprungen, solange es geöffnet ist.", "{0} is running – skipped while it is open.", finding.Cleaner.Group),
        FindingState.NeedsAdmin when finding.Bytes == 0 && finding.HasUnreadable =>
            T("Administratorrechte nötig – die Größe zeigt sich erst beim Reinigen.", "Administrator rights needed – the size shows only when cleaning."),
        FindingState.NeedsAdmin => T("Wird mit Administratorrechten bereinigt (das System fragt nach).", "Cleaned with administrator rights (the system asks)."),
        FindingState.NoAccess when Core.Machines.Machine.IsMacOS => T(
            "ThixCleaner braucht „Festplattenvollzugriff“ (Systemeinstellungen › Datenschutz & Sicherheit). Steht der Schalter schon auf an, " +
            "erkennt macOS die Freigabe nach einem Update nicht mehr – ThixCleaner dort einmal aus- und wieder einschalten.",
            "ThixCleaner needs “Full Disk Access” (System Settings › Privacy & Security). If the switch is already on, macOS no longer " +
            "recognizes the permission after an update – turn ThixCleaner off and on again there."),
        FindingState.NoAccess => T("Nicht lesbar.", "Unreadable."),
        _ => "",
    };

    /// <summary>How a place is named in the results: the profile and folder of a browser, the original name of a deleted file, the database.</summary>
    public static (string Name, string Detail) PlaceOf(ScanFinding finding, ScanLocation location)
    {
        switch (location.Kind)
        {
            case ScanLocationKind.Command:
                return (finding.Cleaner.Name, finding.Cleaner.Description);
            case ScanLocationKind.Entry when location.OriginalPath.Length > 0:
                return (Core.Machines.MachinePath.GetFileName(location.OriginalPath), F("Ursprünglich in {0}", "Originally in {0}", Core.Machines.MachinePath.GetParent(location.OriginalPath)));
            case ScanLocationKind.Entry:
                return (Core.Machines.MachinePath.GetFileName(location.Path), location.Path);
            case ScanLocationKind.Database:
            {
                var parent = Core.Machines.MachinePath.GetParent(location.Path) ?? "";
                var profile = Core.Machines.MachinePath.GetFileName(parent);
                if (profile.Equals("Network", StringComparison.OrdinalIgnoreCase))
                {
                    profile = Core.Machines.MachinePath.GetFileName(Core.Machines.MachinePath.GetParent(parent) ?? "");
                }

                return ($"{Core.Machines.MachinePath.GetFileName(location.Path)} · {profile}", location.Path);
            }

            default:
            {
                var name = Core.Machines.MachinePath.GetFileName(location.Path);
                var parent = Core.Machines.MachinePath.GetFileName(Core.Machines.MachinePath.GetParent(location.Path) ?? "");
                return (parent.Length > 0 ? $"{parent} › {name}" : name, location.Path);
            }
        }
    }

    /// <summary>"1.234 Dateien · 240 Cookies · 412 Einträge des Verlaufs" – what a clean takes (empty parts left out).</summary>
    public static string WhatOf(int files, int cookies, int entries)
    {
        var parts = new List<string>();
        if (files > 0)
        {
            parts.Add(Count(files, T("Datei", "file"), T("Dateien", "files")));
        }

        if (cookies > 0)
        {
            parts.Add(Count(cookies, T("Cookie", "cookie"), T("Cookies", "cookies")));
        }

        if (entries > 0)
        {
            parts.Add(Count(entries, T("Eintrag", "history entry"), T("Einträge", "history entries")) + T(" des Verlaufs", ""));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The cookies and history entries of an analysis or preview.</summary>
    public static (int Cookies, int Entries) RowsOf(IEnumerable<ScanFinding> findings)
    {
        var list = findings.ToList();
        return (list.Where(finding => finding.Cleaner.Action == CleanerAction.BrowserCookies).Sum(finding => finding.Entries),
            list.Where(finding => finding.Cleaner.Action == CleanerAction.BrowserHistory).Sum(finding => finding.Entries));
    }

    /// <summary>The names of findings, shortened: "Windows – DNS-Cache, Zwischenablage und 2 weitere".</summary>
    public static string NamesOf(IReadOnlyList<ScanFinding> findings, int max = 3)
    {
        var names = findings.Select(finding => Title(finding.Cleaner)).ToList();
        return names.Count <= max ? string.Join(", ", names) : F("{0} und {1} weitere", "{0} and {1} more", string.Join(", ", names.Take(max)), names.Count - max);
    }

    /// <summary>Something of the preview goes into the backup (else everything of it is final).</summary>
    public static bool BacksUp(CleanPreview preview) => preview.Plan.Mode != BackupMode.None && (preview.Plan.BackupBytes > 0 || preview.Entries > 0);

    /// <summary>
    /// The backup line of the confirmation: what goes in, until when; what goes without; what is released. "Alles" only when nothing of the
    /// clean is final and nothing goes without a backup – else "Alles andere" (the "Endgültig" line names the rest).
    /// </summary>
    public static string BackupOf(CleanPreview preview)
    {
        var plan = preview.Plan;
        if (plan.Mode == BackupMode.None)
        {
            return T("Nichts kommt in die Sicherung (Einstellung „Nichts sichern“) – die Reinigung ist endgültig.",
                "Nothing goes into the backup (setting “Back up nothing”) – the cleaning is permanent.");
        }

        if (!BacksUp(preview))
        {
            return T("Nichts davon lässt sich sichern – das ist endgültig.", "None of this can be backed up – it is permanent.");
        }

        var until = preview.BackupUntil is { } date ? F(" bis {0}", " until {0}", Until(date)) : "";
        var everything = preview.Final.Count == 0 && plan.RecreatableOverLimitBytes == 0 ? T("Alles", "Everything") : T("Alles andere", "Everything else");
        var text = plan.DirectBytes > 0 && plan.Mode == BackupMode.Important
            ? F("{0} kommen in die Sicherung{1}. {2} Caches und temporäre Dateien entstehen von selbst neu und werden direkt entfernt.",
                "{0} go into the backup{1}. {2} of caches and temporary files are re-created on their own and are removed directly.",
                Ui.FormatSize(plan.BackupBytes), until, Ui.FormatSize(plan.DirectBytes))
            : F("{0} kommt zuerst in die Sicherung – du kannst es{1} zurückholen.", "{0} goes into the backup first – you can bring it back{1}.", everything, until);
        if (plan.RecreatableOverLimitBytes > 0)
        {
            text += F(" {0} Caches passen nicht mehr hinein und werden ohne Sicherung entfernt.",
                " {0} of caches no longer fit and are removed without a backup.", Ui.FormatSize(plan.RecreatableOverLimitBytes));
        }

        if (plan.ReleasedBytes > 0)
        {
            text += F(" Ältere Sicherungen ({0}) werden dafür freigegeben.", " Older backups ({0}) are released to make room.", Ui.FormatSize(plan.ReleasedBytes));
        }

        return text;
    }

    /// <summary>
    /// What "Alles bereinigen" promises about the backup, from its plan (the hero of the overview – with the confirmation switched off it is the
    /// only text the person sees before the clean): "alles kommt bis 7.12. in die Sicherung", "1,2 GB Caches … werden direkt entfernt, der Rest
    /// kommt …", "endgültig – nichts kommt in die Sicherung". Never more than the plan keeps.
    /// </summary>
    public static string BackupPromise(CleanPreview preview)
    {
        var plan = preview.Plan;
        if (plan.Mode == BackupMode.None)
        {
            return T("endgültig, nichts kommt in die Sicherung (Einstellung „Nichts sichern“).", "permanent, nothing goes into the backup (setting “Back up nothing”).");
        }

        if (!BacksUp(preview))
        {
            return T("endgültig, nichts davon lässt sich sichern.", "permanent, none of it can be backed up.");
        }

        var until = preview.BackupUntil is { } date ? F(" bis {0}", " until {0}", Until(date)) : "";
        var direct = plan.DirectBytes + plan.RecreatableOverLimitBytes;
        if (direct > 0)
        {
            return F("{0} Caches und temporäre Dateien entstehen neu und werden direkt entfernt, der Rest kommt{1} in die Sicherung.",
                "{0} of caches and temporary files are re-created and removed directly, the rest goes into the backup{1}.", Ui.FormatSize(direct), until);
        }

        return preview.Final.Count > 0
            ? F("bis auf {0} (endgültig) kommt alles{1} in die Sicherung.", "apart from {0} (permanent), everything goes into the backup{1}.", NamesOf(preview.Final), until)
            : F("alles kommt{0} in die Sicherung.", "everything goes into the backup{0}.", until);
    }

    public static string Of(HealthArea area) => area switch
    {
        HealthArea.Privacy => T("Datenschutz", "Privacy"),
        HealthArea.Space => T("Speicherplatz", "Disk space"),
        HealthArea.Speed => T("Geschwindigkeit", "Speed"),
        _ => T("Sicherheit", "Security"),
    };

    public static string Of(HealthState state) => state switch
    {
        HealthState.Good => T("Alles gut", "All good"),
        HealthState.Attention => T("Bereinigen empfohlen", "Cleaning recommended"),
        _ => T("Nicht geprüft", "Not checked"),
    };

    /// <summary>The state word of a tile: what is recommended depends on the area (clean, look at the startup entries, update).</summary>
    public static string StateOf(HealthSection section) => section.State != HealthState.Attention ? Of(section.State) : section.Area switch
    {
        HealthArea.Speed => T("Ansehen empfohlen", "Review recommended"),
        HealthArea.Security => T("Aktualisieren empfohlen", "Update recommended"),
        _ => Of(section.State),
    };

    public static string ColorOf(HealthState state) => state switch
    {
        HealthState.Good => "Mat.Success",
        HealthState.Attention => "Mat.Warning",
        _ => "Mat.TextFaint",
    };

    /// <summary>The notification after a scheduled or tray run: "ThixCleaner hat 1,2 GB bereinigt".</summary>
    public static string CleanedTitle(CleanRun run) => run.RemovedBytes > 0
        ? F("ThixCleaner hat {0} bereinigt", "ThixCleaner cleaned {0}", Ui.FormatSize(run.RemovedBytes))
        : T("ThixCleaner hat bereinigt", "ThixCleaner has cleaned up");

    /// <summary>The sentence of that notification: the profile, what lies in the backup (by the run's state – "Alles" only when it is all there).</summary>
    public static string CleanedText(CleanRun run)
    {
        var profile = run.ProfileName.Length > 0 ? F("Profil „{0}“", "Profile “{0}”", run.ProfileName) : T("Reinigung", "Cleaning");
        return run.HasBackup
            ? $"{profile}: {BackupSentence(run, undo: "")}"
            : $"{profile} – {run.Summary}.";
    }
}
