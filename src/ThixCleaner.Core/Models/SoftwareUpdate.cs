namespace ThixCleaner.Core.Models;

/// <summary>The package managers that know newer versions: winget (Windows), Homebrew and mas (the App Store, macOS).</summary>
public enum UpdateTool
{
    Winget,
    Homebrew,
    AppStore,
}

/// <summary>An installed program a newer version is known for (<see cref="Business.SoftwareUpdateService"/>).</summary>
public sealed record OutdatedProgram
{
    public UpdateTool Tool { get; init; }

    /// <summary>The id of the tool (winget: "Mozilla.Firefox"; Homebrew: the formula or cask; mas: the App Store number).</summary>
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string InstalledVersion { get; init; } = "";

    public string AvailableVersion { get; init; } = "";

    /// <summary>Where it comes from ("winget", "msstore", "Homebrew", "Homebrew Cask", "App Store").</summary>
    public string Source { get; init; } = "";

    /// <summary>Homebrew: a cask (an app), not a formula.</summary>
    public bool IsCask { get; init; }

    /// <summary>The tool shortened the name or the id ("…") because its table was too narrow.</summary>
    public bool IsTruncated { get; init; }

    /// <summary>It is only updated on its own ("Alle aktualisieren" leaves it out): winget's table of packages that need explicit targeting.</summary>
    public bool OnlyAlone { get; init; }

    /// <summary>It can be updated from here (not pinned, its id complete).</summary>
    public bool CanUpdate { get; init; } = true;

    /// <summary>Why it cannot be updated, or what to know ("Angeheftet", "Id gekürzt").</summary>
    public string Note { get; init; } = "";

    /// <summary>What identifies it over a refresh ("Winget:Mozilla.Firefox").</summary>
    public string Key => $"{Tool}:{Id}";
}

/// <summary>Whether a tool is there (<see cref="Path"/>), and what the last check with it said.</summary>
public sealed record UpdateToolState
{
    public UpdateTool Tool { get; init; }

    public bool IsAvailable { get; init; }

    /// <summary>Where the tool is (null when it is missing).</summary>
    public string? Path { get; init; }

    /// <summary>German: what is missing or went wrong ("" when it worked).</summary>
    public string Note { get; init; } = "";

    /// <summary>The last check with this tool failed (<see cref="Note"/> says why).</summary>
    public bool Failed { get; init; }

    /// <summary>The tool is needed for updates on this system (winget, Homebrew); mas only adds the App Store.</summary>
    public bool IsOptional { get; init; }
}

/// <summary>The last "Nach Updates suchen": when, what was found and the state of every tool (kept for the health check: "Sicherheit").</summary>
public sealed record UpdateCheck
{
    public DateTimeOffset CheckedAt { get; init; }

    public List<OutdatedProgram> Programs { get; init; } = [];

    public List<UpdateToolState> Tools { get; init; } = [];
}
