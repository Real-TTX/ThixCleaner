using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Rückgängig machen": a whole run or chosen items go back (docs/DESIGN.md › Revert). Files and folders move back from the backup to their
/// place – when the place is taken now, next to it as "name (wiederhergestellt).ext"; a copy of a database replaces the changed file (the program
/// must be closed); registry values and keys are written back as they were. Each item reports Restored or RestoreFailed with the reason; the run
/// becomes "Wiederhergestellt" or "Teilweise wiederhergestellt". Items that need administrator rights are named in
/// <see cref="RevertResult.NeedsAdmin"/> and go back through <see cref="RevertElevatedAsync"/>.
///
/// A feature whose items need their own way back (a login item of macOS) registers it: <see cref="RegisterHandler"/>.
/// </summary>
public static class RevertService
{
    public const string AdminNeeded = "Administratorrechte nötig.";

    private static readonly Dictionary<RunItemKind, Func<RunItem, string?>> Handlers = [];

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

    /// <summary>Puts back items that need administrator rights through the elevated helper run (the system asks first).</summary>
    public static async Task<RevertResult> RevertElevatedAsync(Guid runId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        var run = CleanerStore.Find<CleanRun>(runId) ?? throw new BusinessException("Diesen Lauf gibt es nicht mehr.");
        AccessGuard.EnsureBackupAvailable(run);
        var folder = BackupService.FolderOf(run)!;
        var all = CleanerStore.LoadItems(runId).Where(IsRevertible).ToList();
        var items = HistoryService.WithCompanions(all, all.Where(item => itemIds.Contains(item.Id)).ToList());
        if (items.Count == 0)
        {
            throw new BusinessException("Keines der ausgewählten Elemente kann wiederhergestellt werden.");
        }

        var job = new ElevationJob
        {
            RunId = runId,
            BackupFolder = folder,
            Operations = [new JobOperation { Kind = JobOperationKind.Restore, Items = items }],
        };
        var result = await ElevationService.RunJobAsync(job, cancellationToken).ConfigureAwait(false);
        var updated = result.Completed
            ? result.Items.Where(item => items.Any(original => original.Id == item.Id)).ToList()
            : items.Select(item => Failed(item, result.Declined ? "Administratorrechte abgelehnt." : result.Error)).ToList();
        if (updated.Count > 0)
        {
            CleanerStore.SaveItems(updated);
        }

        var saved = Finish(run, folder, updated);
        return new RevertResult(saved, updated);
    }

    private static RevertResult Revert(Guid runId, IReadOnlyCollection<Guid>? itemIds)
    {
        var run = CleanerStore.Find<CleanRun>(runId) ?? throw new BusinessException("Diesen Lauf gibt es nicht mehr.");
        AccessGuard.EnsureBackupAvailable(run);
        if (BackupService.IsActive(runId))
        {
            throw new BusinessException("Dieser Lauf ist noch nicht fertig.");
        }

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
            throw new BusinessException("Keines der ausgewählten Elemente kann wiederhergestellt werden.");
        }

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

    /// <summary>One item back (also in the elevated helper): the item with its new outcome, and whether it failed for missing rights.</summary>
    internal static (RunItem Item, bool NeedsAdmin) RevertItem(RunItem item, string backupFolder)
    {
        string? failure;
        string? note = null;
        try
        {
            if (item.BackupPath.Length > 0)
            {
                failure = item.Kind == RunItemKind.DatabaseRows ? RestoreCopy(item, backupFolder) : RestoreFiles(item, backupFolder, out note);
            }
            else if (RunSession.DataOf(item) is { } data)
            {
                failure = RestoreRegistry(data);
            }
            else if (HandlerOf(item.Kind) is { } handler)
            {
                failure = handler(item);
            }
            else
            {
                failure = "Dafür gibt es keine Sicherung.";
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (Failed(item, AdminNeeded), true);
        }
        catch (IOException exception)
        {
            failure = $"In Verwendung oder gesperrt ({exception.Message.Trim()}).";
        }

        if (failure is not null)
        {
            return (Failed(item, failure), failure == AdminNeeded);
        }

        var message = note ?? "Wiederhergestellt.";
        return (item with { Outcome = RunItemOutcome.Restored, Revertible = false, Message = message, UpdateDate = AppClock.Stamp() }, false);
    }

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

    private static RunItem Failed(RunItem item, string reason) =>
        item with { Outcome = RunItemOutcome.RestoreFailed, Revertible = true, Message = reason, UpdateDate = AppClock.Stamp() };

    /// <summary>A file, link or folder back from items/&lt;id&gt;/&lt;name&gt;; a folder is merged file by file into its place.</summary>
    private static string? RestoreFiles(RunItem item, string backupFolder, out string? note)
    {
        note = null;
        if (SafetyGuard.CheckChosenFolder(item.Location) is { } protection)
        {
            // nothing is ever written into a protected tree (System32, Program Files, ThixCleaner's data …), whatever a journal or a job says
            return protection;
        }

        var source = MachinePath.Combine(backupFolder, item.BackupPath);
        var entry = Machine.Files.Info(source);
        if (entry is null)
        {
            return "Die Sicherung dieses Elements fehlt.";
        }

        if (!entry.IsFolder)
        {
            var target = FreeName(item.Location);
            Machine.Files.CreateFolder(MachinePath.GetParent(target)!);
            Machine.Files.MoveFile(source, target);
            note = MachinePath.AreEqual(target, item.Location) ? null : $"Wiederhergestellt als „{MachinePath.GetFileName(target)}“ (der Platz war belegt).";
            return null;
        }

        var entries = Machine.Files.Enumerate(source, recursive: true).ToList();
        int moved = 0, failed = 0, denied = 0, renamed = 0;
        Machine.Files.CreateFolder(item.Location);
        foreach (var child in entries)
        {
            var target = MachinePath.Combine(item.Location, MachinePath.Relative(child.Path, source));
            try
            {
                if (child.IsFolder)
                {
                    if (Machine.Files.Info(target) is null)
                    {
                        Machine.Files.CreateFolder(target);
                    }

                    continue;
                }

                var free = FreeName(target);
                Machine.Files.CreateFolder(MachinePath.GetParent(free)!);
                Machine.Files.MoveFile(child.Path, free);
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
        if (denied > 0 && moved == 0 && failed == 0)
        {
            return AdminNeeded;
        }

        if (denied + failed > 0)
        {
            return $"{GermanText.Count(denied + failed)} von {GermanText.Count(denied + failed + moved, "Datei", "Dateien")} konnten nicht zurückgelegt werden" +
                   (denied > 0 ? " (Administratorrechte nötig)." : " (in Verwendung).");
        }

        note = renamed > 0 ? $"Wiederhergestellt – {GermanText.Count(renamed, "Datei", "Dateien")} daneben als „… (wiederhergestellt)“, der Platz war belegt." : null;
        return null;
    }

    /// <summary>The copy of a database replaces the changed file again (only while its program is closed).</summary>
    private static string? RestoreCopy(RunItem item, string backupFolder)
    {
        var cleaner = CleanerCatalog.ById(item.CleanerId);
        if (cleaner?.BlockingProcesses.FirstOrDefault(Machine.Processes.IsRunning) is { } running)
        {
            return $"Bitte zuerst „{running}“ schließen und dann noch einmal.";
        }

        var source = MachinePath.Combine(backupFolder, item.BackupPath);
        if (!Machine.Files.FileExists(source))
        {
            return "Die Sicherung dieses Elements fehlt.";
        }

        Machine.Files.CreateFolder(MachinePath.GetParent(item.Location)!);
        Machine.Files.CopyFile(source, item.Location, overwrite: true);
        Machine.Files.DeleteFile(source);
        return null;
    }

    /// <summary>A registry value or key as it was before (a value that did not exist before a change is deleted again).</summary>
    private static string? RestoreRegistry(RegistryItemData data)
    {
        if (!Machine.IsWindows)
        {
            return "Die Registry gibt es nur unter Windows.";
        }

        if (SafetyGuard.CheckRegistryValue(data.Key, data.ValueName) is { } refusal)
        {
            return refusal;
        }

        if (data.KeyBefore is { } key)
        {
            RegistrySnapshots.Restore(Machine.Registry, key);
        }
        else if (data.Before is { } before)
        {
            Machine.Registry.SetValue(data.Key, before);
        }
        else
        {
            Machine.Registry.DeleteValue(data.Key, data.ValueName);
        }

        return null;
    }

    /// <summary>The run after a revert: its state and the bytes still in the backup; the protocol and the journal say what went back.</summary>
    private static CleanRun Finish(CleanRun run, string folder, IReadOnlyList<RunItem> changed)
    {
        var all = CleanerStore.LoadItems(run.Id);
        var remaining = all.Where(item => item is { Revertible: true, Outcome: RunItemOutcome.Removed or RunItemOutcome.RestoreFailed }).ToList();
        var restored = all.Count(item => item.Outcome == RunItemOutcome.Restored);
        var state = restored == 0 ? run.BackupState : remaining.Count == 0 ? BackupState.Restored : BackupState.PartlyRestored;
        var updated = run with
        {
            BackupState = state,
            BackedUpBytes = remaining.Where(item => item.BackedUp).Sum(item => item.Bytes),
            UpdateDate = AppClock.Stamp(),
        };
        CleanerStore.Save(updated);
        try
        {
            var lines = changed.Select(item =>
                $"{GermanText.Stamp(AppClock.Now)}  {(item.Outcome == RunItemOutcome.Restored ? "Wiederhergestellt" : "Nicht wiederhergestellt")}: {item.Location} – {item.Message}");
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
