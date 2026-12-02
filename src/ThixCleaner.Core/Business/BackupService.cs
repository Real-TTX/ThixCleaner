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

    /// <summary>
    /// The pre-check of a run: with the backup mode and the limit, what goes into the backup, what goes without (by the mode; re-creatable things
    /// over the limit), what cannot be backed up (the person decides), and how much of older backups will be released.
    /// </summary>
    public static BackupPlan Plan(IEnumerable<BackupNeed> needs)
    {
        var list = needs.ToList();
        var mode = AccessGuard.EffectiveBackupMode;
        var limit = SettingsService.Get().BackupMaxBytes;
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
        if (wantedBytes > limit)
        {
            recreatableOver = AccessPolicy.IsBackupRequired ? 0 : wanted.Where(need => need.Recreatable).Sum(need => need.Bytes);
            backup = wantedBytes - recreatableOver;
            if (backup > limit)
            {
                over = backup - limit;
                backup = limit;
            }
        }

        var released = Math.Max(0, TotalBytes() + backup - limit);
        return new BackupPlan
        {
            Mode = mode,
            LimitBytes = limit,
            TotalBytes = total,
            BackupBytes = backup,
            DirectBytes = total - wantedBytes,
            RecreatableOverLimitBytes = recreatableOver,
            OverLimitBytes = over,
            ReleasedBytes = released,
        };
    }

    /// <summary>
    /// Opens a run: the row (outcome Running), the backup folder and the protocol. Runs the program ended in the middle of are closed as cancelled
    /// first. Under the policy RequireBackup "Ohne Sicherung fortfahren" is refused.
    /// </summary>
    public static RunSession BeginRun(RunStart start)
    {
        if (start.AllowWithoutBackup)
        {
            AccessGuard.EnsureRemovalWithoutBackupAllowed();
        }

        CloseInterruptedRuns();
        var settings = SettingsService.Get();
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

        CleanerStore.Save(run, SyncState.LocalOnly);
        var session = new RunSession(run, folder, start, AccessGuard.EffectiveBackupMode, settings.BackupMaxBytes, settings.BackupRetentionDays,
            RemovalRules.Current(start.ExcludePatterns), persist: true);
        var profile = start.ProfileName.Length > 0 ? $", Profil „{start.ProfileName}“" : "";
        var mode = session.Mode switch
        {
            BackupMode.None => "nichts sichern",
            BackupMode.Important => "nur Wichtiges sichern",
            _ => "alles sichern",
        };
        session.Log($"ThixCleaner {AppInfo.Version} auf {Machine.ComputerName}: {KindText(start.Kind)}{profile} – {mode} " +
                    $"(höchstens {GermanText.Size(settings.BackupMaxBytes)}, {settings.BackupRetentionDays} Tage).");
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

    /// <summary>
    /// Releases backups: expired ones (BackupRetentionDays), then the oldest while all together exceed BackupMaxBytes (<paramref name="keep"/>
    /// stays: the run that just ended), and the folders whose protocol is older than <see cref="ProtocolRetentionDays"/> days.
    /// </summary>
    public static PruneResult Prune(Guid? keep = null)
    {
        var settings = SettingsService.Get();
        var now = AppClock.UtcNow;
        var expired = 0;
        long released = 0;
        var candidates = LocalRuns().Where(run => run.HasBackup && run.Id != keep && !IsActive(run.Id)).OrderBy(run => run.StartedAt).ToList();
        foreach (var run in candidates.Where(run => run.BackupExpiresAt is { } expiry && expiry <= now).ToList())
        {
            released += Release(run, BackupState.Expired);
            expired++;
            candidates.Remove(run);
        }

        var total = TotalBytes();
        foreach (var run in candidates)
        {
            if (total <= settings.BackupMaxBytes)
            {
                break;
            }

            var bytes = Release(run, BackupState.Expired);
            released += bytes;
            total -= bytes;
            expired++;
        }

        var removedFolders = RemoveOldFolders(settings, now);
        if (expired > 0 || removedFolders > 0)
        {
            Infrastructure.Log.Info($"Backups pruned: {expired} expired, {GermanText.Size(released)} released, {removedFolders} old folders removed");
        }

        return new PruneResult(expired, released, removedFolders);
    }

    /// <summary>"Sicherung jetzt löschen": the space is free at once, the run can no longer be reverted.</summary>
    public static CleanRun DeleteBackup(Guid runId)
    {
        var run = CleanerStore.Find<CleanRun>(runId) ?? throw new BusinessException("Diesen Lauf gibt es nicht mehr.");
        AccessGuard.EnsureBackupAvailable(run);
        if (IsActive(runId))
        {
            throw new BusinessException("Dieser Lauf ist noch nicht fertig.");
        }

        Release(run, BackupState.Deleted);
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

    /// <summary>Runs the program ended in the middle of (outcome Running, not in progress here) are closed as cancelled.</summary>
    public static void CloseInterruptedRuns()
    {
        foreach (var run in LocalRuns().Where(run => run.Outcome == RunOutcome.Running && !IsActive(run.Id)))
        {
            var items = CleanerStore.LoadItems(run.Id);
            var removed = items.Where(item => item.Outcome == RunItemOutcome.Removed).ToList();
            var backedUp = removed.Where(item => item.BackedUp).Sum(item => item.Bytes);
            var closed = run with
            {
                Outcome = RunOutcome.Cancelled,
                FinishedAt = run.UpdateDate,
                ItemCount = items.Count,
                RemovedBytes = removed.Sum(item => item.Bytes),
                BackedUpBytes = backedUp,
                BackupState = removed.Count == 0 ? BackupState.None : removed.All(item => item.BackedUp) ? BackupState.Backed : backedUp > 0 ? BackupState.Partial : BackupState.None,
                BackupExpiresAt = backedUp > 0 ? run.StartedAt.AddDays(SettingsService.Get().BackupRetentionDays) : null,
                Summary = $"Unterbrochen – {GermanText.Count(removed.Count, "Element", "Elemente")} entfernt",
                UpdateDate = AppClock.Stamp(),
            };
            CleanerStore.Save(closed);
            DataEvents.Raise(EntityKind.Run, run.Id);
        }
    }

    /// <summary>The session completed: no longer active; the backups are pruned with this one kept.</summary>
    internal static void Finished(RunSession session)
    {
        lock (Gate)
        {
            ActiveRuns.Remove(session.RunId);
        }

        DataEvents.Raise(EntityKind.Run, session.RunId);
        try
        {
            Prune(keep: session.RunId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Infrastructure.Log.Warning($"Pruning the backups failed: {exception.Message}");
        }
    }

    /// <summary>Tests: the program "ended" – no run is in progress any more.</summary>
    internal static void ForgetActiveRunsForTests()
    {
        lock (Gate)
        {
            ActiveRuns.Clear();
        }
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
        _ => "Speicher",
    };

    /// <summary>The runs of this device.</summary>
    internal static List<CleanRun> LocalRuns() => CleanerStore.Load<CleanRun>().Where(run => !run.IsRemote).ToList();

    /// <summary>Deletes the items and registry.reg of a run's backup (journal and protocol stay); returns the bytes released.</summary>
    private static long Release(CleanRun run, BackupState state)
    {
        var folder = FolderOf(run);
        if (folder is not null)
        {
            try
            {
                Machine.Files.DeleteFolder(MachinePath.Combine(folder, "items"));
                Machine.Files.DeleteFile(MachinePath.Combine(folder, "registry.reg"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Infrastructure.Log.Warning($"The backup of run {run.Id} could not be deleted completely: {exception.Message}");
                return 0;
            }
        }

        var now = AppClock.Stamp();
        CleanerStore.Save(run with { BackupState = state, BackedUpBytes = 0, UpdateDate = now });
        CleanerStore.SetItemsNotRevertible(run.Id);
        if (folder is not null)
        {
            try
            {
                Machine.Files.AppendAllText(MachinePath.Combine(folder, "log.txt"),
                    $"{GermanText.Stamp(AppClock.Now)}  Sicherung {(state == BackupState.Deleted ? "gelöscht" : "abgelaufen")} – {GermanText.Size(run.BackedUpBytes)} freigegeben.{Environment.NewLine}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        DataEvents.Raise(EntityKind.Run, run.Id);
        return run.BackedUpBytes;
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
            if (known is not null && IsActive(known.Id))
            {
                continue;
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
