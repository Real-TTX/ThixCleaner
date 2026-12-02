namespace ThixCleaner.Core.Models;

/// <summary>Where a startup entry comes from (docs/DESIGN.md › Startup).</summary>
public enum StartupSource
{
    /// <summary>A value of a Run key (HKCU / HKLM, also the 32-bit view WOW6432Node).</summary>
    Run,

    /// <summary>A value of a RunOnce key: starts once at the next sign-in, then Windows removes it.</summary>
    RunOnce,

    /// <summary>A shortcut or file in a startup folder (of the user or of all users).</summary>
    StartupFolder,

    /// <summary>A scheduled task that starts at log-on (read only).</summary>
    ScheduledTask,

    /// <summary>A LaunchAgent (macOS: ~/Library/LaunchAgents; /Library/LaunchAgents read only).</summary>
    LaunchAgent,

    /// <summary>A LaunchDaemon (macOS: /Library/LaunchDaemons, read only).</summary>
    LaunchDaemon,

    /// <summary>A login item of macOS ("Bei der Anmeldung öffnen", System Events).</summary>
    LoginItem,

    /// <summary>
    /// The startup task of a packaged app (MSIX, Microsoft Store: &lt;StartupTask&gt; in its AppxManifest.xml) – Windows keeps its state per user in
    /// …\AppModel\SystemAppData\&lt;package family&gt;\&lt;task id&gt;, value "State". Only enabled / disabled, never deleted (it belongs to the app).
    /// </summary>
    PackagedApp,
}

/// <summary>
/// The state of a packaged app's startup task, the numbers Windows writes into its value "State" (Windows.ApplicationModel.StartupTaskState). Without
/// a value the manifest's Enabled decides.
/// </summary>
public enum PackagedTaskState
{
    /// <summary>Off – as the app brings it, or the app switched it off.</summary>
    Disabled = 0,

    /// <summary>Switched off by the person (Task Manager, the settings, ThixCleaner): the app cannot switch it on again by itself.</summary>
    DisabledByUser = 1,

    Enabled = 2,

    /// <summary>A policy of the organization keeps it off (read only).</summary>
    DisabledByPolicy = 3,

    /// <summary>A policy of the organization keeps it on (read only).</summary>
    EnabledByPolicy = 4,
}

/// <summary>For whom something is installed or starts: the person signed in, or every user of the computer (needs administrator rights to change).</summary>
public enum InstallScope
{
    User,
    AllUsers,
}

/// <summary>Whether a startup entry starts.</summary>
public enum StartupState
{
    Enabled,
    Disabled,
}

/// <summary>How much an entry slows the sign-in down – an estimate (the size of the program and what it is), like Task Manager's "Startauswirkung".</summary>
public enum StartupImpact
{
    /// <summary>Nothing starts (the program is missing).</summary>
    None,
    Low,
    Medium,
    High,
}

/// <summary>
/// One thing that starts when the person signs in (<see cref="Business.StartupService"/>): its name, the command, the program and whether it exists, the
/// publisher when known, where it comes from, its state (Windows: the StartupApproved value like Task Manager; macOS: a LaunchAgent or login item
/// ThixCleaner put into the backup is "Deaktiviert") and an estimate of its impact. Plain data: the service reads and changes the machine.
/// </summary>
public sealed record StartupEntry
{
    /// <summary>What identifies the entry over a refresh ("Run|HKCU\…\Run|Spotify").</summary>
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>The command line (Run value, shortcut target with arguments, ProgramArguments of a plist, the app of a login item).</summary>
    public string Command { get; init; } = "";

    /// <summary>The program the command starts (null when it cannot be told).</summary>
    public string? ProgramPath { get; init; }

    /// <summary>Whether the program exists (null: unknown – a program without a full path).</summary>
    public bool? ProgramExists { get; init; }

    public string Publisher { get; init; } = "";

    public StartupSource Source { get; init; }

    public InstallScope Scope { get; init; }

    /// <summary>The 32-bit view of the registry (WOW6432Node).</summary>
    public bool Is32Bit { get; init; }

    /// <summary>Where the entry lives: the registry key, the startup folder, the folder of the plist, the task's folder, "System Events".</summary>
    public string Location { get; init; } = "";

    /// <summary>The name inside <see cref="Location"/>: the registry value, the file name of the shortcut or plist, the task, the login item.</summary>
    public string ValueName { get; init; } = "";

    /// <summary>The file of the entry (a shortcut, a plist; null for a registry value, a task or a login item).</summary>
    public string? FilePath { get; init; }

    /// <summary>Windows: the StartupApproved key that holds the state (null: the entry has none, e.g. RunOnce).</summary>
    public string? ApprovedKey { get; init; }

    public StartupState State { get; init; }

    /// <summary>When it was disabled (Task Manager writes the time into StartupApproved; ThixCleaner's run on macOS).</summary>
    public DateTimeOffset? DisabledAt { get; init; }

    public StartupImpact Impact { get; init; }

    /// <summary>Only shown, never changed (scheduled tasks, /Library/LaunchAgents and LaunchDaemons, a packaged app's task a policy decides).</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>Why it is only shown.</summary>
    public string ReadOnlyReason { get; init; } = "";

    /// <summary>A change needs administrator rights (HKLM, the startup folder of all users).</summary>
    public bool RequiresAdmin { get; init; }

    /// <summary>The entry can be disabled and enabled again (not RunOnce, not read only).</summary>
    public bool CanToggle { get; init; }

    /// <summary>The entry can be deleted (into the backup; never a packaged app's task).</summary>
    public bool CanDelete { get; init; }

    /// <summary>macOS: the label of a LaunchAgent / LaunchDaemon.</summary>
    public string Label { get; init; } = "";

    /// <summary>macOS: a login item that opens hidden.</summary>
    public bool Hidden { get; init; }

    /// <summary>A scheduled task: its trigger as Windows tells it ("Bei Anmeldung").</summary>
    public string Trigger { get; init; } = "";

    /// <summary>A packaged app: the family name of its package ("MSTeams_8wekyb3d8bbwe").</summary>
    public string PackageFamilyName { get; init; } = "";

    /// <summary>A packaged app: the TaskId of its startup task in the manifest.</summary>
    public string TaskId { get; init; } = "";

    /// <summary>A packaged app: the state as Windows keeps it (null for every other source).</summary>
    public PackagedTaskState? TaskState { get; init; }

    /// <summary>macOS: the run and the item that put a disabled LaunchAgent or login item into the backup ("Aktivieren" puts it back).</summary>
    public Guid? BackupRunId { get; init; }

    public Guid? BackupItemId { get; init; }

    /// <summary>macOS: until when a disabled entry stays in the backup (afterwards it is gone for good).</summary>
    public DateTimeOffset? BackupExpiresAt { get; init; }

    public bool IsEnabled => State == StartupState.Enabled;

    /// <summary>The program of the entry is gone (an entry left behind by an uninstalled program).</summary>
    public bool IsProgramMissing => ProgramExists == false;
}

/// <summary>What <see cref="Business.StartupService.ListAsync"/> found, and what it could not read (German notes: "Geplante Aufgaben: …").</summary>
public sealed record StartupList(IReadOnlyList<StartupEntry> Entries, IReadOnlyList<string> Notes);

/// <summary>The numbers of the health check ("Geschwindigkeit"): entries, enabled ones, entries whose program is missing, enabled ones of high impact.</summary>
public sealed record StartupSummary(int Total, int Enabled, int MissingProgram, int HighImpact);

/// <summary>
/// What ThixCleaner keeps with a startup item of a run (<see cref="RunItem.Data"/>): the kind of entry, what was done and what is needed to put it back
/// (a login item is added again by its path). Deliberately without a "key": the registry way back must not read it.
/// </summary>
public sealed record StartupItemData
{
    /// <summary>"launchAgent", "loginItem", "run", "folder".</summary>
    public string Entry { get; init; } = "";

    /// <summary>"disable", "enable" or "delete".</summary>
    public string Action { get; init; } = "";

    public string Name { get; init; } = "";

    public string Path { get; init; } = "";

    public string Label { get; init; } = "";

    public string Command { get; init; } = "";

    public bool Hidden { get; init; }
}

/// <summary>What an action of the startup, program or update pages did: the run (in the history) and its items (each with its outcome and message).</summary>
public sealed record ChangeResult(CleanRun Run, IReadOnlyList<RunItem> Items)
{
    /// <summary>Everything the action was about happened (nothing skipped or failed).</summary>
    public bool Succeeded => Items.Count > 0 && Items.All(item => item.Outcome is RunItemOutcome.Removed or RunItemOutcome.Restored);

    /// <summary>The first reason something did not happen (or "").</summary>
    public string Problem => Items.FirstOrDefault(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed or RunItemOutcome.RestoreFailed)?.Message ?? "";
}
