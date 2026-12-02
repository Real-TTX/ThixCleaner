using System.Text.RegularExpressions;
using ThixCleaner.Core.Machines;

namespace ThixCleaner.Core.Business;

/// <summary>
/// Command lines of Windows as the registry keeps them (a Run value, an UninstallString, a task's action): the program and its arguments
/// ("\"C:\Program Files\…\x.exe\" --background", an unquoted "C:\Program Files (x86)\Steam\uninstall.exe", "MsiExec.exe /I{…}"), the
/// environment variables of the machine (%windir%, %ProgramFiles% … from <see cref="Machine.Paths"/>, so the demo resolves them too) and the full
/// path of the program. Backslashes are part of the path here – never escapes (unlike <see cref="CommandLine"/>).
/// </summary>
public static partial class WindowsCommand
{
    /// <summary>The command with the variables of the machine filled in (unknown ones stay as they are).</summary>
    public static string Expand(string command) => Variable().Replace(command, match => ValueOf(match.Groups[1].Value) ?? match.Value);

    /// <summary>The program (unquoted, not expanded) and the rest of the command line as it is.</summary>
    public static (string Program, string Arguments) Split(string command)
    {
        var text = command.Trim();
        if (text.Length == 0)
        {
            return ("", "");
        }

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end < 0 ? (text.Trim('"').Trim(), "") : (text[1..end].Trim(), text[(end + 1)..].Trim());
        }

        // an unquoted path with spaces ends at its extension: C:\Program Files (x86)\Steam\uninstall.exe -silent
        var program = ProgramWithExtension().Match(text);
        if (program.Success)
        {
            return (program.Groups[1].Value.Trim(), text[program.Length..].Trim());
        }

        var space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
    }

    /// <summary>
    /// The full path of the program the command starts: expanded; a bare name ("rundll32.exe") in System32 or the Windows folder when it is there;
    /// null when it cannot be told.
    /// </summary>
    public static string? ProgramPath(string command)
    {
        var (program, _) = Split(Expand(command));
        if (program.Length == 0)
        {
            return null;
        }

        if (MachinePath.IsWindowsStyle(program))
        {
            return MachinePath.HasRelativeSegments(program) ? null : MachinePath.Normalize(program);
        }

        if (program.Contains('\\') || program.Contains('/'))
        {
            return null;
        }

        var name = MachinePath.GetExtension(program).Length == 0 ? program + ".exe" : program;
        foreach (var folder in new[] { KnownFolder.System, KnownFolder.Windows })
        {
            if (Machine.Paths.Resolve(folder, name) is { } candidate && Machine.Files.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>A program of the system itself (System32, the Windows folder): MsiExec, rundll32 … – it exists even when ThixCleaner cannot see it.</summary>
    public static bool IsSystemProgram(string program)
    {
        var name = MachinePath.GetFileName(program.Trim('"'));
        return name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("msiexec", StringComparison.OrdinalIgnoreCase)
               || name.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("rundll32", StringComparison.OrdinalIgnoreCase)
               || (Machine.Paths[KnownFolder.Windows] is { } windows && MachinePath.IsWindowsStyle(program) && MachinePath.IsInside(program, windows));
    }

    private static string? ValueOf(string variable)
    {
        var paths = Machine.Paths;
        var programFiles = paths[KnownFolder.ProgramFiles];
        var programFilesX86 = paths[KnownFolder.ProgramFilesX86];
        return variable.ToUpperInvariant() switch
        {
            "WINDIR" or "SYSTEMROOT" => paths[KnownFolder.Windows],
            "PROGRAMFILES" or "PROGRAMW6432" => programFiles,
            "PROGRAMFILES(X86)" => programFilesX86,
            "COMMONPROGRAMFILES" or "COMMONPROGRAMW6432" => programFiles is null ? null : MachinePath.Combine(programFiles, "Common Files"),
            "COMMONPROGRAMFILES(X86)" => programFilesX86 is null ? null : MachinePath.Combine(programFilesX86, "Common Files"),
            "PROGRAMDATA" or "ALLUSERSPROFILE" => paths[KnownFolder.ProgramData],
            "LOCALAPPDATA" => paths[KnownFolder.LocalAppData],
            "APPDATA" => paths[KnownFolder.RoamingAppData],
            "USERPROFILE" => paths[KnownFolder.UserProfile],
            "TEMP" or "TMP" => paths[KnownFolder.UserTemp],
            "SYSTEMDRIVE" or "HOMEDRIVE" => paths[KnownFolder.SystemDrive]?.TrimEnd('\\'),
            "PUBLIC" => paths[KnownFolder.Users] is { } users ? MachinePath.Combine(users, "Public") : null,
            _ => null,
        };
    }

    [GeneratedRegex(@"%([A-Za-z_][A-Za-z0-9_()]*)%")]
    private static partial Regex Variable();

    [GeneratedRegex(@"^(.+?\.(?:exe|com|bat|cmd|scr|lnk))(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramWithExtension();
}
