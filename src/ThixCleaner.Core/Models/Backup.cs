namespace ThixCleaner.Core.Models;

/// <summary>What goes into the backup before it is removed (setting; the policy RequireBackup fixes "All").</summary>
public enum BackupMode
{
    /// <summary>Everything is backed up (default).</summary>
    All,

    /// <summary>Re-creatable caches and temporary files are removed directly, everything else is backed up.</summary>
    Important,

    /// <summary>Nothing is backed up: every confirmation says "Endgültig".</summary>
    None,
}

/// <summary>What happens when a browser runs whose cookies or history should be cleaned.</summary>
public enum BrowserCloseMode
{
    /// <summary>Its cookies and history are skipped (the caches are cleaned anyway).</summary>
    Skip,

    /// <summary>ThixCleaner asks to close it.</summary>
    Ask,
}

/// <summary>
/// Something a run will remove, for the pre-check before the confirmation: its size, whether it comes back by itself, whether it can go into a
/// backup at all, and whether it is many files (a folder, the matches of a rule) that the run backs up one by one while the limit lasts
/// (<see cref="Divisible"/>) – a single file or an app bundle goes into the backup whole or not at all.
/// </summary>
public sealed record BackupNeed(long Bytes, bool Recreatable = false, bool CanBackUp = true, bool Divisible = false);

/// <summary>
/// The pre-check of a run (<see cref="Business.BackupService.Plan"/>), shown before the person confirms: how much goes into the backup, how much is
/// removed without one (by the mode, re-creatable items over the limit), how much cannot be backed up because of the limit (<see cref="OverLimitBytes"/>:
/// the person decides "Ohne Sicherung fortfahren" / "Abbrechen"), and how much of older backups is released to make room. The limit is the smaller
/// of the setting and what the drive of the backups can still take (<see cref="SpaceBytes"/>): a backup never fills that drive.
/// </summary>
public sealed record BackupPlan
{
    public BackupMode Mode { get; init; }

    /// <summary>The limit of the settings (BackupMaxBytes).</summary>
    public long LimitBytes { get; init; }

    /// <summary>What the drive of the backups can still take: its free space less what always stays free (null: unknown – only the limit counts).</summary>
    public long? SpaceBytes { get; init; }

    /// <summary>The free space of the drive of the backups (null: unknown).</summary>
    public long? FreeBytes { get; init; }

    /// <summary>The name of the drive of the backups ("Windows (C:)", "Macintosh HD"; empty: unknown).</summary>
    public string BackupDrive { get; init; } = "";

    /// <summary>The drive of the backups has less room than the limit: what does not fit, does not fit there (the words name the drive, not the limit).</summary>
    public bool IsShortOfSpace => SpaceBytes is { } space && space < LimitBytes;

    public long TotalBytes { get; init; }

    /// <summary>What goes into the backup.</summary>
    public long BackupBytes { get; init; }

    /// <summary>What is removed without a backup by the mode or because it cannot be backed up (commands, vendor uninstallers).</summary>
    public long DirectBytes { get; init; }

    /// <summary>Re-creatable items that go without a backup because the backup would exceed the limit.</summary>
    public long RecreatableOverLimitBytes { get; init; }

    /// <summary>What cannot be backed up because of the limit (not re-creatable): needs the person's decision.</summary>
    public long OverLimitBytes { get; init; }

    /// <summary>Older backups that will be released (oldest first) so all backups stay within the limit.</summary>
    public long ReleasedBytes { get; init; }

    /// <summary>Re-creatable items go without a backup (the first answer to the limit).</summary>
    public bool RecreatableWithoutBackup => RecreatableOverLimitBytes > 0;

    /// <summary>The confirmation must ask "Ohne Sicherung fortfahren" / "Abbrechen".</summary>
    public bool NeedsDecision => OverLimitBytes > 0;

    /// <summary>Nothing of it can be reverted (BackupMode None or nothing that can be backed up): the confirmation says "Endgültig".</summary>
    public bool IsFinal => BackupBytes == 0 && TotalBytes > 0;
}

/// <summary>How a run starts (<see cref="Business.BackupService.BeginRun"/>).</summary>
public sealed record RunStart(RunKind Kind, RunTrigger Trigger = RunTrigger.Manual)
{
    public string ProfileName { get; init; } = "";

    /// <summary>The pre-check the person confirmed (null: decided item by item – re-creatable items go without a backup once the limit is reached, others are skipped).</summary>
    public BackupPlan? Plan { get; init; }

    /// <summary>The person chose "Ohne Sicherung fortfahren": what does not fit into the backup is removed without one (never under the policy RequireBackup).</summary>
    public bool AllowWithoutBackup { get; init; }

    /// <summary>The patterns of the profile that are never removed (besides the global exclusions).</summary>
    public IReadOnlyList<string> ExcludePatterns { get; init; } = [];

    /// <summary>Progress of the removals (any thread).</summary>
    public IProgress<RunProgress>? Progress { get; init; }
}

/// <summary>Where a run is: the place it works on, the files and bytes removed so far.</summary>
public sealed record RunProgress(string Location, int Files, long Bytes);

/// <summary>Options of one item of a run.</summary>
public sealed record ItemOptions
{
    public string CleanerId { get; init; } = "";

    /// <summary>It comes back by itself (caches, temporary files): BackupMode Important removes it without a backup.</summary>
    public bool Recreatable { get; init; }

    /// <summary>The kind the item is shown as (a startup entry, a program) instead of the kind of the primitive operation.</summary>
    public RunItemKind? Kind { get; init; }

    /// <summary>A text for the item (else the operation writes its own).</summary>
    public string? Message { get; init; }

    /// <summary>JSON the feature keeps with the item (a startup entry, the name of a program).</summary>
    public string? Data { get; init; }

    /// <summary>A folder that goes into the backup whole or not at all (an app bundle: half of it in the backup would be a broken app).</summary>
    public bool KeepWhole { get; init; }

    public static ItemOptions For(string cleanerId, bool recreatable = false) => new() { CleanerId = cleanerId, Recreatable = recreatable };
}

/// <summary>What a revert did (<see cref="Business.RevertService"/>).</summary>
public sealed record RevertResult(CleanRun Run, IReadOnlyList<RunItem> Items)
{
    public int Restored => Items.Count(item => item.Outcome == RunItemOutcome.Restored);

    public int Failed => Items.Count(item => item.Outcome == RunItemOutcome.RestoreFailed);

    /// <summary>Items that need administrator rights to go back (<see cref="Business.RevertService.RevertElevatedAsync"/>).</summary>
    public IReadOnlyList<Guid> NeedsAdmin { get; init; } = [];
}

/// <summary>What a pruning of the backups did.</summary>
public sealed record PruneResult(int ExpiredRuns, long ReleasedBytes, int RemovedFolders);

/// <summary>journal.json of a backup folder: the run and every item – the backup describes itself, also without the database.</summary>
public sealed record BackupJournal
{
    public int Format { get; init; } = 1;

    public CleanRun? Run { get; init; }

    public List<RunItem> Items { get; init; } = [];
}

/// <summary>The data of a registry item (<see cref="RunItem.Data"/>): the key, the value before (null: there was none) or the key before.</summary>
public sealed record RegistryItemData
{
    public string Key { get; init; } = "";

    public string ValueName { get; init; } = "";

    public Machines.RegistryValue? Before { get; init; }

    public Machines.RegistryValue? After { get; init; }

    public Machines.RegistryKeySnapshot? KeyBefore { get; init; }

    /// <summary>The key was deleted only in part (a protected sub key stopped it): the revert writes the snapshot back over what is left.</summary>
    public bool Partial { get; init; }

    /// <summary>
    /// What the person knows the change by when the value's own name says nothing (the value "State" of a packaged app's startup task is
    /// „Microsoft Teams“); empty: the value's name. Only shown, never used to find the value.
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// The keys a write made because they were missing (from the topmost down to the value's key): the way back deletes them again, the deepest
    /// first, while each is empty – so a tweak that made a key (the classic context menu) leaves nothing behind.
    /// </summary>
    public List<string> CreatedKeys { get; init; } = [];
}
