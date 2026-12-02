using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Models;

/// <summary>A primitive operation the elevated helper run executes.</summary>
public enum JobOperationKind
{
    RemoveFile,
    RemoveFolder,
    RemoveRuleMatches,
    RemoveRegistryValue,
    RemoveRegistryKey,
    SetRegistryValue,
    RunCommand,

    /// <summary>Puts items of a run back (the revert of items that need administrator rights).</summary>
    Restore,
}

/// <summary>One operation of an <see cref="ElevationJob"/> (only the fields of its kind are used).</summary>
public sealed record JobOperation
{
    public JobOperationKind Kind { get; init; }

    public string CleanerId { get; init; } = "";

    public bool Recreatable { get; init; }

    public RunItemKind? ItemKind { get; init; }

    /// <summary>RemoveFile, RemoveFolder: the path and the root it must lie in.</summary>
    public string Path { get; init; } = "";

    public string Root { get; init; } = "";

    /// <summary>RemoveRuleMatches: the rule (the elevated run resolves its known folder itself) and the resolved root it works below.</summary>
    public FileRule? Rule { get; init; }

    /// <summary>Registry operations.</summary>
    public string Key { get; init; } = "";

    public string ValueName { get; init; } = "";

    public RegistryValue? Value { get; init; }

    /// <summary>RunCommand: an allowed program (ElevationService.AllowedCommands) and its arguments; what the item says.</summary>
    public string Program { get; init; } = "";

    public List<string> Arguments { get; init; } = [];

    public string Description { get; init; } = "";

    /// <summary>Restore: the items to put back (the elevated run has no database).</summary>
    public List<RunItem> Items { get; init; } = [];

    public static JobOperation RemoveFile(string path, string root, ItemOptions options) =>
        new() { Kind = JobOperationKind.RemoveFile, Path = path, Root = root, CleanerId = options.CleanerId, Recreatable = options.Recreatable, ItemKind = options.Kind };

    public static JobOperation RemoveFolder(string path, string root, ItemOptions options) =>
        new() { Kind = JobOperationKind.RemoveFolder, Path = path, Root = root, CleanerId = options.CleanerId, Recreatable = options.Recreatable, ItemKind = options.Kind };

    public static JobOperation RemoveRuleMatches(FileRule rule, string root, ItemOptions options) =>
        new() { Kind = JobOperationKind.RemoveRuleMatches, Rule = rule, Root = root, CleanerId = options.CleanerId, Recreatable = options.Recreatable };

    public static JobOperation RemoveRegistryValue(string key, string valueName, ItemOptions options) =>
        new() { Kind = JobOperationKind.RemoveRegistryValue, Key = key, ValueName = valueName, CleanerId = options.CleanerId, ItemKind = options.Kind };

    public static JobOperation RemoveRegistryKey(string key, ItemOptions options) =>
        new() { Kind = JobOperationKind.RemoveRegistryKey, Key = key, CleanerId = options.CleanerId, ItemKind = options.Kind };

    public static JobOperation SetRegistryValue(string key, RegistryValue value, ItemOptions options) =>
        new() { Kind = JobOperationKind.SetRegistryValue, Key = key, Value = value, CleanerId = options.CleanerId, ItemKind = options.Kind };

    public static JobOperation RunCommand(string description, string program, IEnumerable<string> arguments, ItemOptions options) =>
        new() { Kind = JobOperationKind.RunCommand, Description = description, Program = program, Arguments = [.. arguments], CleanerId = options.CleanerId, ItemKind = options.Kind };
}

/// <summary>
/// The job of the elevated helper run ("ThixCleaner --elevated-job &lt;job.json&gt;"): primitive operations prepared by the normal process for
/// one run, executed through the same RunSession into the same backup folder. It lies in that backup folder (jobs/), its result next to it.
/// </summary>
public sealed record ElevationJob
{
    public int Format { get; init; } = 1;

    public Guid JobId { get; init; } = Guid.NewGuid();

    public Guid RunId { get; init; }

    /// <summary>The backup folder of the run (full path; it must lie in a folder named "backups").</summary>
    public string BackupFolder { get; init; } = "";

    public BackupMode Mode { get; init; }

    /// <summary>What may still go into the backup (bytes).</summary>
    public long BackupBudget { get; init; }

    /// <summary>
    /// The drive of the backups when its free space, not the limit of the settings, is the budget: the helper's words of what did not fit name
    /// it as the run's own do. Null: the limit.
    /// </summary>
    public string? BackupDriveName { get; init; }

    public bool AllowWithoutBackup { get; init; }

    public bool RecreatableWithoutBackup { get; init; }

    public List<ExclusionRule> Exclusions { get; init; } = [];

    public List<string> ExcludePatterns { get; init; } = [];

    public List<JobOperation> Operations { get; init; } = [];

    /// <summary>macOS: the user whose backup it is (the elevated run gives the folders it creates back to them).</summary>
    public int? OwnerUserId { get; init; }
}

/// <summary>What the elevated run did: one item per operation (or more), written next to the job.</summary>
public sealed record ElevationResult
{
    public Guid JobId { get; init; }

    public bool Completed { get; init; }

    /// <summary>Why the job did not run (declined, the program failed).</summary>
    public string Error { get; init; } = "";

    public bool Declined { get; init; }

    public List<RunItem> Items { get; init; } = [];
}
