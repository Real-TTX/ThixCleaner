using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Platform.Mac;

/// <summary>
/// The elevated helper's changes on macOS through descriptors, never through a path a process of the user could redirect between a check and the
/// call (docs/DESIGN.md › Elevation, <see cref="PhysicalFileSystem.VerifyEveryPath"/>). The folder a call works in is opened from the root of the
/// file system folder by folder, each with O_DIRECTORY | O_NOFOLLOW – a link anywhere on the way is refused, never followed – and checked: fstat
/// says it is a folder, F_GETPATH that it is the folder its path names (/var, /tmp and /etc spelled through /private as the system's own links
/// lead, <see cref="VerifiedPaths.ThroughSystemLinks"/>). The call then goes relative to that descriptor: renameatx_np (never over an entry that is
/// there; across volumes a copy with the bytes, extended attributes, access list, owner, permission bits and times of the original), unlinkat,
/// mkdirat, a new file opened with O_EXCL | O_NOFOLLOW (a file is replaced by a rename, never written into: a hard link to another file only loses
/// its name), an append only to a file of its own (one link), or fchown / fchmod of a folder opened itself (never a set-user-id or set-group-id
/// bit). What fails a check is refused with <see cref="UnauthorizedAccessException"/>.
///
/// fcntl and openat are variadic: on Apple silicon a variadic argument goes on the stack, so their declarations there fill the free registers
/// first; on Intel it goes in the next register, as declared.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class MacVerifiedPaths
{
    // open(2), the *at(2) calls and fcntl(2) of Darwin
    private const int ReadOnly = 0x0000;
    private const int WriteOnly = 0x0001;
    private const int NonBlocking = 0x0004;
    private const int AppendOnly = 0x0008;
    private const int NoFollow = 0x0100;
    private const int Create = 0x0200;
    private const int Exclusive = 0x0800;
    private const int FolderOnly = 0x0010_0000;
    private const int CloseOnExec = 0x0100_0000;
    private const int FolderFlags = ReadOnly | FolderOnly | NoFollow | CloseOnExec;
    private const int WorkingFolder = -2;
    private const int RemoveFolderFlag = 0x0080;
    private const int GetPathCommand = 50;
    private const int MaxPathBytes = 1024;
    private const uint RenameExclusive = 0x4;
    private const uint KeepId = uint.MaxValue;

    // struct stat of Darwin with 64-bit inodes (st_mode at 4, st_nlink at 6, st_uid at 16, st_gid at 20, st_atimespec at 32, st_mtimespec at 48,
    // st_size at 96)
    private const int StatBytes = 144;
    private const int TypeMask = 0xF000;
    private const int FolderType = 0x4000;
    private const int FileType = 0x8000;

    // errno of Darwin
    private const int NotPermitted = 1;
    private const int NotFound = 2;
    private const int Interrupted = 4;
    private const int AccessDenied = 13;
    private const int Exists = 17;
    private const int OtherDevice = 18;
    private const int NotAFolder = 20;
    private const int LinkLoop = 62;
    private const int NotEmpty = 66;

    /// <summary>Permission bits and sticky (01777): what a folder is given – never set-user-id or set-group-id.</summary>
    private const int PermissionsAndSticky = 0x3FF;

    /// <summary>The permission bits (0777): what a copy keeps.</summary>
    private const int Permissions = 0x1FF;

    /// <summary>A new folder: 0777 less the umask, as Directory.CreateDirectory makes it.</summary>
    private const ushort NewFolderMode = 0x1FF;

    /// <summary>A new file: 0644.</summary>
    private const int NewFileMode = 0x1A4;

    /// <summary>A copy while it is written: 0600, its own mode once it is complete.</summary>
    private const int CopyMode = 0x180;

    /// <summary>What fcopyfile adds to a copy: the access list and the extended attributes (COPYFILE_ACL | COPYFILE_XATTR) – never mode or owner.</summary>
    private const uint CopyAccessListAndExtendedAttributes = 0x1 | 0x4;

    private static bool IsAppleSilicon => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    /// <summary>Moves a file or a link (the link itself) to the target – never over an entry that is there; across volumes a copy, then the original goes.</summary>
    public static void Move(string source, string target, FileEntry entry)
    {
        using var from = OpenFolder(ParentOf(source));
        using var to = OpenFolder(ParentOf(target));
        if (renameatx_np(from.Value, NameOf(source), to.Value, NameOf(target), RenameExclusive) == 0)
        {
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        if (error != OtherDevice)
        {
            throw ErrorOf(error, source);
        }

        MoveByCopy(from, to, source, target, entry);
    }

    /// <summary>Tests: the move across volumes (a copy, then the original goes) – tried on one volume, where a rename would do.</summary>
    internal static void MoveByCopyForTests(string source, string target, FileEntry entry)
    {
        using var from = OpenFolder(ParentOf(source));
        using var to = OpenFolder(ParentOf(target));
        MoveByCopy(from, to, source, target, entry);
    }

    /// <summary>Another volume: a copy into the checked folder (a link made again), then the original goes from its checked folder.</summary>
    private static void MoveByCopy(Descriptor from, Descriptor to, string source, string target, FileEntry entry)
    {
        var name = NameOf(source);
        var newName = NameOf(target);
        switch (entry.Kind)
        {
            case FileEntryKind.File:
                CopyFile(from, name, to, newName, target);
                break;
            case FileEntryKind.Link:
                CopyLink(from, name, to, newName, target);
                break;
            default:
                throw new IOException($"{source} is a folder: folders are moved file by file.");
        }

        if (unlinkat(from.Value, name, 0) != 0)
        {
            var unlinkError = Marshal.GetLastPInvokeError();
            _ = unlinkat(to.Value, newName, 0); // no copy stays of what was not moved
            throw ErrorOf(unlinkError, source);
        }
    }

    /// <summary>Deletes a file or a link (the link itself) out of its checked folder.</summary>
    public static void Delete(string path)
    {
        using var folder = OpenFolder(ParentOf(path));
        if (unlinkat(folder.Value, NameOf(path), 0) != 0)
        {
            throw ErrorOf(Marshal.GetLastPInvokeError(), path);
        }
    }

    /// <summary>Deletes an empty folder out of its checked folder; false when it is not empty.</summary>
    public static bool DeleteEmptyFolder(string path)
    {
        using var folder = OpenFolder(ParentOf(path));
        if (unlinkat(folder.Value, NameOf(path), RemoveFolderFlag) == 0)
        {
            return true;
        }

        var error = Marshal.GetLastPInvokeError();
        return error is NotEmpty or Exists ? false : throw ErrorOf(error, path);
    }

    /// <summary>Makes the folder and every missing one above it – each in the checked folder above it.</summary>
    public static void CreateFolder(string path)
    {
        using var _ = OpenFolder(path, create: true);
    }

    /// <summary>
    /// Gives the folder itself an owner (and a group, a mode – never a set-id bit): the folder opened without a link on the way and checked, then
    /// fchown / fchmod of what was opened.
    /// </summary>
    public static void ChangeFolderOwner(string path, int userId, int? groupId, int? mode)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(userId);
        if (groupId is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(groupId));
        }

        using var folder = OpenFolder(path);
        if (fchown(folder.Value, (uint)userId, groupId is { } group ? (uint)group : KeepId) != 0)
        {
            throw ErrorOf(Marshal.GetLastPInvokeError(), path);
        }

        if (mode is { } bits && fchmod(folder.Value, (ushort)(bits & PermissionsAndSticky)) != 0)
        {
            throw ErrorOf(Marshal.GetLastPInvokeError(), path);
        }
    }

    /// <summary>Writes a file: a new file in the checked folder, then renamed over the name – whatever lay there is replaced, never written into.</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        using var folder = OpenFolder(ParentOf(path), create: true);
        var name = NameOf(path);
        var temporary = $".thixcleaner-{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = OpenAt(folder, temporary, WriteOnly | Create | Exclusive | NoFollow | CloseOnExec, NewFileMode, path))
            {
                WriteAll(file, bytes, path);
            }

            if (renameatx_np(folder.Value, temporary, folder.Value, name, 0) != 0)
            {
                throw ErrorOf(Marshal.GetLastPInvokeError(), path);
            }
        }
        catch
        {
            _ = unlinkat(folder.Value, temporary, 0);
            throw;
        }
    }

    /// <summary>Appends to a file of its own in the checked folder: never through a link, never to a FIFO or device, never to a file with another name (a hard link).</summary>
    public static void AppendAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        using var folder = OpenFolder(ParentOf(path), create: true);
        using var file = OpenAt(folder, NameOf(path), WriteOnly | AppendOnly | Create | NoFollow | NonBlocking | CloseOnExec, NewFileMode, path);
        if (StatOf(file, path) is not { Type: FileType, Links: 1 })
        {
            throw new UnauthorizedAccessException($"{path} is no file of its own: not written.");
        }

        WriteAll(file, bytes, path);
    }

    /// <summary>
    /// The bytes of a regular file: opened without following a link and without waiting (a FIFO never blocks), then fstat of what was opened – null
    /// when it is no regular file, bigger than <paramref name="maxBytes"/>, of an owner not in <paramref name="owners"/>, missing, a link, or not the
    /// size it said.
    /// </summary>
    public static byte[]? ReadPlainFile(string path, long maxBytes, IReadOnlyCollection<int>? owners)
    {
        var file = TryOpenAt(WorkingFolder, path, ReadOnly | NoFollow | NonBlocking | CloseOnExec, 0, out var error);
        if (file is null)
        {
            return error is NotFound or LinkLoop ? null : throw ErrorOf(error, path);
        }

        using (file)
        {
            var stat = StatOf(file, path);
            if (stat.Type != FileType || stat.Size > maxBytes || owners is not null && !owners.Contains(unchecked((int)stat.UserId)))
            {
                return null;
            }

            // never more than the file was (whatever grows it meanwhile)
            var bytes = new byte[stat.Size + 1];
            var length = 0;
            int read;
            while (length < bytes.Length && (read = ReadSome(file, bytes.AsSpan(length), path)) > 0)
            {
                length += read;
            }

            return length == stat.Size ? bytes[..length] : null;
        }
    }

    // ---- The checked folder ---------------------------------------------------------------------------------------

    /// <summary>
    /// The folder at the path, opened from the root folder by folder without following a link (a missing one made when <paramref name="create"/>),
    /// and checked to be a folder that is where its path says.
    /// </summary>
    private static Descriptor OpenFolder(string path, bool create = false)
    {
        var expected = Expected(path);
        var folder = OpenAt(null, "/", FolderFlags, 0, path);
        try
        {
            foreach (var name in expected.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = TryOpenAt(folder.Value, name, FolderFlags, 0, out var error);
                if (next is null && error == NotFound && create)
                {
                    if (mkdirat(folder.Value, name, NewFolderMode) != 0 && Marshal.GetLastPInvokeError() is var made && made != Exists)
                    {
                        throw ErrorOf(made, path);
                    }

                    next = TryOpenAt(folder.Value, name, FolderFlags, 0, out error);
                }

                if (next is null)
                {
                    throw ErrorOf(error, path);
                }

                folder.Dispose();
                folder = next;
            }

            if (StatOf(folder, path).Type != FolderType)
            {
                throw new UnauthorizedAccessException($"{path} is no folder – not followed.");
            }

            var actual = PathOf(folder, path);
            if (!MachinePath.AreEqual(actual, expected))
            {
                throw new UnauthorizedAccessException($"{path} leads to {actual}: a link on the way – not followed.");
            }

            return folder;
        }
        catch
        {
            folder.Dispose();
            throw;
        }
    }

    /// <summary>The path as the system spells the folder it opened: absolute, through /private where the system's own links lead, no slash at the end.</summary>
    private static string Expected(string path)
    {
        var full = VerifiedPaths.ThroughSystemLinks(Path.GetFullPath(path));
        return full.Length > 1 ? full.TrimEnd('/') : full;
    }

    private static string ParentOf(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('/')) ?? throw new ArgumentException($"{path} has no folder above it.", nameof(path));

    private static string NameOf(string path)
    {
        var name = Path.GetFileName(Path.GetFullPath(path).TrimEnd('/'));
        return name.Length > 0 ? name : throw new ArgumentException($"{path} names no entry.", nameof(path));
    }

    private static string PathOf(Descriptor folder, string path)
    {
        byte* buffer = stackalloc byte[MaxPathBytes];
        var result = IsAppleSilicon
            ? GetPathAppleSilicon(folder.Value, GetPathCommand, 0, 0, 0, 0, 0, 0, buffer)
            : GetPathIntel(folder.Value, GetPathCommand, buffer);
        if (result == -1)
        {
            throw new UnauthorizedAccessException($"The path of {path} could not be read ({Marshal.GetLastPInvokeError()}).");
        }

        return Marshal.PtrToStringUTF8((nint)buffer) ?? "";
    }

    // ---- Across volumes -------------------------------------------------------------------------------------------

    /// <summary>
    /// A copy of a regular file into the checked folder (never over an entry): its bytes, its extended attributes and access list, the owner and
    /// the permission bits and the times of the original – as the copy of File.Move did – but never a set-user-id or set-group-id bit on a copy
    /// root made. A copy that failed goes again.
    /// </summary>
    private static void CopyFile(Descriptor from, string name, Descriptor to, string newName, string target)
    {
        using var source = OpenAt(from, name, ReadOnly | NoFollow | NonBlocking | CloseOnExec, 0, target);
        var stat = StatOf(source, target);
        if (stat.Type != FileType)
        {
            throw new UnauthorizedAccessException($"{name} is no file: not copied.");
        }

        using var copy = OpenAt(to, newName, WriteOnly | Create | Exclusive | NoFollow | CloseOnExec, CopyMode, target);
        try
        {
            var buffer = new byte[81_920];
            int read;
            while ((read = ReadSome(source, buffer, target)) > 0)
            {
                WriteAll(copy, buffer.AsSpan(0, read), target);
            }

            // what the file carries besides its bytes (a resource fork, Finder's tags and comments, an access list) – as far as the volume takes it
            _ = fcopyfile(source.Value, copy.Value, 0, CopyAccessListAndExtendedAttributes);

            // the owner first (a change of owner may clear bits), then the mode; a copy whose owner could not be given keeps root – the revert says so
            _ = fchown(copy.Value, stat.UserId, stat.GroupId);
            if (fchmod(copy.Value, (ushort)(stat.Mode & Permissions)) != 0)
            {
                throw ErrorOf(Marshal.GetLastPInvokeError(), target);
            }

            // the times last (the writes above changed them): last read and last written as the original
            TimeSpec* times = stackalloc TimeSpec[] { stat.AccessTime, stat.WriteTime };
            _ = futimens(copy.Value, times);
        }
        catch
        {
            _ = unlinkat(to.Value, newName, 0);
            throw;
        }
    }

    /// <summary>A symbolic link made again in the checked folder, pointing where the original points (read from its checked folder).</summary>
    private static void CopyLink(Descriptor from, string name, Descriptor to, string newName, string target)
    {
        byte* buffer = stackalloc byte[MaxPathBytes];
        var length = readlinkat(from.Value, name, buffer, MaxPathBytes);
        if (length < 0)
        {
            throw ErrorOf(Marshal.GetLastPInvokeError(), target);
        }

        if (symlinkat(Encoding.UTF8.GetString(buffer, (int)length), to.Value, newName) != 0)
        {
            throw ErrorOf(Marshal.GetLastPInvokeError(), target);
        }
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    /// <summary>An open descriptor, closed once on dispose (a number closed twice could be another file's by then).</summary>
    private sealed class Descriptor(int value) : IDisposable
    {
        private int _value = value;

        public int Value => _value;

        public void Dispose()
        {
            var value = Interlocked.Exchange(ref _value, -1);
            if (value >= 0)
            {
                _ = close(value);
            }
        }
    }

    private readonly record struct Stat(int Type, int Mode, int Links, uint UserId, uint GroupId, long Size, TimeSpec AccessTime, TimeSpec WriteTime);

    /// <summary>struct timespec of Darwin (64-bit): seconds and nanoseconds, as fstat gives them and futimens takes them.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TimeSpec(long Seconds, long Nanoseconds);

    private static Descriptor OpenAt(Descriptor? folder, string name, int flags, int mode, string path) =>
        TryOpenAt(folder?.Value ?? WorkingFolder, name, flags, mode, out var error) ?? throw ErrorOf(error, path);

    private static Descriptor? TryOpenAt(int folder, string name, int flags, int mode, out int error)
    {
        var descriptor = IsAppleSilicon ? OpenAtAppleSilicon(folder, name, flags, 0, 0, 0, 0, 0, mode) : OpenAtIntel(folder, name, flags, mode);
        error = descriptor < 0 ? Marshal.GetLastPInvokeError() : 0;
        return descriptor < 0 ? null : new Descriptor(descriptor);
    }

    private static Stat StatOf(Descriptor descriptor, string path)
    {
        byte* buffer = stackalloc byte[StatBytes * 2]; // room to spare
        var result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? FStatInode64(descriptor.Value, buffer) : FStat(descriptor.Value, buffer);
        if (result != 0)
        {
            throw ErrorOf(Marshal.GetLastPInvokeError(), path);
        }

        var stat = new ReadOnlySpan<byte>(buffer, StatBytes);
        var mode = BinaryPrimitives.ReadUInt16LittleEndian(stat[4..]);
        return new Stat(mode & TypeMask, mode & 0xFFF, BinaryPrimitives.ReadUInt16LittleEndian(stat[6..]), BinaryPrimitives.ReadUInt32LittleEndian(stat[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(stat[20..]), BinaryPrimitives.ReadInt64LittleEndian(stat[96..]), TimeAt(stat, 32), TimeAt(stat, 48));
    }

    private static TimeSpec TimeAt(ReadOnlySpan<byte> stat, int offset) =>
        new(BinaryPrimitives.ReadInt64LittleEndian(stat[offset..]), BinaryPrimitives.ReadInt64LittleEndian(stat[(offset + 8)..]));

    private static int ReadSome(Descriptor file, Span<byte> buffer, string path)
    {
        fixed (byte* start = buffer)
        {
            while (true)
            {
                var count = read(file.Value, start, (nuint)buffer.Length);
                if (count >= 0)
                {
                    return (int)count;
                }

                var error = Marshal.GetLastPInvokeError();
                if (error != Interrupted)
                {
                    throw ErrorOf(error, path);
                }
            }
        }
    }

    private static void WriteAll(Descriptor file, ReadOnlySpan<byte> bytes, string path)
    {
        fixed (byte* start = bytes)
        {
            var written = 0;
            while (written < bytes.Length)
            {
                var count = write(file.Value, start + written, (nuint)(bytes.Length - written));
                if (count >= 0)
                {
                    written += (int)count;
                    continue;
                }

                var error = Marshal.GetLastPInvokeError();
                if (error != Interrupted)
                {
                    throw ErrorOf(error, path);
                }
            }
        }
    }

    private static Exception ErrorOf(int error, string path) => error switch
    {
        NotFound => new FileNotFoundException("Nicht gefunden.", path),
        NotPermitted or AccessDenied => new UnauthorizedAccessException($"Zugriff verweigert: {path}"),
        LinkLoop or NotAFolder => new UnauthorizedAccessException($"{path}: a link (or a file) on the way – not followed."),
        Exists => new IOException($"{path} exists already.", error),
        _ => new IOException($"{path}: {Marshal.GetPInvokeErrorMessage(error)}", error),
    };

    // ---- libc -----------------------------------------------------------------------------------------------------

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAtIntel(int folder, string name, int flags, int mode);

    /// <summary>openat on Apple silicon: the mode (variadic) goes on the stack, after the five registers left free.</summary>
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAtAppleSilicon(int folder, string name, int flags, nint free3, nint free4, nint free5, nint free6, nint free7, nint mode);

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int GetPathIntel(int descriptor, int command, byte* buffer);

    /// <summary>fcntl(F_GETPATH) on Apple silicon: the buffer (variadic) goes on the stack, after the six registers left free.</summary>
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int GetPathAppleSilicon(int descriptor, int command, nint free2, nint free3, nint free4, nint free5, nint free6, nint free7, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static partial int FStatInode64(int descriptor, byte* buffer);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(int descriptor, byte* buffer);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int renameatx_np(int fromFolder, string from, int toFolder, string to, uint flags);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int unlinkat(int folder, string name, int flags);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int mkdirat(int folder, string name, ushort mode);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint readlinkat(int folder, string name, byte* buffer, nuint size);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int symlinkat(string target, int folder, string name);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fchown(int descriptor, uint owner, uint group);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fchmod(int descriptor, ushort mode);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fcopyfile(int from, int to, nint state, uint flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int futimens(int descriptor, TimeSpec* times);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint read(int descriptor, byte* buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(int descriptor, byte* buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int close(int descriptor);
}
