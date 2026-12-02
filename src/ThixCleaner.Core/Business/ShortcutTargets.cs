using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Platform.Windows;

namespace ThixCleaner.Core.Business;

/// <summary>
/// Where a Windows shortcut (.lnk) points – the registry scan's way to broken shortcuts. On this computer the shell reads it
/// (<see cref="ShellLink.ReadTarget"/>); a file system in memory (the demo, the tests) carries a table of its own (<see cref="Define"/>). Null when
/// the target cannot be read (an advertised shortcut of an installer, a shell item without a path, a file that is no shortcut): such a shortcut is
/// never called broken.
/// </summary>
public static class ShortcutTargets
{
    private static readonly ConditionalWeakTable<IFileSystem, ConcurrentDictionary<string, string>> Tables = [];

    /// <summary>The demo and the tests: the target of a shortcut of a file system in memory (as the shell would give it: raw, variables kept).</summary>
    public static void Define(IFileSystem files, string shortcut, string target) =>
        Tables.GetValue(files, _ => new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase))[MachinePath.Normalize(shortcut)] = target;

    /// <summary>The target of the shortcut on the machine, or null when it cannot be read.</summary>
    public static string? TargetOf(string shortcut)
    {
        if (Tables.TryGetValue(Machine.Files, out var table))
        {
            return table.TryGetValue(MachinePath.Normalize(shortcut), out var target) ? target : null;
        }

        if (Machine.IsThisComputer && OperatingSystem.IsWindows())
        {
            return ShellLink.ReadTarget(shortcut);
        }

        return null;
    }
}
