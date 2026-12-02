using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The definitions of the catalog. A STARTER set of the foundation (user temp, recycle bin, the caches of Edge and Chrome; on macOS user caches,
/// logs, Trash, the Safari cache) – the feature "Reinigung" completes it after docs/DESIGN.md › Cleaner catalog (Windows admin cleaners,
/// thumbnails, error reports, crash dumps, shader cache, recent documents, DNS, clipboard, the Chromium family and Firefox with cookies and history,
/// applications, developer, Thix apps). Ids are the same on both systems when the cleaner exists on both (a synced profile selects it everywhere).
/// </summary>
public static partial class CleanerCatalog
{
    private static readonly TimeSpan OneDay = TimeSpan.FromHours(24);

    private static void AddStarterDefinitions(List<CleanerDefinition> definitions)
    {
        definitions.AddRange(WindowsSystem());
        definitions.AddRange(MacSystem());
        definitions.AddRange(BrowserCaches());
    }

    private static IEnumerable<CleanerDefinition> WindowsSystem() =>
    [
        new()
        {
            Id = "win.system.temp",
            Category = Category.System,
            Group = "Windows",
            Name = "Temporäre Dateien",
            Description = "Dateien im Temp-Ordner des Benutzers, die älter als 24 Stunden sind. Programme legen sie bei Bedarf neu an.",
            Platform = OsPlatform.Windows,
            SelectedByDefault = true,
            Recreatable = true,
            Rules = [FileRule.Below(KnownFolder.UserTemp, minAge: OneDay, removeEmptyFolders: true)],
        },
        new()
        {
            Id = "win.system.recyclebin",
            Category = Category.System,
            Group = "Windows",
            Name = "Papierkorb",
            Description = "Was im Papierkorb liegt. Es kommt mit seinem ursprünglichen Ort in die Sicherung und lässt sich zurücklegen.",
            Platform = OsPlatform.Windows,
            SelectedByDefault = true,
            Action = CleanerAction.RecycleBin,
            Rules = [FileRule.Below(KnownFolder.RecycleBin, "*", removeEmptyFolders: true)],
        },
    ];

    private static IEnumerable<CleanerDefinition> MacSystem() =>
    [
        new()
        {
            Id = "mac.system.caches",
            Category = Category.System,
            Group = "macOS",
            Name = "Benutzer-Caches",
            Description = "Zwischenspeicher der Apps in ~/Library/Caches. Die Apps legen sie bei Bedarf neu an.",
            Platform = OsPlatform.MacOS,
            SelectedByDefault = true,
            Recreatable = true,
            Rules = [FileRule.Below(KnownFolder.LibraryCaches)],
        },
        new()
        {
            Id = "mac.system.logs",
            Category = Category.System,
            Group = "macOS",
            Name = "Protokolle",
            Description = "Protokolldateien der Apps in ~/Library/Logs, die älter als 7 Tage sind.",
            Platform = OsPlatform.MacOS,
            SelectedByDefault = true,
            Rules = [FileRule.Below(KnownFolder.LibraryLogs, minAge: TimeSpan.FromDays(7), removeEmptyFolders: true)],
        },
        new()
        {
            Id = "mac.system.trash",
            Category = Category.System,
            Group = "macOS",
            Name = "Papierkorb",
            Description = "Was im Papierkorb liegt. Es kommt in die Sicherung und lässt sich zurücklegen.",
            Platform = OsPlatform.MacOS,
            SelectedByDefault = true,
            Action = CleanerAction.RecycleBin,
            Rules = [FileRule.Below(KnownFolder.Trash, removeEmptyFolders: true)],
        },
    ];

    private static IEnumerable<CleanerDefinition> BrowserCaches() =>
    [
        new()
        {
            Id = "browser.edge.cache",
            Category = Category.Browser,
            Group = "Microsoft Edge",
            Name = "Cache",
            Description = "Zwischengespeicherte Seiten, Skripte und Bilder aller Profile. Wird beim Surfen neu angelegt; Dateien in Verwendung bleiben.",
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                .. ChromiumCache(KnownFolder.LocalAppData, "Microsoft/Edge/User Data", OsPlatform.Windows),
                FileRule.Below(KnownFolder.LibraryCaches, "Microsoft Edge/*/Cache", platform: OsPlatform.MacOS),
                FileRule.Below(KnownFolder.ApplicationSupport, "Microsoft Edge/*/Code Cache", platform: OsPlatform.MacOS),
                FileRule.Below(KnownFolder.ApplicationSupport, "Microsoft Edge/*/GPUCache", platform: OsPlatform.MacOS),
            ],
        },
        new()
        {
            Id = "browser.chrome.cache",
            Category = Category.Browser,
            Group = "Google Chrome",
            Name = "Cache",
            Description = "Zwischengespeicherte Seiten, Skripte und Bilder aller Profile. Wird beim Surfen neu angelegt; Dateien in Verwendung bleiben.",
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                .. ChromiumCache(KnownFolder.LocalAppData, "Google/Chrome/User Data", OsPlatform.Windows),
                FileRule.Below(KnownFolder.LibraryCaches, "Google/Chrome/*/Cache", platform: OsPlatform.MacOS),
                FileRule.Below(KnownFolder.ApplicationSupport, "Google/Chrome/*/Code Cache", platform: OsPlatform.MacOS),
                FileRule.Below(KnownFolder.ApplicationSupport, "Google/Chrome/*/GPUCache", platform: OsPlatform.MacOS),
            ],
        },
        new()
        {
            Id = "browser.safari.cache",
            Category = Category.Browser,
            Group = "Safari",
            Name = "Cache",
            Description = "Zwischengespeicherte Seiten und Bilder von Safari. Wird beim Surfen neu angelegt.",
            Platform = OsPlatform.MacOS,
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                FileRule.Below(KnownFolder.LibraryCaches, "com.apple.Safari"),
                FileRule.Below(KnownFolder.Containers, "com.apple.Safari/Data/Library/Caches"),
            ],
        },
    ];

    /// <summary>The cache folders of a Chromium browser below its "User Data" (every profile: "*").</summary>
    private static IEnumerable<FileRule> ChromiumCache(KnownFolder root, string userData, OsPlatform platform) =>
        new[] { "Cache", "Code Cache", "GPUCache", "Service Worker/CacheStorage" }
            .Select(folder => FileRule.Below(root, $"{userData}/*/{folder}", platform: platform));
}
