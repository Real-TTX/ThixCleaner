using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of "Verlauf", "Profile" and the settings of cleaning, backup, exclusions, cookies and schedule.</summary>
internal static partial class Texts
{
    /// <summary>The icon of a kind of run (the menu's icon of its section).</summary>
    public static string IconOf(RunKind kind) => kind switch
    {
        RunKind.Clean => "broom",
        RunKind.Registry => "registry",
        RunKind.Leftovers => "archive",
        RunKind.Startup => "power",
        RunKind.Programs => "box",
        RunKind.Duplicates => "copy",
        _ => "hard-drive",
    };

    public static string IconOf(RunItemKind kind) => kind switch
    {
        RunItemKind.File => "file",
        RunItemKind.Folder => "folder",
        RunItemKind.Files => "layers",
        RunItemKind.RegistryValue or RunItemKind.RegistryKey => "registry",
        RunItemKind.StartupEntry => "power",
        RunItemKind.DatabaseRows => "database",
        RunItemKind.Command => "terminal",
        _ => "box",
    };

    public static string IconOf(ExclusionKind kind) => kind switch
    {
        ExclusionKind.Folder => "folder",
        ExclusionKind.File => "file",
        _ => "filter",
    };

    /// <summary>The colour of a backup state (with its word, never alone).</summary>
    public static string ColorOf(BackupState state) => state switch
    {
        BackupState.Backed => "Mat.Success",
        BackupState.Partial or BackupState.PartlyRestored => "Mat.Info",
        BackupState.Restored => "Mat.Accent",
        _ => "Mat.TextFaint",
    };

    public static string ColorOf(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Completed => "Mat.Success",
        RunOutcome.CompletedWithErrors => "Mat.Warning",
        RunOutcome.Running => "Mat.Info",
        _ => "Mat.Danger",
    };

    public static string ColorOf(RunItemOutcome outcome) => outcome switch
    {
        RunItemOutcome.Removed => "Mat.Success",
        RunItemOutcome.Restored => "Mat.Accent",
        RunItemOutcome.Skipped => "Mat.TextFaint",
        _ => "Mat.Danger",
    };

    /// <summary>"Reinigung · Heute, 09:00".</summary>
    public static string TitleOf(CleanRun run) => $"{Of(run.Kind)} · {Ui.FormatDateTime(run.StartedAt)}";

    /// <summary>"Standard · Zeitplan" / "Von Hand".</summary>
    public static string StartOf(CleanRun run) => run.ProfileName.Length > 0 ? $"{run.ProfileName} · {Of(run.Trigger)}" : Of(run.Trigger);

    /// <summary>Under the state of a backup: "bis 7.12. · 1,20 GB", "nur die Zusammenfassung", "".</summary>
    public static string BackupDetailOf(CleanRun run)
    {
        if (run.IsRemote)
        {
            return "nur die Zusammenfassung";
        }

        if (!run.HasBackup || run.BackupExpiresAt is not { } expiry)
        {
            return "";
        }

        return run.BackedUpBytes > 0 ? $"{Ui.FormatSize(run.BackedUpBytes)} bis {Until(expiry)}" : $"bis {Until(expiry)}";
    }

    /// <summary>What a run's backup means now (the overview of a run): what "Rückgängig machen" does, or why it is not possible.</summary>
    public static string RevertExplanation(CleanRun run)
    {
        if (run.IsRemote)
        {
            return $"Dieser Lauf stammt von „{run.DeviceName}“. Über die Cloud kommt nur seine Zusammenfassung – ohne Dateipfade, ohne Elemente. Rückgängig machen geht nur dort.";
        }

        return run.BackupState switch
        {
            BackupState.Backed or BackupState.Partial or BackupState.PartlyRestored =>
                "„Rückgängig machen“ legt alles, was in der Sicherung liegt, an seinen Platz zurück. Ist ein Platz inzwischen belegt, kommt die Datei " +
                "daneben als „… (wiederhergestellt)“. Einzelne Elemente holst du unter „Elemente“ zurück. Was ohne Sicherung entfernt wurde, bleibt weg.",
            BackupState.Restored => "Alles, was sich zurückholen ließ, ist wieder an seinem Platz. Das Protokoll sagt, was wohin kam.",
            BackupState.Expired => "Die Sicherung ist abgelaufen, der Platz ist wieder frei – dieser Lauf lässt sich nicht mehr rückgängig machen. Das Protokoll bleibt 90 Tage.",
            BackupState.Deleted => "Die Sicherung wurde gelöscht, der Platz ist wieder frei – dieser Lauf lässt sich nicht mehr rückgängig machen. Das Protokoll bleibt 90 Tage.",
            _ => "Dieser Lauf hatte keine Sicherung (Einstellung „Nichts sichern“, nur Caches oder Endgültiges wie ein geleerter DNS-Cache) – er lässt sich nicht rückgängig machen.",
        };
    }

    /// <summary>
    /// How many elements a run removed – what "Bereinigt" counts, the same number as its summary: skipped and failed items are not, items put back
    /// since are (they were removed). A run of another device has no items: its counts tell.
    /// </summary>
    public static int RemovedCountOf(CleanRun run) => run.IsRemote
        ? Math.Max(0, run.ItemCount - run.SkippedCount - run.FailedCount)
        : HistoryService.Items(run.Id).Count(item => item.Outcome is RunItemOutcome.Removed or RunItemOutcome.Restored or RunItemOutcome.RestoreFailed);

    /// <summary>The name of an item and where it was: a file and its folder, a registry value and its key.</summary>
    public static (string Name, string Where) NameOf(RunItem item)
    {
        if (item.Kind is RunItemKind.RegistryValue or RunItemKind.RegistryKey or RunItemKind.StartupEntry && RunSession.DataOf(item) is { } data)
        {
            if (data.KeyBefore is not null || item.Kind == RunItemKind.RegistryKey)
            {
                var cut = data.Key.LastIndexOf('\\');
                return cut > 0 ? (data.Key[(cut + 1)..], data.Key[..cut]) : (data.Key, "");
            }

            if (data.Name.Length > 0)
            {
                // the value's own name says nothing (a packaged app's "State"): the name the person knows it by
                return (data.Name, data.Key);
            }

            return (data.ValueName.Length == 0 ? "(Standard)" : data.ValueName, data.Key);
        }

        // a recycle bin / Trash entry is named as the person knows it, not "$RZ81KQ4.mp4" (the tool tip keeps the place in the recycle bin)
        if (HistoryService.OriginalPathOf(item) is { } original)
        {
            var file = MachinePath.GetFileName(original);
            return HistoryService.IsCompanion(item)
                ? ($"Angaben zu „{file}“", "Papierkorb · kommt mit der Datei zurück")
                : (file, $"Papierkorb · {MachinePath.GetParent(original)}");
        }

        if (!MachinePath.IsRooted(item.Location))
        {
            return (item.Location, "");
        }

        return (MachinePath.GetFileName(item.Location) is { Length: > 0 } name ? name : item.Location, MachinePath.GetParent(item.Location) ?? "");
    }

    /// <summary>"1,20 GB", "1,20 GB · 140 Dateien", "–".</summary>
    public static string SizeOf(RunItem item)
    {
        if (item.Bytes <= 0 && item.FileCount <= 1)
        {
            return "–";
        }

        var size = Ui.FormatSize(item.Bytes);
        return item.FileCount > 1 ? $"{size} · {Count(item.FileCount, "Datei", "Dateien")}" : size;
    }

    /// <summary>What a revert did: "6 Elemente wiederhergestellt." / "5 wiederhergestellt, 1 nicht – …".</summary>
    public static string RevertOutcome(RevertResult result)
    {
        // the $I file of a recycle bin entry goes back with it and is not counted as an element of its own (a failure always is)
        var restored = result.Items.Count(item => item.Outcome == RunItemOutcome.Restored && !HistoryService.IsCompanion(item));
        if (result.Failed == 0)
        {
            return restored == 0 ? "Es gab nichts zurückzulegen." : $"{Count(restored, "Element", "Elemente")} wiederhergestellt.";
        }

        var first = result.Items.First(item => item.Outcome == RunItemOutcome.RestoreFailed);
        return $"{Ui.FormatCount(restored)} wiederhergestellt, {Ui.FormatCount(result.Failed)} nicht – zum Beispiel „{NameOf(first).Name}“: {first.Message} " +
               "Die Elemente zeigen, was mit jedem geschah.";
    }

    /// <summary>The hint under a backup mode in the settings (what it means for the next clean).</summary>
    public static string BackupModeHint(BackupMode mode) => mode switch
    {
        BackupMode.All => "Empfohlen. Jede Reinigung lässt sich rückgängig machen, solange ihre Sicherung da ist.",
        BackupMode.Important => "Spart Platz in der Sicherung: Caches kommen nicht zurück, alles andere schon.",
        _ => "Nur wenn du ganz sicher bist – jede Bestätigung sagt dann „Endgültig“.",
    };

    /// <summary>"Bei der Anmeldung" needs no time; only "Wöchentlich" a weekday.</summary>
    public static bool HasTime(ScheduleKind kind) => kind is ScheduleKind.Daily or ScheduleKind.Weekly;

    /// <summary>The weekdays from Monday to Sunday (the German week).</summary>
    public static IReadOnlyList<DayOfWeek> Weekdays { get; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    /// <summary>The words of a policy that locks a view (the views show them instead of their buttons).</summary>
    public const string LockedConfiguration = "Von deiner Organisation festgelegt: Profile, Ausnahmen, Cookies und Einstellungen sind schreibgeschützt (Richtlinie LockConfiguration). Reinigen geht weiterhin.";
}
