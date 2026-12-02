namespace ThixCleaner.Core.Models;

/// <summary>What kind of file it is, by its extension (the disk analyzer's categories, docs/DESIGN.md › Disk analyzer).</summary>
public enum FileCategory
{
    Pictures,
    Music,
    Videos,
    Documents,
    Archives,
    Installers,
    Programs,
    Other,
}

/// <summary>Where a scan of the disk analyzer is: the folder it reads now, what it found so far.</summary>
public sealed record DiskScanProgress(string Folder, int Files, int Folders, long Bytes);

/// <summary>The space of one category in a scan: bytes and files.</summary>
public sealed record CategoryUsage(FileCategory Category, long Bytes, int Files);

/// <summary>
/// A folder or file of a scan (the lists "Größte Ordner" and "Größte Dateien"): where it is, how big (a folder: everything below it), how many
/// files, when it was written, its category (a file) or the bytes of each category below it (a folder, so a removal can be counted off), and why it
/// may never be removed (null: it may).
/// </summary>
public sealed record DiskEntry
{
    public required string Path { get; init; }

    public required string Name { get; init; }

    public bool IsFolder { get; init; }

    public long Bytes { get; init; }

    /// <summary>A file: 1; a folder: the files below it.</summary>
    public int Files { get; init; }

    public DateTimeOffset LastWriteTime { get; init; }

    /// <summary>The category of a file (a folder: <see cref="FileCategory.Other"/>, see <see cref="CategoryBytes"/>).</summary>
    public FileCategory Category { get; init; }

    /// <summary>A folder: the bytes of every category below it (index = <see cref="FileCategory"/>); a file: empty.</summary>
    public IReadOnlyList<long> CategoryBytes { get; init; } = [];

    /// <summary>A folder: the files of every category below it (index = <see cref="FileCategory"/>); a file: empty.</summary>
    public IReadOnlyList<int> CategoryFiles { get; init; } = [];

    /// <summary>The folder it lies in.</summary>
    public string Folder { get; init; } = "";

    /// <summary>The German reason it is never removed (SafetyGuard), or null.</summary>
    public string? Protection { get; init; }
}

/// <summary>
/// What a scan of a drive or folder found: the totals, the categories, the biggest folders (tree sizes) and the biggest files – overall and per
/// category – and what could not be read. A removal changes it through <c>DiskAnalyzerService.AfterRemoval</c>; the scan itself is not repeated.
/// </summary>
public sealed record DiskScanResult
{
    /// <summary>The drive or folder that was scanned – the allowed area of a removal.</summary>
    public required string Root { get; init; }

    /// <summary>A drive (its root) was scanned, not a folder.</summary>
    public bool IsDrive { get; init; }

    /// <summary>The name of the drive or the folder ("Windows (C:)", "Videos").</summary>
    public string Label { get; init; } = "";

    public DateTimeOffset ScannedAt { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>The bytes of every file found.</summary>
    public long TotalBytes { get; init; }

    public int FileCount { get; init; }

    public int FolderCount { get; init; }

    /// <summary>Links (junctions, symbolic links) that were listed but never entered.</summary>
    public int LinkCount { get; init; }

    /// <summary>Folders that could not be read ("nicht lesbar": rights, in use) – counted, never an error.</summary>
    public int UnreadableCount { get; init; }

    /// <summary>The first folders that could not be read.</summary>
    public IReadOnlyList<string> UnreadableFolders { get; init; } = [];

    /// <summary>Folders that belong to another drive or volume (macOS: /Volumes, the data volume) and were left out.</summary>
    public IReadOnlyList<string> OtherVolumes { get; init; } = [];

    /// <summary>Every category in the order of <see cref="FileCategory"/> (also the empty ones).</summary>
    public IReadOnlyList<CategoryUsage> Categories { get; init; } = [];

    /// <summary>The biggest folders below the root (the root itself is not listed), biggest first.</summary>
    public IReadOnlyList<DiskEntry> Folders { get; init; } = [];

    /// <summary>The biggest files, biggest first (the biggest of every category are kept, so a filter by category has its own list).</summary>
    public IReadOnlyList<DiskEntry> Files { get; init; } = [];

    /// <summary>The usage of a category.</summary>
    public CategoryUsage Of(FileCategory category) => Categories.FirstOrDefault(usage => usage.Category == category) ?? new CategoryUsage(category, 0, 0);
}

/// <summary>
/// "Entfernen" of the disk analyzer: the chosen files and folders of a scan, removed in one run (kind DiskCleanup) with the confirmed pre-check.
/// </summary>
public sealed record DiskRemovalRequest(DiskScanResult Scan, IReadOnlyList<string> Paths)
{
    /// <summary>The pre-check the person confirmed (<c>DiskAnalyzerService.PlanRemoval</c>).</summary>
    public BackupPlan? Plan { get; init; }

    /// <summary>"Ohne Sicherung fortfahren" (never under the policy RequireBackup).</summary>
    public bool AllowWithoutBackup { get; init; }

    public IProgress<RunProgress>? Progress { get; init; }
}

/// <summary>What a removal did: the run (revertible through its backup) and its items.</summary>
public sealed record FileRemovalResult(CleanRun Run, IReadOnlyList<RunItem> Items)
{
    public int Removed => Items.Count(item => item.Outcome == RunItemOutcome.Removed);

    public int Skipped => Items.Count(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed);

    public long RemovedBytes => Items.Where(item => item.Outcome == RunItemOutcome.Removed).Sum(item => item.Bytes);
}
