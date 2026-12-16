using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of the pages Registry and App-Reste: the kinds of problems, the areas of ~/Library, their icons.</summary>
internal static partial class Texts
{
    /// <summary>One problem of the kind ("Ungültiger Programmpfad").</summary>
    public static string Of(RegistryIssueType type) => type switch
    {
        RegistryIssueType.MissingSharedDll => T("Fehlende gemeinsame DLL", "Missing shared DLL"),
        RegistryIssueType.InvalidAppPath => T("Ungültiger Programmpfad", "Invalid program path"),
        RegistryIssueType.ObsoleteUninstallEntry => T("Veralteter Deinstallationseintrag", "Obsolete uninstall entry"),
        RegistryIssueType.InvalidStartupEntry => T("Ungültiger Autostart-Eintrag", "Invalid startup entry"),
        RegistryIssueType.MuiCacheEntry => T("MUI-Cache eines fehlenden Programms", "MUI cache of a missing program"),
        RegistryIssueType.UnusedFileExtension => T("Ungenutzte Dateiendung", "Unused file extension"),
        _ => T("Defekte Verknüpfung", "Broken shortcut"),
    };

    /// <summary>The heading of the kind's group in the table ("Ungültige Programmpfade").</summary>
    public static string PluralOf(RegistryIssueType type) => type switch
    {
        RegistryIssueType.MissingSharedDll => T("Fehlende gemeinsame DLLs", "Missing shared DLLs"),
        RegistryIssueType.InvalidAppPath => T("Ungültige Programmpfade", "Invalid program paths"),
        RegistryIssueType.ObsoleteUninstallEntry => T("Veraltete Deinstallationseinträge", "Obsolete uninstall entries"),
        RegistryIssueType.InvalidStartupEntry => T("Ungültige Autostart-Einträge", "Invalid startup entries"),
        RegistryIssueType.MuiCacheEntry => T("MUI-Cache fehlender Programme", "MUI cache of missing programs"),
        RegistryIssueType.UnusedFileExtension => T("Ungenutzte Dateiendungen", "Unused file extensions"),
        _ => T("Defekte Verknüpfungen", "Broken shortcuts"),
    };

    /// <summary>The icon of the kind (MatDesktop's sprite).</summary>
    public static string IconOf(RegistryIssueType type) => type switch
    {
        RegistryIssueType.MissingSharedDll => "layers",
        RegistryIssueType.InvalidAppPath => "route",
        RegistryIssueType.ObsoleteUninstallEntry => "box",
        RegistryIssueType.InvalidStartupEntry => "power",
        RegistryIssueType.MuiCacheEntry => "type",
        RegistryIssueType.UnusedFileExtension => "file",
        _ => "link",
    };

    /// <summary>The folder of ~/Library as the Finder names it.</summary>
    public static string Of(LeftoverArea area) => area switch
    {
        LeftoverArea.ApplicationSupport => "Application Support",
        LeftoverArea.Caches => "Caches",
        LeftoverArea.Preferences => "Preferences",
        LeftoverArea.Containers => "Containers",
        LeftoverArea.SavedApplicationState => "Saved Application State",
        LeftoverArea.HttpStorages => "HTTPStorages",
        LeftoverArea.WebKit => "WebKit",
        LeftoverArea.Logs => "Logs",
        _ => "LaunchAgents",
    };

    /// <summary>What the folder holds, in a few words ("Einstellungen", "Zwischenspeicher" …).</summary>
    public static string ExplainOf(LeftoverArea area) => area switch
    {
        LeftoverArea.ApplicationSupport => T("Daten der App", "App data"),
        LeftoverArea.Caches => T("Zwischenspeicher", "Cache"),
        LeftoverArea.Preferences => T("Einstellungen", "Settings"),
        LeftoverArea.Containers => T("Sandbox der App", "App sandbox"),
        LeftoverArea.SavedApplicationState => T("Fensterzustand", "Window state"),
        LeftoverArea.HttpStorages => T("Cookies und Webdaten", "Cookies and web data"),
        LeftoverArea.WebKit => T("Webinhalte", "Web content"),
        LeftoverArea.Logs => T("Protokolle", "Logs"),
        _ => T("Startet bei der Anmeldung", "Starts at sign-in"),
    };

    public static string IconOf(LeftoverArea area) => area switch
    {
        LeftoverArea.ApplicationSupport => "folder",
        LeftoverArea.Caches => "database",
        LeftoverArea.Preferences => "sliders",
        LeftoverArea.Containers => "box",
        LeftoverArea.SavedApplicationState => "monitor",
        LeftoverArea.HttpStorages or LeftoverArea.WebKit => "globe",
        LeftoverArea.Logs => "file-text",
        _ => "power",
    };

    /// <summary>"1 Problem", "27 Probleme".</summary>
    public static string Problems(int count) => Count(count, T("Problem", "problem"), T("Probleme", "problems"));
}
