using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>The words of the pages Registry and App-Reste: the kinds of problems, the areas of ~/Library, their icons.</summary>
internal static partial class Texts
{
    /// <summary>One problem of the kind ("Ungültiger Programmpfad").</summary>
    public static string Of(RegistryIssueType type) => type switch
    {
        RegistryIssueType.MissingSharedDll => "Fehlende gemeinsame DLL",
        RegistryIssueType.InvalidAppPath => "Ungültiger Programmpfad",
        RegistryIssueType.ObsoleteUninstallEntry => "Veralteter Deinstallationseintrag",
        RegistryIssueType.InvalidStartupEntry => "Ungültiger Autostart-Eintrag",
        RegistryIssueType.MuiCacheEntry => "MUI-Cache eines fehlenden Programms",
        RegistryIssueType.UnusedFileExtension => "Ungenutzte Dateiendung",
        _ => "Defekte Verknüpfung",
    };

    /// <summary>The heading of the kind's group in the table ("Ungültige Programmpfade").</summary>
    public static string PluralOf(RegistryIssueType type) => type switch
    {
        RegistryIssueType.MissingSharedDll => "Fehlende gemeinsame DLLs",
        RegistryIssueType.InvalidAppPath => "Ungültige Programmpfade",
        RegistryIssueType.ObsoleteUninstallEntry => "Veraltete Deinstallationseinträge",
        RegistryIssueType.InvalidStartupEntry => "Ungültige Autostart-Einträge",
        RegistryIssueType.MuiCacheEntry => "MUI-Cache fehlender Programme",
        RegistryIssueType.UnusedFileExtension => "Ungenutzte Dateiendungen",
        _ => "Defekte Verknüpfungen",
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
        LeftoverArea.ApplicationSupport => "Daten der App",
        LeftoverArea.Caches => "Zwischenspeicher",
        LeftoverArea.Preferences => "Einstellungen",
        LeftoverArea.Containers => "Sandbox der App",
        LeftoverArea.SavedApplicationState => "Fensterzustand",
        LeftoverArea.HttpStorages => "Cookies und Webdaten",
        LeftoverArea.WebKit => "Webinhalte",
        LeftoverArea.Logs => "Protokolle",
        _ => "Startet bei der Anmeldung",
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
    public static string Problems(int count) => Count(count, "Problem", "Probleme");
}
