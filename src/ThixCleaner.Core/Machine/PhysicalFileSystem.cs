using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ThixCleaner.Core.Platform.Mac;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The files of this computer (System.IO), after the rules of <see cref="IFileSystem"/>: a reparse point of a folder (junction, symbolic link,
/// mount point, a cloud folder) and every symbolic link are links – listed, removed as links, never entered.
/// </summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    /// <summary>
    /// The elevated helper: every move and delete opens the path without following a link, checks the system's final path of what it opened is the
    /// path it was given (no junction or symbolic link swapped in on the way since the check) and acts through that handle – on Windows. On macOS
    /// (<see cref="MacVerifiedPaths"/>) every move, delete, new folder and written file goes through descriptors: its folder opened from the root
    /// without following a link and checked (F_GETPATH), the call relative to it; a file is replaced by a rename, never written into, and appended
    /// to only when it has no other name. A path that fails is refused as "not allowed".
    /// </summary>
    public static bool VerifyEveryPath { get; set; }

    /// <summary>macOS, the elevated helper: what is made and written goes through checked descriptors too (it runs as root in folders of the user).</summary>
    [SupportedOSPlatformGuard("macos")]
    private static bool VerifyWrites => VerifyEveryPath && OperatingSystem.IsMacOS();

    public FileEntry? Info(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        catch (System.Security.SecurityException exception)
        {
            // denied is not "nothing": the callers report the place as unreadable
            throw new UnauthorizedAccessException(exception.Message, exception);
        }
        catch (IOException)
        {
            return null;
        }

        FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
        return ToEntry(info);
    }

    public string? FinalPath(string path) => VerifiedPaths.Resolve(path);

    public UnixOwner? OwnerOf(string path) => OperatingSystem.IsMacOS() ? MacOwner.Of(path) : null;

    public bool CanWrite(string folder) => !OperatingSystem.IsMacOS() || MacOwner.CanWrite(folder);

    /// <summary>macOS: fchown / fchmod of the folder opened from the root without following a link and checked (<see cref="MacVerifiedPaths"/>).</summary>
    public void ChangeFolderOwner(string folder, int userId, int? groupId = null, int? mode = null)
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("Owners are given on macOS only.");
        }

        MacVerifiedPaths.ChangeFolderOwner(folder, userId, groupId, mode);
    }

    /// <summary>macOS: opened with O_NOFOLLOW | O_NONBLOCK and checked by fstat (<see cref="MacVerifiedPaths"/>); elsewhere by <see cref="FileSystemExtensions.ReadPlainFileByPath"/>.</summary>
    public byte[]? ReadPlainFile(string path, long maxBytes, IReadOnlyCollection<int>? owners = null) =>
        OperatingSystem.IsMacOS() ? MacVerifiedPaths.ReadPlainFile(path, maxBytes, owners) : this.ReadPlainFileByPath(path, maxBytes, owners);

    public bool FileExists(string path) => Info(path) is { Kind: FileEntryKind.File };

    public bool FolderExists(string path) => Info(path) is { Kind: FileEntryKind.Folder };

    public IEnumerable<FileEntry> List(string folder)
    {
        if (Info(folder) is not { Kind: FileEntryKind.Folder })
        {
            return [];
        }

        return new DirectoryInfo(folder).EnumerateFileSystemInfos("*", OneLevel).Select(TryEntry).OfType<FileEntry>();
    }

    public IEnumerable<FileEntry> Enumerate(string folder, bool recursive = true, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default)
    {
        FileEntry? start;
        try
        {
            start = Info(folder);
        }
        catch (UnauthorizedAccessException exception)
        {
            // a folder that may not even be looked at is unreadable, like one that may not be listed
            onError?.Invoke(folder, exception);
            yield break;
        }

        if (start is not { Kind: FileEntryKind.Folder })
        {
            yield break;
        }

        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            IEnumerator<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(current).EnumerateFileSystemInfos("*", OneLevel).GetEnumerator();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                onError?.Invoke(current, exception);
                continue;
            }

            using (entries)
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileSystemInfo info;
                    try
                    {
                        if (!entries.MoveNext())
                        {
                            break;
                        }

                        info = entries.Current;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        onError?.Invoke(current, exception);
                        break;
                    }

                    // an entry that went away meanwhile is left out
                    if (TryEntry(info) is not { } entry)
                    {
                        continue;
                    }

                    yield return entry;
                    if (recursive && entry.Kind == FileEntryKind.Folder)
                    {
                        pending.Push(entry.Path);
                    }
                }
            }
        }
    }

    public long SizeOf(string path, CancellationToken cancellationToken = default)
    {
        var entry = this.TryInfo(path, out _);
        return entry switch
        {
            null => 0,
            { Kind: FileEntryKind.File } => entry.Length,
            { Kind: FileEntryKind.Folder } => Enumerate(path, cancellationToken: cancellationToken).Where(item => item.IsFile).Sum(item => item.Length),
            _ => 0,
        };
    }

    public void CreateFolder(string path)
    {
        if (VerifyWrites)
        {
            MacVerifiedPaths.CreateFolder(path);
            return;
        }

        Directory.CreateDirectory(path);
    }

    public void MoveFile(string source, string target)
    {
        var entry = Info(source) ?? throw new FileNotFoundException("Nicht gefunden.", source);
        if (Info(target) is not null)
        {
            throw new IOException($"{target} exists already.");
        }

        if (entry.Kind == FileEntryKind.Folder)
        {
            throw new IOException($"{source} is a folder: folders are moved file by file.");
        }

        if (VerifyEveryPath)
        {
            VerifiedPaths.Move(source, target, entry);
            return;
        }

        if (entry is { Kind: FileEntryKind.Link, IsFolderLink: true })
        {
            MoveFolderLink(source, target, entry);
            return;
        }

        if (entry is { Kind: FileEntryKind.Link, LinkTarget: { Length: > 0 } linkTarget } && !OperatingSystem.IsWindows())
        {
            // a symbolic link stays a link: made again at the target, then unlinked (a move across volumes would copy what it points to)
            File.CreateSymbolicLink(target, linkTarget);
            try
            {
                File.Delete(source);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                File.Delete(target);
                throw;
            }

            return;
        }

        try
        {
            File.Move(source, target, overwrite: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a move across volumes that copied and then failed to delete leaves no copy behind
            if (File.Exists(source) && File.Exists(target))
            {
                TryDelete(target);
            }

            throw;
        }

        // across volumes Windows reports success when the copy worked but the original could not be deleted (a running program): not moved
        if (Info(source) is not null)
        {
            TryDelete(target);
            throw new IOException($"{source} is in use (it was copied, not moved).");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void CopyFile(string source, string target, bool overwrite = false) => File.Copy(source, target, overwrite);

    public void DeleteFile(string path)
    {
        var entry = Info(path);
        if (entry is null)
        {
            return;
        }

        if (VerifyEveryPath && entry.Kind != FileEntryKind.Folder)
        {
            VerifiedPaths.Delete(path, entry);
            return;
        }

        if (entry is { Kind: FileEntryKind.Link, IsFolderLink: true })
        {
            // removes the junction / directory link itself, never what it points to
            if (OperatingSystem.IsWindows())
            {
                Directory.Delete(path, recursive: false);
            }
            else
            {
                File.Delete(path); // unlink: a symbolic link is no folder there
            }

            return;
        }

        if (entry.Kind == FileEntryKind.Folder)
        {
            throw new IOException($"{path} is a folder.");
        }

        if (entry.IsReadOnly)
        {
            File.SetAttributes(path, entry.Attributes & ~FileAttributes.ReadOnly);
        }

        File.Delete(path);
    }

    public bool DeleteEmptyFolder(string path)
    {
        if (Info(path) is not { Kind: FileEntryKind.Folder })
        {
            return false;
        }

        try
        {
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                return false;
            }

            if (VerifyEveryPath)
            {
                return VerifiedPaths.DeleteEmptyFolder(path);
            }

            Directory.Delete(path, recursive: false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void DeleteFolder(string path)
    {
        var entry = Info(path);
        if (entry is null)
        {
            return;
        }

        if (entry.Kind != FileEntryKind.Folder)
        {
            DeleteFile(path);
            return;
        }

        foreach (var child in List(path).ToList())
        {
            if (child.Kind == FileEntryKind.Folder)
            {
                DeleteFolder(child.Path);
            }
            else
            {
                DeleteFile(child.Path);
            }
        }

        Directory.Delete(path, recursive: false);
    }

    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));

    public void WriteAllBytes(string path, byte[] bytes)
    {
        if (VerifyWrites)
        {
            MacVerifiedPaths.WriteAllBytes(path, bytes);
            return;
        }

        EnsureFolderOf(path);
        File.WriteAllBytes(path, bytes);
    }

    public void WriteAllText(string path, string text)
    {
        if (VerifyWrites)
        {
            MacVerifiedPaths.WriteAllBytes(path, Utf8.GetBytes(text));
            return;
        }

        EnsureFolderOf(path);
        File.WriteAllText(path, text, Utf8);
    }

    public void AppendAllText(string path, string text)
    {
        if (VerifyWrites)
        {
            MacVerifiedPaths.AppendAllBytes(path, Utf8.GetBytes(text));
            return;
        }

        EnsureFolderOf(path);
        File.AppendAllText(path, text, Utf8);
    }

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public IReadOnlyList<DriveSpace> Drives()
    {
        var drives = new List<DriveSpace>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || drive.TotalSize <= 0)
                {
                    continue;
                }

                var root = drive.RootDirectory.FullName;
                if (OperatingSystem.IsMacOS() && root != "/" && !root.StartsWith("/Volumes/", StringComparison.Ordinal))
                {
                    continue; // the system's own volumes (/System/Volumes/…, /dev …)
                }

                if (OperatingSystem.IsLinux() && root is not ("/" or "/home") && !new[] { "/media/", "/run/media/", "/mnt/" }.Any(place => root.StartsWith(place, StringComparison.Ordinal)))
                {
                    continue; // snaps, containers, /boot …
                }

                // on Unix the "label" of .NET is the mount point: the name is the one under /Volumes (Finder's name)
                var label = OperatingSystem.IsWindows() ? drive.VolumeLabel : UnixVolumeName(root);
                drives.Add(new DriveSpace(root, label, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveType == DriveType.Removable));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // a drive that went away meanwhile
            }
        }

        return drives;
    }

    /// <summary>
    /// The volume of the path's nearest existing folder: on Windows its mount point (GetVolumePathName – also a drive mounted in a folder or a share)
    /// and the space free for this user (GetDiskFreeSpaceEx: a quota counts); elsewhere the free space of the file system that holds the folder
    /// (statvfs) with the name of the deepest volume of <see cref="Drives"/>.
    /// </summary>
    public DriveSpace? DriveOf(string path)
    {
        try
        {
            var folder = Path.GetFullPath(path);
            while (!Directory.Exists(folder))
            {
                folder = Path.GetDirectoryName(folder);
                if (string.IsNullOrEmpty(folder))
                {
                    return null;
                }
            }

            if (OperatingSystem.IsWindows())
            {
                return WindowsDriveOf(folder);
            }

            var space = new DriveInfo(folder);
            var volume = Drives().Where(drive => MachinePath.IsAtOrInside(folder, drive.Root)).OrderByDescending(drive => drive.Root.Length).FirstOrDefault();
            return new DriveSpace(volume?.Root ?? folder, volume?.Label ?? "", space.TotalSize, space.AvailableFreeSpace, volume?.IsRemovable ?? false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                              or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static DriveSpace? WindowsDriveOf(string folder)
    {
        if (!GetDiskFreeSpaceExW(folder, out var available, out var total, out _))
        {
            return null;
        }

        var buffer = new StringBuilder(1024);
        var root = GetVolumePathNameW(folder, buffer, (uint)buffer.Capacity) ? buffer.ToString() : Path.GetPathRoot(folder) ?? folder;
        var label = "";
        var removable = false;
        if (root.Length == 3 && root[1] == ':')
        {
            try
            {
                var drive = new DriveInfo(root);
                label = drive.VolumeLabel;
                removable = drive.DriveType == DriveType.Removable;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the name is only for the words; the space is known
            }
        }

        return new DriveSpace(root, label, (long)total, (long)available, removable);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string directoryName, out ulong freeBytesAvailable, out ulong totalNumberOfBytes, out ulong totalNumberOfFreeBytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string fileName, StringBuilder volumePathName, uint bufferLength);

    /// <summary>"Backup" for /Volumes/Backup; for "/" the name of the /Volumes entry that leads to it ("Macintosh HD").</summary>
    private static string UnixVolumeName(string root)
    {
        if (root != "/")
        {
            return Path.GetFileName(root.TrimEnd('/'));
        }

        try
        {
            foreach (var entry in new DirectoryInfo("/Volumes").EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is "/" or "/.")
                {
                    return entry.Name;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return OperatingSystem.IsLinux() ? T("Dieser Computer", "This computer") : "Macintosh HD";
    }

    private static void EnsureFolderOf(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }
    }

    /// <summary>A junction or directory link: renamed on the same volume; across volumes made again as a symbolic link and the old one removed.</summary>
    private static void MoveFolderLink(string source, string target, FileEntry entry)
    {
        try
        {
            Directory.Move(source, target);
        }
        catch (IOException) when (entry.LinkTarget is { Length: > 0 } linkTarget && !SameRoot(source, target))
        {
            Directory.CreateSymbolicLink(target, linkTarget);
            Directory.Delete(source, recursive: false);
        }
    }

    private static bool SameRoot(string first, string second) =>
        string.Equals(Path.GetPathRoot(first), Path.GetPathRoot(second), StringComparison.OrdinalIgnoreCase);

    private static FileEntry? TryEntry(FileSystemInfo info)
    {
        try
        {
            return ToEntry(info);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static FileEntry ToEntry(FileSystemInfo info)
    {
        var attributes = info.Attributes;
        var isFolder = info is DirectoryInfo;
        string? linkTarget = null;
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try
            {
                linkTarget = info.LinkTarget;
            }
            catch (IOException)
            {
            }
        }

        // every reparse point of a folder is a link (never entered); a file is a link only when it is a symbolic link
        var isLink = attributes.HasFlag(FileAttributes.ReparsePoint) && (isFolder || linkTarget is not null);
        var kind = isLink ? FileEntryKind.Link : isFolder ? FileEntryKind.Folder : FileEntryKind.File;
        return new FileEntry(info.FullName, kind, kind == FileEntryKind.File ? ((FileInfo)info).Length : 0, ToUtc(info.LastWriteTimeUtc), attributes)
        {
            CreationTime = ToUtc(info.CreationTimeUtc),
            LastAccessTime = ToUtc(info.LastAccessTimeUtc),
            LinkTarget = linkTarget,
            IsFolderLink = isLink && isFolder,
        };
    }

    private static DateTimeOffset ToUtc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
