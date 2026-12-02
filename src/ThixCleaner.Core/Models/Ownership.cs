using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Models;

/// <summary>
/// macOS: who owned an item before it went into the backup – recorded for everything the elevated helper moves and for every item moved out of a
/// folder of root (<see cref="Business.MacOwnership"/>, docs/DESIGN.md › Elevation). It lies in the backup next to the item
/// (items/&lt;item id&gt;/&lt;name&gt;.owner.json), never in the database of the cloud. The revert decides by it who puts the item back, and the elevated
/// helper gives the folders it makes again this owner and mode.
/// </summary>
public sealed record OwnershipRecord
{
    public int Format { get; init; } = 1;

    /// <summary>The item it belongs to (a record of another item is never used).</summary>
    public Guid ItemId { get; init; }

    /// <summary>Where the item was (its Location).</summary>
    public string Location { get; init; } = "";

    /// <summary>The item itself: the file, link or folder – for the files of a rule the rule's folder, which stays.</summary>
    public OwnedEntry Top { get; init; } = new();

    /// <summary>The entries inside whose owner differs from the top's (folders also by their mode), with their path below the top.</summary>
    public List<OwnedEntry> Inside { get; init; } = [];

    /// <summary>
    /// More entries differed than a record keeps (<see cref="Business.MacOwnership.MaxEntries"/>): the rest is not in it – so an entry without one
    /// is not known (it is never given the top's owner), and a revert of the user waits for the helper.
    /// </summary>
    public bool Incomplete { get; init; }
}

/// <summary>The owner, group and mode (octal, "0755") of one entry of an <see cref="OwnershipRecord"/>; <see cref="Path"/> is below the top ("" the top).</summary>
public sealed record OwnedEntry
{
    public string Path { get; init; } = "";

    public FileEntryKind Kind { get; init; }

    public int UserId { get; init; }

    public int GroupId { get; init; }

    public string Mode { get; init; } = "";

    /// <summary>
    /// The owner of the entry could not be read when the record was taken (owned by nobody, or lstat and .NET disagreed): it names no owner, so the
    /// entry is never given the top's – a restore leaves it to the owner the restore gives (<see cref="Business.MacOwnership"/>).
    /// </summary>
    public bool OwnerUnknown { get; init; }

    public static OwnedEntry Of(string path, FileEntryKind kind, UnixOwner owner) =>
        new() { Path = path, Kind = kind, UserId = owner.UserId, GroupId = owner.GroupId, Mode = owner.ModeText };

    /// <summary>An entry whose owner could not be read: no ids, no mode.</summary>
    public static OwnedEntry WithUnknownOwner(string path, FileEntryKind kind) =>
        new() { Path = path, Kind = kind, UserId = -1, GroupId = -1, OwnerUnknown = true };

    /// <summary>The owner it names; null when it names none that can be given (not known, a negative id, a mode that is no octal number).</summary>
    public UnixOwner? ToOwner() =>
        !OwnerUnknown && UserId >= 0 && GroupId >= 0 && UnixOwner.ParseMode(Mode) is { } mode ? new UnixOwner(UserId, GroupId, mode) : null;
}
