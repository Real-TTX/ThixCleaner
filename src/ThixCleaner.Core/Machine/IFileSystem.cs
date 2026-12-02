namespace ThixCleaner.Core.Machines;

/// <summary>What an entry of a folder is. A link (symbolic link, junction, other reparse point of a folder) is never entered.</summary>
public enum FileEntryKind
{
    File,
    Folder,
    Link,
}

/// <summary>A file, folder or link as the file system describes it (times in UTC). A link is described itself, never what it points to.</summary>
public sealed record FileEntry(string Path, FileEntryKind Kind, long Length, DateTimeOffset LastWriteTime, FileAttributes Attributes = FileAttributes.Normal)
{
    public DateTimeOffset CreationTime { get; init; }

    public DateTimeOffset LastAccessTime { get; init; }

    /// <summary>Where a link points (null when it is no link or the target cannot be read).</summary>
    public string? LinkTarget { get; init; }

    /// <summary>A link to a folder (junction, directory symlink) – removed as a link, never entered.</summary>
    public bool IsFolderLink { get; init; }

    public string Name => MachinePath.GetFileName(Path);

    public bool IsFile => Kind == FileEntryKind.File;

    public bool IsFolder => Kind == FileEntryKind.Folder;

    public bool IsLink => Kind == FileEntryKind.Link;

    public bool IsHidden => Attributes.HasFlag(FileAttributes.Hidden);

    public bool IsSystem => Attributes.HasFlag(FileAttributes.System);

    public bool IsReadOnly => Attributes.HasFlag(FileAttributes.ReadOnly);
}

/// <summary>
/// macOS: the owner, group and permission bits of an entry as lstat describes it (a link is described itself). <see cref="Mode"/> holds the
/// permission bits with set-user-id, set-group-id and sticky (07777). The backup keeps it for what the elevated helper moved (docs/DESIGN.md ›
/// Elevation).
/// </summary>
public sealed record UnixOwner(int UserId, int GroupId, int Mode)
{
    /// <summary>The user id of root (and the id of its group wheel).</summary>
    public const int RootUserId = 0;

    /// <summary>The group "staff" (a user's own files).</summary>
    public const int StaffGroupId = 20;

    /// <summary>The group "admin" (the administrators of the Mac; /Applications belongs to root and admin).</summary>
    public const int AdminGroupId = 80;

    /// <summary>"0:80" – owner and group as chown takes them.</summary>
    public string Ids => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{UserId}:{GroupId}");

    /// <summary>"0755" – the mode as chmod takes it.</summary>
    public string ModeText => Convert.ToString(Mode & 0xFFF, 8).PadLeft(4, '0');

    /// <summary>The mode of an octal text ("0755", "755"); null when it is none.</summary>
    public static int? ParseMode(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 4 || text.Any(digit => digit is < '0' or > '7'))
        {
            return null;
        }

        return Convert.ToInt32(text, 8);
    }
}

/// <summary>A drive or volume (the disk analyzer, the overview).</summary>
public sealed record DriveSpace(string Root, string Label, long TotalBytes, long FreeBytes, bool IsRemovable = false)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

/// <summary>
/// The files of the machine (<see cref="Machine.Files"/>): the business layer never calls File or Directory itself. <see cref="PhysicalFileSystem"/>
/// is this computer, <see cref="MemoryFileSystem"/> the demo, the snapshots and the tests.
///
/// The rules every implementation keeps:
///  - nothing ever follows a link: enumeration lists a link as a <see cref="FileEntryKind.Link"/> entry and never enters it; moving or deleting a
///    link moves or deletes the link, not its target;
///  - enumeration is lazy (an entry at a time) and cancellable;
///  - a folder that cannot be read is reported (onError), not thrown, while enumerating;
///  - "in use" is an <see cref="IOException"/>, "not allowed" an <see cref="UnauthorizedAccessException"/>;
///  - a place that may not even be looked at (a path below a folder of another account, macOS's privacy protection) is not "nothing":
///    <see cref="Info"/>, <see cref="FileExists"/> and <see cref="FolderExists"/> throw <see cref="UnauthorizedAccessException"/> for it
///    (<see cref="FileSystemExtensions.TryInfo"/> answers without throwing).
/// </summary>
public interface IFileSystem
{
    /// <summary>The entry at the path (a link is described itself), or null when there is nothing. Throws <see cref="UnauthorizedAccessException"/> when the place may not be looked at.</summary>
    FileEntry? Info(string path);

    bool FileExists(string path);

    bool FolderExists(string path);

    /// <summary>The entries directly in the folder (lazily; nothing when the folder is missing or is a link). Throws when it may not be read.</summary>
    IEnumerable<FileEntry> List(string folder);

    /// <summary>
    /// Every entry below the folder (pre-order: a folder before what it holds; links are listed, never entered). A folder that cannot be read
    /// goes to <paramref name="onError"/> and is left out. Nothing when the folder itself is missing or a link.
    /// </summary>
    IEnumerable<FileEntry> Enumerate(string folder, bool recursive = true, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default);

    /// <summary>The size of a file, or of all files below a folder (links count 0 and are not entered).</summary>
    long SizeOf(string path, CancellationToken cancellationToken = default);

    /// <summary>Creates the folder and every missing folder above it.</summary>
    void CreateFolder(string path);

    /// <summary>Moves a file or a link (the link itself) to <paramref name="target"/>, whose folder must exist and which must not exist; across volumes copy + delete.</summary>
    void MoveFile(string source, string target);

    /// <summary>Copies a file (a link is not copied).</summary>
    void CopyFile(string source, string target, bool overwrite = false);

    /// <summary>Deletes a file or a link (only the link; a read-only file too).</summary>
    void DeleteFile(string path);

    /// <summary>Deletes the folder when it is empty; false when it is not (or is in use).</summary>
    bool DeleteEmptyFolder(string path);

    /// <summary>Deletes a folder with everything in it; links inside are deleted as links, never entered.</summary>
    void DeleteFolder(string path);

    Stream OpenRead(string path);

    byte[] ReadAllBytes(string path);

    string ReadAllText(string path);

    /// <summary>Writes a file (creates its folder when needed, replaces an existing file).</summary>
    void WriteAllBytes(string path, byte[] bytes);

    /// <summary>Writes a UTF-8 text file (creates its folder when needed, replaces an existing file).</summary>
    void WriteAllText(string path, string text);

    /// <summary>Appends UTF-8 text (creates the file and its folder when needed).</summary>
    void AppendAllText(string path, string text);

    /// <summary>The fixed and removable drives / volumes with their size and free space.</summary>
    IReadOnlyList<DriveSpace> Drives();

    /// <summary>
    /// The drive or volume that holds the path (it need not exist yet: its nearest folder counts), with its size and the space free for new files –
    /// the backup's pre-check never fills the drive of the backups. Null when it cannot be told (the default: an implementation without drives).
    /// </summary>
    DriveSpace? DriveOf(string path) => null;

    /// <summary>
    /// Where the path really is, with every link, subst drive, short name and alias on the way resolved (null when it cannot be resolved). The
    /// default (an implementation without links) is the path itself.
    /// </summary>
    string? FinalPath(string path) => path;

    /// <summary>
    /// macOS: the owner, group and mode of the entry itself (lstat – a link is never followed); null on Windows, when nothing is there or when it
    /// cannot be read. The default (a file system without owners) knows none.
    /// </summary>
    UnixOwner? OwnerOf(string path) => null;

    /// <summary>
    /// macOS: whether this process may make and remove entries in the folder (access W_OK). The default (Windows, a file system without owners) says
    /// yes – a change that is not allowed shows itself as <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    bool CanWrite(string folder) => true;

    /// <summary>
    /// macOS, the elevated helper: gives the folder itself an owner – and the group and mode when given, never a set-user-id or set-group-id bit.
    /// The folder is reached from the root without following a link and must still be where its path says (a link or a file on the way is refused
    /// with <see cref="UnauthorizedAccessException"/>); the change goes to what was opened. The default (a file system without owners) cannot.
    /// </summary>
    void ChangeFolderOwner(string folder, int userId, int? groupId = null, int? mode = null) =>
        throw new NotSupportedException("This file system has no owners.");

    /// <summary>
    /// The bytes of a small regular file, read as data: null when it is missing, a link, no regular file (a FIFO is never waited for), bigger than
    /// <paramref name="maxBytes"/>, of an owner not in <paramref name="owners"/> (when the owner is known) or not as big as it said. The default
    /// asks by the path (<see cref="FileSystemExtensions.ReadPlainFileByPath"/>).
    /// </summary>
    byte[]? ReadPlainFile(string path, long maxBytes, IReadOnlyCollection<int>? owners = null) => this.ReadPlainFileByPath(path, maxBytes, owners);
}

/// <summary>The questions about a place that never throw for missing rights.</summary>
public static class FileSystemExtensions
{
    /// <summary>The entry at the path or null; <paramref name="denied"/> when the place may not be looked at (then it is not "missing").</summary>
    public static FileEntry? TryInfo(this IFileSystem files, string path, out bool denied)
    {
        denied = false;
        try
        {
            return files.Info(path);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            denied = true;
            return null;
        }
    }

    /// <summary>A real folder (false when missing, a file, a link – or when it may not be looked at).</summary>
    public static bool IsFolder(this IFileSystem files, string path) => files.TryInfo(path, out _) is { Kind: FileEntryKind.Folder };

    /// <summary>A real folder, or a place that may not be looked at (it may be one: the reader reports it as unreadable).</summary>
    public static bool IsFolderOrDenied(this IFileSystem files, string path) =>
        files.TryInfo(path, out var denied) is { Kind: FileEntryKind.Folder } || denied;

    /// <summary>
    /// <see cref="IFileSystem.ReadPlainFile"/> by the path (a file system without FIFOs, or Windows): the entry must be a file of the size, and the
    /// owner when it is known; never more is read than the file was.
    /// </summary>
    public static byte[]? ReadPlainFileByPath(this IFileSystem files, string path, long maxBytes, IReadOnlyCollection<int>? owners)
    {
        if (files.Info(path) is not { Kind: FileEntryKind.File } entry || entry.Length > maxBytes
            || owners is not null && files.OwnerOf(path) is { } owner && !owners.Contains(owner.UserId))
        {
            return null;
        }

        using var stream = files.OpenRead(path);
        var buffer = new byte[entry.Length + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length == entry.Length ? buffer[..length] : null;
    }
}
