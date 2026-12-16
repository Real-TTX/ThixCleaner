using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Rückgängig machen": a whole run or chosen items go back (docs/DESIGN.md › Revert). Files and folders move back from the backup to their
/// place – when the place is taken now, next to it as "name (wiederhergestellt).ext"; the rows a clean removed from a browser database go back
/// into the database as it is now (never swapped back; the browser must be closed and closed cleanly); registry values and keys are written back
/// only while the place is as the change left it. Each item reports Restored or RestoreFailed with the reason; the run
/// becomes "Wiederhergestellt" or "Teilweise wiederhergestellt". Items that need administrator rights are named in
/// <see cref="RevertResult.NeedsAdmin"/> and go back through <see cref="RevertElevatedAsync"/>.
///
/// A feature whose items need their own way back (a login item of macOS) registers it: <see cref="RegisterHandler"/>.
/// </summary>
public static class RevertService
{
    /// <summary>The German reason of an item that needs administrator rights to go back (a constant: the tests take it); <see cref="AdminNeededText"/> is what is stored.</summary>
    public const string AdminNeeded = "Administratorrechte nötig.";

    private const string AdminNeededEnglish = "Administrator rights needed.";

    /// <summary>The reason of an item that needs administrator rights to go back, in the language in force.</summary>
    public static string AdminNeededText => T(AdminNeeded, AdminNeededEnglish);

    /// <summary>Whether a message is <see cref="AdminNeeded"/> in either language (the helper's result, a stored item of the program in the other one).</summary>
    public static bool IsAdminNeeded(string? message) => message is AdminNeeded or AdminNeededEnglish;

    private static readonly Dictionary<RunItemKind, Func<RunItem, string?>> Handlers = [];

    private static readonly Dictionary<RunKind, Func<IReadOnlyList<RunItem>, string?>> Guards = [];

    /// <summary>
    /// What a feature does not let go back (a policy: under DisableTweaks a run that set tweaks to their standard would apply them again): the guard
    /// returns null when the items may go back, else the German reason – then the revert is refused as a whole and nothing changes. Register it
    /// once, e.g. from a module initializer of the feature.
    /// </summary>
    public static void RegisterGuard(RunKind kind, Func<IReadOnlyList<RunItem>, string?> guard)
    {
        lock (Handlers)
        {
            Guards[kind] = guard;
        }
    }

    /// <summary>
    /// The way back for items of a kind that have neither a backup path nor registry data (a login item, a program): the handler returns null when
    /// it worked, else the German reason. Register it once, e.g. from a module initializer of the feature.
    /// </summary>
    public static void RegisterHandler(RunItemKind kind, Func<RunItem, string?> revert)
    {
        lock (Handlers)
        {
            Handlers[kind] = revert;
        }
    }

    /// <summary>Whether the run can be reverted here (its backup is on this device).</summary>
    public static bool CanRevert(CleanRun run) => run.HasBackup && !BackupService.IsActive(run.Id);

    /// <summary>Puts back everything of the run that can go back.</summary>
    public static RevertResult RevertRun(Guid runId) => Revert(runId, null);

    /// <summary>Puts back the chosen items of the run.</summary>
    public static RevertResult RevertItems(Guid runId, IReadOnlyCollection<Guid> itemIds) => Revert(runId, itemIds);

    /// <summary>
    /// Puts back items that need administrator rights through the elevated helper run (the system asks first). Like every revert it holds the lock of
    /// runs and reverts the whole time, the prompt included (<see cref="BackupService.BeginRevert"/>).
    /// </summary>
    public static async Task<RevertResult> RevertElevatedAsync(Guid runId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        using var gate = Begin(runId, out var run);
        var folder = BackupService.FolderOf(run)!;
        var all = CleanerStore.LoadItems(runId).Where(IsRevertible).ToList();
        var items = HistoryService.WithCompanions(all, all.Where(item => itemIds.Contains(item.Id)).ToList());
        if (items.Count == 0)
        {
            throw new BusinessException(T("Keines der ausgewählten Elemente kann wiederhergestellt werden.", "None of the selected items can be restored."));
        }

        EnsureAllowed(run, items);
        var job = new ElevationJob
        {
            RunId = runId,
            BackupFolder = folder,
            Operations = [new JobOperation { Kind = JobOperationKind.Restore, Items = items }],
        };
        var result = await ElevationService.RunJobAsync(job, cancellationToken).ConfigureAwait(false);
        var updated = result.Completed
            ? result.Items.Where(item => items.Any(original => original.Id == item.Id)).ToList()
            : items.Select(item => Failed(item, result.Declined ? T("Administratorrechte abgelehnt.", "Administrator rights declined.") : result.Error)).ToList();
        if (updated.Count > 0)
        {
            CleanerStore.SaveItems(updated);
        }

        var saved = Finish(run, folder, updated);
        return new RevertResult(saved, updated);
    }

    /// <summary>
    /// The beginning of every revert: the run must be there with its backup and complete; then the lock of runs and reverts is taken (one run or revert
    /// at a time in every ThixCleaner process – <see cref="RunBusyException"/> while another one holds it) and the run is read again under it: a pruning
    /// of another process that released the backup just before is seen, and nothing releases it from now on.
    /// </summary>
    private static IDisposable Begin(Guid runId, out CleanRun run)
    {
        var before = CleanerStore.Find<CleanRun>(runId) ?? throw new BusinessException(T("Diesen Lauf gibt es nicht mehr.", "This run no longer exists."));
        AccessGuard.EnsureBackupAvailable(before);
        if (BackupService.IsActive(before))
        {
            throw new BusinessException(T("Dieser Lauf ist noch nicht fertig.", "This run is not finished yet."));
        }

        var gate = BackupService.BeginRevert(runId);
        try
        {
            run = CleanerStore.Find<CleanRun>(runId) ?? throw new BusinessException(T("Diesen Lauf gibt es nicht mehr.", "This run no longer exists."));
            AccessGuard.EnsureBackupAvailable(run);
            return gate;
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    private static RevertResult Revert(Guid runId, IReadOnlyCollection<Guid>? itemIds)
    {
        using var gate = Begin(runId, out var run);
        var folder = BackupService.FolderOf(run)!;
        var all = CleanerStore.LoadItems(runId);
        var chosen = all.Where(item => IsRevertible(item) && (itemIds is null || itemIds.Contains(item.Id))).ToList();
        if (itemIds is not null)
        {
            // a recycle bin entry goes back with its $I file, never one of them alone
            chosen = HistoryService.WithCompanions(all.Where(IsRevertible).ToList(), chosen);
        }

        if (itemIds is not null && chosen.Count == 0)
        {
            throw new BusinessException(T("Keines der ausgewählten Elemente kann wiederhergestellt werden.", "None of the selected items can be restored."));
        }

        EnsureAllowed(run, chosen);
        var results = new List<RunItem>();
        var needsAdmin = new List<Guid>();
        foreach (var item in chosen)
        {
            var (updated, admin) = RevertItem(item, folder);
            results.Add(updated);
            if (admin)
            {
                needsAdmin.Add(item.Id);
            }
        }

        CleanerStore.SaveItems(results);
        var saved = Finish(run, folder, results);
        return new RevertResult(saved, results) { NeedsAdmin = needsAdmin };
    }

    /// <summary>
    /// One item back (also in the elevated helper, <paramref name="elevated"/>): the item with its new outcome, and whether (some of) it failed for
    /// missing rights – then the elevated helper puts back what is still in the backup.
    /// </summary>
    internal static (RunItem Item, bool NeedsAdmin) RevertItem(RunItem item, string backupFolder, bool elevated = false)
    {
        Outcome outcome;
        try
        {
            if (item.BackupPath.Length > 0)
            {
                // macOS: what belonged to another user, or goes into a folder the user may not write, is never moved by the user (it would come
                // back as the user's): the elevated helper puts it back with its owner
                outcome = !IsInBackup(item.BackupPath) ? new Outcome(T("Die Sicherung dieses Elements fehlt.", "The backup of this item is missing."))
                    : item.Kind == RunItemKind.DatabaseRows ? RestoreCopy(item, backupFolder)
                    : !elevated && MacOwnership.NeedsHelper(item, backupFolder) ? new Outcome(AdminNeededText, NeedsAdmin: true)
                    : RestoreFiles(item, backupFolder, asRoot: elevated || Machine.IsElevated);
            }
            else if (RunSession.DataOf(item) is { } data)
            {
                outcome = RestoreRegistry(item.CleanerId, data, elevated);
            }
            else if (elevated && HandlerOf(item.Kind) is not null)
            {
                // a feature's own way back (a login item, a preference of macOS) never needs administrator rights: the helper never runs it – as root
                // it would act on root's own settings with a value a forged job names
                outcome = new Outcome(T("Das stellt der Hilfsprozess nicht wieder her – es braucht keine Administratorrechte.",
                    "The helper does not restore this – it needs no administrator rights."));
            }
            else if (HandlerOf(item.Kind) is { } handler)
            {
                // a feature's value changed since is final, like the registry's
                var reason = handler(item);
                outcome = new Outcome(reason, Final: reason == ChangedSince);
            }
            else
            {
                outcome = new Outcome(T("Dafür gibt es keine Sicherung.", "There is no backup for this."));
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (Failed(item, AdminNeededText), true);
        }
        catch (IOException exception)
        {
            outcome = new Outcome(F("In Verwendung oder gesperrt ({0}).", "In use or locked ({0}).", exception.Message.Trim()));
        }

        if (outcome.Failure is { } failure)
        {
            // a failure for good (the place changed since): the item stays as it is, nothing offers it again
            var failed = outcome.Final ? item with { Outcome = RunItemOutcome.RestoreFailed, Revertible = false, Message = failure, UpdateDate = AppClock.Stamp() }
                : Failed(item, failure);
            return (failed, outcome.NeedsAdmin || IsAdminNeeded(failure));
        }

        var message = outcome.Note ?? T("Wiederhergestellt.", "Restored.");
        return (item with { Outcome = RunItemOutcome.Restored, Revertible = false, Message = message, UpdateDate = AppClock.Stamp() }, false);
    }

    /// <summary>What putting one item back did: the reason it failed (null: it worked), a note, missing rights, and whether it failed for good.</summary>
    private readonly record struct Outcome(string? Failure, string? Note = null, bool NeedsAdmin = false, bool Final = false);

    /// <summary>A backup path of an item lies in its backup folder (items/…, no "." or ".."): nothing outside is ever read or moved.</summary>
    private static bool IsInBackup(string backupPath) =>
        backupPath.StartsWith("items/", StringComparison.Ordinal) && !MachinePath.Segments("/" + backupPath).Any(segment => segment is "." or "..");

    /// <summary>"name (wiederhergestellt).ext", "name (wiederhergestellt 2).ext" … – the first free name next to a taken place.</summary>
    public static string FreeName(string path)
    {
        if (Machine.Files.Info(path) is null)
        {
            return path;
        }

        var parent = MachinePath.GetParent(path) ?? throw new IOException($"{path} has no folder.");
        var stem = MachinePath.GetNameWithoutExtension(path);
        var extension = MachinePath.GetExtension(path);
        for (var number = 1; ; number++)
        {
            var name = number == 1 ? $"{stem} (wiederhergestellt){extension}" : $"{stem} (wiederhergestellt {number}){extension}";
            var candidate = MachinePath.Combine(parent, name);
            if (Machine.Files.Info(candidate) is null)
            {
                return candidate;
            }
        }
    }

    private static bool IsRevertible(RunItem item) => item is { Revertible: true, Outcome: RunItemOutcome.Removed or RunItemOutcome.RestoreFailed };

    private static Func<RunItem, string?>? HandlerOf(RunItemKind kind)
    {
        lock (Handlers)
        {
            return Handlers.GetValueOrDefault(kind);
        }
    }

    /// <summary>The guard of the run's kind refuses the items (<see cref="RegisterGuard"/>): the whole revert is refused, nothing changes.</summary>
    private static void EnsureAllowed(CleanRun run, IReadOnlyList<RunItem> items)
    {
        Func<IReadOnlyList<RunItem>, string?>? guard;
        lock (Handlers)
        {
            guard = Guards.GetValueOrDefault(run.Kind);
        }

        if (guard?.Invoke(items) is { } refusal)
        {
            throw new BusinessException(refusal);
        }
    }

    private static RunItem Failed(RunItem item, string reason) =>
        item with { Outcome = RunItemOutcome.RestoreFailed, Revertible = true, Message = reason, UpdateDate = AppClock.Stamp() };

    /// <summary>
    /// A file, link or folder back from items/&lt;id&gt;/&lt;name&gt;; a folder is merged file by file into its place. <paramref name="asRoot"/> (the
    /// elevated helper): on macOS the folders it makes again get the owner and mode of the item's record (<see cref="MacOwnership.Settle"/>).
    /// </summary>
    private static Outcome RestoreFiles(RunItem item, string backupFolder, bool asRoot)
    {
        if (SafetyGuard.CheckChosenFolder(item.Location) is { } protection)
        {
            // nothing is ever written into a protected tree (System32, Program Files, ThixCleaner's data …), whatever a journal or a job says
            return new Outcome(protection);
        }

        var trace = asRoot && Machine.IsMacOS ? new RestoreTrace() : null;
        var source = MachinePath.Combine(backupFolder, item.BackupPath);
        var entry = Machine.Files.Info(source);
        if (entry is null)
        {
            // an empty folder of an older run never had a folder in the backup: it is simply made again
            if (item is { Kind: RunItemKind.Folder, FileCount: 0 } && Machine.Files.Info(item.Location) is null)
            {
                MakeFolder(item.Location, trace);
                return new Outcome(null, Settled(backupFolder, item, trace));
            }

            return new Outcome(T("Die Sicherung dieses Elements fehlt.", "The backup of this item is missing."));
        }

        if (!entry.IsFolder)
        {
            var target = FreeName(item.Location);
            MakeFolder(MachinePath.GetParent(target)!, trace);
            Machine.Files.MoveFile(source, target);
            trace?.Files.Add(("", target));
            var placed = MachinePath.AreEqual(target, item.Location) ? null
                : F("Wiederhergestellt als „{0}“ (der Platz war belegt).", "Restored as “{0}” (the place was taken).", MachinePath.GetFileName(target));
            return new Outcome(null, Joined(placed, Settled(backupFolder, item, trace)));
        }

        var entries = Machine.Files.Enumerate(source, recursive: true).ToList();
        int moved = 0, failed = 0, denied = 0, renamed = 0;
        MakeFolder(item.Location, trace);
        foreach (var child in entries)
        {
            var relative = MachinePath.Relative(child.Path, source);
            var target = MachinePath.Combine(item.Location, relative);
            try
            {
                if (child.IsFolder)
                {
                    if (Machine.Files.Info(target) is null)
                    {
                        MakeFolder(target, trace);
                    }

                    continue;
                }

                var free = FreeName(target);
                MakeFolder(MachinePath.GetParent(free)!, trace);
                Machine.Files.MoveFile(child.Path, free);
                trace?.Files.Add((relative, free));
                moved++;
                renamed += MachinePath.AreEqual(free, target) ? 0 : 1;
            }
            catch (UnauthorizedAccessException)
            {
                denied++;
            }
            catch (IOException)
            {
                failed++;
            }
        }

        foreach (var folder in entries.Where(child => child.IsFolder).Select(child => child.Path).OrderByDescending(path => path.Length))
        {
            Machine.Files.DeleteEmptyFolder(folder);
        }

        Machine.Files.DeleteEmptyFolder(source);
        var settled = Settled(backupFolder, item, trace);
        if (denied > 0 && moved == 0 && failed == 0)
        {
            return new Outcome(AdminNeededText, NeedsAdmin: true);
        }

        if (denied + failed > 0)
        {
            // what was denied is still in the backup: the elevated helper puts it back (NeedsAdmin), whatever went back now stays
            return new Outcome(Joined(F("{0} von {1} konnten nicht zurückgelegt werden", "{0} of {1} could not be put back",
                                   GermanText.Count(denied + failed), GermanText.Count(denied + failed + moved, T("Datei", "file"), T("Dateien", "files"))) +
                               (denied > 0 ? T(" (Administratorrechte nötig).", " (administrator rights needed).") : T(" (in Verwendung).", " (in use).")), settled),
                NeedsAdmin: denied > 0);
        }

        // the name "… (wiederhergestellt)" is the file's name on the disk (German in both languages)
        var renamedNote = renamed > 0
            ? F("Wiederhergestellt – {0} daneben als „… (wiederhergestellt)“, der Platz war belegt.", "Restored – {0} next to it as “… (wiederhergestellt)”, the place was taken.",
                GermanText.Count(renamed, T("Datei", "file"), T("Dateien", "files")))
            : null;
        return new Outcome(null, Joined(renamedNote, settled));
    }

    /// <summary>A folder made for a restore – as root on macOS remembered, so it gets the owner of the record.</summary>
    private static void MakeFolder(string path, RestoreTrace? trace)
    {
        if (trace is null)
        {
            Machine.Files.CreateFolder(path);
            return;
        }

        trace.MakeFolder(path);
    }

    private static string? Settled(string backupFolder, RunItem item, RestoreTrace? trace) => trace is null ? null : MacOwnership.Settle(backupFolder, item, trace);

    private static string? Joined(string? first, string? second) => first is null ? second : second is null ? first : $"{first} {second}";

    /// <summary>
    /// A browser database (cookies, history) back: the rows the clean removed go into the database as it is NOW – what the browser wrote since
    /// (bookmarks, logins, newer history) stays, the file is never swapped back. Only while the browser is closed and closed cleanly (no
    /// write-ahead log or journal next to it), never into a protected place.
    /// </summary>
    private static Outcome RestoreCopy(RunItem item, string backupFolder)
    {
        if (SafetyGuard.CheckChosenFolder(item.Location) is { } protection)
        {
            return new Outcome(protection);
        }

        var cleaner = CleanerCatalog.ById(item.CleanerId);
        if (cleaner is null || cleaner.Action is not (CleanerAction.BrowserCookies or CleanerAction.BrowserHistory))
        {
            return new Outcome(T("Diese Datenbank kennt ThixCleaner nicht – sie wird nicht verändert.", "ThixCleaner does not know this database – it is not changed."));
        }

        if (cleaner.BlockingProcesses.FirstOrDefault(Machine.Processes.IsRunning) is { } running)
        {
            return new Outcome(F("Bitte zuerst „{0}“ schließen und dann noch einmal.", "Please close “{0}” first, then try again.", running));
        }

        if (BrowserData.OpenJournalOf(item.Location) is { } journal)
        {
            return new Outcome(F("Die Datenbank ist noch geöffnet ({0}) – bitte {1} einmal starten und wieder beenden, dann noch einmal.",
                "The database is still open ({0}) – please start {1} once and quit it again, then try again.", MachinePath.GetFileName(journal), cleaner.Group));
        }

        var source = MachinePath.Combine(backupFolder, item.BackupPath);
        if (!Machine.Files.FileExists(source))
        {
            return new Outcome(T("Die Sicherung dieses Elements fehlt.", "The backup of this item is missing."));
        }

        var keepAs = MachinePath.Combine(MachinePath.GetParent(source)!, $"vor der Wiederherstellung – {MachinePath.GetFileName(source)}");
        var failure = BrowserData.RestoreRows(cleaner.Action, item.Location, source, keepAs, out var note);
        if (failure is not null)
        {
            return new Outcome(failure);
        }

        return new Outcome(null, note ?? (cleaner.Action == CleanerAction.BrowserCookies
            ? T("Wiederhergestellt – die entfernten Cookies sind zurück, neuere bleiben.", "Restored – the removed cookies are back, newer ones stay.")
            : T("Wiederhergestellt – der entfernte Verlauf ist zurück, Neueres (auch Lesezeichen) bleibt.",
                "Restored – the removed history is back, anything newer (bookmarks too) stays.")));
    }

    /// <summary>
    /// A registry item back (<see cref="WriteRegistryBack"/>). With administrator rights – the helper, or the app run as administrator – an item below
    /// HKLM goes back only when <see cref="ElevationService.AllowsRestore"/> says so: at a place of a feature only that feature's change an elevated
    /// ThixCleaner made and recorded (its receipt, <see cref="HelperReceipts"/>), at a place that is the helper's only because of a tweak exactly what
    /// the catalog's tweak changed. A write Windows refuses below HKCU is a value it protects from programs: administrator rights would not help (the
    /// helper never writes HKCU), so it is never escalated.
    /// </summary>
    private static Outcome RestoreRegistry(string cleanerId, RegistryItemData data, bool elevated)
    {
        var asAdministrator = (elevated || Machine.IsElevated) && IsMachineKey(data.Key);
        if (asAdministrator && !ElevationService.AllowsRestore(cleanerId, data))
        {
            return new Outcome(ElevationService.IsFeaturePlace(data.Key)
                ? F("„{0}“ wird mit Administratorrechten nur zurückgeschrieben, was ThixCleaner dort selbst geändert hat – dafür fehlt der " +
                    "Beleg (etwa bei einem Lauf einer älteren Version). Der Wert davor steht in registry.reg der Sicherung.",
                    "With administrator rights, “{0}” is only written back where ThixCleaner changed it itself – the record of that is missing " +
                    "(for example for a run of an older version). The value before is in registry.reg of the backup.", data.Key)
                : F("„{0}“ wird so nicht zurückgeschrieben.", "“{0}” is not written back this way.", data.Key));
        }

        Outcome outcome;
        try
        {
            outcome = WriteRegistryBack(data, elevated);
        }
        catch (Exception exception) when ((exception is UnauthorizedAccessException or System.Security.SecurityException) && IsUserKey(data.Key))
        {
            return new Outcome(ProtectedByWindowsText);
        }

        if (asAdministrator && outcome.Failure is null && ElevationService.IsFeaturePlace(data.Key))
        {
            HelperReceipts.Forget(data);
        }

        return outcome;
    }

    private static bool IsMachineKey(string key)
    {
        try
        {
            return RegistryPath.Hive(key) == "HKLM";
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The reason of a value below HKCU that Windows does not let programs change (applying or putting back): never tried as administrator.</summary>
    internal const string ProtectedByWindows = "Windows lässt diesen Wert nicht von Programmen ändern – er bleibt, wie er ist.";

    /// <summary><see cref="ProtectedByWindows"/> (German, a constant: TweakService and the tests take it) in the language in force – what an item stores.</summary>
    internal static string ProtectedByWindowsText => T(ProtectedByWindows, "Windows doesn’t let programs change this value – it stays as it is.");

    private static bool IsUserKey(string key)
    {
        try
        {
            return RegistryPath.Hive(key) == "HKCU";
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// A registry value or key as it was before (a value that did not exist before a change is deleted again) – but only while the place is as the
    /// change left it: a value that was written again since (a program installed anew) is never overwritten, a key that exists again never merged.
    /// </summary>
    private static Outcome WriteRegistryBack(RegistryItemData data, bool elevated)
    {
        if (!Machine.IsWindows)
        {
            return new Outcome(T("Die Registry gibt es nur unter Windows.", "The registry exists only on Windows."));
        }

        if (SafetyGuard.CheckRegistryValue(data.Key, data.ValueName) is { } refusal)
        {
            return new Outcome(refusal);
        }

        if (data.KeyBefore is { } key)
        {
            // every key of the snapshot must lie in the item's key and pass the rules of a key (a forged journal writes nowhere else)
            if (KeysOf(key).FirstOrDefault(sub => !RegistryPath.IsAtOrInside(sub, data.Key) || SafetyGuard.CheckRegistryKey(sub) is not null
                                                  || elevated && !ElevationService.IsJobRegistryKey(sub)) is { } outside)
            {
                return new Outcome(F("„{0}“ wird nicht zurückgeschrieben.", "“{0}” is not written back.", outside));
            }

            if (!data.Partial && Machine.Registry.KeyExists(key.Key))
            {
                return new Outcome(ChangedSince, Final: true);
            }

            RegistrySnapshots.Restore(Machine.Registry, key);
            return new Outcome(null);
        }

        if (elevated && !ElevationService.IsJobRegistryKey(data.Key))
        {
            return new Outcome(F("„{0}“ wird nicht zurückgeschrieben.", "“{0}” is not written back.", data.Key));
        }

        if (data.Before is { } before && !before.Name.Equals(data.ValueName, StringComparison.OrdinalIgnoreCase))
        {
            return new Outcome(T("Die Daten dieses Elements passen nicht zusammen.", "The data of this item does not fit together."));
        }

        // the value must still be what the change left: the new value (After), or none when it was removed – one written since that cannot be read is
        // not "none"
        var now = Machine.Registry.GetValue(data.Key, data.ValueName);
        if (!RegistrySnapshots.SameData(now, data.After) || RegistrySnapshots.IsUnreadable(Machine.Registry, data.Key, data.ValueName, now))
        {
            return new Outcome(ChangedSince, Final: true);
        }

        if (data.Before is { } value)
        {
            Machine.Registry.SetValue(data.Key, value);
        }
        else
        {
            Machine.Registry.DeleteValue(data.Key, data.ValueName);
            RemoveCreatedKeys(data, elevated);
        }

        return new Outcome(null);
    }

    /// <summary>
    /// The keys the change made (<see cref="RegistryItemData.CreatedKeys"/>) go again, the deepest first – each only while it holds nothing, lies
    /// above the item's key and passes the rules of a key (the helper: only its own places). A key that holds something now stays, and so do its
    /// parents.
    /// </summary>
    private static void RemoveCreatedKeys(RegistryItemData data, bool elevated)
    {
        foreach (var key in data.CreatedKeys.Where(created => IsAbove(created, data.Key)).OrderByDescending(RegistryPath.Depth))
        {
            if (SafetyGuard.CheckRegistryKey(key) is not null || elevated && !ElevationService.IsJobRegistryKey(key))
            {
                return;
            }

            if (!Machine.Registry.KeyExists(key))
            {
                continue;
            }

            if (Machine.Registry.ValueNames(key).Count > 0 || Machine.Registry.SubKeyNames(key).Count > 0)
            {
                return;
            }

            try
            {
                Machine.Registry.DeleteKey(key);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // the value is back as it was; an empty key that stays changes nothing
                Log.Warning($"The empty key {key} could not be removed after the revert: {exception.Message}");
                return;
            }
        }
    }

    /// <summary>The created key is the item's key or one of its parents (a journal that names anything else is not followed).</summary>
    private static bool IsAbove(string created, string key)
    {
        try
        {
            return RegistryPath.IsAtOrInside(key, created);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The reason of a value or key that was changed since the run (final: nothing offers it again).</summary>
    internal static string ChangedSince => T("Seit der Änderung verändert – nicht zurückgeschrieben (der Wert von heute bleibt).",
        "Changed since – not written back (today’s value stays).");

    private static IEnumerable<string> KeysOf(RegistryKeySnapshot snapshot) => [snapshot.Key, .. snapshot.SubKeys.SelectMany(KeysOf)];

    /// <summary>
    /// The run after a revert: its state and the bytes still in the backup; the protocol and the journal say what went back. The run is read again
    /// (a backup released meanwhile stays released).
    /// </summary>
    private static CleanRun Finish(CleanRun run, string folder, IReadOnlyList<RunItem> changed)
    {
        run = CleanerStore.Find<CleanRun>(run.Id) ?? run;
        var all = CleanerStore.LoadItems(run.Id);
        var remaining = all.Where(item => item is { Revertible: true, Outcome: RunItemOutcome.Removed or RunItemOutcome.RestoreFailed }).ToList();
        var restored = all.Count(item => item.Outcome == RunItemOutcome.Restored);
        var released = run.BackupState is BackupState.Expired or BackupState.Deleted;
        var state = released ? run.BackupState : restored == 0 ? run.BackupState : remaining.Count == 0 ? BackupState.Restored : BackupState.PartlyRestored;
        var updated = run with
        {
            BackupState = state,
            BackedUpBytes = released ? 0 : remaining.Where(item => item.BackedUp).Sum(item => item.Bytes),
            UpdateDate = AppClock.Stamp(),
        };
        CleanerStore.Save(updated);
        try
        {
            var lines = changed.Select(item =>
                $"{GermanText.ProtocolStamp(AppClock.Now)}  {(item.Outcome == RunItemOutcome.Restored ? "Wiederhergestellt" : "Nicht wiederhergestellt")}: {item.Location} – {item.Message}");
            Machine.Files.AppendAllText(MachinePath.Combine(folder, "log.txt"), string.Join(Environment.NewLine, lines) + Environment.NewLine);
            var journal = new BackupJournal { Run = updated, Items = all };
            Machine.Files.WriteAllText(MachinePath.Combine(folder, "journal.json"),
                JsonSerializer.Serialize(journal, CleanerStore.ReadableJson));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The protocol of run {run.Id} could not be written after the revert: {exception.Message}");
        }

        DataEvents.Raise(EntityKind.Run, run.Id);
        return updated;
    }
}
