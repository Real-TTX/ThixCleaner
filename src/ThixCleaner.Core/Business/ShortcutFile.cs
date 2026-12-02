using System.Text;

namespace ThixCleaner.Core.Business;

/// <summary>
/// A Windows shortcut (.lnk, [MS-SHLLINK]) read from its bytes – the target and the arguments of an entry of a startup folder, on this computer and
/// on the demo alike (no COM, no file of the system). <see cref="Build"/> writes a minimal shortcut (the demo, the tests).
/// </summary>
public static class ShortcutFile
{
    private const int HeaderSize = 0x4C;
    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint HasName = 0x4;
    private const uint HasRelativePath = 0x8;
    private const uint HasWorkingDir = 0x10;
    private const uint HasArguments = 0x20;
    private const uint IsUnicode = 0x80;
    private const uint EnvironmentBlockSignature = 0xA0000001;

    private static readonly Guid LinkClassId = new("00021401-0000-0000-C000-000000000046");

    /// <summary>The target of a shortcut: the program, its arguments and its working folder.</summary>
    public sealed record Target(string Path, string Arguments, string WorkingDirectory);

    /// <summary>The target of the shortcut, or null when the bytes are no shortcut or it points to no file (an app of the Store, a folder of the shell).</summary>
    public static Target? Read(byte[] bytes)
    {
        try
        {
            return ReadOrThrow(bytes);
        }
        catch (Exception exception) when (exception is ArgumentException or IndexOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A minimal shortcut to <paramref name="target"/> (a local path) with arguments and working folder.</summary>
    public static byte[] Build(string target, string arguments = "", string workingDirectory = "")
    {
        var flags = HasLinkInfo | IsUnicode | (arguments.Length > 0 ? HasArguments : 0) | (workingDirectory.Length > 0 ? HasWorkingDir : 0);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(HeaderSize);
        writer.Write(LinkClassId.ToByteArray());
        writer.Write(flags);
        writer.Write(0x20u); // FILE_ATTRIBUTE_ARCHIVE
        writer.Write(new byte[24]); // creation, access, write time
        writer.Write(0u); // file size
        writer.Write(0); // icon index
        writer.Write(1u); // SW_SHOWNORMAL
        writer.Write((ushort)0); // hot key
        writer.Write(new byte[10]); // reserved

        // LinkInfo: header (0x1C), an empty VolumeID, the local base path (ANSI), an empty common path suffix
        var basePath = Encoding.Latin1.GetBytes(target + "\0");
        const int infoHeader = 0x1C;
        const int volumeSize = 0x11;
        var size = infoHeader + volumeSize + basePath.Length + 1;
        writer.Write(size);
        writer.Write(infoHeader);
        writer.Write(1u); // VolumeIDAndLocalBasePath
        writer.Write(infoHeader); // VolumeID
        writer.Write(infoHeader + volumeSize); // LocalBasePath
        writer.Write(0); // CommonNetworkRelativeLink
        writer.Write(infoHeader + volumeSize + basePath.Length); // CommonPathSuffix
        writer.Write(volumeSize);
        writer.Write(3u); // DRIVE_FIXED
        writer.Write(0x1234ABCDu);
        writer.Write(0x10u); // label offset
        writer.Write((byte)0);
        writer.Write(basePath);
        writer.Write((byte)0);

        foreach (var text in new[] { workingDirectory, arguments }.Where(text => text.Length > 0))
        {
            writer.Write((ushort)text.Length);
            writer.Write(Encoding.Unicode.GetBytes(text));
        }

        writer.Write(0u); // terminal block
        writer.Flush();
        return stream.ToArray();
    }

    private static Target? ReadOrThrow(byte[] bytes)
    {
        if (bytes.Length < HeaderSize || BitConverter.ToUInt32(bytes, 0) != HeaderSize || new Guid(bytes.AsSpan(4, 16)) != LinkClassId)
        {
            return null;
        }

        var flags = BitConverter.ToUInt32(bytes, 20);
        var position = HeaderSize;
        if ((flags & HasLinkTargetIdList) != 0)
        {
            position += 2 + BitConverter.ToUInt16(bytes, position);
        }

        string? path = null;
        if ((flags & HasLinkInfo) != 0)
        {
            var infoSize = (int)BitConverter.ToUInt32(bytes, position);
            path = LocalPathOf(bytes, position);
            position += infoSize;
        }

        var unicode = (flags & IsUnicode) != 0;
        string ReadString()
        {
            var count = BitConverter.ToUInt16(bytes, position);
            position += 2;
            var length = unicode ? count * 2 : count;
            var text = unicode ? Encoding.Unicode.GetString(bytes, position, length) : Encoding.Latin1.GetString(bytes, position, length);
            position += length;
            return text;
        }

        _ = (flags & HasName) != 0 ? ReadString() : "";
        var relative = (flags & HasRelativePath) != 0 ? ReadString() : "";
        var workingDirectory = (flags & HasWorkingDir) != 0 ? ReadString() : "";
        var arguments = (flags & HasArguments) != 0 ? ReadString() : "";
        path ??= EnvironmentTargetOf(bytes, flags, position) ?? (relative.Length > 0 ? relative : null);
        return path is null ? null : new Target(path, arguments, workingDirectory);
    }

    private static string? LocalPathOf(byte[] bytes, int info)
    {
        var headerSize = BitConverter.ToUInt32(bytes, info + 4);
        var infoFlags = BitConverter.ToUInt32(bytes, info + 8);
        if ((infoFlags & 1) == 0)
        {
            return null;
        }

        if (headerSize >= 0x24)
        {
            var unicodeOffset = (int)BitConverter.ToUInt32(bytes, info + 28);
            if (unicodeOffset > 0)
            {
                return UnicodeZ(bytes, info + unicodeOffset);
            }
        }

        var baseOffset = (int)BitConverter.ToUInt32(bytes, info + 16);
        var suffixOffset = (int)BitConverter.ToUInt32(bytes, info + 24);
        var basePath = AnsiZ(bytes, info + baseOffset);
        var suffix = suffixOffset > 0 ? AnsiZ(bytes, info + suffixOffset) : "";
        return basePath.Length == 0 ? null : basePath + suffix;
    }

    /// <summary>The EnvironmentVariableDataBlock of the extra data: the target with %variables% (shortcuts to %ProgramFiles% …).</summary>
    private static string? EnvironmentTargetOf(byte[] bytes, uint flags, int position)
    {
        if ((flags & 0x200) == 0)
        {
            return null;
        }

        while (position + 8 <= bytes.Length)
        {
            var size = (int)BitConverter.ToUInt32(bytes, position);
            if (size < 4)
            {
                return null;
            }

            if (BitConverter.ToUInt32(bytes, position + 4) == EnvironmentBlockSignature && position + 8 + 260 + 520 <= bytes.Length)
            {
                var unicode = UnicodeZ(bytes, position + 8 + 260);
                return unicode.Length > 0 ? unicode : AnsiZ(bytes, position + 8);
            }

            position += size;
        }

        return null;
    }

    private static string AnsiZ(byte[] bytes, int start)
    {
        var end = start;
        while (end < bytes.Length && bytes[end] != 0)
        {
            end++;
        }

        return Encoding.Latin1.GetString(bytes, start, end - start);
    }

    private static string UnicodeZ(byte[] bytes, int start)
    {
        var end = start;
        while (end + 1 < bytes.Length && (bytes[end] != 0 || bytes[end + 1] != 0))
        {
            end += 2;
        }

        return Encoding.Unicode.GetString(bytes, start, end - start);
    }
}
