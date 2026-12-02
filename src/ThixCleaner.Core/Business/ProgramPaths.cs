using System.Text.RegularExpressions;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Business;

/// <summary>Whether what an entry names is there: <see cref="Unknown"/> whenever it cannot be said for certain.</summary>
public enum TargetState
{
    Present,
    Missing,
    Unknown,
}

/// <summary>
/// The paths and command lines of the registry and of shortcuts, read the careful way (docs/DESIGN.md › Registry): a target is only
/// <see cref="TargetState.Missing"/> when that is certain. Environment variables are expanded with the folders of the machine; a quoted path
/// with arguments, an unquoted one up to its program ("C:\Program Files\x\a.exe -b"), a resource ("@shell32.dll,-12") or a name without a folder
/// ("ctfmon.exe": Windows finds it on its path) are told apart. Never missing (always <see cref="TargetState.Unknown"/>): a host program and what it
/// runs (rundll32, msiexec, regsvr32, cmd, powershell …), anything in the Windows folder (System32, SysWOW64 – a 32-bit entry sees another
/// System32), network paths, drives that are not fixed drives of this computer (a USB stick, a mapped drive), a path behind a link, a folder that
/// cannot be read, an unknown variable.
/// </summary>
public static partial class ProgramPaths
{
    /// <summary>Programs that only run something else: what they name is in their arguments.</summary>
    private static readonly HashSet<string> HostPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "rundll32", "rundll", "msiexec", "regsvr32", "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "explorer", "conhost",
        "schtasks", "sc", "reg", "control", "dllhost", "svchost", "taskhostw", "wmic", "start", "runonce", "wusa", "dism",
    };

    /// <summary>The endings of a program file in an unquoted command line ("C:\Program Files\x\a.exe -b" ends after ".exe").</summary>
    private static readonly string[] ProgramEndings = [".exe", ".com", ".bat", ".cmd", ".scr", ".cpl", ".msc", ".vbs", ".ps1", ".dll", ".ocx", ".msi", ".lnk"];

    private static readonly char[] InvalidCharacters = ['<', '>', '|', '"', '*', '?'];

    /// <summary>The fixed drives a scan on this thread remembered (<see cref="RememberDrives"/>); null: ask the machine.</summary>
    [ThreadStatic]
    private static List<string>? _fixedDrives;

    /// <summary>
    /// The program a command line starts, its variables expanded: "\"C:\x\a.exe\" -b" → C:\x\a.exe, "C:\x y\a.exe /b" → C:\x y\a.exe,
    /// "C:\Tools\a.exe" → C:\Tools\a.exe. Null when that cannot be said (an unknown variable, an open quote, no program ending).
    /// </summary>
    public static string? ProgramOf(string commandLine)
    {
        var text = Expand(commandLine.Trim());
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end].Trim() : null;
        }

        if (!text.Any(char.IsWhiteSpace) && !text.Contains(','))
        {
            return text;
        }

        // unquoted with spaces or arguments: up to the first program ending that is followed by the end, a space or a comma
        var best = -1;
        foreach (var ending in ProgramEndings)
        {
            for (var index = text.IndexOf(ending, StringComparison.OrdinalIgnoreCase); index >= 0;
                 index = text.IndexOf(ending, index + 1, StringComparison.OrdinalIgnoreCase))
            {
                var after = index + ending.Length;
                if (after == text.Length || text[after] is ' ' or '\t' or ',')
                {
                    best = best < 0 ? after : Math.Min(best, after);
                    break;
                }
            }
        }

        return best > 0 ? text[..best].Trim() : null;
    }

    /// <summary>
    /// The text with its %VARIABLES% replaced by the folders of the machine (%SystemRoot%, %ProgramFiles%, %LocalAppData% …; on this computer
    /// also any other variable of the process). Null when a variable is unknown.
    /// </summary>
    public static string? Expand(string text)
    {
        if (!text.Contains('%'))
        {
            return text;
        }

        var unknown = false;
        var expanded = Variable().Replace(text, match =>
        {
            if (ValueOf(match.Groups[1].Value) is { } value)
            {
                return value;
            }

            unknown = true;
            return match.Value;
        });
        return unknown ? null : expanded;
    }

    /// <summary>The state of the program a command line starts (<paramref name="program"/>: what it names, "" when that cannot be said).</summary>
    public static TargetState StateOfCommand(string commandLine, out string program)
    {
        program = ProgramOf(commandLine) ?? "";
        return program.Length == 0 ? TargetState.Unknown : StateOf(program);
    }

    /// <summary>
    /// Whether a file or folder of the machine is there – <see cref="TargetState.Missing"/> only when that is certain (see the class). A plain
    /// %ProgramFiles% or %CommonProgramFiles% is ambiguous (a 32-bit program reads it as "Program Files (x86)"): missing only when it is missing in
    /// both views.
    /// </summary>
    public static TargetState StateOf(string path)
    {
        var state = StateOfExpanded(path);
        if (state != TargetState.Missing || !AmbiguousProgramFiles().IsMatch(path))
        {
            return state;
        }

        var x86 = AmbiguousProgramFiles().Replace(path, match => $"%{match.Groups[1].Value}ProgramFiles(x86)%");
        return StateOfExpanded(x86) switch
        {
            TargetState.Present => TargetState.Present,
            TargetState.Missing => TargetState.Missing,
            _ => TargetState.Unknown,
        };
    }

    /// <summary>A plain %ProgramFiles% / %CommonProgramFiles% (not the (x86) or W6432 forms).</summary>
    [GeneratedRegex("%(Common)?ProgramFiles%", RegexOptions.IgnoreCase)]
    private static partial Regex AmbiguousProgramFiles();

    private static TargetState StateOfExpanded(string path)
    {
        if (Expand(path.Trim()) is not { Length: >= 3 } expanded || expanded.IndexOfAny(InvalidCharacters) >= 0)
        {
            return TargetState.Unknown;
        }

        // only "X:\…" on a fixed drive of this computer: no network path, no relative name, no stick that is not plugged in
        if (!char.IsAsciiLetter(expanded[0]) || expanded[1] != ':' || expanded[2] is not ('\\' or '/') || MachinePath.HasRelativeSegments(expanded))
        {
            return TargetState.Unknown;
        }

        var normalized = MachinePath.Normalize(expanded);
        if (!IsOnFixedDrive(normalized) || IsInWindowsFolder(normalized) || HostPrograms.Contains(MachinePath.GetNameWithoutExtension(normalized)))
        {
            return TargetState.Unknown;
        }

        try
        {
            if (Machine.Files.Info(normalized) is not null)
            {
                return TargetState.Present;
            }

            return NearestFolderIsReadable(normalized) ? TargetState.Missing : TargetState.Unknown;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return TargetState.Unknown;
        }
    }

    /// <summary>Whether the program of a path or command line is one that only runs something else (rundll32, msiexec …).</summary>
    public static bool IsHostProgram(string program) => HostPrograms.Contains(MachinePath.GetNameWithoutExtension(program.Trim()));

    /// <summary>
    /// Remembers the fixed drives while a scan runs on this thread (the system is asked once, not for every path – asking can take a while for a
    /// drive that went away). Dispose ends it.
    /// </summary>
    public static IDisposable RememberDrives()
    {
        var previous = _fixedDrives;
        _fixedDrives = FixedDrives();
        return new DriveScope(previous);
    }

    private static bool IsOnFixedDrive(string path)
    {
        var root = MachinePath.Root(path);
        return (_fixedDrives ?? FixedDrives()).Any(drive => MachinePath.AreEqual(drive, root));
    }

    private static List<string> FixedDrives() => [.. Machine.Files.Drives().Where(drive => !drive.IsRemovable).Select(drive => drive.Root)];

    private static bool IsInWindowsFolder(string path) =>
        Machine.Paths[KnownFolder.Windows] is { } windows && MachinePath.IsAtOrInside(path, windows);

    /// <summary>
    /// The first folder above a missing path that exists must be a folder that can be read (not a link, not closed to this user): a path that
    /// cannot be seen is not missing.
    /// </summary>
    private static bool NearestFolderIsReadable(string path)
    {
        for (var folder = MachinePath.GetParent(path); folder is not null; folder = MachinePath.GetParent(folder))
        {
            var entry = Machine.Files.Info(folder);
            if (entry is null)
            {
                continue;
            }

            if (!entry.IsFolder)
            {
                return false;
            }

            using var listing = Machine.Files.List(folder).GetEnumerator();
            listing.MoveNext();
            return true;
        }

        return false;
    }

    private static string? ValueOf(string name)
    {
        var paths = Machine.Paths;
        var windows = paths[KnownFolder.Windows];
        var drive = windows is not null ? MachinePath.Root(windows).TrimEnd('\\') : null;
        var value = name.ToUpperInvariant() switch
        {
            "SYSTEMROOT" or "WINDIR" => windows,
            "SYSTEMDRIVE" or "HOMEDRIVE" => drive,
            "PROGRAMFILES" or "PROGRAMW6432" => paths[KnownFolder.ProgramFiles],
            "PROGRAMFILES(X86)" => paths[KnownFolder.ProgramFilesX86],
            "COMMONPROGRAMFILES" or "COMMONPROGRAMW6432" => paths.Resolve(KnownFolder.ProgramFiles, "Common Files"),
            "COMMONPROGRAMFILES(X86)" => paths.Resolve(KnownFolder.ProgramFilesX86, "Common Files"),
            "PROGRAMDATA" or "ALLUSERSPROFILE" => paths[KnownFolder.ProgramData],
            "LOCALAPPDATA" => paths[KnownFolder.LocalAppData],
            "APPDATA" => paths[KnownFolder.RoamingAppData],
            "USERPROFILE" => paths[KnownFolder.UserProfile],
            "HOMEPATH" => paths[KnownFolder.UserProfile] is { } profile ? "\\" + string.Join('\\', MachinePath.Segments(profile)) : null,
            "TEMP" or "TMP" => paths[KnownFolder.UserTemp],
            "PUBLIC" => paths.Resolve(KnownFolder.Users, "Public"),
            _ => null,
        };
        if (value is not null || !Machine.IsThisComputer)
        {
            return value;
        }

        return Environment.GetEnvironmentVariable(name) is { Length: > 0 } own ? own : null;
    }

    [GeneratedRegex("%([^%\\s]+)%")]
    private static partial Regex Variable();

    private sealed class DriveScope(List<string>? previous) : IDisposable
    {
        public void Dispose() => _fixedDrives = previous;
    }
}
