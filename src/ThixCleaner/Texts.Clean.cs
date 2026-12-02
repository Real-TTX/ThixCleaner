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
            return finding.Entries > 0 || !finding.HasUnreadable ? Count(finding.Entries, "Cookie", "Cookies") : "–";
        }

        if (finding.Cleaner.Action == CleanerAction.BrowserHistory)
        {
            return finding.Entries > 0 || !finding.HasUnreadable ? Count(finding.Entries, "Eintrag", "Einträge") : "–";
        }

        return finding.Bytes == 0 && finding.HasUnreadable ? "–" : Ui.FormatSize(finding.Bytes);
    }

    /// <summary>The amount of a place: "1,24 GB", "240 Cookies (12 behalten)", "–".</summary>
    public static string Amount(ScanFinding finding, ScanLocation location) => location.Kind switch
    {
        ScanLocationKind.Database when location.Unreadable && location.Entries == 0 => "–",
        ScanLocationKind.Database => finding.Cleaner.Action == CleanerAction.BrowserCookies
            ? Count(location.Entries, "Cookie", "Cookies")
            : Count(location.Entries, "Eintrag", "Einträge"),
        ScanLocationKind.Command => "",
        _ => location.Bytes == 0 && location.Unreadable ? "–" : Ui.FormatSize(location.Bytes),
    };

    /// <summary>The files of a place: "1.234 Dateien", "12 behalten" (cookies), "".</summary>
    public static string FilesOf(ScanFinding finding, ScanLocation location) => location.Kind switch
    {
        ScanLocationKind.Database => location.Kept > 0 ? $"{Ui.FormatCount(location.Kept)} behalten" : "",
        ScanLocationKind.Command => "",
        _ => location.Files > 0 ? Count(location.Files, "Datei", "Dateien") : "",
    };

    /// <summary>The state of a finding in words (never colour alone).</summary>
    public static string StateOf(ScanFinding finding) => finding.State switch
    {
        FindingState.Blocked => $"{finding.Cleaner.Group} läuft",
        FindingState.NeedsAdmin => "Administratorrechte",
        FindingState.NoAccess => Core.Machines.Machine.IsMacOS ? "Festplattenvollzugriff fehlt" : "Nicht lesbar",
        FindingState.Empty => "Nichts gefunden",
        _ => finding.IsCommand ? "Wird geleert" : finding.Cleaner.Revertibility == Revertibility.None ? "Endgültig" : "Bereit",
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
        FindingState.Blocked => $"{finding.Cleaner.Group} läuft – wird übersprungen, solange es geöffnet ist.",
        FindingState.NeedsAdmin when finding.Bytes == 0 && finding.HasUnreadable => "Administratorrechte nötig – die Größe zeigt sich erst beim Reinigen.",
        FindingState.NeedsAdmin => "Wird mit Administratorrechten bereinigt (das System fragt nach).",
        FindingState.NoAccess when Core.Machines.Machine.IsMacOS => "ThixCleaner braucht „Festplattenvollzugriff“ (Systemeinstellungen › Datenschutz & Sicherheit).",
        FindingState.NoAccess => "Nicht lesbar.",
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
                return (Core.Machines.MachinePath.GetFileName(location.OriginalPath), $"Ursprünglich in {Core.Machines.MachinePath.GetParent(location.OriginalPath)}");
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
            parts.Add(Count(files, "Datei", "Dateien"));
        }

        if (cookies > 0)
        {
            parts.Add(Count(cookies, "Cookie", "Cookies"));
        }

        if (entries > 0)
        {
            parts.Add(Count(entries, "Eintrag", "Einträge") + " des Verlaufs");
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
        return names.Count <= max ? string.Join(", ", names) : $"{string.Join(", ", names.Take(max))} und {names.Count - max} weitere";
    }

    /// <summary>The backup line of the confirmation: what goes in, until when; what goes without; what is released.</summary>
    public static string BackupOf(CleanPreview preview)
    {
        var plan = preview.Plan;
        if (plan.Mode == BackupMode.None)
        {
            return "Nichts kommt in die Sicherung (Einstellung „Nichts sichern“) – die Reinigung ist endgültig.";
        }

        var until = preview.BackupUntil is { } date
            ? " bis " + date.ToLocalTime().ToString("dddd, d.M.", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))
            : "";
        var text = plan.DirectBytes > 0 && plan.Mode == BackupMode.Important
            ? $"{Ui.FormatSize(plan.BackupBytes)} kommen in die Sicherung{until}. {Ui.FormatSize(plan.DirectBytes)} Caches und temporäre Dateien entstehen von selbst neu und werden direkt entfernt."
            : plan.BackupBytes > 0 || preview.Entries > 0
                ? $"Alles kommt zuerst in die Sicherung – du kannst es{until} zurückholen."
                : "Nichts davon lässt sich sichern.";
        if (plan.RecreatableOverLimitBytes > 0)
        {
            text += $" {Ui.FormatSize(plan.RecreatableOverLimitBytes)} Caches passen nicht mehr hinein und werden ohne Sicherung entfernt.";
        }

        if (plan.ReleasedBytes > 0)
        {
            text += $" Ältere Sicherungen ({Ui.FormatSize(plan.ReleasedBytes)}) werden dafür freigegeben.";
        }

        return text;
    }

    public static string Of(HealthArea area) => area switch
    {
        HealthArea.Privacy => "Datenschutz",
        HealthArea.Space => "Speicherplatz",
        HealthArea.Speed => "Geschwindigkeit",
        _ => "Sicherheit",
    };

    public static string Of(HealthState state) => state switch
    {
        HealthState.Good => "Alles gut",
        HealthState.Attention => "Bereinigen empfohlen",
        _ => "Nicht geprüft",
    };

    /// <summary>The state word of a tile: what is recommended depends on the area (clean, look at the startup entries, update).</summary>
    public static string StateOf(HealthSection section) => section.State != HealthState.Attention ? Of(section.State) : section.Area switch
    {
        HealthArea.Speed => "Ansehen empfohlen",
        HealthArea.Security => "Aktualisieren empfohlen",
        _ => Of(section.State),
    };

    public static string ColorOf(HealthState state) => state switch
    {
        HealthState.Good => "Mat.Success",
        HealthState.Attention => "Mat.Warning",
        _ => "Mat.TextFaint",
    };

    /// <summary>The notification after a scheduled or tray run: "ThixCleaner hat 1,2 GB bereinigt".</summary>
    public static string CleanedTitle(CleanRun run) => run.RemovedBytes > 0 ? $"ThixCleaner hat {Ui.FormatSize(run.RemovedBytes)} bereinigt" : "ThixCleaner hat bereinigt";

    /// <summary>The sentence of that notification: the profile, the backup.</summary>
    public static string CleanedText(CleanRun run)
    {
        var profile = run.ProfileName.Length > 0 ? $"Profil „{run.ProfileName}“" : "Reinigung";
        return run.HasBackup && run.BackupExpiresAt is { } expiry
            ? $"{profile} – alles liegt bis {expiry.ToLocalTime():d.M.} in der Sicherung."
            : $"{profile} – {run.Summary}.";
    }
}
