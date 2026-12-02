namespace ThixCleaner.Core.Models;

/// <summary>The order of the runs in "Verlauf".</summary>
public enum RunSort
{
    Newest,
    Oldest,
    Largest,
    Kind,
}

/// <summary>Which runs "Verlauf" shows: search, the filters Art / Gerät / Sicherung, the order and the page (0-based).</summary>
public sealed record RunQuery
{
    public string Search { get; init; } = "";

    public RunKind? Kind { get; init; }

    /// <summary>The device name (null: every device).</summary>
    public string? Device { get; init; }

    /// <summary>Only runs of this device (true) or of others (false); null: both.</summary>
    public bool? Local { get; init; }

    public BackupState? Backup { get; init; }

    public RunSort Sort { get; init; } = RunSort.Newest;

    public int Page { get; init; }

    public int PageSize { get; init; } = 50;
}

/// <summary>One page of runs and how many there are in all.</summary>
public sealed record RunPage(IReadOnlyList<CleanRun> Runs, int Total, int Page, int PageSize)
{
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (Total + PageSize - 1) / PageSize);
}

/// <summary>Which items of a run "Elemente" shows.</summary>
public sealed record ItemQuery
{
    public string Search { get; init; } = "";

    public RunItemOutcome? Outcome { get; init; }

    public RunItemKind? Kind { get; init; }

    /// <summary>Only items that can be put back.</summary>
    public bool OnlyRevertible { get; init; }

    public int Page { get; init; }

    public int PageSize { get; init; } = 100;
}

/// <summary>One page of items.</summary>
public sealed record ItemPage(IReadOnlyList<RunItem> Items, int Total, int Page, int PageSize)
{
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (Total + PageSize - 1) / PageSize);
}

/// <summary>The totals of the history (the overview): runs of this device, what they removed, what lies in backups now.</summary>
public sealed record HistoryTotals(int RunCount, long RemovedBytes, long BackupBytes, int RevertibleRuns, DateTimeOffset? LastRun, DateTimeOffset? NextExpiry);
