namespace ThixCleaner.Core.Models;

/// <summary>What makes two files duplicates (any combination; the content is compared by SHA-256, and only after the sizes matched).</summary>
[Flags]
public enum DuplicateCriteria
{
    None = 0,

    /// <summary>The same file name (case ignored).</summary>
    Name = 1,

    /// <summary>The same size.</summary>
    Size = 2,

    /// <summary>The same time of the last change (to the second).</summary>
    Date = 4,

    /// <summary>The same content (SHA-256, streamed; only for files of the same size).</summary>
    Content = 8,
}

/// <summary>Which file of every group stays when a selection helper chooses the others.</summary>
public enum DuplicateKeep
{
    /// <summary>"Alle außer der neuesten": the most recently changed file stays.</summary>
    Newest,

    /// <summary>"Alle außer der ältesten": the oldest file stays.</summary>
    Oldest,

    /// <summary>"Alle außer dem ersten Ordner": the files in the first folder of the search stay.</summary>
    FirstFolder,
}

/// <summary>A search for duplicates: the folders, the criteria, the minimum size and what is skipped.</summary>
public sealed record DuplicateSearch
{
    /// <summary>The folders to search (each one checked by SafetyGuard.CheckChosenFolder; none inside another).</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    public DuplicateCriteria Criteria { get; init; } = DuplicateCriteria.Size | DuplicateCriteria.Content;

    /// <summary>Files smaller than this are left out (empty files always).</summary>
    public long MinimumBytes { get; init; } = 1024 * 1024;

    /// <summary>Hidden files and folders (and what lies in a hidden folder) are left out.</summary>
    public bool SkipHidden { get; init; } = true;

    /// <summary>System files are left out.</summary>
    public bool SkipSystem { get; init; } = true;

    public IProgress<DuplicateProgress>? Progress { get; init; }
}

/// <summary>Where a search is: listing the folders, then comparing the contents (files and bytes hashed of those to compare).</summary>
public sealed record DuplicateProgress(string Phase, string Location, int Files, int Compared, int ToCompare, long Bytes);

/// <summary>A file of a group: where it is, how big, when it was changed, and which folder of the search found it (0 = the first).</summary>
public sealed record DuplicateFile(string Path, long Bytes, DateTimeOffset LastWriteTime, int FolderIndex)
{
    public string Name => Machines.MachinePath.GetFileName(Path);

    public string Folder => Machines.MachinePath.GetParent(Path) ?? "";
}

/// <summary>Files that are the same by the criteria of the search; the newest first.</summary>
public sealed record DuplicateGroup(string Key, IReadOnlyList<DuplicateFile> Files)
{
    /// <summary>The SHA-256 of the content (hex) when the content was compared.</summary>
    public string? Hash { get; init; }

    /// <summary>The name of the group: the name most of its files have.</summary>
    public string Name => Files.GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase).OrderByDescending(group => group.Count()).First().Key;

    public long TotalBytes => Files.Sum(file => file.Bytes);

    /// <summary>What removing every copy but the biggest frees.</summary>
    public long WastedBytes => TotalBytes - Files.Max(file => file.Bytes);
}

/// <summary>What a search found: the groups (most wasted space first) and what it looked at.</summary>
public sealed record DuplicateResult
{
    public required DuplicateSearch Search { get; init; }

    public IReadOnlyList<DuplicateGroup> Groups { get; init; } = [];

    /// <summary>The files that were looked at (after the minimum size and the skipped ones).</summary>
    public int ScannedFiles { get; init; }

    public long ScannedBytes { get; init; }

    /// <summary>The files whose content was hashed.</summary>
    public int HashedFiles { get; init; }

    /// <summary>Folders or files that could not be read (rights, in use) – left out, never an error.</summary>
    public int UnreadableCount { get; init; }

    /// <summary>Links that were never followed.</summary>
    public int LinkCount { get; init; }

    public DateTimeOffset SearchedAt { get; init; }

    public TimeSpan Duration { get; init; }

    public int DuplicateFiles => Groups.Sum(group => group.Files.Count);

    public long WastedBytes => Groups.Sum(group => group.WastedBytes);

    /// <summary>The group a file belongs to (null: none).</summary>
    public DuplicateGroup? GroupOf(string path) =>
        Groups.FirstOrDefault(group => group.Files.Any(file => Machines.MachinePath.AreEqual(file.Path, path)));
}

/// <summary>"Ausgewählte entfernen": the chosen files of a search, removed in one run (kind Duplicates) with the confirmed pre-check.</summary>
public sealed record DuplicateRemovalRequest(DuplicateResult Result, IReadOnlyCollection<string> Paths)
{
    public BackupPlan? Plan { get; init; }

    /// <summary>"Ohne Sicherung fortfahren" (never under the policy RequireBackup).</summary>
    public bool AllowWithoutBackup { get; init; }

    public IProgress<RunProgress>? Progress { get; init; }
}
