using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The golden rule of docs/DESIGN.md: every change is a run with a journal and – by default – a backup. <see cref="BeginRun"/> opens a run and its
/// backup folder (&lt;backups&gt;/&lt;yyyyMMdd-HHmmss&gt;-&lt;run id&gt;/ with items/, journal.json, registry.reg, log.txt); the features remove and
/// change through the <see cref="RunSession"/>. <see cref="Plan"/> is the pre-check the confirmation shows (what goes into the backup, what goes
/// without, what does not fit). Backups expire after BackupRetentionDays or – oldest first – when all together exceed BackupMaxBytes
/// (<see cref="Prune"/>); then the items go, the journal and the protocol stay for <see cref="ProtocolRetentionDays"/> days.
/// </summary>
public static class BackupService
{
    /// <summary>How long the journal and the protocol of a run stay after its backup is gone.</summary>
    public const int ProtocolRetentionDays = 90;

    private static readonly object Gate = new();
    private static readonly HashSet<Guid> ActiveRuns = [];
    private static readonly HashSet<Guid> RevertingRuns = [];

    /// <summary>What always stays free on the drive of the backups: 1 GB – on a small drive 5 % of it.</summary>
    public const long SpaceMarginBytes = 1L << 30;

    /// <summary>
    /// The pre-check of a run: with the backup mode and the limit, what goes into the backup, what goes without (by the mode; re-creatable things
    /// over the limit), what cannot be backed up (the person decides), and how much of older backups will be released. The limit is the smaller
    /// of the setting and what the drive of the backups can still take (<see cref="SpaceForBackup"/>): a shortfall of the drive is answered like the
    /// limit, so a run never fills that drive.
    /// </summary>
    public static BackupPlan Plan(IEnumerable<BackupNeed> needs)
    {
        var list = needs.ToList();
        var mode = AccessGuard.EffectiveBackupMode;
        var limit = SettingsService.Get().BackupMaxBytes;
        var space = SpaceForBackup();
        var room = space is { } drive ? Math.Min(limit, drive.Usable) : limit;
        var total = list.Sum(need => need.Bytes);
        var wanted = list.Where(need => need.CanBackUp && mode switch
        {
            BackupMode.None => false,
            BackupMode.Important => !need.Recreatable,
            _ => true,
        }).ToList();
        var wantedBytes = wanted.Sum(need => need.Bytes);
        long recreatableOver = 0;
        long over = 0;
        var backup = wantedBytes;
        if (wantedBytes > room)
        {
            // re-creatable things go without a backup first; the rest fills the limit in the order of the run, as RunSession decides it: a need that
            // no longer fits goes whole without a backup – only many files (a folder, a rule) are backed up one by one while the limit lasts
            var required = AccessPolicy.IsBackupRequired;
            recreatableOver = required ? 0 : wanted.Where(need => need.Recreatable).Sum(need => need.Bytes);
            backup = 0;
            var left = room;
            foreach (var need in wanted.Where(need => required || !need.Recreatable))
            {
                if (need.Bytes <= left)
                {
                    backup += need.Bytes;
                    left -= need.Bytes;
                }
                else if (need.Divisible)
                {
                    backup += left;
                    over += need.Bytes - left;
                    left = 0;
                }
                else
                {
                    over += need.Bytes;
                }
            }
        }

        var released = Math.Max(0, TotalBytes() + backup - limit);
        return new BackupPlan
        {
            Mode = mode,
            LimitBytes = limit,
            SpaceBytes = space?.Usable,
            FreeBytes = space?.Drive.FreeBytes,
            BackupDrive = space is { } named ? DiskAnalyzerService.LabelOf(named.Drive) : "",
            TotalBytes = total,
            BackupBytes = backup,
            DirectBytes = total - wantedBytes,
            RecreatableOverLimitBytes = recreatableOver,
            OverLimitBytes = over,
            ReleasedBytes = released,
        };
    }

    /// <summary>
    /// The drive of the backup folder and what it can still take for a backup: its free space less <see cref="SpaceMarginBytes"/> (5 % of a small
    /// drive). Null when the machine cannot tell (then only the limit counts). Older backups released after a run do not count: during the run they
    /// are still there.
    /// </summary>
    public static (DriveSpace Drive, long Usable)? SpaceForBackup()
    {
        DriveSpace? drive;
        try
        {
            drive = Machine.Files.DriveOf(Machine.BackupFolder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (drive is null)
        {
            return null;
        }

        var margin = Math.Min(SpaceMarginBytes, drive.TotalBytes / 20);
        return (drive, Math.Max(0, drive.FreeBytes - margin));
    }

    /// <summary>
    /// Opens a run: the row (outcome Running), the backup folder and the protocol. Runs the program ended in the middle of are closed as cancelled
    /// first. Under the policy RequireBackup "Ohne Sicherung fortfahren" is refused. One run or revert at a time: the run takes the lock of runs and
    /// reverts (<see cref="WorkLock"/>) here – atomically, whatever a caller looked at before – and holds it until it is complete; while another run,
    /// revert or pruning of this or another ThixCleaner process holds it, <see cref="RunBusyException"/> (nothing was changed).
    /// </summary>
    public static RunSession BeginRun(RunStart start)
    {
        if (start.AllowWithoutBackup)
        {
            AccessGuard.EnsureRemovalWithoutBackupAllowed();
        }

        var work = TakeWork(KindText(start.Kind));
        try
        {
            return OpenRun(start, work);
        }
        catch
        {
            work.Dispose();
            throw;
        }
    }

    /// <summary>The run of <see cref="BeginRun"/>, opened under its lock (the session gives the lock back when it completes).</summary>
    private static RunSession OpenRun(RunStart start, IDisposable work)
    {
        CloseInterruptedRuns();
        var settings = SettingsService.Get();
        // read before the run is made: once its row exists and it is active, nothing may fail before the session that completes it is there
        var mode = AccessGuard.EffectiveBackupMode;
        var rules = RemovalRules.Current(start.ExcludePatterns);
        var now = AppClock.Stamp();
        var run = new CleanRun
        {
            Kind = start.Kind,
            ProfileName = start.ProfileName,
            Trigger = start.Trigger,
            StartedAt = now,
            DeviceName = Machine.ComputerName,
            Outcome = RunOutcome.Running,
            CreateDate = now,
            UpdateDate = now,
        };
        run = run with { BackupFolder = $"{now.ToLocalTime():yyyyMMdd-HHmmss}-{run.Id.ToString("N")[..8]}" };
        var folder = MachinePath.Combine(Machine.BackupFolder, run.BackupFolder);
        Machine.Files.CreateFolder(folder);
        lock (Gate)
        {
            ActiveRuns.Add(run.Id);
        }

        if (Machine.IsThisComputer)
        {
            // other ThixCleaner processes (the tray, the window, "--clean") see the run is alive
            RunLock.Take(run.Id, folder);
        }

        try
        {
            CleanerStore.Save(run, SyncState.LocalOnly);
        }
        catch
        {
            // no row, no run: nothing stays active (an update would wait for it forever) and no empty backup folder is left behind (the lock
            // deletes itself when it is released)
            lock (Gate)
            {
                ActiveRuns.Remove(run.Id);
            }

            RunLock.Release(run.Id);
            try
            {
                Machine.Files.DeleteEmptyFolder(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Infrastructure.Log.Warning($"The empty backup folder {folder} could not be removed: {exception.Message}");
            }

            throw;
        }

        // the budget of the backup: the limit – or less when the drive of the backups has less room (a run never fills that drive)
        var budget = settings.BackupMaxBytes;
        string? driveName = null;
        if (SpaceForBackup() is { } space && space.Usable < budget)
        {
            budget = space.Usable;
            driveName = DiskAnalyzerService.LabelOf(space.Drive);
        }

        var session = new RunSession(run, folder, start, mode, budget, settings.BackupRetentionDays, rules, persist: true)
        {
            FullDriveName = driveName,
            Work = work,
        };
        var profile = start.ProfileName.Length > 0 ? $", Profil „{start.ProfileName}“" : "";
        var modeText = session.Mode switch
        {
            BackupMode.None => "nichts sichern",
            BackupMode.Important => "nur Wichtiges sichern",
            _ => "alles sichern",
        };
        var room = driveName is null ? "" : $"; auf „{driveName}“ ist nur Platz für {GermanText.Size(budget)}";
        session.Log($"ThixCleaner {AppInfo.Version} auf {Machine.ComputerName}: {KindText(start.Kind)}{profile} – {modeText} " +
                    $"(höchstens {GermanText.Size(settings.BackupMaxBytes)}, {settings.BackupRetentionDays} Tage{room}).");
        DataEvents.Raise(EntityKind.Run, run.Id);
        return session;
    }

    /// <summary>All backups of this device together (bytes, what lies in them now).</summary>
    public static long TotalBytes() => LocalRuns().Where(run => run.HasBackup).Sum(run => run.BackedUpBytes);

    /// <summary>The full path of a run's backup folder (null for a run of another device or without one).</summary>
    public static string? FolderOf(CleanRun run) => run.IsRemote || run.BackupFolder.Length == 0 ? null : MachinePath.Combine(Machine.BackupFolder, run.BackupFolder);

    /// <summary>Whether the run is still in progress in this process.</summary>
    public static bool IsActive(Guid runId)
    {
        lock (Gate)
        {
            return ActiveRuns.Contains(runId);
        }
    }

    /// <summary>Whether the run is still in progress – in this process or in another ThixCleaner process (its lock is held there).</summary>
    public static bool IsActive(CleanRun run) =>
        IsActive(run.Id) || Machine.IsThisComputer && FolderOf(run) is { } folder && RunLock.IsHeldElsewhere(run.Id, folder);

    /// <summary>
    /// A quick hint (the tray's state, the schedule, "--clean"): whether a run or a revert is in progress now – in this process, or in another ThixCleaner
    /// process (the lock of runs and reverts or a run's running.lock is held there). Only a hint: what decides is the lock <see cref="BeginRun"/> and
    /// <see cref="BeginRevert"/> take, which answers <see cref="RunBusyException"/>.
    /// </summary>
    public static bool IsAnyRunActive()
    {
        lock (Gate)
        {
            if (ActiveRuns.Count > 0 || RevertingRuns.Count > 0)
            {
                return true;
            }
        }

        return WorkLock.Current.IsHeld || LocalRuns().Any(run => run.Outcome == RunOutcome.Running && IsActive(run));
    }

    /// <summary>
    /// The housekeeping of the schedule (the tray process, every hour): expired backups are released (<see cref="Prune"/>) – but never while a run or a
    /// revert is in progress (here or in another ThixCleaner process, "--clean" of a task): then null, and the next look tries again. A failure is logged,
    /// never thrown (an empty result: it was tried).
    /// </summary>
    public static PruneResult? PruneWhenIdle()
    {
        if (IsAnyRunActive())
        {
            return null;
        }

        try
        {
            return Prune();
        }
        catch (RunBusyException)
        {
            // a run or a revert began right after the look
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Infrastructure.Log.Warning($"The backups could not be pruned: {exception.Message}");
            return new PruneResult(0, 0, 0);
        }
    }

    /// <summary>
    /// A revert of the run begins: it takes the lock of runs and reverts (<see cref="WorkLock"/>) – no run, other revert or pruning of this or another
    /// ThixCleaner process goes on meanwhile, so nothing releases the backup it reads – and holds it until the returned gate is disposed (also while the
    /// system asks for administrator rights). <see cref="RunBusyException"/> while another one holds it.
    /// </summary>
    public static IDisposable BeginRevert(Guid runId)
    {
        var work = TakeWork("Rückgängig");
        lock (Gate)
        {
            RevertingRuns.Add(runId);
        }

        return new RevertGate(runId, work);
    }

    /// <summary>
    /// The lock of runs and reverts for a job of the backups that must not run beside one (deleting all backups): one at a time, here and in every other
    /// ThixCleaner process with this data folder; <see cref="RunBusyException"/> while another one holds it. Dispose to give it back.
    /// </summary>
    internal static IDisposable Exclusive(string what) => TakeWork(what);

    /// <summary>
    /// This process gave the lock of runs and reverts back (a run completed, a revert, a pruning or a deletion of backups ended) – raised on that thread
    /// once the lock is free. <see cref="IsAnyRunActive"/> counts a revert and the lock as "in progress", and their last change of data is raised while
    /// they still hold it: whoever shows that state (the tray) looks again now instead of showing "in progress" until its next look.
    /// </summary>
    public static event EventHandler? WorkEnded;

    /// <summary>Takes the lock of runs and reverts, or <see cref="RunBusyException"/>; disposed, it gives it back and raises <see cref="WorkEnded"/>.</summary>
    private static IDisposable TakeWork(string what) => new Work(WorkLock.Current.TryTake(what) ?? throw new RunBusyException());

    /// <summary>
    /// A feature's run ended by an error nobody expected (a full disk, a locked database): the protocol says so and the run is completed with
    /// errors – never left "running" (not revertible, its journal unwritten) until the program starts again. The caller rethrows.
    /// </summary>
    public static void Abort(RunSession session, Exception exception)
    {
        if (session.IsCompleted)
        {
            return;
        }

        Infrastructure.Log.Error($"Run {session.RunId} ended by an error", exception);
        session.Log($"Fehler: {exception.Message.Trim()}");
        try
        {
            session.Complete(RunOutcome.CompletedWithErrors);
        }
        catch (Exception completing) when (completing is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Infrastructure.Log.Error($"Run {session.RunId} could not be completed", completing);
        }
    }

    /// <summary>Whether a revert of the run is in progress.</summary>
    public static bool IsReverting(Guid runId)
    {
        lock (Gate)
        {
            return RevertingRuns.Contains(runId);
        }
    }

    /// <summary>
    /// What ThixCleaner does with its backups when it starts (and "--clean" before its run): runs another start ended in the middle of are closed (and
    /// can be reverted at once), and expired backups are released – not only after the next run. Under the lock of runs and reverts: while a run or a
    /// revert holds it (also of another process) nothing is done now – that run, or the schedule's next look, tidies up. A failure is logged, never thrown.
    /// </summary>
    public static void Housekeeping()
    {
        try
        {
            using var work = TakeWork("Aufräumen");
            CloseInterruptedRuns();
            PruneHeld(keep: null);
        }
        catch (RunBusyException)
        {
            Infrastructure.Log.Info("The backups were not tidied up now: a run or a revert is in progress (it, or the schedule, does it later)");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Infrastructure.Log.Warning($"The backups could not be tidied up: {exception.Message}");
        }
    }

    /// <summary>
    /// A run removes or changes something in this process right now: an update, "Beenden" and the setup's exit signal wait for it, so every removal
    /// reaches the journal (also the elevated helper's, which only its run merges).
    /// </summary>
    public static bool HasActiveRuns
    {
        get
        {
            lock (Gate)
            {
                return ActiveRuns.Count > 0;
            }
        }
    }

    /// <summary>Waits until no run is in progress any more, at most <paramref name="timeout"/>; true when none is left.</summary>
    public static bool WaitForActiveRuns(TimeSpan timeout)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (HasActiveRuns)
        {
            if (watch.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Sleep(100);
        }

        return true;
    }

    /// <summary>
    /// Releases backups: expired ones (BackupRetentionDays), then the oldest while all together exceed BackupMaxBytes (<paramref name="keep"/>
    /// stays: the run that just ended), and the folders whose protocol is older than <see cref="ProtocolRetentionDays"/> days. It takes the lock of
    /// runs and reverts: nothing is chosen or released while a run or a revert of any ThixCleaner process holds it (<see cref="RunBusyException"/>),
    /// and a run in progress elsewhere (its running.lock) is never touched; a backup that cannot be deleted completely is no longer counted as a backup
    /// (its run is not revertible any more) and never makes a newer one go in its place.
    /// </summary>
    public static PruneResult Prune(Guid? keep = null)
    {
        using var work = TakeWork("Aufräumen");
        return PruneHeld(keep);
    }

    /// <summary><see cref="Prune"/> by the holder of the lock (the run that just completed, the housekeeping).</summary>
    private static PruneResult PruneHeld(Guid? keep)
    {
        var settings = SettingsService.Get();
        var now = AppClock.UtcNow;
        var expired = 0;
        long released = 0;
        var candidates = LocalRuns().Where(run => run.HasBackup && run.Id != keep && !IsActive(run) && !IsReverting(run.Id)).OrderBy(run => run.StartedAt).ToList();
        foreach (var run in candidates.Where(run => run.BackupExpiresAt is { } expiry && expiry <= now).ToList())
        {
            if (Release(run, BackupState.Expired))
            {
                released += run.BackedUpBytes;
                expired++;
            }

            candidates.Remove(run);
        }

        var total = TotalBytes();
        foreach (var run in candidates)
        {
            if (total <= settings.BackupMaxBytes)
            {
                break;
            }

            // a release that failed half way still took the run out of the count (it is no backup any more): no newer one goes for it
            if (Release(run, BackupState.Expired))
            {
                released += run.BackedUpBytes;
                expired++;
            }

            total -= run.BackedUpBytes;
        }

        var removedFolders = RemoveOldFolders(settings, now);
        if (expired > 0 || removedFolders > 0)
        {
            Infrastructure.Log.Info($"Backups pruned: {expired} expired, {GermanText.Size(released)} released, {removedFolders} old folders removed");
        }

        return new PruneResult(expired, released, removedFolders);
    }

    /// <summary>
    /// "Sicherung jetzt löschen": the space is free at once, the run can no longer be reverted. Under the lock of runs and reverts (never while a run or a
    /// revert of any ThixCleaner process holds it: <see cref="RunBusyException"/>).
    /// </summary>
    public static CleanRun DeleteBackup(Guid runId)
    {
        using var work = TakeWork("Sicherung löschen");
        return DeleteBackupHeld(runId);
    }

    /// <summary><see cref="DeleteBackup"/> by the holder of the lock (<see cref="HistoryActions.DeleteAllBackups"/> takes it once for all).</summary>
    internal static CleanRun DeleteBackupHeld(Guid runId)
    {
        var run = CleanerStore.Find<CleanRun>(runId) ?? throw new BusinessException(T("Diesen Lauf gibt es nicht mehr.", "This run no longer exists."));
        AccessGuard.EnsureBackupAvailable(run);
        if (IsActive(run))
        {
            throw new BusinessException(T("Dieser Lauf ist noch nicht fertig.", "This run is not finished yet."));
        }

        if (IsReverting(runId))
        {
            throw new BusinessException(T("Dieser Lauf wird gerade wiederhergestellt.", "This run is being restored right now."));
        }

        if (!Release(run, BackupState.Deleted))
        {
            throw new BusinessException(T("Die Sicherung ließ sich nicht vollständig löschen (eine Datei ist geöffnet oder gesperrt) – " +
                                          "der Lauf kann nicht mehr zurückgenommen werden; der Rest wird beim nächsten Aufräumen gelöscht.",
                                          "The backup could not be deleted completely (a file is open or locked) – the run can no longer be undone; " +
                                          "the rest is deleted at the next cleanup."));
        }

        return CleanerStore.Find<CleanRun>(runId) ?? run;
    }

    /// <summary>journal.json of a backup folder (null when it is missing or unreadable).</summary>
    public static BackupJournal? ReadJournal(string backupFolder)
    {
        try
        {
            var path = MachinePath.Combine(backupFolder, "journal.json");
            return Machine.Files.FileExists(path) ? JsonSerializer.Deserialize<BackupJournal>(Machine.Files.ReadAllText(path), CleanerStore.Json) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs a program ended in the middle of (outcome Running, in progress neither here nor in another process) are closed as cancelled: an item that
    /// was recorded before its files moved is counted again from what lies in the backup, what the elevated helper did for the run is taken in (it
    /// may have gone on after the program ended, and its items lie only in the run's jobs/ folder until they are merged here), and the backup
    /// describes itself again (journal.json, registry.reg, the end of the protocol).
    /// </summary>
    public static void CloseInterruptedRuns()
    {
        foreach (var run in LocalRuns().Where(run => run.Outcome == RunOutcome.Running && !IsActive(run)))
        {
            var folder = FolderOf(run);
            var items = CleanerStore.LoadItems(run.Id);
            if (folder is not null)
            {
                var helped = HelperItems(folder, run.Id, items);
                if (helped.Count > 0)
                {
                    Infrastructure.Log.Info($"Merged {helped.Count} items of the elevated helper into the interrupted run {run.Id}");
                }

                items = RecountPending(folder, [.. items, .. helped]);
                CleanerStore.SaveItems(items);
            }

            var finished = items.Count > 0 ? items.Max(item => item.UpdateDate) : run.StartedAt;
            var closed = RunSession.Closed(run, items, finished, RunOutcome.Cancelled, SettingsService.Get().BackupRetentionDays, expiryBase: run.StartedAt);
            closed = closed with
            {
                Summary = F("Unterbrochen – {0} entfernt", "Interrupted – {0} removed",
                    GermanText.Count(items.Count(item => item.Outcome == RunItemOutcome.Removed), T("Element", "item"), T("Elemente", "items"))),
                UpdateDate = AppClock.Stamp(),
            };
            CleanerStore.Save(closed);
            if (folder is not null && SafeInfo(folder) is { Kind: FileEntryKind.Folder })
            {
                WriteJournal(folder, closed, items);
            }

            DataEvents.Raise(EntityKind.Run, run.Id);
        }
    }

    /// <summary>An item recorded before its files moved (the program ended in the middle): its bytes and files are what lies in the backup now.</summary>
    internal static List<RunItem> RecountPending(string folder, List<RunItem> items)
    {
        var result = new List<RunItem>();
        foreach (var item in items)
        {
            if (item.Outcome != RunItemOutcome.Removed || !RunSession.IsPending(item.Message))
            {
                result.Add(item);
                continue;
            }

            var backup = item.BackupPath.Length > 0 ? MachinePath.Combine(folder, item.BackupPath) : null;
            var entry = backup is null ? null : SafeInfo(backup);
            var files = entry switch
            {
                { Kind: FileEntryKind.Folder } => Machine.Files.Enumerate(backup!, recursive: true).Where(file => !file.IsFolder).ToList(),
                null => [],
                _ => [entry],
            };
            if (item.BackedUp && files.Count == 0 && entry is null)
            {
                result.Add(item with { Outcome = RunItemOutcome.Skipped, BackedUp = false, Revertible = false, BackupPath = "", Message = T("Unterbrochen – nichts entfernt.", "Interrupted – nothing removed.") });
                continue;
            }

            result.Add(item with
            {
                Bytes = item.BackedUp ? files.Sum(file => file.Length) : item.Bytes,
                FileCount = item.BackedUp ? files.Count : item.FileCount,
                Message = item.BackedUp
                    ? F("Unterbrochen – {0} liegen in der Sicherung.", "Interrupted – {0} in the backup.", GermanText.Count(files.Count, T("Datei", "file"), T("Dateien", "files")))
                    : T("Unterbrochen – ohne Sicherung entfernt (mindestens so viel).", "Interrupted – removed without a backup (at least this much)."),
                UpdateDate = AppClock.Stamp(),
            });
        }

        return result;
    }

    /// <summary>
    /// The items of the elevated helper in the run's own jobs/ folder that the database does not know yet (the run ended before it merged them): per
    /// job its result (&lt;job&gt;.result.json), else what it wrote as it went (&lt;job&gt;.partial.json of a helper that ended half way). Only files
    /// inside that folder, only items of this run.
    /// </summary>
    private static List<RunItem> HelperItems(string folder, Guid runId, List<RunItem> known)
    {
        var jobs = MachinePath.Combine(folder, "jobs");
        List<FileEntry> files;
        try
        {
            files = SafeInfo(jobs) is { Kind: FileEntryKind.Folder } ? [.. Machine.Files.List(jobs).Where(file => file.IsFile)] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"The jobs of the interrupted run {runId} could not be read: {exception.Message}");
            return [];
        }

        const string Result = ".result.json";
        const string Partial = ".partial.json";
        var ids = known.Select(item => item.Id).ToHashSet();
        var found = new List<RunItem>();
        var results = files.Where(file => file.Name.EndsWith(Result, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var file in results)
        {
            found.AddRange(ReadItems(file.Path, runId, partial: false).Where(item => ids.Add(item.Id)));
        }

        // a partial file counts only for a job without its result (the result holds the same items, maybe merged differently)
        foreach (var file in files.Where(file => file.Name.EndsWith(Partial, StringComparison.OrdinalIgnoreCase)))
        {
            var stem = file.Name[..^Partial.Length];
            if (results.Any(result => string.Equals(result.Name[..^Result.Length], stem, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            found.AddRange(ReadItems(file.Path, runId, partial: true).Where(item => ids.Add(item.Id)));
        }

        return found;
    }

    private static IEnumerable<RunItem> ReadItems(string file, Guid runId, bool partial)
    {
        try
        {
            var text = Machine.Files.ReadAllText(file);
            var items = partial
                ? JsonSerializer.Deserialize<List<RunItem>>(text, CleanerStore.Json)
                : JsonSerializer.Deserialize<ElevationResult>(text, CleanerStore.Json)?.Items;
            return (items ?? []).Where(item => item.RunId == runId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Infrastructure.Log.Warning($"The helper result {MachinePath.GetFileName(file)} of the interrupted run {runId} could not be read: {exception.Message}");
            return [];
        }
    }

    /// <summary>
    /// journal.json, registry.reg and the end of the protocol of a closed run (the backup describes itself, also with what the helper did after the
    /// program ended).
    /// </summary>
    private static void WriteJournal(string folder, CleanRun run, List<RunItem> items)
    {
        try
        {
            Machine.Files.WriteAllText(MachinePath.Combine(folder, "journal.json"),
                JsonSerializer.Serialize(new BackupJournal { Run = run, Items = items }, CleanerStore.ReadableJson));
            RunSession.WriteRegistryFile(folder, items);
            Machine.Files.AppendAllText(MachinePath.Combine(folder, "log.txt"), $"{GermanText.ProtocolStamp(AppClock.Now)}  Ende: {run.Summary}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"The journal of the interrupted run {run.Id} could not be written: {exception.Message}");
        }
    }

    private static FileEntry? SafeInfo(string path)
    {
        try
        {
            return Machine.Files.Info(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The session completed: no longer active; the backups are pruned with this one kept – still under the run's lock, so nothing else begins in
    /// between –, then the lock of runs and reverts is given back.
    /// </summary>
    internal static void Finished(RunSession session)
    {
        lock (Gate)
        {
            ActiveRuns.Remove(session.RunId);
        }

        RunLock.Release(session.RunId);
        try
        {
            PruneHeld(keep: session.RunId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"Pruning the backups failed: {exception.Message}");
        }
        finally
        {
            session.Work?.Dispose();
        }

        DataEvents.Raise(EntityKind.Run, session.RunId);
    }

    /// <summary>Tests: the program "ended" – no run or revert is in progress any more, and its lock is given back (as the system does for a process).</summary>
    internal static void ForgetActiveRunsForTests()
    {
        lock (Gate)
        {
            ActiveRuns.Clear();
            RevertingRuns.Clear();
        }

        WorkLock.ReleaseAllForTests();
    }

    /// <summary>The German word of a kind of run for the protocol (the UI has its own words in Texts).</summary>
    internal static string KindText(RunKind kind) => kind switch
    {
        RunKind.Clean => "Reinigung",
        RunKind.Registry => "Registry-Reinigung",
        RunKind.Leftovers => "App-Reste",
        RunKind.Startup => "Autostart",
        RunKind.Programs => "Programme",
        RunKind.Duplicates => "Duplikate",
        RunKind.Tweak => "Tweaks",
        _ => "Speicher",
    };

    /// <summary>The word of a kind of run for a person (the export of a protocol, the search of Verlauf), in the language in force; German = <see cref="KindText"/>.</summary>
    internal static string KindWord(RunKind kind) => kind switch
    {
        RunKind.Clean => T("Reinigung", "Cleaning"),
        RunKind.Registry => T("Registry-Reinigung", "Registry cleaning"),
        RunKind.Leftovers => T("App-Reste", "App leftovers"),
        RunKind.Startup => T("Autostart", "Startup"),
        RunKind.Programs => T("Programme", "Programs"),
        RunKind.Duplicates => T("Duplikate", "Duplicates"),
        RunKind.Tweak => T("Tweaks", "Tweaks"),
        _ => T("Speicher", "Disk"),
    };

    /// <summary>The runs of this device.</summary>
    internal static List<CleanRun> LocalRuns() => CleanerStore.Load<CleanRun>().Where(run => !run.IsRemote).ToList();

    /// <summary>
    /// Deletes the items and registry.reg of a run's backup (journal and protocol stay). The run stops being a backup BEFORE anything is deleted, so
    /// a half-deleted backup never claims to be complete; what could not be deleted is tried again by the next pruning (<see cref="RemoveOldFolders"/>).
    /// True when everything went.
    /// </summary>
    private static bool Release(CleanRun run, BackupState state)
    {
        var folder = FolderOf(run);
        var fresh = CleanerStore.Find<CleanRun>(run.Id) ?? run;
        CleanerStore.Save(fresh with { BackupState = state, BackedUpBytes = 0, UpdateDate = AppClock.Stamp() });
        CleanerStore.SetItemsNotRevertible(run.Id);
        var complete = folder is null || DeleteBackupFiles(folder, run.Id);
        if (folder is not null)
        {
            try
            {
                var what = state == BackupState.Deleted ? "gelöscht" : "abgelaufen";
                Machine.Files.AppendAllText(MachinePath.Combine(folder, "log.txt"), complete
                    ? $"{GermanText.ProtocolStamp(AppClock.Now)}  Sicherung {what} – {GermanText.Size(run.BackedUpBytes)} freigegeben.{Environment.NewLine}"
                    : $"{GermanText.ProtocolStamp(AppClock.Now)}  Sicherung {what} – nicht alles ließ sich löschen (in Verwendung); der Rest wird später gelöscht.{Environment.NewLine}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        DataEvents.Raise(EntityKind.Run, run.Id);
        return complete;
    }

    /// <summary>items/ and registry.reg of a backup folder; false when something stayed.</summary>
    private static bool DeleteBackupFiles(string folder, Guid runId)
    {
        try
        {
            Machine.Files.DeleteFolder(MachinePath.Combine(folder, "items"));
            Machine.Files.DeleteFile(MachinePath.Combine(folder, "registry.reg"));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"The backup of run {runId} could not be deleted completely: {exception.Message}");
            return false;
        }
    }

    /// <summary>The lock of runs and reverts held by this process: given back once, then <see cref="WorkEnded"/>.</summary>
    private sealed class Work(IDisposable held) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            held.Dispose();
            WorkEnded?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>A revert in progress: disposed, the run is no longer "being reverted" and the lock of runs and reverts is given back.</summary>
    private sealed class RevertGate(Guid runId, IDisposable work) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lock (Gate)
                {
                    RevertingRuns.Remove(runId);
                }

                work.Dispose();
            }
        }
    }

    /// <summary>Folders whose protocol is old (the run's backup is gone) and folders no run knows (older than the retention).</summary>
    private static int RemoveOldFolders(AppSettings settings, DateTimeOffset now)
    {
        var root = Machine.BackupFolder;
        if (!Machine.Files.FolderExists(root))
        {
            return 0;
        }

        var runs = LocalRuns().Where(run => run.BackupFolder.Length > 0).ToDictionary(run => run.BackupFolder, StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var entry in Machine.Files.List(root).Where(entry => entry.IsFolder).ToList())
        {
            var known = runs.GetValueOrDefault(entry.Name);
            if (known is not null && (IsActive(known) || IsReverting(known.Id)))
            {
                continue;
            }

            if (known is { HasBackup: false, BackupState: BackupState.Expired or BackupState.Deleted }
                && Machine.Files.FolderExists(MachinePath.Combine(entry.Path, "items")))
            {
                // the rest of a release that failed (a file was open): tried again
                DeleteBackupFiles(entry.Path, known.Id);
            }

            var tooOld = known is null
                ? entry.LastWriteTime < now.AddDays(-Math.Max(1, settings.BackupRetentionDays))
                : !known.HasBackup && known.StartedAt < now.AddDays(-ProtocolRetentionDays);
            if (!tooOld)
            {
                continue;
            }

            try
            {
                Machine.Files.DeleteFolder(entry.Path);
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Infrastructure.Log.Warning($"The old backup folder {entry.Name} could not be deleted: {exception.Message}");
            }
        }

        return removed;
    }
}
