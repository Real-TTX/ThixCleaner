using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Nach Problemen suchen" of the page Registry (Windows; on the demo computer on any system – docs/DESIGN.md › Registry): reads the registry
/// and the shortcuts of the machine, changes nothing. The kinds of problems (<see cref="RegistryIssueType"/>): missing shared DLLs (HKLM),
/// invalid application paths (App Paths), obsolete uninstall entries (program folder and uninstaller gone), invalid startup entries (Run values
/// to a missing program), MUI cache entries of missing programs, unused file extensions of the user (no handler, Caution) and broken shortcuts in
/// the Start menu and on the desktop.
///
/// Careful by rule: when it is not certain, it is no problem (<see cref="ProgramPaths"/>: variables expanded, quoted paths with arguments,
/// rundll32 / msiexec / the Windows folder, network paths and drives that are not fixed are never "missing"; an uninstall entry of Windows
/// Installer, a system component or an update is left alone; an extension the machine knows or the person chose a program for stays).
/// <see cref="Recheck"/> asks again for one problem right before it is fixed.
/// </summary>
public static class RegistryScanService
{
    public const string UserClasses = @"HKCU\Software\Classes";

    public const string MachineClasses = @"HKLM\SOFTWARE\Classes";

    public const string MuiCacheKey = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";

    private const string FileExtsKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";

    private static readonly string[] SharedDllKeys =
    [
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs",
    ];

    private static readonly string[] AppPathKeys =
    [
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths",
    ];

    private static readonly string[] UninstallKeys =
    [
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    private static readonly string[] RunKeys =
    [
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
    ];

    private static readonly string[] MuiSuffixes = [".FriendlyAppName", ".ApplicationCompany"];

    /// <summary>Every kind of problem, in the order of the page.</summary>
    public static IReadOnlyList<RegistryIssueType> Types { get; } = Enum.GetValues<RegistryIssueType>();

    /// <summary>The cleaner id of the items of a kind in the history ("registry.apppaths" …).</summary>
    public static string CleanerIdOf(RegistryIssueType type) => type switch
    {
        RegistryIssueType.MissingSharedDll => "registry.shareddlls",
        RegistryIssueType.InvalidAppPath => "registry.apppaths",
        RegistryIssueType.ObsoleteUninstallEntry => "registry.uninstall",
        RegistryIssueType.InvalidStartupEntry => "registry.startup",
        RegistryIssueType.MuiCacheEntry => "registry.muicache",
        RegistryIssueType.UnusedFileExtension => "registry.extensions",
        _ => "registry.shortcuts",
    };

    /// <summary>How careful one should be with a kind: a shared DLL counter and a file extension are "Vorsicht", the rest is safe.</summary>
    public static Risk RiskOf(RegistryIssueType type) =>
        type is RegistryIssueType.MissingSharedDll or RegistryIssueType.UnusedFileExtension ? Risk.Caution : Risk.Safe;

    /// <summary>
    /// Finds every problem of the machine (reads only), sorted by kind and name. <paramref name="progress"/> tells the kind being read. Throws a
    /// <see cref="BusinessException"/> on a Mac.
    /// </summary>
    public static IReadOnlyList<RegistryIssue> Scan(IProgress<RegistryIssueType>? progress = null, CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        using var drives = ProgramPaths.RememberDrives();
        var issues = new List<RegistryIssue>();
        foreach (var type in Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(type);
            issues.AddRange(Find(type, cancellationToken).OrderBy(issue => issue.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(issue => issue.Location, StringComparer.OrdinalIgnoreCase));
        }

        return issues;
    }

    /// <summary>The problems of one kind (reads only).</summary>
    public static IReadOnlyList<RegistryIssue> Scan(RegistryIssueType type, CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        using var drives = ProgramPaths.RememberDrives();
        return [.. Find(type, cancellationToken)];
    }

    /// <summary>
    /// The problem as it is now, read again at its place (the person may have reinstalled the program since the scan): null when it is no problem
    /// any more or does not lie where problems of its kind lie. The fix trusts only this, never what the page hands in.
    /// </summary>
    public static RegistryIssue? Recheck(RegistryIssue issue)
    {
        if (!Machine.IsWindows)
        {
            return null;
        }

        return Safely(() => issue.Type switch
        {
            RegistryIssueType.MissingSharedDll when IsOneOf(issue.Key, SharedDllKeys) => SharedDll(issue.Key, Machine.Registry.GetValue(issue.Key, issue.ValueName)),
            RegistryIssueType.InvalidAppPath when IsChildOf(issue.Key, AppPathKeys) => AppPath(issue.Key),
            RegistryIssueType.ObsoleteUninstallEntry when IsChildOf(issue.Key, UninstallKeys) => UninstallEntry(issue.Key),
            RegistryIssueType.InvalidStartupEntry when IsOneOf(issue.Key, RunKeys) => StartupEntry(issue.Key, Machine.Registry.GetValue(issue.Key, issue.ValueName)),
            RegistryIssueType.MuiCacheEntry when RegistryPath.AreEqual(issue.Key, MuiCacheKey) => MuiCacheEntry(Machine.Registry.GetValue(issue.Key, issue.ValueName)),
            RegistryIssueType.UnusedFileExtension when IsChildOf(issue.Key, [UserClasses]) => FileExtension(issue.Key),
            RegistryIssueType.BrokenShortcut => RecheckShortcut(issue),
            _ => null,
        });
    }

    private static void EnsureWindows()
    {
        if (!Machine.IsWindows)
        {
            throw new BusinessException(T("Die Registry gibt es nur unter Windows.", "The Registry exists only on Windows."));
        }
    }

    private static IEnumerable<RegistryIssue> Find(RegistryIssueType type, CancellationToken cancellationToken)
    {
        var registry = Machine.Registry;
        IEnumerable<Func<RegistryIssue?>> candidates = type switch
        {
            RegistryIssueType.MissingSharedDll => SharedDllKeys.SelectMany(key => Safely(() => registry.Values(key)) ?? [], (key, value) => (Func<RegistryIssue?>)(() => SharedDll(key, value))),
            RegistryIssueType.InvalidAppPath => SubKeysOf(AppPathKeys).Select(key => (Func<RegistryIssue?>)(() => AppPath(key))),
            RegistryIssueType.ObsoleteUninstallEntry => SubKeysOf(UninstallKeys).Select(key => (Func<RegistryIssue?>)(() => UninstallEntry(key))),
            RegistryIssueType.InvalidStartupEntry => RunKeys.SelectMany(key => Safely(() => registry.Values(key)) ?? [], (key, value) => (Func<RegistryIssue?>)(() => StartupEntry(key, value))),
            RegistryIssueType.MuiCacheEntry => (Safely(() => registry.Values(MuiCacheKey)) ?? []).Select(value => (Func<RegistryIssue?>)(() => MuiCacheEntry(value))),
            RegistryIssueType.UnusedFileExtension => (Safely(() => registry.SubKeyNames(UserClasses)) ?? [])
                .Where(name => name.Length > 1 && name[0] == '.')
                .Select(name => (Func<RegistryIssue?>)(() => FileExtension(RegistryPath.Combine(UserClasses, name)))),
            _ => ShortcutRoots().SelectMany(root => ShortcutFiles(root.Folder, root.Recursive, cancellationToken),
                (root, entry) => (Func<RegistryIssue?>)(() => Shortcut(entry, root.Folder, root.RequiresAdmin))),
        };

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Safely(candidate) is { } issue)
            {
                yield return issue;
            }
        }
    }

    // ---- The kinds ------------------------------------------------------------------------------------------------

    /// <summary>A value of SharedDLLs: its name is the DLL, its data the number of programs that use it.</summary>
    private static RegistryIssue? SharedDll(string key, RegistryValue? value)
    {
        if (value is null || value.Name.Length == 0 || ProgramPaths.StateOf(value.Name) != TargetState.Missing)
        {
            return null;
        }

        var path = ProgramPaths.Expand(value.Name) ?? value.Name;
        return new RegistryIssue
        {
            Type = RegistryIssueType.MissingSharedDll,
            Fix = RegistryFix.RemoveValue,
            Key = RegistryPath.Normalize(key),
            ValueName = value.Name,
            Target = path,
            Name = MachinePath.GetFileName(path),
            Reason = T("Die DLL gibt es nicht mehr – ihr Zähler ist verwaist.", "The DLL no longer exists – its counter is orphaned."),
            Risk = RiskOf(RegistryIssueType.MissingSharedDll),
            RequiresAdmin = NeedsAdmin(key),
            Bytes = value.ByteSize,
        };
    }

    /// <summary>A key of App Paths ("firefox.exe"): its default value is the program Windows starts for that name.</summary>
    private static RegistryIssue? AppPath(string key)
    {
        var command = Machine.Registry.GetValue(key, "")?.Text;
        if (string.IsNullOrWhiteSpace(command) || ProgramPaths.StateOfCommand(command, out var program) != TargetState.Missing)
        {
            return null;
        }

        return new RegistryIssue
        {
            Type = RegistryIssueType.InvalidAppPath,
            Fix = RegistryFix.RemoveKey,
            Key = RegistryPath.Normalize(key),
            Target = program,
            Name = RegistryPath.Name(key),
            Reason = F("Zeigt ins Leere – „{0}“ gibt es nicht mehr.", "Points nowhere – “{0}” no longer exists.", MachinePath.GetFileName(program)),
            Risk = RiskOf(RegistryIssueType.InvalidAppPath),
            RequiresAdmin = NeedsAdmin(key),
            Bytes = SizeOfKey(key),
        };
    }

    /// <summary>
    /// An uninstall entry is obsolete only when its uninstaller is gone, its folder too and its install location (when it names one): an entry
    /// of Windows Installer (msiexec), a system component, an update or one without a name is never touched.
    /// </summary>
    private static RegistryIssue? UninstallEntry(string key)
    {
        var values = Machine.Registry.Values(key).ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
        string Text(string name) => values.GetValueOrDefault(name)?.Text?.Trim() ?? "";
        bool IsSet(string name) => values.GetValueOrDefault(name) is { } value && (value.Number == 1 || value.Text?.Trim() == "1");

        var name = Text("DisplayName");
        var uninstall = Text("UninstallString") is { Length: > 0 } command ? command : Text("QuietUninstallString");
        if (name.Length == 0 || uninstall.Length == 0 || IsSet("SystemComponent") || IsSet("WindowsInstaller") || Text("ParentKeyName").Length > 0
            || Text("ReleaseType").Length > 0)
        {
            return null;
        }

        if (ProgramPaths.StateOfCommand(uninstall, out var uninstaller) != TargetState.Missing
            || MachinePath.GetParent(uninstaller) is not { } uninstallerFolder || ProgramPaths.StateOf(uninstallerFolder) != TargetState.Missing)
        {
            return null;
        }

        var location = Text("InstallLocation").Trim('"');
        if (location.Length > 0 && ProgramPaths.StateOf(location) != TargetState.Missing)
        {
            return null;
        }

        var icon = Text("DisplayIcon");
        if (icon.Length > 0 && ProgramPaths.StateOfCommand(icon, out _) != TargetState.Missing)
        {
            return null;
        }

        return new RegistryIssue
        {
            Type = RegistryIssueType.ObsoleteUninstallEntry,
            Fix = RegistryFix.RemoveKey,
            Key = RegistryPath.Normalize(key),
            Target = location.Length > 0 ? MachinePath.Normalize(ProgramPaths.Expand(location) ?? location) : uninstallerFolder,
            Name = name,
            Reason = T("Nicht mehr installiert – Ordner und Deinstallationsprogramm fehlen.", "No longer installed – folder and uninstaller are missing."),
            Risk = RiskOf(RegistryIssueType.ObsoleteUninstallEntry),
            RequiresAdmin = NeedsAdmin(key),
            Bytes = SizeOfKey(key),
        };
    }

    /// <summary>A value of a Run key: the command Windows starts at sign-in.</summary>
    private static RegistryIssue? StartupEntry(string key, RegistryValue? value)
    {
        if (value is not { Kind: RegistryKind.String or RegistryKind.ExpandString } || value.Name.Length == 0 || string.IsNullOrWhiteSpace(value.Text)
            || ProgramPaths.StateOfCommand(value.Text, out var program) != TargetState.Missing)
        {
            return null;
        }

        return new RegistryIssue
        {
            Type = RegistryIssueType.InvalidStartupEntry,
            Fix = RegistryFix.RemoveValue,
            Key = RegistryPath.Normalize(key),
            ValueName = value.Name,
            Target = program,
            Name = value.Name,
            Reason = F("Startet „{0}“ – das gibt es nicht mehr.", "Starts “{0}” – which no longer exists.", MachinePath.GetFileName(program)),
            Risk = RiskOf(RegistryIssueType.InvalidStartupEntry),
            RequiresAdmin = NeedsAdmin(key),
            Bytes = value.ByteSize,
        };
    }

    /// <summary>A value of the MUI cache: "C:\…\app.exe.FriendlyAppName" (the name the shell shows for a program). Resources ("@…") stay.</summary>
    private static RegistryIssue? MuiCacheEntry(RegistryValue? value)
    {
        if (value is null || value.Name.StartsWith('@') || MuiSuffixes.FirstOrDefault(suffix => value.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) is not { } suffix)
        {
            return null;
        }

        var path = value.Name[..^suffix.Length];
        if (ProgramPaths.StateOf(path) != TargetState.Missing)
        {
            return null;
        }

        var expanded = ProgramPaths.Expand(path) ?? path;
        var isName = suffix.Equals(MuiSuffixes[0], StringComparison.OrdinalIgnoreCase);
        return new RegistryIssue
        {
            Type = RegistryIssueType.MuiCacheEntry,
            Fix = RegistryFix.RemoveValue,
            Key = MuiCacheKey,
            ValueName = value.Name,
            Target = expanded,
            Name = isName && value.Text is { Length: > 0 } friendly ? friendly : MachinePath.GetFileName(expanded),
            Reason = isName
                ? T("Name eines Programms, das es nicht mehr gibt.", "Name of a program that no longer exists.")
                : T("Hersteller eines Programms, das es nicht mehr gibt.", "Vendor of a program that no longer exists."),
            Risk = RiskOf(RegistryIssueType.MuiCacheEntry),
            RequiresAdmin = false,
            Bytes = value.ByteSize,
        };
    }

    /// <summary>
    /// An extension of the user (HKCU\Software\Classes\.ext) is unused only when nothing but an empty default value or one naming a program
    /// that is gone is in it (OpenWithProgids naming only such programs aside): the machine's own registration, a program the person chose
    /// (UserChoice), a content type, a perceived type, a verb, a ShellNew or any other key keep it.
    /// </summary>
    private static RegistryIssue? FileExtension(string key)
    {
        var registry = Machine.Registry;
        var extension = RegistryPath.Name(key);
        if (!registry.KeyExists(key) || registry.KeyExists(RegistryPath.Combine(MachineClasses, extension)) || WasOpenedWithAProgram(extension))
        {
            return null;
        }

        var handler = "";
        foreach (var value in registry.Values(key))
        {
            if (value.Name.Length > 0)
            {
                return null;
            }

            handler = value.Text?.Trim() ?? "";
        }

        foreach (var sub in registry.SubKeyNames(key))
        {
            if (!sub.Equals("OpenWithProgids", StringComparison.OrdinalIgnoreCase)
                || registry.SubKeyNames(RegistryPath.Combine(key, sub)).Count > 0
                || registry.Values(RegistryPath.Combine(key, sub)).Any(value => value.Name.Length == 0 || ProgIdExists(value.Name)))
            {
                return null;
            }
        }

        if (handler.Length > 0 && ProgIdExists(handler))
        {
            return null;
        }

        return new RegistryIssue
        {
            Type = RegistryIssueType.UnusedFileExtension,
            Fix = RegistryFix.RemoveKey,
            Key = RegistryPath.Normalize(key),
            Target = handler,
            Name = extension,
            Reason = handler.Length > 0
                ? F("Kein Programm öffnet sie – „{0}“ gibt es nicht mehr.", "No program opens it – “{0}” no longer exists.", handler)
                : T("Kein Programm öffnet diese Dateiendung.", "No program opens this file extension."),
            Risk = RiskOf(RegistryIssueType.UnusedFileExtension),
            RequiresAdmin = false,
            Bytes = SizeOfKey(key),
        };
    }

    /// <summary>
    /// Explorer remembers a program for the extension: the person chose one (UserChoice) or opened such a file with one ("Öffnen mit":
    /// OpenWithList, OpenWithProgids of FileExts).
    /// </summary>
    private static bool WasOpenedWithAProgram(string extension)
    {
        var registry = Machine.Registry;
        var fileExts = RegistryPath.Combine(FileExtsKey, extension);
        return registry.KeyExists(RegistryPath.Combine(fileExts, "UserChoice"))
               || registry.Values(RegistryPath.Combine(fileExts, "OpenWithList")).Any(value => !value.Name.Equals("MRUList", StringComparison.OrdinalIgnoreCase) && value.Name.Length > 0)
               || registry.Values(RegistryPath.Combine(fileExts, "OpenWithProgids")).Any(value => value.Name.Length > 0);
    }

    /// <summary>A shortcut (.lnk) whose target is certainly gone; one whose target cannot be read is never broken.</summary>
    private static RegistryIssue? Shortcut(FileEntry entry, string root, bool requiresAdmin)
    {
        if (!entry.IsFile || !entry.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || ShortcutTargets.TargetOf(entry.Path) is not { Length: > 0 } target
            || ProgramPaths.StateOf(target) != TargetState.Missing)
        {
            return null;
        }

        var expanded = MachinePath.Normalize(ProgramPaths.Expand(target) ?? target);
        return new RegistryIssue
        {
            Type = RegistryIssueType.BrokenShortcut,
            Fix = RegistryFix.RemoveFile,
            Path = entry.Path,
            Root = root,
            Target = expanded,
            Name = MachinePath.GetNameWithoutExtension(entry.Path),
            Reason = F("Das Ziel „{0}“ gibt es nicht mehr.", "The target “{0}” no longer exists.", MachinePath.GetFileName(expanded)),
            Risk = RiskOf(RegistryIssueType.BrokenShortcut),
            RequiresAdmin = requiresAdmin,
            Bytes = entry.Length,
        };
    }

    private static RegistryIssue? RecheckShortcut(RegistryIssue issue)
    {
        var root = ShortcutRoots().FirstOrDefault(candidate => MachinePath.AreEqual(candidate.Folder, issue.Root));
        if (root.Folder is null || !(root.Recursive ? MachinePath.IsInside(issue.Path, root.Folder) : MachinePath.AreEqual(MachinePath.GetParent(issue.Path) ?? "", root.Folder))
            || Machine.Files.Info(issue.Path) is not { } entry)
        {
            return null;
        }

        return Shortcut(entry, root.Folder, root.RequiresAdmin);
    }

    // ---- Plumbing -------------------------------------------------------------------------------------------------

    /// <summary>Where shortcuts are looked for: the Start menu of the user and of all users (administrator rights), the desktop (only its top).</summary>
    private static IEnumerable<(string Folder, bool Recursive, bool RequiresAdmin)> ShortcutRoots()
    {
        var paths = Machine.Paths;
        foreach (var (folder, recursive, admin) in new[] { (KnownFolder.StartMenu, true, false), (KnownFolder.CommonStartMenu, true, true), (KnownFolder.Desktop, false, false) })
        {
            if (paths[folder] is { } path)
            {
                yield return (path, recursive, admin);
            }
        }
    }

    private static IEnumerable<FileEntry> ShortcutFiles(string folder, bool recursive, CancellationToken cancellationToken) =>
        Machine.Files.Enumerate(folder, recursive, onError: (_, _) => { }, cancellationToken)
            .Where(entry => entry.IsFile && entry.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> SubKeysOf(IEnumerable<string> keys) =>
        keys.SelectMany(key => (Safely(() => Machine.Registry.SubKeyNames(key)) ?? []).Select(name => RegistryPath.Combine(key, name)));

    private static bool NeedsAdmin(string key) => RegistryPath.Hive(key) == "HKLM";

    private static long SizeOfKey(string key) => Machine.Registry.Values(key).Sum(value => value.ByteSize) + RegistryPath.Normalize(key).Length * 2L;

    private static bool ProgIdExists(string progId) =>
        progId.Contains('\\') || Machine.Registry.KeyExists(RegistryPath.Combine(UserClasses, progId)) || Machine.Registry.KeyExists(RegistryPath.Combine(MachineClasses, progId));

    private static bool IsOneOf(string key, IEnumerable<string> keys) => TryNormalize(key) is { } normalized && keys.Any(candidate => RegistryPath.AreEqual(candidate, normalized));

    private static bool IsChildOf(string key, IEnumerable<string> parents) =>
        TryNormalize(key) is { } normalized && RegistryPath.Parent(normalized) is { } parent && parents.Any(candidate => RegistryPath.AreEqual(candidate, parent));

    private static string? TryNormalize(string key)
    {
        try
        {
            return RegistryPath.Normalize(key);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A part of the registry or a file that cannot be read is no problem (careful by rule).</summary>
    private static T? Safely<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException
                                              or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
