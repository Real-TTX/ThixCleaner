using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// macOS: the owners of what goes into the backup and comes back (docs/DESIGN.md › Elevation). What the elevated helper moves, and every item moved
/// out of a folder of root, gets an <see cref="OwnershipRecord"/> next to it in the backup (items/&lt;id&gt;/&lt;name&gt;.owner.json, never in the
/// cloud): owner, group and mode of the item (lstat) and of the entries inside that differ from it, taken before anything moves.
///
/// An entry whose owner cannot be read when the record is taken (owned by nobody, or lstat and .NET disagree) is recorded as unknown
/// (<see cref="OwnedEntry.OwnerUnknown"/>), never as having the top's owner: a restore leaves it to the owner the restore gives (the user's for what
/// the user puts back, root's for a folder the helper makes – the item says so), and alone it never sends a revert to the helper.
///
/// A revert of the user hands such an item to the elevated helper when it, or something inside it, belonged to another user, or when the folder it
/// goes back into may not be written (<see cref="NeedsHelper"/>) – the user never moves it, so it never comes back as the user's. The helper puts it
/// back and gives the folders of the item it made again their owner and mode (<see cref="Settle"/>): fchown / fchmod of exactly those folders, each
/// opened from the root without following a link and checked to be where its path says (<see cref="IFileSystem.ChangeFolderOwner"/>), from the
/// deepest up (a folder only after every folder below it, so one already handed over never lies on the way of a later call), never recursive, never
/// a set-user-id or set-group-id bit, never write for everybody. Files and links are never changed: the move (a rename) keeps their owner and mode,
/// so they are only checked. A record is read as data and never trusted further than that: a regular file of root or of the backup's owner, never
/// a link or a FIFO in its place, it names only the item it was written for, and it can only give folders the helper made itself an owner and a
/// mode without those bits. Windows has no owners here: nothing of this runs there.
/// </summary>
public static class MacOwnership
{
    /// <summary>A record keeps at most this many entries that differ from the top.</summary>
    public const int MaxEntries = 10_000;

    private const string Suffix = ".owner.json";

    /// <summary>What the helper gives a folder: the permission bits and sticky (01775) – never set-user-id, set-group-id or write for everybody.</summary>
    private static readonly int FolderModeMask = Convert.ToInt32("1775", 8);

    /// <summary>The record of an item in the backup: next to the item's copy (items/&lt;id&gt;/&lt;name&gt;.owner.json).</summary>
    public static string FileOf(string backupItemPath) => backupItemPath + Suffix;

    // ---- Recording (RunSession) -----------------------------------------------------------------------------------

    /// <summary>Whether a removal records the owners: on macOS for everything of the elevated helper and for what lies in a folder of root.</summary>
    internal static bool ShouldRecord(bool elevatedJob, string? location) =>
        Machine.IsMacOS && (elevatedJob || location is not null && SafeOwner(location)?.UserId == UnixOwner.RootUserId);

    /// <summary>
    /// The owners of the top (the item itself; for the files of a rule its folder) and of the entries inside that differ from it – read before
    /// anything moves; an entry whose owner cannot be read is recorded as unknown. Null when the top's owner cannot be read.
    /// </summary>
    internal static OwnershipRecord? Take(Guid itemId, string top, FileEntryKind topKind, IEnumerable<FileEntry> inside)
    {
        if (SafeOwner(top) is not { } topOwner)
        {
            return null;
        }

        var differing = new List<OwnedEntry>();
        var incomplete = false;
        foreach (var entry in inside)
        {
            var owner = SafeOwner(entry.Path);
            if (owner is not null && !Differs(owner, topOwner, entry.Kind))
            {
                continue;
            }

            if (differing.Count == MaxEntries)
            {
                incomplete = true;
                break;
            }

            var relative = MachinePath.Relative(entry.Path, top);
            differing.Add(owner is null ? OwnedEntry.WithUnknownOwner(relative, entry.Kind) : OwnedEntry.Of(relative, entry.Kind, owner));
        }

        return new OwnershipRecord
        {
            ItemId = itemId,
            Location = top,
            Top = OwnedEntry.Of("", topKind, topOwner),
            Inside = differing,
            Incomplete = incomplete,
        };
    }

    /// <summary>Writes the record next to the item's copy; one that cannot be written is left out (the revert then judges by the copy itself).</summary>
    internal static void Write(string backupItemPath, OwnershipRecord? record)
    {
        if (record is null)
        {
            return;
        }

        try
        {
            Machine.Files.WriteAllText(FileOf(backupItemPath), JsonSerializer.Serialize(record, CleanerStore.ReadableJson));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning($"The owners of {record.Location} could not be recorded: {exception.Message}");
        }
    }

    /// <summary>Removes the record of an item that did not go into the backup after all.</summary>
    internal static void Forget(string backupItemPath)
    {
        try
        {
            Machine.Files.DeleteFile(FileOf(backupItemPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning($"{FileOf(backupItemPath)} could not be removed: {exception.Message}");
        }
    }

    /// <summary>
    /// The record of an item (null: none, unreadable, a link, a FIFO or anything else than a regular file, of another owner than root or the
    /// backup's, too big, or written for another item or place).
    /// </summary>
    public static OwnershipRecord? Load(string backupFolder, RunItem item)
    {
        if (!Machine.IsMacOS || item.BackupPath.Length == 0)
        {
            return null;
        }

        var file = FileOf(MachinePath.Combine(backupFolder, item.BackupPath));
        try
        {
            // read as data: opened without following a link or waiting on a FIFO, a regular file of its writer and never more than it was
            if (Machine.Files.ReadPlainFile(file, MaxRecordBytes, RecordWriters(backupFolder)) is not { } bytes)
            {
                return null;
            }

            var record = JsonSerializer.Deserialize<OwnershipRecord>(bytes, CleanerStore.Json);
            return record is { Format: 1 } && record.ItemId == item.Id && MachinePath.AreEqual(record.Location, item.Location) ? record : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // never the text of the exception: it could quote what was read
            Log.Warning($"The owners of {item.Location} could not be read ({exception.GetType().Name}).");
            return null;
        }
    }

    /// <summary>A record is never bigger than this (<see cref="MaxEntries"/> entries of a few hundred bytes).</summary>
    private const int MaxRecordBytes = 8 * 1024 * 1024;

    /// <summary>Who writes records: the helper (root) and the user's ThixCleaner – the owner of the backup folder (also when this process is the helper).</summary>
    private static int[] RecordWriters(string backupFolder) =>
        [.. new[] { UnixOwner.RootUserId, Machine.UserId, SafeOwner(backupFolder)?.UserId }.OfType<int>().Distinct()];

    // ---- The revert ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A revert of the user on macOS: whether the item goes back through the elevated helper instead – it, or something inside it, belonged to
    /// another user (by its record; a backup without one, of something in a folder of root, by the owners of the files in it, which the move kept),
    /// or the folder it goes back into may not be written. False on Windows and for a process that has the rights itself.
    /// </summary>
    public static bool NeedsHelper(RunItem item, string backupFolder)
    {
        if (!Machine.IsMacOS || Machine.IsElevated || item.BackupPath.Length == 0)
        {
            return false;
        }

        var copy = MachinePath.Combine(backupFolder, item.BackupPath);
        if (Machine.UserId is { } user && BelongsToOthers(item, backupFolder, copy, user))
        {
            return true;
        }

        var isFolder = Machine.Files.TryInfo(copy, out _) is { Kind: FileEntryKind.Folder };
        return NearestFolder(isFolder ? item.Location : MachinePath.GetParent(item.Location)) is { } folder && !Machine.Files.CanWrite(folder);
    }

    /// <summary>
    /// After the helper (or a process with the rights) put an item back: the folders it made again inside the item get the owner and mode of the
    /// record – the top's, or the entry's of the record where one differed (<see cref="ChangeFolders"/>). Files and links are only checked (the move
    /// kept their owner). A note for the item when something is not as it was (also a folder left as the helper made it); null when all is or there
    /// is no record.
    /// </summary>
    internal static string? Settle(string backupFolder, RunItem item, RestoreTrace trace)
    {
        if (Load(backupFolder, item) is not { } record)
        {
            return null;
        }

        // what was moved keeps its owner (a rename); only a copy across volumes would not – checked, never changed
        var changed = trace.Files.Count(file => Expected(record, file.Relative) is { } expected && SafeOwner(file.Path) is { } now
                                                && (now.UserId != expected.UserId || now.GroupId != expected.GroupId));

        // the folders of the item it made again – a folder whose owner the record does not know stays as the helper made it
        var applied = ChangeFolders(trace.Folders
            .Where(folder => MachinePath.IsAtOrInside(folder, item.Location))
            .Distinct(StringComparer.Ordinal)
            .Select(folder => (folder, FolderOwner(record, item.Location, folder))));

        var notes = new List<string>();
        if (!applied)
        {
            notes.Add(T("Besitzer und Rechte der Ordner ließen sich nicht ganz wiederherstellen.", "The owners and permissions of the folders could not be fully restored."));
        }

        if (changed > 0)
        {
            notes.Add(changed == 1
                ? T("1 Datei hat jetzt einen anderen Besitzer als vorher.", "1 file now has a different owner than before.")
                : F("{0} Dateien haben jetzt einen anderen Besitzer als vorher.", "{0} files now have a different owner than before.", GermanText.Count(changed)));
        }

        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    /// <summary>
    /// The owner and mode of folders the helper made, from the deepest up: a folder gets its owner and mode only after every folder below it got
    /// theirs, so a folder already handed over (to the user, or opened to a group) never lies on the way of a later call. Each folder is opened from
    /// the root without following a link and checked to be where its path says before fchown / fchmod of what was opened
    /// (<see cref="IFileSystem.ChangeFolderOwner"/>). True when every folder got its owner and mode; a folder that is no real folder any more (a link
    /// on the way), or whose owner is not known (null), is left as it is.
    /// </summary>
    private static bool ChangeFolders(IEnumerable<(string Folder, UnixOwner? Owner)> folders)
    {
        var complete = true;
        foreach (var (folder, owner) in folders.OrderByDescending(pair => MachinePath.Segments(pair.Folder).Count))
        {
            complete &= owner is not null && GiveOwner(folder, owner.UserId, owner.GroupId, owner.Mode);
        }

        return complete;
    }

    /// <summary>
    /// The helper gives one folder it made an owner (and a group and mode when given) – through <see cref="IFileSystem.ChangeFolderOwner"/>, never
    /// through a link; false (logged) when it could not.
    /// </summary>
    internal static bool GiveOwner(string folder, int userId, int? groupId = null, int? mode = null)
    {
        try
        {
            Machine.Files.ChangeFolderOwner(folder, userId, groupId, mode);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The owner of {folder} could not be given: {exception.Message}");
            return false;
        }
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    private static bool Differs(UnixOwner owner, UnixOwner top, FileEntryKind kind) =>
        owner.UserId != top.UserId || owner.GroupId != top.GroupId || kind == FileEntryKind.Folder && owner.Mode != top.Mode;

    private static bool BelongsToOthers(RunItem item, string backupFolder, string copy, int user)
    {
        if (Load(backupFolder, item) is { } record)
        {
            // an incomplete record does not name every entry that differed: one of the others could be another user's; an entry whose owner was
            // not known is left to the owner of the restore – the user's here
            return record.Incomplete || record.Top.UserId != user || record.Inside.Any(candidate => !candidate.OwnerUnknown && candidate.UserId != user);
        }

        // no record (an older backup, or it could not be written): only for something of a folder of root, by what the move kept – its files' owners
        if (MachinePath.GetParent(item.Location) is not { } parent || SafeOwner(parent)?.UserId != UnixOwner.RootUserId)
        {
            return false;
        }

        var entry = Machine.Files.TryInfo(copy, out _);
        return entry switch
        {
            null => false,
            { Kind: FileEntryKind.Folder } => Machine.Files.Enumerate(copy, recursive: true).Any(child => !child.IsFolder && IsForeign(child.Path, user)),
            _ => IsForeign(copy, user),
        };
    }

    private static bool IsForeign(string path, int user) => SafeOwner(path) is { } owner && owner.UserId != user;

    /// <summary>The nearest folder that exists at or above the path (a place that may not be looked at counts: it cannot be written either).</summary>
    private static string? NearestFolder(string? path)
    {
        for (var folder = path; folder is not null; folder = MachinePath.GetParent(folder))
        {
            var entry = Machine.Files.TryInfo(folder, out var denied);
            if (denied || entry is { Kind: FileEntryKind.Folder })
            {
                return folder;
            }
        }

        return null;
    }

    /// <summary>
    /// The owner a file or link put back at <paramref name="relative"/> (below the item; "" the item itself) had: its entry, else the top's – unless
    /// the record is incomplete (then one without an entry is not known: null).
    /// </summary>
    private static UnixOwner? Expected(OwnershipRecord record, string relative)
    {
        if (relative.Length == 0)
        {
            return record.Top.Kind == FileEntryKind.Folder ? null : record.Top.ToOwner();
        }

        var entry = record.Inside.FirstOrDefault(candidate => candidate.Kind != FileEntryKind.Folder && SameRelative(candidate.Path, relative));
        return (entry ?? (record.Incomplete ? null : record.Top))?.ToOwner();
    }

    /// <summary>
    /// The owner and mode of a folder made again: the record's entry for it, else the top's (when the top is a folder and the record is complete –
    /// an incomplete one does not know a folder without an entry: null); never set-id bits.
    /// </summary>
    private static UnixOwner? FolderOwner(OwnershipRecord record, string location, string folder)
    {
        var relative = MachinePath.Relative(folder, location);
        var entry = relative.Length == 0 ? null : record.Inside.FirstOrDefault(candidate => candidate.Kind == FileEntryKind.Folder && SameRelative(candidate.Path, relative));
        entry ??= record.Top.Kind == FileEntryKind.Folder && (relative.Length == 0 || !record.Incomplete) ? record.Top : null;
        return entry?.ToOwner() is { } owner ? owner with { Mode = owner.Mode & FolderModeMask } : null;
    }

    private static bool SameRelative(string first, string second) =>
        string.Equals(MachinePath.Comparable(first.Replace('\\', '/')), MachinePath.Comparable(second.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase);

    private static UnixOwner? SafeOwner(string path)
    {
        try
        {
            return Machine.Files.OwnerOf(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>What a restore as root made and put back (macOS): the folders it made, the files and links it moved with their place below the item.</summary>
internal sealed class RestoreTrace
{
    public List<string> Folders { get; } = [];

    public List<(string Relative, string Path)> Files { get; } = [];

    /// <summary>Makes the folder and every missing one above it, and remembers each it made.</summary>
    public void MakeFolder(string path)
    {
        for (var folder = path; folder is not null && Machine.Files.TryInfo(folder, out var denied) is null && !denied; folder = MachinePath.GetParent(folder))
        {
            Folders.Add(folder);
        }

        Machine.Files.CreateFolder(path);
    }
}
