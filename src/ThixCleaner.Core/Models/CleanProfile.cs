namespace ThixCleaner.Core.Models;

/// <summary>When a profile runs by itself.</summary>
public enum ScheduleKind
{
    None,
    AtLogin,
    Daily,
    Weekly,
}

/// <summary>The schedule of a profile: the kind, the time (Daily, Weekly) and the weekday (Weekly).</summary>
public sealed record Schedule
{
    public ScheduleKind Kind { get; init; }

    public TimeOnly Time { get; init; } = new(12, 0);

    public DayOfWeek Weekday { get; init; } = DayOfWeek.Monday;
}

/// <summary>An own folder of a profile: what to take below it (pattern, sub folders, only files older than <see cref="MinAgeDays"/> days).</summary>
public sealed record IncludeFolder
{
    public string Path { get; init; } = "";

    public string Pattern { get; init; } = "*";

    public bool Subfolders { get; init; } = true;

    public int MinAgeDays { get; init; }
}

/// <summary>
/// A cleaning profile ("Reinigungsprofil", synced collection "profiles"): which cleaners, own folders, patterns to leave alone and the schedule.
/// The built-in profile "Standard" (<see cref="IsDefault"/>) has no selection of its own while <see cref="SelectedCleanerIds"/> is empty: it is the
/// defaults of the catalog. The own folders are what the person typed (a folder that does not exist on a device is skipped there).
/// </summary>
public sealed record CleanProfile : CleanerEntity
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The built-in profile "Standard" (it cannot be deleted).</summary>
    public bool IsDefault { get; init; }

    /// <summary>The ids of the chosen cleaners (both systems; each device uses the ones it has).</summary>
    public List<string> SelectedCleanerIds { get; init; } = [];

    public List<IncludeFolder> IncludeFolders { get; init; } = [];

    /// <summary>Patterns of files and folders this profile never removes ("*.kdbx", "C:\Projekte\*").</summary>
    public List<string> ExcludePatterns { get; init; } = [];

    public Schedule Schedule { get; init; } = new();

    /// <summary>A scheduled run shows no window, only a notification.</summary>
    public bool Quiet { get; init; }

    public override string SortName() => (IsDefault ? "0" : "1") + Name;
}

/// <summary>What a person enters for a profile (create / update).</summary>
public sealed record ProfileInput
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public IReadOnlyList<string> SelectedCleanerIds { get; init; } = [];

    public IReadOnlyList<IncludeFolder> IncludeFolders { get; init; } = [];

    public IReadOnlyList<string> ExcludePatterns { get; init; } = [];

    public Schedule Schedule { get; init; } = new();

    public bool Quiet { get; init; }

    public static ProfileInput From(CleanProfile profile) => new()
    {
        Name = profile.Name,
        Description = profile.Description,
        SelectedCleanerIds = profile.SelectedCleanerIds,
        IncludeFolders = profile.IncludeFolders,
        ExcludePatterns = profile.ExcludePatterns,
        Schedule = profile.Schedule,
        Quiet = profile.Quiet,
    };
}

/// <summary>What a global exclusion names.</summary>
public enum ExclusionKind
{
    /// <summary>A folder with everything in it.</summary>
    Folder,

    /// <summary>One file.</summary>
    File,

    /// <summary>A pattern of names ("*.kdbx") or of paths ("*\Projekte\*").</summary>
    Pattern,
}

/// <summary>A global exclusion ("Ausnahme", synced collection "exclusions"): ThixCleaner never removes what it names.</summary>
public sealed record ExclusionRule : CleanerEntity
{
    /// <summary>The folder, the file or the pattern.</summary>
    public string Value { get; init; } = "";

    public ExclusionKind Kind { get; init; }

    public string Note { get; init; } = "";

    public override string SortName() => Value;
}

/// <summary>What a person enters for an exclusion.</summary>
public sealed record ExclusionInput(string Value, ExclusionKind Kind, string Note = "");

/// <summary>A domain whose cookies stay ("Cookies behalten", synced collection "cookies"); "example.com" keeps its sub domains too.</summary>
public sealed record CookieKeep : CleanerEntity
{
    public string Domain { get; init; } = "";

    public string Note { get; init; } = "";

    public override string SortName() => Domain;
}

/// <summary>What a person enters for a cookie to keep.</summary>
public sealed record CookieKeepInput(string Domain, string Note = "");
