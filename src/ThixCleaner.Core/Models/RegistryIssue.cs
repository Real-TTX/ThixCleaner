namespace ThixCleaner.Core.Models;

/// <summary>The kinds of problems the registry scan finds (docs/DESIGN.md › Registry), in the order the page shows them.</summary>
public enum RegistryIssueType
{
    /// <summary>A counter in SharedDLLs (HKLM) of a DLL that is gone.</summary>
    MissingSharedDll,

    /// <summary>An entry of "App Paths" whose program is gone.</summary>
    InvalidAppPath,

    /// <summary>An uninstall entry whose program folder and uninstaller are gone.</summary>
    ObsoleteUninstallEntry,

    /// <summary>A "Run" value that starts a program that is gone.</summary>
    InvalidStartupEntry,

    /// <summary>A name the shell remembered for a program that is gone (MuiCache).</summary>
    MuiCacheEntry,

    /// <summary>A file extension of the user without any program to open it.</summary>
    UnusedFileExtension,

    /// <summary>A shortcut in the Start menu or on the desktop whose target is gone (a file, not a registry entry).</summary>
    BrokenShortcut,
}

/// <summary>How a problem is fixed: one registry value, a whole key, or a file (a shortcut) – always through a run with its backup.</summary>
public enum RegistryFix
{
    RemoveValue,
    RemoveKey,
    RemoveFile,
}

/// <summary>
/// One problem the registry scan found (<see cref="Business.RegistryScanService"/>): what it is, where it is, what it names, why it is a problem
/// (German), how careful one should be and whether it needs administrator rights. <see cref="Id"/> stays the same over a new scan (the page keeps
/// the selection by it).
/// </summary>
public sealed record RegistryIssue
{
    public RegistryIssueType Type { get; init; }

    public RegistryFix Fix { get; init; }

    /// <summary>The registry key (RemoveValue, RemoveKey).</summary>
    public string Key { get; init; } = "";

    /// <summary>The value (RemoveValue; "" is the default value).</summary>
    public string ValueName { get; init; } = "";

    /// <summary>RemoveFile: the shortcut.</summary>
    public string Path { get; init; } = "";

    /// <summary>RemoveFile: the known folder the shortcut was found in (the root of the removal).</summary>
    public string Root { get; init; } = "";

    /// <summary>What the entry names (the missing program, DLL, folder or target; the handler of an extension).</summary>
    public string Target { get; init; } = "";

    /// <summary>The short name shown first (the program, the extension, the shortcut).</summary>
    public string Name { get; init; } = "";

    /// <summary>Why it is a problem (German).</summary>
    public string Reason { get; init; } = "";

    public Risk Risk { get; init; }

    /// <summary>Changing it needs administrator rights (HKLM, the Start menu of all users).</summary>
    public bool RequiresAdmin { get; init; }

    /// <summary>A rough size (the data of the value or key, the length of the file) for the pre-check of the backup.</summary>
    public long Bytes { get; init; }

    /// <summary>Where it is: the file, the key or "key\value".</summary>
    public string Location => Fix switch
    {
        RegistryFix.RemoveFile => Path,
        RegistryFix.RemoveKey => Key,
        _ => $"{Key}\\{(ValueName.Length == 0 ? T("(Standard)", "(Default)") : ValueName)}",
    };

    /// <summary>Stays the same over a new scan.</summary>
    public string Id => $"{Type}|{Location}";
}
