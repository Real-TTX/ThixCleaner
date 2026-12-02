namespace ThixCleaner.Core.Models;

/// <summary>
/// An installed program (<see cref="Business.ProgramService"/>): on Windows an uninstall entry (HKLM / HKCU, also WOW6432Node) with its uninstall
/// command; on macOS an app bundle in /Applications or ~/Applications with the facts of its Info.plist. Plain data: the service reads and removes.
/// </summary>
public sealed record InstalledProgram
{
    /// <summary>What identifies the program over a refresh: the registry key of its entry (Windows) or the path of its bundle (macOS).</summary>
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Publisher { get; init; } = "";

    public string Version { get; init; } = "";

    public DateTimeOffset? InstallDate { get; init; }

    /// <summary>The size (Windows: EstimatedSize of the entry; macOS: the bundle), null when unknown.</summary>
    public long? SizeBytes { get; init; }

    public InstallScope Scope { get; init; }

    // ---- Windows ----

    /// <summary>The uninstall entry ("HKLM\SOFTWARE\…\Uninstall\Steam").</summary>
    public string RegistryKey { get; init; } = "";

    /// <summary>The entry is in the 32-bit view (WOW6432Node).</summary>
    public bool Is32Bit { get; init; }

    public string UninstallCommand { get; init; } = "";

    public string QuietUninstallCommand { get; init; } = "";

    public string InstallLocation { get; init; } = "";

    /// <summary>Whether the program folder exists (null: the entry names none).</summary>
    public bool? InstallLocationExists { get; init; }

    /// <summary>Whether the uninstaller of the vendor exists (null: a program without a full path such as MsiExec.exe).</summary>
    public bool? UninstallerExists { get; init; }

    /// <summary>The program is gone, its entry is left behind: neither its folder nor its uninstaller exists ("Eintrag entfernen").</summary>
    public bool IsOrphaned { get; init; }

    // ---- macOS ----

    public string BundleId { get; init; } = "";

    public string BundlePath { get; init; } = "";

    /// <summary>The name of the running program (CFBundleExecutable).</summary>
    public string Executable { get; init; } = "";

    // ---- both ----

    /// <summary>The program cannot be removed here (part of macOS, ThixCleaner itself, the vendor forbids it).</summary>
    public bool IsProtected { get; init; }

    public string ProtectedReason { get; init; } = "";

    /// <summary>"Deinstallieren" is possible (not protected, an uninstaller or a bundle exists).</summary>
    public bool CanUninstall { get; init; }

    /// <summary>"Eintrag entfernen" is possible (Windows, an orphaned entry).</summary>
    public bool CanRemoveEntry { get; init; }
}

/// <summary>A leftover of a macOS app in ~/Library, named after its bundle id (support data, caches, preferences …), removed with the app.</summary>
public sealed record ProgramLeftover(string Path, string Root, bool IsFolder, long Bytes)
{
    public string Name => Machines.MachinePath.GetFileName(Path);
}
