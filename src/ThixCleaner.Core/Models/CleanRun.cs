using System.Text.Json.Serialization;

namespace ThixCleaner.Core.Models;

/// <summary>What a run did.</summary>
public enum RunKind
{
    Clean,
    Registry,
    Leftovers,
    Startup,
    Programs,
    Duplicates,
    DiskCleanup,

    /// <summary>Tweaks applied or set back to the standard (one item per change).</summary>
    Tweak,
}

/// <summary>What started a run.</summary>
public enum RunTrigger
{
    Manual,
    Schedule,
    Tray,
    CommandLine,
    HealthCheck,
}

/// <summary>The state of the backup of a run.</summary>
public enum BackupState
{
    /// <summary>Everything removed is in the backup.</summary>
    Backed,

    /// <summary>Some of it is in the backup (BackupMode Important, the limit, items that cannot be backed up).</summary>
    Partial,

    /// <summary>Nothing is in the backup.</summary>
    None,

    /// <summary>The backup expired (retention days or the size limit) and is gone.</summary>
    Expired,

    /// <summary>The person deleted the backup ("Sicherung jetzt löschen").</summary>
    Deleted,

    /// <summary>Everything that could be reverted was put back.</summary>
    Restored,

    /// <summary>Some of it was put back.</summary>
    PartlyRestored,
}

/// <summary>How a run ended.</summary>
public enum RunOutcome
{
    /// <summary>Still running (or the program ended during the run: <see cref="Business.BackupService"/> marks those Cancelled).</summary>
    Running,
    Completed,
    CompletedWithErrors,
    Cancelled,
}

/// <summary>What an item of a run is.</summary>
public enum RunItemKind
{
    File,
    Folder,

    /// <summary>The files of a rule below a folder (<see cref="RunItem.Location"/>; <see cref="RunItem.FileCount"/> files, kept with their sub folders).</summary>
    Files,
    RegistryValue,
    RegistryKey,
    StartupEntry,

    /// <summary>Rows of a database (browser cookies, history): the file was backed up before the change.</summary>
    DatabaseRows,
    Command,
    Program,

    /// <summary>A key of the macOS preferences a tweak changed (<see cref="PreferenceItemData"/>: the value before and after).</summary>
    Preference,
}

/// <summary>What happened to an item.</summary>
public enum RunItemOutcome
{
    Removed,
    Skipped,
    Failed,
    Restored,
    RestoreFailed,
}

/// <summary>
/// One run ("Lauf": a clean, a registry fix, a removal of duplicates …) with its summary. Synced (collection "runs") as a summary only: the
/// cloud never gets a path – <see cref="ForCloud"/> leaves out the backup folder, and items stay on the device. A run of another device
/// (<see cref="IsRemote"/>) has no items and cannot be reverted here.
/// </summary>
public sealed record CleanRun : CleanerEntity
{
    public RunKind Kind { get; init; }

    public string ProfileName { get; init; } = "";

    public RunTrigger Trigger { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    public string DeviceName { get; init; } = "";

    public int ItemCount { get; init; }

    public int SkippedCount { get; init; }

    public int FailedCount { get; init; }

    /// <summary>What was removed (bytes).</summary>
    public long RemovedBytes { get; init; }

    /// <summary>What lies in the backup now (bytes; less after a revert, 0 once the backup is gone).</summary>
    public long BackedUpBytes { get; init; }

    /// <summary>The name of the backup folder below the backups ("20261130-090012-3f2a9c1b"; local only).</summary>
    public string BackupFolder { get; init; } = "";

    public DateTimeOffset? BackupExpiresAt { get; init; }

    public BackupState BackupState { get; init; } = BackupState.None;

    public RunOutcome Outcome { get; init; } = RunOutcome.Running;

    /// <summary>German: "1,2 GB bereinigt · 1.234 Elemente".</summary>
    public string Summary { get; init; } = "";

    /// <summary>A run of another device (from the cloud): only its summary.</summary>
    public bool IsRemote { get; init; }

    /// <summary>The backup still lies on this device (it can be reverted, deleted, opened).</summary>
    [JsonIgnore]
    public bool HasBackup => !IsRemote && BackupFolder.Length > 0 && BackupState is BackupState.Backed or BackupState.Partial or BackupState.PartlyRestored;

    /// <summary>The summary the cloud gets: no backup folder (and never an item or a path).</summary>
    public CleanRun ForCloud() => this with { BackupFolder = "", IsRemote = false };

    public override string SortName() => StartedAt.UtcDateTime.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// One thing a run removed or changed (local only, table RunItem): where it was (<see cref="Location"/>: a path, a registry key with value, an
/// entry), where it lies in the backup (<see cref="BackupPath"/>, relative to the run's backup folder: "items/&lt;id&gt;/&lt;name&gt;"), how big,
/// whether it can be reverted, the outcome and a German message. <see cref="Data"/> is JSON: the registry snapshot, a startup entry …
/// </summary>
public sealed record RunItem : CleanerEntity
{
    public Guid RunId { get; init; }

    public RunItemKind Kind { get; init; }

    public string CleanerId { get; init; } = "";

    public string Location { get; init; } = "";

    public string BackupPath { get; init; } = "";

    public long Bytes { get; init; }

    /// <summary>The files the item covers (a folder or the files of a rule).</summary>
    public int FileCount { get; init; }

    public RunItemOutcome Outcome { get; init; }

    public bool Revertible { get; init; }

    public bool BackedUp { get; init; }

    public string Message { get; init; } = "";

    public string Data { get; init; } = "";
}
