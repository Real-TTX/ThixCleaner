using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ThixCleaner.Core.Platform.Mac;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// Moves and deletes of the elevated helper that no junction or symbolic link swapped in after the check can redirect
/// (<see cref="PhysicalFileSystem.VerifyEveryPath"/>). Windows: the source is opened without following a link, the system's final path of the
/// handle must be the path the helper checked, the target's folder likewise (held open, so it cannot be swapped), and the rename or delete goes
/// through the handles. macOS: through descriptors (<see cref="MacVerifiedPaths"/>) – the folder of each path opened from the root without
/// following a link, checked (F_GETPATH), and the rename or delete relative to it. A path that fails is refused with
/// <see cref="UnauthorizedAccessException"/> ("not allowed": the item is skipped). The helper exists on Windows and macOS only.
/// </summary>
internal static class VerifiedPaths
{
    private const uint DeleteAccess = 0x00010000;
    private const uint ReadAttributes = 0x80;
    private const uint Traverse = 0x20;
    private const uint Synchronize = 0x00100000;
    private const uint ShareAll = 0x7;
    private const uint ShareReadWrite = 0x3;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int FileRenameInformation = 10;
    private const int FileDispositionInfo = 4;
    private const int FileDispositionInfoEx = 21;
    private const int ErrorNotSameDevice = 17;
    private const int ErrorDirNotEmpty = 145;

    public static void Move(string source, string target, FileEntry entry)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacVerifiedPaths.Move(source, target, entry);
            return;
        }

        EnsureWindows();
        using var handle = Open(source, DeleteAccess | ReadAttributes | Synchronize, ShareAll, OpenReparsePoint | BackupSemantics);
        EnsureFinalPath(handle, source);
        var folder = Path.GetDirectoryName(target)!;
        using var targetFolder = Open(folder, Traverse | ReadAttributes | Synchronize, ShareReadWrite, OpenReparsePoint | BackupSemantics);
        EnsureFinalPath(targetFolder, folder);
        try
        {
            Rename(handle, targetFolder, Path.GetFileName(target));
        }
        catch (IOException exception) when (exception.HResult == ErrorNotSameDevice && entry.Kind == FileEntryKind.File)
        {
            // another volume: a copy into the checked folder, then the original goes through its handle
            File.Copy(source, target, overwrite: false);
            SetDelete(handle);
        }
    }

    public static void Delete(string path, FileEntry entry)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacVerifiedPaths.Delete(path);
            return;
        }

        EnsureWindows();
        if (entry.IsReadOnly)
        {
            File.SetAttributes(path, entry.Attributes & ~FileAttributes.ReadOnly);
        }

        using var handle = Open(path, DeleteAccess | ReadAttributes | Synchronize, ShareAll, OpenReparsePoint | BackupSemantics);
        EnsureFinalPath(handle, path);
        SetDelete(handle);
    }

    public static bool DeleteEmptyFolder(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            return MacVerifiedPaths.DeleteEmptyFolder(path);
        }

        EnsureWindows();
        using var handle = Open(path, DeleteAccess | ReadAttributes | Synchronize, ShareAll, OpenReparsePoint | BackupSemantics);
        EnsureFinalPath(handle, path);
        try
        {
            SetDelete(handle);
            return true;
        }
        catch (IOException exception) when (exception.HResult == ErrorDirNotEmpty)
        {
            return false;
        }
    }

    /// <summary>Where the path really is (links, junctions, subst drives, 8.3 names resolved); null when it cannot be opened.</summary>
    public static string? Resolve(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return RealPath(path);
        }

        try
        {
            using var handle = Open(path, ReadAttributes, ShareAll, BackupSemantics);
            return FinalPathOf(handle);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The system's own path of what the handle opened ("\\?\C:\…" without its prefix).</summary>
    internal static string FinalPathOf(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(1024);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity)
        {
            throw new UnauthorizedAccessException($"The final path could not be read ({Marshal.GetLastPInvokeError()}).");
        }

        var path = buffer.ToString();
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
            : path;
    }

    private static void EnsureFinalPath(SafeFileHandle handle, string expected)
    {
        var final = FinalPathOf(handle).TrimEnd('\\');
        var wanted = Path.GetFullPath(expected).TrimEnd('\\');
        if (!string.Equals(final, wanted, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"{expected} leads to {final}: a link on the way – not followed.");
        }
    }

    /// <summary>The checked calls exist for Windows and macOS (where the helper runs); another system refuses them rather than act on a path.</summary>
    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The elevated helper runs on Windows and macOS only.");
        }
    }

    /// <summary>
    /// macOS's own links at the root (/var, /tmp and /etc lead to /private/…) belong to the system and only root can change them: a path
    /// through them is spelled the way realpath spells it before the comparison, so the temp and cache folders below /var/folders are not
    /// taken for a swapped link.
    /// </summary>
    internal static string ThroughSystemLinks(string path)
    {
        foreach (var link in MacSystemLinks)
        {
            if (path == link || path.StartsWith(link + "/", StringComparison.Ordinal))
            {
                return "/private" + path;
            }
        }

        return path;
    }

    private static readonly string[] MacSystemLinks = ["/var", "/tmp", "/etc"];

    private static SafeFileHandle Open(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFileW(path, access, share, 0, OpenExisting, flags, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error switch
            {
                2 or 3 => new FileNotFoundException("Nicht gefunden.", path),
                5 => new UnauthorizedAccessException($"Zugriff verweigert: {path}"),
                _ => new IOException($"{path} could not be opened ({new Win32Exception(error).Message}).", error),
            };
        }

        return handle;
    }

    /// <summary>FILE_RENAME_INFO with the target's folder as root and only the name: the move ends in the folder that was checked.</summary>
    private static void Rename(SafeFileHandle handle, SafeFileHandle folder, string name)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var rootOffset = IntPtr.Size; // the union of ReplaceIfExists / Flags, padded to a pointer
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var size = nameOffset + nameBytes.Length + 2;
        var buffer = Marshal.AllocHGlobal(size);
        var added = false;
        try
        {
            folder.DangerousAddRef(ref added);
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.WriteIntPtr(buffer, rootOffset, folder.DangerousGetHandle());
            Marshal.WriteInt32(buffer, lengthOffset, nameBytes.Length);
            Marshal.Copy(nameBytes, 0, buffer + nameOffset, nameBytes.Length);
            // the API of kernel32 refuses a root folder: the call it makes, with the folder as root (FileRenameInformation)
            var status = NtSetInformationFile(handle, out _, buffer, (uint)size, FileRenameInformation);
            if (status != 0)
            {
                throw Win32((int)RtlNtStatusToDosError(status));
            }
        }
        finally
        {
            if (added)
            {
                folder.DangerousRelease();
            }

            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetDelete(SafeFileHandle handle)
    {
        // FILE_DISPOSITION_DELETE | POSIX_SEMANTICS | IGNORE_READONLY_ATTRIBUTE (Windows 10 1709+), else the classic flag
        var flags = 0x1 | 0x2 | 0x10;
        if (SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(int)))
        {
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        if (error is not (87 or 1 or 50))
        {
            throw Win32(error);
        }

        var delete = 1;
        if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, sizeof(int)))
        {
            ThrowLast();
        }
    }

    private static void ThrowLast() => throw Win32(Marshal.GetLastPInvokeError());

    private static Exception Win32(int error) => error switch
    {
        5 => new UnauthorizedAccessException(new Win32Exception(error).Message),
        _ => new IOException(new Win32Exception(error).Message, error),
    };

    private static string? RealPath(string path)
    {
        var resolved = realpath(path, 0);
        if (resolved == 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(resolved);
        }
        finally
        {
            free(resolved);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, nint info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref int info, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status;
        public nint Information;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationFile(SafeFileHandle handle, out IoStatusBlock status, nint information, uint length, int informationClass);

    [DllImport("ntdll.dll")]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("libc", SetLastError = true)]
    private static extern nint realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, nint resolved);

    [DllImport("libc")]
    private static extern void free(nint pointer);
}
