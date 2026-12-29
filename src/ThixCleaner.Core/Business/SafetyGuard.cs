using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>The exclusions a removal honours: the global ones (<see cref="ExclusionService"/>) and the patterns of the profile.</summary>
public sealed record RemovalRules(IReadOnlyList<ExclusionRule> Exclusions, IReadOnlyList<string> ExcludePatterns)
{
    public static RemovalRules None { get; } = new([], []);

    /// <summary>The global exclusions of now and the given patterns of a profile.</summary>
    public static RemovalRules Current(IReadOnlyList<string>? profilePatterns = null) => new(ExclusionService.List(), profilePatterns ?? []);
}

/// <summary>
/// The safety rules of every removal and every registry change (docs/DESIGN.md › Safety). <see cref="RunSession"/> asks before each one,
/// whatever the UI did; a refusal becomes a skipped item with the German reason.
///  - Only paths strictly inside the root of the rule that found them, or of a folder the person chose.
///  - Never: drives, the known folders themselves (profile, Documents, Desktop, Downloads, ProgramData, Library, Applications, …), a user's
///    profile folder, anything in Program Files, System32 / SysWOW64 / WinSxS and the rest of the Windows folder except its temporary and
///    log places (Temp, SoftwareDistribution, Minidump, Logs, LiveKernelReports, the delivery optimization cache, MEMORY.DMP),
///    /System, /usr, /bin, /sbin, /etc, /private and /var (except their temporary folders), ThixCleaner's own data and backups, and the data of the
///    other Thix apps (only their logs/ and updates/ may go).
///  - Never through a link: a path behind a junction or symbolic link (between the root and it, the root included) is refused; a link itself is
///    removed as a link.
///  - The exclusions (global and of the profile).
/// </summary>
public static class SafetyGuard
{
    /// <summary>The places of the Windows folder a cleaner may touch (everything else of it is the system).</summary>
    private static readonly string[] WindowsCleanable =
    [
        "Temp", "SoftwareDistribution", "Minidump", "Logs", "LiveKernelReports", "MEMORY.DMP",
        @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization",
    ];

    private static readonly string[] UnixSystem = ["/System", "/usr", "/bin", "/sbin", "/etc", "/private", "/var", "/dev", "/cores", "/opt"];

    private static readonly string[] UnixTemporary = ["/private/tmp", "/private/var/folders", "/private/var/tmp", "/var/folders", "/var/tmp", "/tmp"];

    /// <summary>What belongs to the system on Linux besides <see cref="UnixSystem"/>.</summary>
    private static readonly string[] LinuxSystem = ["/boot", "/lib", "/lib32", "/lib64", "/proc", "/sys", "/run", "/root", "/srv", "/snap", "/nix", "/ostree", "/sysroot", "/lost+found"];

    /// <summary>Drives that were plugged in, and the home folders of the systems that keep them in /var (Fedora Silverblue).</summary>
    private static readonly string[] LinuxOpen = ["/run/media", "/var/home"];

    /// <summary>Keys whose whole tree is never changed.</summary>
    private static readonly string[] ProtectedRegistryTrees =
    [
        @"HKLM\SYSTEM", @"HKLM\SAM", @"HKLM\SECURITY", @"HKLM\HARDWARE", @"HKLM\BCD00000000", @"HKLM\SOFTWARE\Policies", @"HKCU\Software\Policies",
        @"HKLM\SOFTWARE\WOW6432Node\Policies",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Policies",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Policies",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Winlogon",
        @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon",
    ];

    /// <summary>Keys that are never deleted themselves (their values and sub keys may be).</summary>
    private static readonly string[] ProtectedRegistryKeys =
    [
        @"HKCU\Software\Microsoft", @"HKLM\SOFTWARE\Microsoft", @"HKLM\SOFTWARE\WOW6432Node", @"HKLM\SOFTWARE\WOW6432Node\Microsoft",
        @"HKCU\Software\Classes", @"HKLM\SOFTWARE\Classes", @"HKCU\Software\Microsoft\Windows", @"HKLM\SOFTWARE\Microsoft\Windows",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs",
        @"HKCU\Software\Classes\CLSID", @"HKLM\SOFTWARE\Classes\CLSID", @"HKCU\Software\Classes\Interface", @"HKLM\SOFTWARE\Classes\Interface",
        @"HKCU\Software\Classes\TypeLib", @"HKLM\SOFTWARE\Classes\TypeLib",
    ];

    /// <summary>Null when the path may be removed (it was found below <paramref name="root"/>); otherwise the German reason.</summary>
    public static string? Check(string path, string root, RemovalRules? rules = null) => Check(path, root, rules, checkedFolders: null);

    /// <summary>Throws a <see cref="BusinessException"/> with the reason when the path may not be removed.</summary>
    public static void EnsureRemovable(string path, string root, RemovalRules? rules = null)
    {
        if (Check(path, root, rules) is { } reason)
        {
            throw new BusinessException(reason);
        }
    }

    /// <summary>
    /// Null when the place itself is never refused (no drive, known folder, system or protected data); otherwise the reason. The disk analyzer
    /// hides "Entfernen" for such a place.
    /// </summary>
    public static string? ProtectionOf(string path)
    {
        if (!MachinePath.IsRooted(path))
        {
            return T("Der Pfad ist nicht vollständig.", "The path is not complete.");
        }

        if (MachinePath.IsRoot(path))
        {
            return T("Ein Laufwerk wird nie entfernt.", "A drive is never removed.");
        }

        if (ProtectedTreeOf(path) is { } tree)
        {
            return tree;
        }

        var paths = Machine.Paths;
        foreach (var (folder, location) in paths.Fixed)
        {
            if (folder != KnownFolder.ThixCleanerData && MachinePath.AreEqual(path, location))
            {
                return F("„{0}“ ist ein Ordner des Systems und wird nie entfernt.", "“{0}” is a folder of the system and is never removed.", MachinePath.GetFileName(location));
            }
        }

        // a profile of any user ("C:\Users\Bob", "/Users/bob") and the folders above the known ones (AppData, Library)
        if (paths[KnownFolder.Users] is { } users && MachinePath.GetParent(path) is { } parent && MachinePath.AreEqual(parent, users))
        {
            return T("Der Ordner eines Benutzers wird nie entfernt.", "A user’s folder is never removed.");
        }

        if (paths[KnownFolder.UserProfile] is { } profile && MachinePath.AreEqual(path, MachinePath.Combine(profile, "AppData")))
        {
            return T("„AppData“ ist ein Ordner des Systems und wird nie entfernt.", "“AppData” is a folder of the system and is never removed.");
        }

        return null;
    }

    /// <summary>
    /// A folder the person chooses to search (an own folder of a profile, the disk analyzer, the duplicates): null when it may be searched and
    /// what is found in it removed; the reason when it lies in a protected tree (a drive or the home folder may be chosen).
    /// </summary>
    public static string? CheckChosenFolder(string folder)
    {
        if (!MachinePath.IsRooted(folder))
        {
            return T("Bitte einen vollständigen Ordnerpfad angeben.", "Please enter a complete folder path.");
        }

        if (OtherSpellingOf(folder) is { } spelling)
        {
            return spelling;
        }

        return MachinePath.HasRelativeSegments(folder) ? T("Der Pfad darf kein „.“ oder „..“ enthalten.", "The path must not contain “.” or “..”.") : ProtectedTreeOf(folder, asRoot: true);
    }

    /// <summary>
    /// A folder the person typed or picked: <see cref="CheckChosenFolder"/>, and its real place (links, subst drives, 8.3 names and
    /// "/Volumes/Macintosh HD" resolved) must not lie in a protected tree either – the rules compare text, the system follows links.
    /// </summary>
    public static string? CheckChosenRoot(string folder)
    {
        if (CheckChosenFolder(folder) is { } refusal)
        {
            return refusal;
        }

        var real = Machine.Files.FinalPath(MachinePath.Normalize(folder));
        if (real is null || MachinePath.AreEqual(real, folder))
        {
            return null;
        }

        if (OtherSpellingOf(real) is { } spelling)
        {
            return spelling;
        }

        var reason = ProtectedTreeOf(real, asRoot: true);
        return reason is null ? null : F("{0} (der Ordner führt über eine Verknüpfung nach „{1}“)", "{0} (the folder leads through a link to “{1}”)", reason, real);
    }

    /// <summary>
    /// A path in another spelling of this computer's places that the text rules would not recognise: a device path ("\\?\C:\…", "\\.\…") or an
    /// administrative share of this computer ("\\localhost\C$\…"). Such a path is never searched nor removed.
    /// </summary>
    private static string? OtherSpellingOf(string path)
    {
        var text = path.Trim().Replace('/', '\\');
        if (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return T("Gerätepfade (\\\\?\\ …) werden nicht verwendet – bitte den Ordner mit Laufwerksbuchstaben angeben.",
                "Device paths (\\\\?\\ …) are not used – please enter the folder with its drive letter.");
        }

        if (!text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = text[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var server = parts.Length > 0 ? parts[0] : "";
        var share = parts.Length > 1 ? parts[1] : "";
        var thisComputer = server.Equals("localhost", StringComparison.OrdinalIgnoreCase) || server is "127.0.0.1" or "[::1]" or "::1"
                           || server.Equals(Machine.ComputerName, StringComparison.OrdinalIgnoreCase)
                           || server.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) && Machine.IsThisComputer;
        return thisComputer
            ? T("Freigaben dieses Computers (\\\\localhost\\C$ …) werden nicht verwendet – bitte den Ordner mit Laufwerksbuchstaben angeben.",
                "Shares of this computer (\\\\localhost\\C$ …) are not used – please enter the folder with its drive letter.")
            : null;
    }

    /// <summary>Null when the key may be deleted; otherwise the reason.</summary>
    public static string? CheckRegistryKey(string key)
    {
        string normalized;
        try
        {
            normalized = RegistryPath.Normalize(key);
        }
        catch (ArgumentException)
        {
            return T("Das ist kein Registry-Schlüssel.", "That is not a registry key.");
        }

        if (RegistryTreeOf(normalized) is { } tree)
        {
            return tree;
        }

        if (RegistryPath.Depth(normalized) < 4 || ProtectedRegistryKeys.Any(protectedKey => RegistryPath.AreEqual(normalized, protectedKey)))
        {
            return T("Dieser Schlüssel gehört zum System und wird nie gelöscht.", "This key belongs to the system and is never deleted.");
        }

        return null;
    }

    /// <summary>Null when the value may be deleted or changed; otherwise the reason.</summary>
    public static string? CheckRegistryValue(string key, string valueName)
    {
        string normalized;
        try
        {
            normalized = RegistryPath.Normalize(key);
        }
        catch (ArgumentException)
        {
            return T("Das ist kein Registry-Schlüssel.", "That is not a registry key.");
        }

        if (RegistryTreeOf(normalized) is { } tree)
        {
            return tree;
        }

        return RegistryPath.Depth(normalized) < 3 ? T("Werte direkt unter einem Hauptschlüssel werden nie geändert.", "Values directly below a root key are never changed.") : null;
    }

    /// <summary>The check of <see cref="RunSession"/>: <paramref name="checkedFolders"/> remembers the folders already found to be no link.</summary>
    internal static string? Check(string path, string root, RemovalRules? rules, HashSet<string>? checkedFolders)
    {
        if (!MachinePath.IsRooted(path) || !MachinePath.IsRooted(root))
        {
            return T("Der Pfad ist nicht vollständig.", "The path is not complete.");
        }

        if (MachinePath.HasRelativeSegments(path) || MachinePath.HasRelativeSegments(root))
        {
            return T("Der Pfad enthält „.“ oder „..“ und wird nicht entfernt.", "The path contains “.” or “..” and is not removed.");
        }

        if ((OtherSpellingOf(path) ?? OtherSpellingOf(root)) is { } spelling)
        {
            return spelling;
        }

        if (!MachinePath.IsInside(path, root))
        {
            return F("Liegt nicht in „{0}“ und wird nicht entfernt.", "Not inside “{0}” and is not removed.", root);
        }

        if (ProtectionOf(path) is { } protection)
        {
            return protection;
        }

        string? link;
        try
        {
            link = LinkOnTheWay(path, root, checkedFolders);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // what cannot be looked at cannot be checked for a link: never removed
            return T("Kein Zugriff – der Weg dorthin lässt sich nicht prüfen (Administratorrechte oder „Festplattenvollzugriff“ nötig).",
                "No access – the way there cannot be checked (administrator rights or “Full Disk Access” needed).");
        }

        if (link is not null)
        {
            return F("Liegt hinter der Verknüpfung „{0}“ – Verknüpfungen werden nie verfolgt.", "Lies behind the link “{0}” – links are never followed.", link);
        }

        return ExclusionOf(path, rules) is { } exclusion ? F("Ausgenommen ({0}).", "Excluded ({0}).", exclusion) : null;
    }

    /// <summary>The exclusion that keeps the path (its text), or null.</summary>
    public static string? ExclusionOf(string path, RemovalRules? rules)
    {
        if (rules is null)
        {
            return null;
        }

        foreach (var exclusion in rules.Exclusions)
        {
            var applies = exclusion.Kind switch
            {
                ExclusionKind.Folder => MachinePath.IsRooted(exclusion.Value) && MachinePath.IsAtOrInside(path, exclusion.Value),
                ExclusionKind.File => MachinePath.IsRooted(exclusion.Value) && MachinePath.AreEqual(path, exclusion.Value),
                _ => PatternApplies(exclusion.Value, path),
            };
            if (applies)
            {
                return exclusion.Value;
            }
        }

        return rules.ExcludePatterns.FirstOrDefault(pattern => PatternApplies(pattern, path));
    }

    /// <summary>A pattern with a separator is matched against the whole path, one without against every name on the path ("node_modules", "*.kdbx").</summary>
    private static bool PatternApplies(string pattern, string path)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        if (pattern.Contains('/') || pattern.Contains('\\'))
        {
            return Wildcard.Matches(pattern.Replace('\\', '/'), MachinePath.Normalize(path).Replace('\\', '/'));
        }

        return MachinePath.Segments(path).Any(segment => Wildcard.Matches(pattern, segment));
    }

    /// <summary>The reason a path lies in a tree that is never touched, or null (<paramref name="asRoot"/>: the folder is searched, not removed).</summary>
    private static string? ProtectedTreeOf(string path, bool asRoot = false)
    {
        var paths = Machine.Paths;
        if (MachinePath.IsAtOrInside(path, paths.DataFolder) || MachinePath.IsAtOrInside(path, AppPaths.DataDirectory))
        {
            return T("Die Daten und Sicherungen von ThixCleaner werden nie entfernt.", "ThixCleaner’s data and backups are never removed.");
        }

        foreach (var folder in new[] { KnownFolder.ProgramFiles, KnownFolder.ProgramFilesX86 })
        {
            if (paths[folder] is { } programs && MachinePath.IsAtOrInside(path, programs))
            {
                return T("Programmordner werden nie verändert (Programme entfernt ihr eigenes Deinstallationsprogramm).",
                "Program folders are never changed (programs are removed by their own uninstaller).");
            }
        }

        if (paths[KnownFolder.Windows] is { } windows && MachinePath.IsInside(path, windows)
            && !WindowsCleanable.Any(place => MachinePath.IsAtOrInside(path, MachinePath.Combine(windows, place))))
        {
            return T("Systemordner von Windows werden nie verändert.", "System folders of Windows are never changed.");
        }

        if (Machine.IsLinux)
        {
            if (UnixSystem.Concat(LinuxSystem).Any(system => MachinePath.IsAtOrInside(path, system)) && !UnixTemporary.Concat(LinuxOpen).Any(open => MachinePath.IsInside(path, open)))
            {
                return T("Systemordner werden nie verändert.", "System folders are never changed.");
            }
        }
        else if (!MachinePath.IsWindowsStyle(path))
        {
            if (UnixSystem.Any(system => MachinePath.IsAtOrInside(path, system)) && !UnixTemporary.Any(temp => MachinePath.IsInside(path, temp)))
            {
                return T("Systemordner von macOS werden nie verändert.", "System folders of macOS are never changed.");
            }
        }

        return ThixAppDataOf(path, asRoot);
    }

    /// <summary>
    /// The data of another Thix app (its folder in AppData / Application Support): only what lies in its logs/ and updates/ may go. The two folders
    /// themselves may be the root of a cleaner's rule (<paramref name="asRoot"/>) but are never removed.
    /// </summary>
    private static string? ThixAppDataOf(string path, bool asRoot)
    {
        foreach (var known in new[] { KnownFolder.LocalAppData, KnownFolder.RoamingAppData, KnownFolder.ApplicationSupport })
        {
            if (Machine.Paths[known] is not { } parent || !MachinePath.IsInside(path, parent))
            {
                continue;
            }

            var segments = MachinePath.Relative(path, parent).Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (!segments[0].StartsWith("Thix", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (segments.Length >= (asRoot ? 2 : 3) && segments[1] is var area && (area.Equals("logs", StringComparison.OrdinalIgnoreCase) || area.Equals("updates", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            return F("Die Daten von {0} werden nie entfernt (nur alte Protokolle und Update-Reste).", "The data of {0} is never removed (only old logs and update leftovers).", segments[0]);
        }

        return null;
    }

    private static string? RegistryTreeOf(string key)
    {
        // only the two hives the features change: HKU, HKCC and HKCR are other names of other (or the same) keys and would pass every rule
        if (RegistryPath.Hive(key) is not ("HKCU" or "HKLM"))
        {
            return T("Nur HKEY_CURRENT_USER und HKEY_LOCAL_MACHINE werden verändert.", "Only HKEY_CURRENT_USER and HKEY_LOCAL_MACHINE are changed.");
        }

        return ProtectedRegistryTrees.Any(tree => RegistryPath.IsAtOrInside(key, tree))
            ? T("Dieser Teil der Registry gehört zum System und wird nie verändert.", "This part of the registry belongs to the system and is never changed.")
            : null;
    }

    /// <summary>The first link between the path and the root (the root included), or null. Folders found to be no link are remembered.</summary>
    private static string? LinkOnTheWay(string path, string root, HashSet<string>? checkedFolders)
    {
        var found = new List<string>();
        for (var folder = MachinePath.GetParent(path); folder is not null && MachinePath.IsAtOrInside(folder, root); folder = MachinePath.GetParent(folder))
        {
            if (checkedFolders?.Contains(folder) == true)
            {
                break;
            }

            if (Machine.Files.Info(folder) is { Kind: FileEntryKind.Link })
            {
                return folder;
            }

            found.Add(folder);
            if (MachinePath.AreEqual(folder, root))
            {
                break;
            }
        }

        checkedFolders?.UnionWith(found);
        return null;
    }
}
