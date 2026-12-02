using System.Text.Json.Serialization;

namespace ThixCleaner.Core.Models;

/// <summary>Whether a row still has to go to the cloud.</summary>
public enum SyncState
{
    Synced = 0,
    Pending = 1,

    /// <summary>The cloud refused it: it stays on this computer only.</summary>
    LocalOnly = 2,
}

/// <summary>
/// Everything ThixCleaner keeps of its own (profiles, exclusions, cookies to keep, the summaries of the runs – see docs/DESIGN.md): one row in
/// the store (<see cref="Infrastructure.CleanerStore"/>) and one item in the general sync of MatCloud. The JSON of a record is what the store
/// keeps and what the cloud gets; <see cref="SyncState"/> is local only. A run never carries a path to the cloud (CleanRun.ForCloud).
/// </summary>
public abstract record CleanerEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateTimeOffset CreateDate { get; init; }

    /// <summary>The last change (the cloud: the last writer wins by this).</summary>
    public DateTimeOffset UpdateDate { get; init; }

    [JsonIgnore]
    public SyncState SyncState { get; init; }

    /// <summary>The name the store orders a list of this kind by (a method, so it never becomes part of the JSON).</summary>
    public virtual string SortName() => "";
}
