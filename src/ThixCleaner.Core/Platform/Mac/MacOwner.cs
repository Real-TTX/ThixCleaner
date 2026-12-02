using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Platform.Mac;

/// <summary>
/// The owner, group and mode of an entry on macOS (lstat – a link is described itself, never followed) and whether this process may write into a
/// folder (access W_OK). .NET has no API for the owner of a file, so lstat fills the struct stat of Darwin (64-bit inodes: st_mode at byte 4,
/// st_uid at 16, st_gid at 20, st_size at 96; "lstat$INODE64" on Intel, "lstat" on Apple silicon). What lstat answers is checked against what
/// .NET knows of the same entry (its kind, its mode, a file's size): when they do not agree the owner is unknown (null) – never a guess.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacOwner
{
    private const int StatBytes = 144;
    private const int TypeMask = 0xF000;
    private const int FolderType = 0x4000;
    private const int FileType = 0x8000;
    private const int LinkType = 0xA000;
    private const int WriteAccess = 2;

    private static int _warned;

    /// <summary>The owner of the entry itself, or null (nothing there, not readable, or lstat and .NET disagree).</summary>
    public static UnixOwner? Of(string path)
    {
        var buffer = new byte[StatBytes * 2]; // room to spare
        int result;
        try
        {
            result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? LStatInode64(path, buffer) : LStat(path, buffer);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        if (result != 0)
        {
            return null;
        }

        var mode = BitConverter.ToUInt16(buffer, 4);
        var userId = BitConverter.ToUInt32(buffer, 16);
        var groupId = BitConverter.ToUInt32(buffer, 20);
        var size = BitConverter.ToInt64(buffer, 96);
        if (userId > int.MaxValue || groupId > int.MaxValue || !AgreesWithDotNet(path, mode, size))
        {
            return null;
        }

        return new UnixOwner((int)userId, (int)groupId, mode & 0xFFF);
    }

    /// <summary>Whether this process may make and remove entries in the folder (access W_OK; true when it cannot be asked).</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            return Access(folder, WriteAccess) == 0;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    /// <summary>The kind, the mode and a file's size of lstat must be what .NET reads of the same entry (else the layout of the struct is not the one expected).</summary>
    private static bool AgreesWithDotNet(string path, int mode, long size)
    {
        var agrees = false;
        try
        {
            agrees = (mode & TypeMask) switch
            {
                LinkType => new FileInfo(path).LinkTarget is not null,
                FolderType => new DirectoryInfo(path) is { Exists: true, LinkTarget: null } folder && (int)folder.UnixFileMode == (mode & 0xFFF),
                FileType => new FileInfo(path) is { Exists: true, LinkTarget: null } file && (int)file.UnixFileMode == (mode & 0xFFF) && file.Length == size,
                _ => false,
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            agrees = false;
        }

        if (!agrees && Interlocked.Exchange(ref _warned, 1) == 0)
        {
            Log.Warning($"lstat of {path} does not agree with what .NET reads: owners are left unknown.");
        }

        return agrees;
    }

#pragma warning disable SYSLIB1054 // a buffer of bytes and a string: the classic marshaller is fine
    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static extern int LStatInode64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
#pragma warning restore SYSLIB1054
}
