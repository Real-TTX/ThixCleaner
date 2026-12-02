using System.Text;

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
        catch (IOException)
        {
            return null;
        }

        FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
        return ToEntry(info);
    }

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
        if (Info(folder) is not { Kind: FileEntryKind.Folder })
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
        var entry = Info(path);
        return entry switch
        {
            null => 0,
            { Kind: FileEntryKind.File } => entry.Length,
            { Kind: FileEntryKind.Folder } => Enumerate(path, cancellationToken: cancellationToken).Where(item => item.IsFile).Sum(item => item.Length),
            _ => 0,
        };
    }

    public void CreateFolder(string path) => Directory.CreateDirectory(path);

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

        if (entry is { Kind: FileEntryKind.Link, IsFolderLink: true })
        {
            MoveFolderLink(source, target, entry);
            return;
        }

        File.Move(source, target, overwrite: false);
    }

    public void CopyFile(string source, string target, bool overwrite = false) => File.Copy(source, target, overwrite);

    public void DeleteFile(string path)
    {
        var entry = Info(path);
        if (entry is null)
        {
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
        EnsureFolderOf(path);
        File.WriteAllBytes(path, bytes);
    }

    public void WriteAllText(string path, string text)
    {
        EnsureFolderOf(path);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public void AppendAllText(string path, string text)
    {
        EnsureFolderOf(path);
        File.AppendAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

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

                drives.Add(new DriveSpace(root, drive.VolumeLabel, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveType == DriveType.Removable));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // a drive that went away meanwhile
            }
        }

        return drives;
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
