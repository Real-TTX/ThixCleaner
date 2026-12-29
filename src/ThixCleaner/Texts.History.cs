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
        RunKind.Tweak => "sliders",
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
        RunItemKind.Preference => "sliders",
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
            return T("nur die Zusammenfassung", "summary only");
        }

        if (!run.HasBackup || run.BackupExpiresAt is not { } expiry)
        {
            return "";
        }

        return run.BackedUpBytes > 0 ? F("{0} bis {1}", "{0} until {1}", Ui.FormatSize(run.BackedUpBytes), Until(expiry)) : F("bis {0}", "until {0}", Until(expiry));
    }

    /// <summary>
    /// What a run's backup means now (the overview of a run): what "Rückgängig machen" does – until when, and the rules of the way back that apply to
    /// its items (<see cref="RevertRules"/>) – or why it is not possible.
    /// </summary>
    public static string RevertExplanation(CleanRun run)
    {
        if (run.IsRemote)
        {
            return F("Dieser Lauf stammt von „{0}“. Über die Cloud kommt nur seine Zusammenfassung – ohne Dateipfade, ohne Elemente. Rückgängig machen geht nur dort.",
                "This run comes from “{0}”. Only its summary comes through the cloud – without file paths, without items. It can only be undone there.", run.DeviceName);
        }

        var until = run.BackupExpiresAt is { } expiry
            ? F(" – bis {0}, dann läuft die Sicherung ab, und was noch darin liegt, kommt nicht mehr zurück",
                " – until {0}; then the backup expires, and what is still in it no longer comes back", Until(expiry))
            : "";
        var back = HistoryService.Items(run.Id).Where(IsChoosable).ToList();
        var taken = TakenPlace(back).Length > 0
            ? T(" Ist ein Platz inzwischen belegt, kommt die Datei daneben als „… (wiederhergestellt)“.",
                " If a place is taken by now, the file comes back next to it as “… (wiederhergestellt)”.")
            : "";
        return run.BackupState switch
        {
            BackupState.Backed or BackupState.Partial or BackupState.PartlyRestored => F(
                "„Rückgängig machen“ legt alles, was in der Sicherung liegt, an seinen Platz zurück{0}.{1}{2} Einzelne Elemente " +
                "holst du unter „Elemente“ zurück. Was ohne Sicherung entfernt wurde, bleibt weg.",
                "“Undo” puts everything in the backup back in its place{0}.{1}{2} You can bring back single items under “Items”. " +
                "What was removed without a backup stays gone.", until, taken, RevertRules(back)),
            BackupState.Restored => T("Alles, was sich zurückholen ließ, ist wieder an seinem Platz. Das Protokoll sagt, was wohin kam.",
                "Everything that could be brought back is in its place again. The log says what went where."),
            BackupState.Expired => T("Die Sicherung ist abgelaufen, der Platz ist wieder frei – dieser Lauf lässt sich nicht mehr rückgängig machen. Das Protokoll bleibt 90 Tage.",
                "The backup has expired and its space is free again – this run can no longer be undone. The log stays for 90 days."),
            BackupState.Deleted => T("Die Sicherung wurde gelöscht, der Platz ist wieder frei – dieser Lauf lässt sich nicht mehr rückgängig machen. Das Protokoll bleibt 90 Tage.",
                "The backup was deleted and its space is free again – this run can no longer be undone. The log stays for 90 days."),
            _ => T("Dieser Lauf hatte keine Sicherung (Einstellung „Nichts sichern“, nur Caches oder Endgültiges wie ein geleerter DNS-Cache) – er lässt sich nicht rückgängig machen.",
                "This run had no backup (setting “Back up nothing”, only caches or something permanent such as a flushed DNS cache) – it cannot be undone."),
        };
    }

    /// <summary>
    /// The question before a whole run goes back – "Rückgängig machen" of "Verlauf" and "Letzten Lauf rückgängig machen" of the tray ask the same: which
    /// run, what comes back from the backup (and where, when its place is taken), the rules of the way back for the kinds of items in it, and what
    /// does not come back (what went without a backup).
    /// </summary>
    public static string RevertQuestion(CleanRun run)
    {
        var items = HistoryService.Items(run.Id);
        var back = items.Where(IsChoosable).ToList();
        var gone = items.Count(item => item is { Outcome: RunItemOutcome.Removed, Revertible: false } && !HistoryService.IsCompanion(item));
        return F("„{0}“: {1}{2}", "“{0}”: {1}{2}", TitleOf(run), ComesBack(back), TakenPlace(back)) +
               RevertRules(back) + (gone > 0
                   ? F(" Nicht zurück kommt, was ohne Sicherung entfernt wurde: {0}.", " What was removed without a backup does not come back: {0}.",
                       Count(gone, T("Element", "item"), T("Elemente", "items")))
                   : "");
    }

    /// <summary>
    /// What goes back, with the verb of its number: "1 Element (2 MB) kommt aus der Sicherung an seinen Platz zurück." / "4 Elemente (1,20 GB) kommen
    /// aus der Sicherung an ihren Platz zurück." – without a size when nothing of it has one (the values of tweaks).
    /// </summary>
    public static string ComesBack(IReadOnlyCollection<RunItem> items)
    {
        var bytes = items.Sum(item => item.Bytes);
        var size = bytes > 0 ? $" ({Ui.FormatSize(bytes)})" : "";
        return items.Count == 1
            ? F("1 Element{0} kommt aus der Sicherung an seinen Platz zurück.", "1 item{0} comes back from the backup to its place.", size)
            : F("{0}{1} kommen aus der Sicherung an ihren Platz zurück.", "{0}{1} come back from the backup to their places.",
                Count(items.Count, T("Element", "item"), T("Elemente", "items")), size);
    }

    /// <summary>
    /// " Ist ein Platz inzwischen belegt, wird die Datei daneben als „… (wiederhergestellt)“ abgelegt." – only when a file can come back (never for a run
    /// of registry values and settings alone, such as a run of tweaks).
    /// </summary>
    private static string TakenPlace(IReadOnlyCollection<RunItem> items) =>
        items.Count == 0 || items.Any(item => RunSession.DataOf(item) is null && item.Kind != RunItemKind.Preference)
            ? T(" Ist ein Platz inzwischen belegt, wird die Datei daneben als „… (wiederhergestellt)“ abgelegt.",
                " If a place is taken by now, the file is put next to it as “… (wiederhergestellt)”.")
            : "";

    /// <summary>The notification after a revert: "1 Element von „…“ ist wieder da." / "4 Elemente von „…“ sind wieder da."</summary>
    public static string AreBack(int count, CleanRun run) => count == 1
        ? F("{0} von „{1}“ ist wieder da.", "{0} of “{1}” is back.", Count(count, T("Element", "item"), T("Elemente", "items")), TitleOf(run))
        : F("{0} von „{1}“ sind wieder da.", "{0} of “{1}” are back.", Count(count, T("Element", "item"), T("Elemente", "items")), TitleOf(run));

    /// <summary>
    /// The rules of the way back that apply to these items (docs/DESIGN.md › Revert), each only when such an item is there: a browser database gets the
    /// removed rows back into the database as it is now (newer bookmarks and history stay; the browser closed), a registry value or key written again
    /// since is never overwritten (that item fails), a recycle bin entry comes back only whole. Empty when none applies.
    /// </summary>
    public static string RevertRules(IReadOnlyCollection<RunItem> items)
    {
        var rules = new List<string>();
        if (items.Any(item => item.Kind == RunItemKind.DatabaseRows))
        {
            rules.Add(T("Cookies und Browserverlauf kommen als Einträge in die Datenbank, wie sie jetzt ist – was der Browser seitdem gespeichert hat " +
                        "(Lesezeichen, neuerer Verlauf), bleibt; der Browser muss dafür geschlossen sein.",
                        "Cookies and browser history come back as entries into the database as it is now – what the browser has saved since " +
                        "(bookmarks, newer history) stays; the browser must be closed for this."));
        }

        if (items.Any(item => RunSession.DataOf(item) is not null))
        {
            rules.Add(F("Ein Registry-Wert oder -Schlüssel, der seitdem neu geschrieben wurde, wird nie überschrieben – er bleibt, wie er jetzt ist, und " +
                        "das Element heißt „{0}“.",
                        "A registry value or key written again since is never overwritten – it stays as it is now, and the item is marked “{0}”.",
                        Of(RunItemOutcome.RestoreFailed)));
        }

        if (items.Any(item => item.Kind == RunItemKind.Preference))
        {
            rules.Add(F("Eine Einstellung von macOS, die seitdem geändert wurde, wird nie überschrieben – sie bleibt, wie sie jetzt ist, und das Element " +
                        "heißt „{0}“.",
                        "A macOS setting changed since is never overwritten – it stays as it is now, and the item is marked “{0}”.",
                        Of(RunItemOutcome.RestoreFailed)));
        }

        if (EffectRule(items) is { Length: > 0 } effects)
        {
            rules.Add(effects);
        }

        if (items.Any(item => HistoryService.OriginalPathOf(item) is not null))
        {
            rules.Add(T("Ein Eintrag des Papierkorbs kommt nur ganz zurück, mit seinen Angaben.",
                $"An entry of the {(Machine.IsWindows ? "Recycle Bin" : "Trash")} only comes back whole, with its details."));
        }

        return rules.Count == 0 ? "" : " " + string.Join(" ", rules);
    }

    /// <summary>An item that can still go back and that a person chooses (never the $I file of a recycle bin entry: it goes back with its entry).</summary>
    public static bool IsChoosable(RunItem item) =>
        item is { Revertible: true, Outcome: RunItemOutcome.Removed or RunItemOutcome.RestoreFailed } && !HistoryService.IsCompanion(item);

    /// <summary>
    /// When the next backup expires, written one way on every page (the overview, "Verlauf", the settings) after what the backups hold:
    /// " · die nächste Sicherung läuft am 7.12. ab" (empty when no backup has a deadline).
    /// </summary>
    public static string NextExpiry(HistoryTotals totals) =>
        totals.NextExpiry is { } expiry ? F(" · die nächste Sicherung läuft am {0} ab", " · the next backup expires on {0}", Until(expiry)) : "";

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
            if (data.Name.Length > 0 && TweakCatalog.FromCleanerId(item.CleanerId) is not null)
            {
                // a tweak's value or key is named by the tweak; the value's name stays in sight, so two values of one key never look alike
                var value = data.KeyBefore is not null ? "" : $" › {(data.ValueName.Length > 0 ? data.ValueName : T("(Standard)", "(Default)"))}";
                return (data.Name, Pages.ReviewSteps.Shorten(data.Key) + value);
            }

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

            return (data.ValueName.Length == 0 ? T("(Standard)", "(Default)") : data.ValueName, data.Key);
        }

        // a macOS setting of a tweak is named by the tweak, its domain and key are where it lives
        if (item.Kind == RunItemKind.Preference && TweakCatalog.FromCleanerId(item.CleanerId) is { } tweak)
        {
            return (tweak.Name, item.Location);
        }

        // a recycle bin / Trash entry is named as the person knows it, not "$RZ81KQ4.mp4" (the tool tip keeps the place in the recycle bin)
        if (HistoryService.OriginalPathOf(item) is { } original)
        {
            var file = MachinePath.GetFileName(original);
            var bin = Machine.IsWindows ? "Recycle Bin" : "Trash";
            return HistoryService.IsCompanion(item)
                ? (F("Angaben zu „{0}“", "Details of “{0}”", file), T("Papierkorb · kommt mit der Datei zurück", $"{bin} · comes back with the file"))
                : (file, F("Papierkorb · {0}", bin + " · {0}", MachinePath.GetParent(original)));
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
        return item.FileCount > 1 ? $"{size} · {Count(item.FileCount, T("Datei", "file"), T("Dateien", "files"))}" : size;
    }

    /// <summary>
    /// The outcome of an item as Verlauf says it: "Geändert" for a setting that was changed (a value of a tweak, a macOS preference, a registry value
    /// written anew – <see cref="RunSession.IsChange"/>), else the word of its outcome ("Entfernt", "Übersprungen" …).
    /// </summary>
    public static string OutcomeOf(RunItem item) =>
        item.Outcome == RunItemOutcome.Removed && RunSession.IsChange(item) ? Changed : Of(item.Outcome);

    /// <summary>The word of an item that changed a setting.</summary>
    public static string Changed => T("Geändert", "Changed");

    /// <summary>
    /// A run whose items have no size (tweaks, switched startup entries): Verlauf shows what it changed and "–", never "Bereinigt 0 B" or
    /// "0 B in der Sicherung".
    /// </summary>
    public static bool HasNoSizes(CleanRun run) => run.RemovedBytes == 0 && run.Kind is RunKind.Tweak or RunKind.Startup;

    /// <summary>"1,20 GB", or "–" for a run whose items have no size (the column "Bereinigt" of Verlauf).</summary>
    public static string RemovedOf(CleanRun run) => HasNoSizes(run) ? "–" : Ui.FormatSize(run.RemovedBytes);

    /// <summary>What a run without sizes changed: "5 Werte" (tweaks), "2 Elemente".</summary>
    public static string ChangedOf(CleanRun run, int count) => run.Kind == RunKind.Tweak
        ? Count(count, T("Wert", "value"), T("Werte", "values"))
        : Count(count, T("Element", "item"), T("Elemente", "items"));

    /// <summary>What a revert did: "6 Elemente wiederhergestellt." / "5 wiederhergestellt, 1 nicht – …".</summary>
    public static string RevertOutcome(RevertResult result)
    {
        // the $I file of a recycle bin entry goes back with it and is not counted as an element of its own (a failure always is)
        var restored = result.Items.Count(item => item.Outcome == RunItemOutcome.Restored && !HistoryService.IsCompanion(item));
        if (result.Failed == 0)
        {
            return restored == 0
                ? T("Es gab nichts zurückzulegen.", "There was nothing to put back.")
                : F("{0} wiederhergestellt.", "{0} restored.", Count(restored, T("Element", "item"), T("Elemente", "items")));
        }

        var first = result.Items.First(item => item.Outcome == RunItemOutcome.RestoreFailed);
        return F("{0} wiederhergestellt, {1} nicht – zum Beispiel {2}: {3} Die Elemente zeigen, was mit jedem geschah.",
            "{0} restored, {1} not – for example {2}: {3} The items show what happened to each.",
            Ui.FormatCount(restored), Ui.FormatCount(result.Failed), Core.Infrastructure.GermanText.Quoted(NameOf(first).Name), first.Message);
    }

    /// <summary>
    /// What of a plan does not fit into the backup and why – the limit of the settings or the free space of the drive of the backups (a backup never
    /// fills it): "1,20 GB passen nicht mehr in die Sicherung (höchstens 10,0 GB)." / "… – auf „Windows (C:)“ sind nur noch 3,10 GB frei, und das
    /// Laufwerk darf nicht volllaufen."
    /// Every confirmation that offers "Ohne Sicherung fortfahren" says it with these words.
    /// </summary>
    public static string DoesNotFit(BackupPlan plan)
    {
        var over = F("{0} passen nicht mehr in die Sicherung", "{0} no longer fit into the backup", Ui.FormatSize(plan.OverLimitBytes));
        if (!plan.IsShortOfSpace)
        {
            return F("{0} (höchstens {1}).", "{0} (at most {1}).", over, Ui.FormatSize(plan.LimitBytes));
        }

        var drive = plan.BackupDrive.Length > 0 ? F("„{0}“", "“{0}”", plan.BackupDrive) : T("dem Laufwerk der Sicherung", "the backup drive");
        return F("{0} – auf {1} sind nur noch {2} frei, und das Laufwerk darf nicht volllaufen.",
            "{0} – only {2} are free on {1}, and the drive must not fill up.", over, drive, Ui.FormatSize(plan.FreeBytes ?? 0));
    }

    /// <summary>The hint under a backup mode in the settings (what it means for the next clean).</summary>
    public static string BackupModeHint(BackupMode mode) => mode switch
    {
        BackupMode.All => T("Empfohlen. Jede Reinigung lässt sich rückgängig machen, solange ihre Sicherung da ist.",
            "Recommended. Every cleaning can be undone as long as its backup is there."),
        BackupMode.Important => T("Spart Platz in der Sicherung: Caches kommen nicht zurück, alles andere schon.",
            "Saves space in the backup: caches do not come back, everything else does."),
        _ => T("Nur wenn du ganz sicher bist – jede Bestätigung sagt dann „Endgültig“.", "Only if you are quite sure – every confirmation then says “Permanent”."),
    };

    /// <summary>"Bei der Anmeldung" needs no time; only "Wöchentlich" a weekday.</summary>
    public static bool HasTime(ScheduleKind kind) => kind is ScheduleKind.Daily or ScheduleKind.Weekly;

    /// <summary>The weekdays from Monday to Sunday (the German week).</summary>
    public static IReadOnlyList<DayOfWeek> Weekdays { get; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    /// <summary>The words of a policy that locks a view (the views show them instead of their buttons).</summary>
    public static string LockedConfiguration => T(
        "Von deiner Organisation festgelegt: Profile, Ausnahmen, Cookies und Einstellungen sind schreibgeschützt (Richtlinie LockConfiguration). Reinigen geht weiterhin.",
        "Set by your organization: profiles, exclusions, cookies and settings are read-only (policy LockConfiguration). Cleaning still works.");
}
