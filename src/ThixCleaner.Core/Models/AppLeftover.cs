namespace ThixCleaner.Core.Models;

/// <summary>The folders of ~/Library where macOS apps leave their data (docs/DESIGN.md › App leftovers), in the order the page shows them.</summary>
public enum LeftoverArea
{
    ApplicationSupport,
    Caches,
    Preferences,
    Containers,
    SavedApplicationState,
    HttpStorages,
    WebKit,
    Logs,
    LaunchAgents,
}

/// <summary>One folder or file an app left behind (named after its bundle id) and the folder of ~/Library it lies in.</summary>
public sealed record LeftoverItem
{
    public string Path { get; init; } = "";

    /// <summary>The folder of ~/Library it lies in (the root of the removal).</summary>
    public string Root { get; init; } = "";

    public LeftoverArea Area { get; init; }

    public bool IsFolder { get; init; }

    public long Bytes { get; init; }

    public DateTimeOffset LastWritten { get; init; }
}

/// <summary>
/// What one app (a bundle id: "com.vendor.App") left behind in ~/Library (<see cref="Business.LeftoverService"/>): its folders and files with
/// their sizes. A group may hold only some of them (the ones the person chose).
/// </summary>
public sealed record LeftoverGroup
{
    public string BundleId { get; init; } = "";

    /// <summary>A readable name ("PhotoTool" of "com.oldvendor.PhotoTool", "Zoom" of "us.zoom.xos").</summary>
    public string Name { get; init; } = "";

    public IReadOnlyList<LeftoverItem> Items { get; init; } = [];

    public long Bytes => Items.Sum(item => item.Bytes);

    /// <summary>When the app last wrote any of it (the newest of its items).</summary>
    public DateTimeOffset LastWritten => Items.Count == 0 ? DateTimeOffset.MinValue : Items.Max(item => item.LastWritten);

    /// <summary>The areas it has something in, in their order.</summary>
    public IReadOnlyList<LeftoverArea> Areas => [.. Items.Select(item => item.Area).Distinct().Order()];
}
