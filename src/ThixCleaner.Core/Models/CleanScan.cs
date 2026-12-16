using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Models;

/// <summary>What an analysis (<see cref="Business.ScanService"/>) covers: the cleaners, the own folders of a profile and its patterns.</summary>
public sealed record ScanRequest
{
    public IReadOnlyList<CleanerDefinition> Cleaners { get; init; } = [];

    /// <summary>The own folders of the profile (folders missing on this machine are left out by the scan).</summary>
    public IReadOnlyList<IncludeFolder> IncludeFolders { get; init; } = [];

    /// <summary>The patterns of the profile that are never removed (besides the global exclusions).</summary>
    public IReadOnlyList<string> ExcludePatterns { get; init; } = [];

    public string ProfileName { get; init; } = "";
}

/// <summary>How a cleaner stands after the analysis.</summary>
public enum FindingState
{
    /// <summary>Something can be cleaned.</summary>
    Ready,

    /// <summary>Nothing found.</summary>
    Empty,

    /// <summary>A program that must be closed first runs (<see cref="ScanFinding.BlockingProcess"/>): skipped.</summary>
    Blocked,

    /// <summary>Needs administrator rights: cleaned by the elevated helper run (the system asks first).</summary>
    NeedsAdmin,

    /// <summary>Its folders cannot be read (macOS: "Festplattenvollzugriff" missing).</summary>
    NoAccess,
}

/// <summary>What a place of a finding is.</summary>
public enum ScanLocationKind
{
    /// <summary>The files of a rule below a root folder.</summary>
    Files,

    /// <summary>One entry of the recycle bin / the Trash (a file or a folder).</summary>
    Entry,

    /// <summary>A browser's database (cookies, history): rows are removed with SQL, the file stays.</summary>
    Database,

    /// <summary>A command (DNS cache, clipboard): no files.</summary>
    Command,
}

/// <summary>One place a cleaner found something: a root folder with its files, an entry of the recycle bin, a database, a command.</summary>
public sealed record ScanLocation
{
    public ScanLocationKind Kind { get; init; }

    /// <summary>The root folder, the entry, the database file ("" for a command).</summary>
    public string Path { get; init; } = "";

    /// <summary>The folder a removal must lie in (SafetyGuard).</summary>
    public string Root { get; init; } = "";

    /// <summary>The rule of a <see cref="ScanLocationKind.Files"/> place.</summary>
    public FileRule? Rule { get; init; }

    public int Files { get; init; }

    public long Bytes { get; init; }

    /// <summary>Database rows that go (cookies, history entries).</summary>
    public int Entries { get; init; }

    /// <summary>Database rows that stay (cookies of kept domains).</summary>
    public int Kept { get; init; }

    /// <summary>The size of the database file (what its backup takes).</summary>
    public long DatabaseBytes { get; init; }

    /// <summary>Where an entry of the recycle bin was before it was deleted ("" when unknown).</summary>
    public string OriginalPath { get; init; } = "";

    /// <summary>The metadata file of a Windows recycle bin entry ($I…) that goes with it.</summary>
    public string CompanionPath { get; init; } = "";

    /// <summary>Parts could not be read (administrator rights, Festplattenvollzugriff, a locked database).</summary>
    public bool Unreadable { get; init; }

    /// <summary>Files left alone because an exclusion names them.</summary>
    public int Excluded { get; init; }
}

/// <summary>What the analysis found for one cleaner.</summary>
public sealed record ScanFinding
{
    public required CleanerDefinition Cleaner { get; init; }

    public IReadOnlyList<ScanLocation> Locations { get; init; } = [];

    public FindingState State { get; init; }

    /// <summary>The program that must be closed first and runs ("msedge"), or "".</summary>
    public string BlockingProcess { get; init; } = "";

    public long Bytes => Locations.Sum(location => location.Bytes);

    public int Files => Locations.Sum(location => location.Files);

    public int Entries => Locations.Sum(location => location.Entries);

    public int Kept => Locations.Sum(location => location.Kept);

    public int Excluded => Locations.Sum(location => location.Excluded);

    public bool HasUnreadable => Locations.Any(location => location.Unreadable);

    /// <summary>A command (DNS, clipboard) always has its one place.</summary>
    public bool IsCommand => Cleaner.Action is CleanerAction.FlushDns or CleanerAction.ClearClipboard;

    /// <summary>Something was found (bytes, files, rows) or it is a command.</summary>
    public bool HasContent => IsCommand || Bytes > 0 || Files > 0 || Entries > 0;

    /// <summary>Nothing to clean: nothing found and nothing that could not be read.</summary>
    public bool IsEmpty => !HasContent && !HasUnreadable;

    /// <summary>
    /// It can be cleaned: something was found – or, for a cleaner that needs administrator rights, its folders could not be read without them (the
    /// elevated helper reads and cleans them).
    /// </summary>
    public bool CanClean => State == FindingState.Ready && HasContent || State == FindingState.NeedsAdmin && !IsEmpty;
}

/// <summary>The analysis of a selection of cleaners (<see cref="Business.ScanService"/>): what a clean would take.</summary>
public sealed record ScanResult
{
    public IReadOnlyList<ScanFinding> Findings { get; init; } = [];

    public OsPlatform Platform { get; init; }

    public string ProfileName { get; init; } = "";

    /// <summary>The patterns of the profile (the clean honours them too).</summary>
    public IReadOnlyList<string> ExcludePatterns { get; init; } = [];

    public DateTimeOffset ScannedAt { get; init; }

    /// <summary>The analysis was stopped before it was complete.</summary>
    public bool Cancelled { get; init; }

    public long TotalBytes => Findings.Where(finding => finding.State != FindingState.Blocked).Sum(finding => finding.Bytes);

    public int TotalFiles => Findings.Where(finding => finding.State != FindingState.Blocked).Sum(finding => finding.Files);

    public int TotalEntries => Findings.Where(finding => finding.State != FindingState.Blocked).Sum(finding => finding.Entries);

    /// <summary>
    /// The root folders of findings that were left out (<see cref="Only"/>): a clean of a wider folder that holds them leaves them alone, so it takes
    /// exactly what the analysis counted for the chosen cleaners (the user caches of macOS hold the caches of the browsers).
    /// </summary>
    public IReadOnlyList<string> Spared { get; init; } = [];

    /// <summary>The findings of some cleaners only (the selection of the table, the safe part of the health check).</summary>
    public ScanResult Only(IEnumerable<string> cleanerIds)
    {
        var ids = cleanerIds.ToHashSet(StringComparer.Ordinal);
        var spared = Findings.Where(finding => !ids.Contains(finding.Cleaner.Id))
            .SelectMany(finding => finding.Locations)
            .Where(location => location.Kind == ScanLocationKind.Files && location.Files > 0)
            .Select(location => location.Path);
        return this with { Findings = [.. Findings.Where(finding => ids.Contains(finding.Cleaner.Id))], Spared = [.. Spared.Concat(spared).Distinct()] };
    }

    public ScanFinding? Find(string cleanerId) => Findings.FirstOrDefault(finding => finding.Cleaner.Id == cleanerId);
}

/// <summary>Where an analysis is: the cleaner and the place it reads, the files and bytes so far, the places done of all.</summary>
public sealed record ScanProgress(string Cleaner, string Location, int Files, long Bytes, int Done, int Total);

/// <summary>How a clean runs (<see cref="Business.CleanService.CleanAsync"/>).</summary>
public sealed record CleanOptions
{
    public RunTrigger Trigger { get; init; } = RunTrigger.Manual;

    /// <summary>The pre-check the person confirmed (null: decided item by item).</summary>
    public BackupPlan? Plan { get; init; }

    /// <summary>The person chose "Ohne Sicherung fortfahren".</summary>
    public bool AllowWithoutBackup { get; init; }

    /// <summary>No prompt (scheduled, tray, command line): what needs administrator rights is skipped unless the process has them.</summary>
    public bool Quiet { get; init; }

    public IProgress<RunProgress>? Progress { get; init; }
}

/// <summary>What the confirmation of a clean shows (<see cref="Business.CleanService.Preview"/>).</summary>
public sealed record CleanPreview
{
    public required BackupPlan Plan { get; init; }

    /// <summary>The findings that will be cleaned.</summary>
    public IReadOnlyList<ScanFinding> Cleaned { get; init; } = [];

    /// <summary>What cannot be brought back (DNS, clipboard; everything under BackupMode "Nichts sichern").</summary>
    public IReadOnlyList<ScanFinding> Final { get; init; } = [];

    /// <summary>What is left out (a program runs, it cannot be read).</summary>
    public IReadOnlyList<ScanFinding> Skipped { get; init; } = [];

    /// <summary>What the system asks administrator rights for.</summary>
    public IReadOnlyList<ScanFinding> NeedsAdmin { get; init; } = [];

    public long Bytes { get; init; }

    public int Files { get; init; }

    public int Entries { get; init; }

    /// <summary>Until when the backup stays (null: nothing goes into it).</summary>
    public DateTimeOffset? BackupUntil { get; init; }
}

/// <summary>The data of a recycle bin / Trash item (<see cref="RunItem.Data"/>): where the deleted file was before it went to the recycle bin.</summary>
public sealed record RecycleBinItemData
{
    public string OriginalPath { get; init; } = "";

    /// <summary>The "$I…" metadata file of a Windows recycle bin entry: it goes back with its "$R…" file, never alone (HistoryService.IsCompanion).</summary>
    public bool IsCompanion { get; init; }
}

/// <summary>What a clean did: the run and its items.</summary>
public sealed record CleanResult(CleanRun Run, IReadOnlyList<RunItem> Items)
{
    public int Removed => Items.Count(item => item.Outcome == RunItemOutcome.Removed);

    public int Skipped => Items.Count(item => item.Outcome == RunItemOutcome.Skipped);

    public int Failed => Items.Count(item => item.Outcome == RunItemOutcome.Failed);
}

/// <summary>The four areas of the health check ("Zustandsprüfung").</summary>
public enum HealthArea
{
    Privacy,
    Space,
    Speed,
    Security,
}

/// <summary>How an area of the health check stands.</summary>
public enum HealthState
{
    Good,
    Attention,
    NotChecked,
}

/// <summary>One area of the health check: its state, the headline ("412 Cookies"), a line under it and the findings in words.</summary>
public sealed record HealthSection(HealthArea Area, HealthState State, string Headline, string Detail)
{
    public long Bytes { get; init; }

    public int Count { get; init; }

    public IReadOnlyList<string> Lines { get; init; } = [];

    public static HealthSection NotChecked(HealthArea area) => new(area, HealthState.NotChecked, T("Nicht geprüft", "Not checked"), "");
}

/// <summary>
/// The result of "Zustand prüfen" (<see cref="Business.HealthCheckService"/>): the analysis behind it and the four areas. Speed and security are
/// filled by the features that know them (startup entries, outdated programs); without them they are "Nicht geprüft".
/// </summary>
public sealed class HealthReport
{
    public DateTimeOffset CheckedAt { get; init; }

    /// <summary>The analysis of the privacy cleaners and of the safe part of the profile.</summary>
    public required ScanResult Scan { get; init; }

    /// <summary>The profile whose safe part "Alles bereinigen" cleans.</summary>
    public string ProfileName { get; init; } = "";

    /// <summary>The cleaners of "Alles bereinigen": the safe, revertible part of the profile.</summary>
    public IReadOnlyList<string> SafeCleanerIds { get; init; } = [];

    public HealthSection Privacy { get; set; } = HealthSection.NotChecked(HealthArea.Privacy);

    public HealthSection Space { get; set; } = HealthSection.NotChecked(HealthArea.Space);

    public HealthSection Speed { get; set; } = HealthSection.NotChecked(HealthArea.Speed);

    public HealthSection Security { get; set; } = HealthSection.NotChecked(HealthArea.Security);

    public IReadOnlyList<HealthSection> Sections => [Privacy, Space, Speed, Security];

    /// <summary>What "Alles bereinigen" cleans.</summary>
    public ScanResult SafePart => Scan.Only(SafeCleanerIds);
}

/// <summary>A profile whose scheduled run is due (<see cref="Business.ScheduleService"/>).</summary>
public sealed record DueRun(CleanProfile Profile, DateTimeOffset DueAt, bool Missed);

/// <summary>What the smart cleaning found (a quick analysis of the profile of this device, at most daily).</summary>
public sealed record SmartCleaningResult(long Bytes, long ThresholdBytes, string ProfileName)
{
    public bool IsAboveThreshold => Bytes >= ThresholdBytes;
}
