using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The history ("Verlauf"): the runs of this device and – from the cloud – of the others, with search, filters, order and pages; the items of a run;
/// its protocol; the totals of the overview and the tray ("Letzte Reinigung rückgängig machen").
/// </summary>
public static class HistoryService
{
    /// <summary>One page of runs.</summary>
    public static RunPage Runs(RunQuery query)
    {
        IEnumerable<CleanRun> runs = CleanerStore.Load<CleanRun>();
        if (query.Search.Trim() is { Length: > 0 } search)
        {
            runs = runs.Where(run => Contains(run.ProfileName, search) || Contains(run.Summary, search) || Contains(run.DeviceName, search)
                                     || Contains(BackupService.KindText(run.Kind), search));
        }

        if (query.Kind is { } kind)
        {
            runs = runs.Where(run => run.Kind == kind);
        }

        if (query.Device is { Length: > 0 } device)
        {
            runs = runs.Where(run => string.Equals(run.DeviceName, device, StringComparison.OrdinalIgnoreCase));
        }

        if (query.Local is { } local)
        {
            runs = runs.Where(run => run.IsRemote != local);
        }

        if (query.Backup is { } backup)
        {
            runs = runs.Where(run => run.BackupState == backup);
        }

        var ordered = query.Sort switch
        {
            RunSort.Oldest => runs.OrderBy(run => run.StartedAt),
            RunSort.Largest => runs.OrderByDescending(run => run.RemovedBytes).ThenByDescending(run => run.StartedAt),
            RunSort.Kind => runs.OrderBy(run => run.Kind).ThenByDescending(run => run.StartedAt),
            _ => runs.OrderByDescending(run => run.StartedAt),
        };
        var all = ordered.ToList();
        var size = Math.Max(1, query.PageSize);
        var page = Math.Clamp(query.Page, 0, Math.Max(0, (all.Count - 1) / size));
        return new RunPage([.. all.Skip(page * size).Take(size)], all.Count, page, size);
    }

    public static CleanRun? Get(Guid runId) => CleanerStore.Find<CleanRun>(runId);

    /// <summary>Every item of a run, in the order they happened (a run of another device has none).</summary>
    public static IReadOnlyList<RunItem> Items(Guid runId) => CleanerStore.LoadItems(runId);

    /// <summary>One page of the items of a run.</summary>
    public static ItemPage Items(Guid runId, ItemQuery query)
    {
        IEnumerable<RunItem> items = CleanerStore.LoadItems(runId);
        if (query.Search.Trim() is { Length: > 0 } search)
        {
            items = items.Where(item => Contains(item.Location, search) || Contains(item.Message, search) || Contains(item.CleanerId, search));
        }

        if (query.Outcome is { } outcome)
        {
            items = items.Where(item => item.Outcome == outcome);
        }

        if (query.Kind is { } kind)
        {
            items = items.Where(item => item.Kind == kind);
        }

        if (query.OnlyRevertible)
        {
            items = items.Where(item => item.Revertible);
        }

        var all = items.ToList();
        var size = Math.Max(1, query.PageSize);
        var page = Math.Clamp(query.Page, 0, Math.Max(0, (all.Count - 1) / size));
        return new ItemPage([.. all.Skip(page * size).Take(size)], all.Count, page, size);
    }

    /// <summary>The devices of the history (the filter "Gerät"): this one first, then the others by name.</summary>
    public static IReadOnlyList<string> Devices()
    {
        var runs = CleanerStore.Load<CleanRun>();
        var own = runs.Where(run => !run.IsRemote).Select(run => run.DeviceName);
        var others = runs.Where(run => run.IsRemote).Select(run => run.DeviceName).Order(StringComparer.CurrentCultureIgnoreCase);
        return [.. own.Prepend(Machine.ComputerName).Concat(others).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The totals of this device: runs, what they removed, what lies in backups now, the last run and the next expiry.</summary>
    public static HistoryTotals Totals()
    {
        var runs = BackupService.LocalRuns().Where(run => run.Outcome != RunOutcome.Running).ToList();
        var backed = runs.Where(run => run.HasBackup).ToList();
        return new HistoryTotals(
            runs.Count,
            runs.Sum(run => run.RemovedBytes),
            backed.Sum(run => run.BackedUpBytes),
            backed.Count,
            runs.Count == 0 ? null : runs.Max(run => run.StartedAt),
            backed.Select(run => run.BackupExpiresAt).Where(expiry => expiry is not null).Min());
    }

    /// <summary>The last finished run of this device (of a kind).</summary>
    public static CleanRun? LastRun(RunKind? kind = null) =>
        BackupService.LocalRuns().Where(run => run.Outcome != RunOutcome.Running && (kind is null || run.Kind == kind)).MaxBy(run => run.StartedAt);

    /// <summary>The newest run of this device that can still be reverted (the tray: "Letzte Reinigung rückgängig machen").</summary>
    public static CleanRun? LastRevertibleRun() =>
        BackupService.LocalRuns().Where(RevertService.CanRevert).MaxBy(run => run.StartedAt);

    /// <summary>The protocol of a run (log.txt; empty when there is none any more or the run is of another device).</summary>
    public static string Protocol(Guid runId)
    {
        if (Get(runId) is not { } run || BackupService.FolderOf(run) is not { } folder)
        {
            return "";
        }

        var path = MachinePath.Combine(folder, "log.txt");
        try
        {
            return Machine.Files.FileExists(path) ? Machine.Files.ReadAllText(path) : "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The protocol of run {runId} could not be read: {exception.Message}");
            return "";
        }
    }

    /// <summary>The backup folder of a run ("Sicherung öffnen"; null when there is none on this device).</summary>
    public static string? BackupFolderOf(Guid runId) =>
        Get(runId) is { } run && BackupService.FolderOf(run) is { } folder && Machine.Files.FolderExists(folder) ? folder : null;

    private static bool Contains(string text, string search) => text.Contains(search, StringComparison.CurrentCultureIgnoreCase);
}
