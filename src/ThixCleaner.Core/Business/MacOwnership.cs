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
/// A revert of the user hands such an item to the elevated helper when it, or something inside it, belonged to another user, or when the folder it
/// goes back into may not be written (<see cref="NeedsHelper"/>) – the user never moves it, so it never comes back as the user's. The helper puts it
/// back and gives the folders of the item it made again their owner and mode (<see cref="Settle"/>): chown -h and chmod -h on exactly those
/// folders, level by level from the deepest (a folder only after every folder below it, so one already handed over never lies on the way of a
/// later call), each level checked right before to be folders with no link on the way (as the helper's moves check their folders), never
/// recursive, never a set-user-id or set-group-id bit, never write for everybody. Files and links are never changed: the move (a rename) keeps
/// their owner and mode, so they are only checked. A record is read as data and never trusted further than that: it names only the item it was
/// written for, and it can only give folders the helper made itself an owner and a mode without those bits. Windows has no owners here: nothing
/// of this runs there.
/// </summary>
public static class MacOwnership
{
    /// <summary>A record keeps at most this many entries that differ from the top.</summary>
    public const int MaxEntries = 10_000;

    /// <summary>The paths of one chown / chmod call (far below the limit of a command line of macOS).</summary>
    private const int BatchCharacters = 64 * 1024;

    private const string Suffix = ".owner.json";

    private const string Chown = "/usr/sbin/chown";

    private const string Chmod = "/bin/chmod";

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
    /// anything moves. Null when the top's owner cannot be read.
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
            if (SafeOwner(entry.Path) is not { } owner || !Differs(owner, topOwner, entry.Kind))
            {
                continue;
            }

            if (differing.Count == MaxEntries)
            {
                incomplete = true;
                break;
            }

            differing.Add(OwnedEntry.Of(MachinePath.Relative(entry.Path, top), entry.Kind, owner));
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

    /// <summary>The record of an item (null: none, unreadable, a link, or written for another item or place).</summary>
    public static OwnershipRecord? Load(string backupFolder, RunItem item)
    {
        if (!Machine.IsMacOS || item.BackupPath.Length == 0)
        {
            return null;
        }

        var file = FileOf(MachinePath.Combine(backupFolder, item.BackupPath));
        try
        {
            if (Machine.Files.Info(file) is not { Kind: FileEntryKind.File, Length: <= MaxRecordBytes } entry)
            {
                return null;
            }

            // read as data, and never more than the file was (whatever was swapped in meanwhile)
            using var stream = Machine.Files.OpenRead(file);
            var buffer = new byte[entry.Length + 1];
            var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (length != entry.Length)
            {
                return null;
            }

            var record = JsonSerializer.Deserialize<OwnershipRecord>(buffer.AsSpan(0, length), CleanerStore.Json);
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
            notes.Add("Besitzer und Rechte der Ordner ließen sich nicht ganz wiederherstellen.");
        }

        if (changed > 0)
        {
            notes.Add($"{GermanText.Count(changed, "Datei hat", "Dateien haben")} jetzt einen anderen Besitzer als vorher.");
        }

        return notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    /// <summary>
    /// chown -h and chmod -h of folders the helper made, level by level from the deepest: a folder gets its owner and mode only after every folder
    /// below it got theirs, so a folder already handed over (to the user, or opened to a group) never lies on the way of a later call – what is
    /// below it could be swapped for a link meanwhile, and -h spares only the last part of a path. Each level is checked right before its calls
    /// to be real folders with no link on the way. True when every folder got its owner and mode; a folder that is no real folder any more, or
    /// whose owner is not known (null), is left as it is.
    /// </summary>
    private static bool ChangeFolders(IEnumerable<(string Folder, UnixOwner? Owner)> folders)
    {
        var complete = true;
        foreach (var level in folders.GroupBy(pair => MachinePath.Segments(pair.Folder).Count).OrderByDescending(level => level.Key))
        {
            var ready = level.Where(pair => pair.Owner is not null && IsRealFolder(pair.Folder)).Select(pair => (pair.Folder, Owner: pair.Owner!)).ToList();
            complete &= ready.Count == level.Count();
            foreach (var group in ready.GroupBy(pair => pair.Owner.Ids, StringComparer.Ordinal))
            {
                complete &= RunForEach(Chown, ["-h", group.Key], [.. group.Select(pair => pair.Folder)]);
            }

            foreach (var group in ready.GroupBy(pair => pair.Owner.ModeText, StringComparer.Ordinal))
            {
                complete &= RunForEach(Chmod, ["-h", group.Key], [.. group.Select(pair => pair.Folder)]);
            }
        }

        return complete;
    }

    /// <summary>
    /// Runs a program on paths in batches of a safe length (chown / chmod of the helper): true when every call worked. A program that fails is
    /// logged, the other batches still run. The batches keep the order of the paths.
    /// </summary>
    internal static bool RunForEach(string program, IReadOnlyList<string> arguments, IReadOnlyList<string> paths)
    {
        var worked = true;
        foreach (var batch in Batches(paths))
        {
            var result = Machine.Commands.RunAsync(program, [.. arguments, .. batch]).GetAwaiter().GetResult();
            if (result.ExitCode != 0)
            {
                worked = false;
                Log.Warning($"{program} {string.Join(' ', arguments)} failed for {batch.Count} paths: {result.Message}");
            }
        }

        return worked;
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    private static bool Differs(UnixOwner owner, UnixOwner top, FileEntryKind kind) =>
        owner.UserId != top.UserId || owner.GroupId != top.GroupId || kind == FileEntryKind.Folder && owner.Mode != top.Mode;

    private static bool BelongsToOthers(RunItem item, string backupFolder, string copy, int user)
    {
        if (Load(backupFolder, item) is { } record)
        {
            // an incomplete record does not name every entry that differed: one of the others could be another user's
            return record.Incomplete || record.Top.UserId != user || record.Inside.Any(candidate => candidate.UserId != user);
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

    /// <summary>A real folder (lstat) that lies where its path says – no link on the way (realpath).</summary>
    private static bool IsRealFolder(string folder) =>
        Machine.Files.TryInfo(folder, out _) is { Kind: FileEntryKind.Folder } && Machine.Files.FinalPath(folder) is { } final && MachinePath.AreEqual(final, folder);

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

    private static IEnumerable<List<string>> Batches(IReadOnlyList<string> paths)
    {
        var batch = new List<string>();
        var length = 0;
        foreach (var path in paths)
        {
            if (batch.Count > 0 && length + path.Length + 1 > BatchCharacters)
            {
                yield return batch;
                batch = [];
                length = 0;
            }

            batch.Add(path);
            length += path.Length + 1;
        }

        if (batch.Count > 0)
        {
            yield return batch;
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
