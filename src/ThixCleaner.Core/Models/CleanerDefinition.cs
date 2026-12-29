using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Models;

/// <summary>Where a cleaner belongs in the tree of "Reinigung".</summary>
public enum Category
{
    System,
    Browser,
    Application,
    Developer,
    Privacy,
    ThixApps,
}

/// <summary>How careful a cleaner is: Safe (caches, temporary files) or Caution (cookies, history, recent documents …).</summary>
public enum Risk
{
    Safe,
    Caution,
}

/// <summary>Whether what a cleaner or action removes can be brought back ("Rückgängig möglich" / "Teilweise" / "Endgültig").</summary>
public enum Revertibility
{
    Full,
    Partial,
    None,
}

/// <summary>What a cleaner does: remove files of its rules, or one of the special actions.</summary>
public enum CleanerAction
{
    Files,
    RecycleBin,
    BrowserCookies,
    BrowserHistory,
    FlushDns,
    ClearClipboard,
    RegistryValues,
}

/// <summary>
/// Which files a cleaner takes: below a known folder (<see cref="Root"/>) or an absolute folder (<see cref="Folder"/>, the own folders of a
/// profile), at <see cref="RelativePath"/> ('/'-separated; "*" stands for one whole folder name: "Google/Chrome/User Data/*/Cache" is every
/// profile), the files matching <see cref="FilePattern"/> ("*", "*.log;*.tmp", "thumbcache_*.db"), with sub folders when <see cref="Recursive"/>,
/// only those older than <see cref="MinAge"/>; afterwards the empty folders below the root go when <see cref="RemoveEmptyFolders"/>. The root
/// itself is never removed. <see cref="Platform"/> null: the rule applies on both systems.
/// </summary>
public sealed record FileRule
{
    public KnownFolder Root { get; init; }

    /// <summary>An absolute folder instead of <see cref="Root"/> (the own folders of a profile).</summary>
    public string? Folder { get; init; }

    public string RelativePath { get; init; } = "";

    public string FilePattern { get; init; } = "*";

    /// <summary>Names the rule never takes although <see cref="FilePattern"/> matches them (";" for several; e.g. Explorer's Quick Access list).</summary>
    public string ExcludePattern { get; init; } = "";

    public bool Recursive { get; init; } = true;

    public TimeSpan? MinAge { get; init; }

    public bool RemoveEmptyFolders { get; init; }

    public OsPlatform? Platform { get; init; }

    /// <summary>A rule below a known folder.</summary>
    public static FileRule Below(KnownFolder root, string relativePath = "", string pattern = "*", bool recursive = true, TimeSpan? minAge = null,
        bool removeEmptyFolders = false, OsPlatform? platform = null) =>
        new()
        {
            Root = root,
            RelativePath = relativePath,
            FilePattern = pattern,
            Recursive = recursive,
            MinAge = minAge,
            RemoveEmptyFolders = removeEmptyFolders,
            Platform = platform,
        };
}

/// <summary>
/// A cleaner of the catalog (not stored: <see cref="Business.CleanerCatalog"/> is code). Its <see cref="Id"/> is the same on both systems
/// ("browser.edge.cache"), so a synced profile selects it everywhere; <see cref="Platform"/> null means both, and <see cref="Rules"/> may be
/// for one system only (<see cref="FileRule.Platform"/>). The texts are German.
/// </summary>
public sealed record CleanerDefinition
{
    /// <summary>"win.system.temp", "browser.edge.cache", "mac.system.caches" …</summary>
    public required string Id { get; init; }

    public required Category Category { get; init; }

    /// <summary>The display group: "Windows", "macOS", "Microsoft Edge", "Discord" …</summary>
    public required string Group { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = "";

    /// <summary>The system (null: both).</summary>
    public OsPlatform? Platform { get; init; }

    public Risk Risk { get; init; } = Risk.Safe;

    /// <summary>Part of the default selection (the profile "Standard").</summary>
    public bool SelectedByDefault { get; init; }

    /// <summary>Needs administrator rights (cleaned by the elevated helper run).</summary>
    public bool RequiresAdmin { get; init; }

    public Revertibility Revertibility { get; init; } = Revertibility.Full;

    /// <summary>Caches and temporary files: they come back by themselves (BackupMode "Important" removes them without a backup).</summary>
    public bool Recreatable { get; init; }

    /// <summary>Programs that must be closed first ("msedge", "chrome", "firefox", "Safari").</summary>
    public IReadOnlyList<string> BlockingProcesses { get; init; } = [];

    public CleanerAction Action { get; init; } = CleanerAction.Files;

    public IReadOnlyList<FileRule> Rules { get; init; } = [];

    /// <summary>Whether the cleaner exists on the system. On Linux one without a system of its own needs a rule that names Linux: the others know only the folders of Windows and macOS.</summary>
    public bool IsFor(OsPlatform platform) => Platform == platform || (Platform is null && (platform != OsPlatform.Linux || Rules.Any(rule => rule.Platform == platform)));

    /// <summary>The cleaner as it is on the system: only the rules of that system.</summary>
    public CleanerDefinition For(OsPlatform platform) => this with { Rules = [.. Rules.Where(rule => rule.Platform is null || rule.Platform == platform)] };
}

/// <summary>A group of the tree ("Microsoft Edge") with its cleaners.</summary>
public sealed record CleanerGroup(Category Category, string Name, IReadOnlyList<CleanerDefinition> Cleaners);

/// <summary>A category of the tree ("Browser") with its groups.</summary>
public sealed record CleanerCategory(Category Category, IReadOnlyList<CleanerGroup> Groups);
