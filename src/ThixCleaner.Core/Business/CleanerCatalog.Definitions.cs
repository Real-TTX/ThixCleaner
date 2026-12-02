using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The definitions of the catalog (docs/DESIGN.md › Cleaner catalog): Windows (user and administrator), macOS, the browsers (the Chromium family
/// Edge, Chrome, Brave, Vivaldi, Opera, Opera GX with every profile folder "Default" / "Profile *", Firefox with every profile, Safari), the
/// applications (Teams, Discord, Slack, Spotify, Zoom), the developer caches (not selected by default) and the Thix apps (their old logs and
/// update leftovers). Ids are the same on both systems when the cleaner exists on both (a synced profile selects it everywhere); a rule names
/// its system when the folders differ.
///
/// Never in here: passwords ("Login Data", logins.json, key4.db), autofill ("Web Data", formhistory.sqlite), payment data or bookmarks
/// ("Bookmarks", places.sqlite is only changed with SQL – the file stays).
/// </summary>
public static partial class CleanerCatalog
{
    private static readonly TimeSpan OneDay = TimeSpan.FromHours(24);

    /// <summary>Explorer's Quick Access (the folders the person pinned): a jump list of its own that "Zuletzt verwendete Dokumente" leaves alone.</summary>
    internal const string QuickAccessList = "f01b4d95cf55d32a.automaticDestinations-ms";

    /// <summary>The profile folders of a Chromium browser below its "User Data" ("Default", "Profile 1" …; ";" separates two patterns).</summary>
    private const string ChromiumProfiles = "Default;Profile *";

    private static readonly string[] ChromiumCacheFolders = ["Cache", "Code Cache", "GPUCache", "Service Worker/CacheStorage"];

    private static readonly string[] ChromiumSessionFiles = ["Current Session", "Current Tabs", "Last Session", "Last Tabs"];

    private static void AddStarterDefinitions(List<CleanerDefinition> definitions)
    {
        definitions.AddRange(WindowsSystem());
        definitions.AddRange(WindowsAdministrator());
        definitions.AddRange(WindowsPrivacy());
        definitions.AddRange(MacSystem());
        definitions.AddRange(MacPrivacy());
        foreach (var browser in ChromiumBrowsers)
        {
            definitions.AddRange(Chromium(browser));
        }

        definitions.AddRange(Firefox());
        definitions.AddRange(Safari());
        definitions.AddRange(Applications());
        definitions.AddRange(Developer());
        definitions.AddRange(ThixApps());
    }

    // ---- Windows --------------------------------------------------------------------------------------------------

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
        new()
        {
            Id = "win.system.thumbnails",
            Category = Category.System,
            Group = "Windows",
            Name = "Miniaturansichten-Cache",
            Description = "Die Vorschaubilder des Explorers (thumbcache_*.db). Windows legt sie neu an; Dateien in Verwendung bleiben.",
            Platform = OsPlatform.Windows,
            SelectedByDefault = true,
            Recreatable = true,
            Rules = [FileRule.Below(KnownFolder.LocalAppData, "Microsoft/Windows/Explorer", "thumbcache_*.db", recursive: false)],
        },
        new()
        {
            Id = "win.system.errorreports",
            Category = Category.System,
            Group = "Windows",
            Name = "Fehlerberichte",
            Description = "Berichte über abgestürzte Programme, die Windows für dich gesammelt hat (WER).",
            Platform = OsPlatform.Windows,
            SelectedByDefault = true,
            Rules = [FileRule.Below(KnownFolder.LocalAppData, "Microsoft/Windows/WER", removeEmptyFolders: true)],
        },
        new()
        {
            Id = "win.system.crashdumps",
            Category = Category.System,
            Group = "Windows",
            Name = "Absturzabbilder",
            Description = "Speicherabbilder abgestürzter Programme (CrashDumps, *.dmp). Sie helfen nur Entwicklern bei der Fehlersuche.",
            Platform = OsPlatform.Windows,
            SelectedByDefault = true,
            Rules = [FileRule.Below(KnownFolder.LocalAppData, "CrashDumps", "*.dmp")],
        },
        new()
        {
            Id = "win.system.shadercache",
            Category = Category.System,
            Group = "Windows",
            Name = "DirectX-Shader-Cache",
            Description = "Vorübersetzte Shader von DirectX und den Grafiktreibern. Spiele und Programme legen sie beim nächsten Start neu an.",
            Platform = OsPlatform.Windows,
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                FileRule.Below(KnownFolder.LocalAppData, "D3DSCache", removeEmptyFolders: true),
                FileRule.Below(KnownFolder.LocalAppData, "NVIDIA/DXCache"),
                FileRule.Below(KnownFolder.LocalAppData, "NVIDIA/GLCache", removeEmptyFolders: true),
                // current NVIDIA drivers keep them in LocalLow, per driver version
                FileRule.Below(KnownFolder.LocalLowAppData, "NVIDIA/PerDriverVersion/DXCache"),
                FileRule.Below(KnownFolder.LocalLowAppData, "NVIDIA/PerDriverVersion/GLCache", removeEmptyFolders: true),
                FileRule.Below(KnownFolder.LocalAppData, "AMD/DxCache"),
                FileRule.Below(KnownFolder.LocalAppData, "AMD/DxcCache"),
            ],
        },
    ];

    /// <summary>The cleaners that need administrator rights (the elevated helper run cleans them).</summary>
    private static IEnumerable<CleanerDefinition> WindowsAdministrator() =>
    [
        new()
        {
            Id = "win.system.windowstemp",
            Category = Category.System,
            Group = "Windows",
            Name = "Temporäre Dateien von Windows",
            Description = "Der Temp-Ordner von Windows (C:\\Windows\\Temp), Dateien älter als 24 Stunden. Braucht Administratorrechte.",
            Platform = OsPlatform.Windows,
            RequiresAdmin = true,
            Recreatable = true,
            Rules = [FileRule.Below(KnownFolder.WindowsTemp, minAge: OneDay, removeEmptyFolders: true)],
        },
        new()
        {
            Id = "win.system.updatecache",
            Category = Category.System,
            Group = "Windows",
            Name = "Windows-Update-Downloads",
            Description = "Heruntergeladene, schon installierte Updates (SoftwareDistribution\\Download). Windows lädt bei Bedarf neu. Braucht Administratorrechte.",
            Platform = OsPlatform.Windows,
            RequiresAdmin = true,
            Recreatable = true,
            Rules = [FileRule.Below(KnownFolder.Windows, "SoftwareDistribution/Download", removeEmptyFolders: true)],
        },
        new()
        {
            Id = "win.system.deliveryoptimization",
            Category = Category.System,
            Group = "Windows",
            Name = "Übermittlungsoptimierung",
            Description = "Der Cache, mit dem Windows Updates an andere Computer weitergibt. Braucht Administratorrechte.",
            Platform = OsPlatform.Windows,
            RequiresAdmin = true,
            Recreatable = true,
            Rules =
            [
                FileRule.Below(KnownFolder.Windows, "ServiceProfiles/NetworkService/AppData/Local/Microsoft/Windows/DeliveryOptimization/Cache",
                    removeEmptyFolders: true),
            ],
        },
        new()
        {
            Id = "win.system.wer",
            Category = Category.System,
            Group = "Windows",
            Name = "Fehlerberichte des Systems",
            Description = "Fehlerberichte aller Benutzer und des Systems (ProgramData\\Microsoft\\Windows\\WER). Braucht Administratorrechte.",
            Platform = OsPlatform.Windows,
            RequiresAdmin = true,
            Rules = [FileRule.Below(KnownFolder.ProgramData, "Microsoft/Windows/WER", removeEmptyFolders: true)],
        },
        new()
        {
            Id = "win.system.memorydumps",
            Category = Category.System,
            Group = "Windows",
            Name = "Speicherabbilder des Systems",
            Description = "Die Abbilder nach einem Bluescreen (Minidump, MEMORY.DMP) – oft mehrere Gigabyte. Braucht Administratorrechte.",
            Platform = OsPlatform.Windows,
            RequiresAdmin = true,
            Rules =
            [
                FileRule.Below(KnownFolder.Windows, "Minidump", "*.dmp"),
                FileRule.Below(KnownFolder.Windows, "", "MEMORY.DMP", recursive: false),
            ],
        },
    ];

    private static IEnumerable<CleanerDefinition> WindowsPrivacy() =>
    [
        new()
        {
            Id = "win.privacy.recent",
            Category = Category.Privacy,
            Group = "Windows",
            Name = "Zuletzt verwendete Dokumente",
            Description = "Die Liste der zuletzt geöffneten Dateien und die Sprunglisten der Taskleiste – auch die dort angehefteten Einträge. " +
                          "Der Schnellzugriff im Explorer (seine angehefteten Ordner) bleibt, die Dateien selbst bleiben.",
            Platform = OsPlatform.Windows,
            Risk = Risk.Caution,
            Rules =
            [
                FileRule.Below(KnownFolder.Recent, "", "*.lnk", recursive: false),
                // f01b4d95cf55d32a: Explorer's Quick Access with the folders the person pinned – never a "recent" list
                FileRule.Below(KnownFolder.Recent, "AutomaticDestinations", "*.automaticDestinations-ms") with { ExcludePattern = QuickAccessList },
                FileRule.Below(KnownFolder.Recent, "CustomDestinations", "*.customDestinations-ms"),
            ],
        },
        new()
        {
            Id = "win.system.dns",
            Category = Category.Privacy,
            Group = "Windows",
            Name = "DNS-Cache",
            Description = "Die Adressen der zuletzt besuchten Seiten, die Windows zwischenspeichert (ipconfig /flushdns). Nichts davon kommt in die Sicherung.",
            Platform = OsPlatform.Windows,
            Revertibility = Revertibility.None,
            Action = CleanerAction.FlushDns,
        },
        new()
        {
            Id = "win.system.clipboard",
            Category = Category.Privacy,
            Group = "Windows",
            Name = "Zwischenablage",
            Description = "Was gerade in der Zwischenablage liegt. Es lässt sich nicht zurückholen.",
            Platform = OsPlatform.Windows,
            Revertibility = Revertibility.None,
            Action = CleanerAction.ClearClipboard,
        },
    ];

    // ---- macOS ----------------------------------------------------------------------------------------------------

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
            Id = "mac.system.crashreports",
            Category = Category.System,
            Group = "macOS",
            Name = "Absturzberichte",
            Description = "Berichte über abgestürzte Apps (~/Library/Logs/DiagnosticReports).",
            Platform = OsPlatform.MacOS,
            SelectedByDefault = true,
            Rules = [FileRule.Below(KnownFolder.DiagnosticReports, removeEmptyFolders: true)],
        },
        new()
        {
            Id = "mac.system.trash",
            Category = Category.System,
            Group = "macOS",
            Name = "Papierkorb",
            Description = "Was im Papierkorb liegt. Es kommt in die Sicherung und lässt sich in den Papierkorb zurücklegen.",
            Platform = OsPlatform.MacOS,
            SelectedByDefault = true,
            Action = CleanerAction.RecycleBin,
            Rules = [FileRule.Below(KnownFolder.Trash, removeEmptyFolders: true)],
        },
        new()
        {
            Id = "mac.system.installers",
            Category = Category.System,
            Group = "macOS",
            Name = "Alte Installationsdateien",
            Description = "Disk-Images und Installationspakete (*.dmg, *.pkg) im Ordner Downloads, die älter als 30 Tage sind.",
            Platform = OsPlatform.MacOS,
            Risk = Risk.Caution,
            Rules = [FileRule.Below(KnownFolder.Downloads, "", "*.dmg;*.pkg", recursive: false, minAge: TimeSpan.FromDays(30))],
        },
    ];

    private static IEnumerable<CleanerDefinition> MacPrivacy() =>
    [
        new()
        {
            Id = "mac.privacy.recent",
            Category = Category.Privacy,
            Group = "macOS",
            Name = "Zuletzt benutzte Objekte",
            Description = "Die Listen der zuletzt benutzten Dokumente, Apps und Server im Apple-Menü und in den Apps. Die Dateien selbst bleiben, " +
                          "die Favoriten der Seitenleiste des Finders auch.",
            Platform = OsPlatform.MacOS,
            Risk = Risk.Caution,
            Rules =
            [
                // only the recent lists: FavoriteItems, FavoriteVolumes, FavoriteServers, ProjectsItems (the Finder's sidebar) and iCloudItems stay
                FileRule.Below(KnownFolder.ApplicationSupport, "com.apple.sharedfilelist", "com.apple.LSSharedFileList.Recent*.sfl*", recursive: false),
                FileRule.Below(KnownFolder.ApplicationSupport, "com.apple.sharedfilelist/com.apple.LSSharedFileList.ApplicationRecentDocuments", "*.sfl*"),
            ],
        },
        new()
        {
            Id = "mac.system.clipboard",
            Category = Category.Privacy,
            Group = "macOS",
            Name = "Zwischenablage",
            Description = "Was gerade in der Zwischenablage liegt. Es lässt sich nicht zurückholen.",
            Platform = OsPlatform.MacOS,
            Revertibility = Revertibility.None,
            Action = CleanerAction.ClearClipboard,
        },
        new()
        {
            Id = "mac.system.dns",
            Category = Category.Privacy,
            Group = "macOS",
            Name = "DNS-Cache",
            Description = "Die Adressen der zuletzt besuchten Seiten, die macOS zwischenspeichert (dscacheutil, mDNSResponder). Braucht Administratorrechte.",
            Platform = OsPlatform.MacOS,
            RequiresAdmin = true,
            Revertibility = Revertibility.None,
            Action = CleanerAction.FlushDns,
        },
    ];

    // ---- Browsers -------------------------------------------------------------------------------------------------

    /// <summary>
    /// A browser of the Chromium family: its key and name, where Windows keeps its profiles ("User Data" below LocalAppData; Opera keeps its one
    /// profile in RoamingAppData and the cache in LocalAppData), where macOS keeps them (Application Support, Caches) and its process names.
    /// </summary>
    private sealed record ChromiumBrowser(string Key, string Name, KnownFolder WindowsRoot, string WindowsData, string? WindowsCache, string MacData,
        string MacCaches, bool SingleProfile, string[] Processes);

    private static readonly ChromiumBrowser[] ChromiumBrowsers =
    [
        new("edge", "Microsoft Edge", KnownFolder.LocalAppData, "Microsoft/Edge/User Data", null, "Microsoft Edge", "Microsoft Edge", false, ["msedge", "Microsoft Edge"]),
        new("chrome", "Google Chrome", KnownFolder.LocalAppData, "Google/Chrome/User Data", null, "Google/Chrome", "Google/Chrome", false, ["chrome", "Google Chrome"]),
        new("brave", "Brave", KnownFolder.LocalAppData, "BraveSoftware/Brave-Browser/User Data", null, "BraveSoftware/Brave-Browser", "BraveSoftware/Brave-Browser", false,
            ["brave", "Brave Browser"]),
        new("vivaldi", "Vivaldi", KnownFolder.LocalAppData, "Vivaldi/User Data", null, "Vivaldi", "Vivaldi", false, ["vivaldi", "Vivaldi"]),
        new("opera", "Opera", KnownFolder.RoamingAppData, "Opera Software/Opera Stable", "Opera Software/Opera Stable", "com.operasoftware.Opera",
            "com.operasoftware.Opera", true, ["opera", "Opera"]),
        new("operagx", "Opera GX", KnownFolder.RoamingAppData, "Opera Software/Opera GX Stable", "Opera Software/Opera GX Stable", "com.operasoftware.OperaGX",
            "com.operasoftware.OperaGX", true, ["opera", "Opera GX"]),
    ];

    private static IEnumerable<CleanerDefinition> Chromium(ChromiumBrowser browser)
    {
        var prefix = $"browser.{browser.Key}";
        yield return new()
        {
            Id = $"{prefix}.cache",
            Category = Category.Browser,
            Group = browser.Name,
            Name = "Cache",
            Description = "Zwischengespeicherte Seiten, Skripte und Bilder aller Profile. Wird beim Surfen neu angelegt; Dateien in Verwendung bleiben.",
            SelectedByDefault = true,
            Recreatable = true,
            Rules = [.. ChromiumCacheRules(browser)],
        };
        yield return new()
        {
            Id = $"{prefix}.cookies",
            Category = Category.Browser,
            Group = browser.Name,
            Name = "Cookies",
            Description = $"Die Cookies aller Profile – außer denen der Domains unter „Cookies behalten“. Du wirst auf den übrigen Seiten abgemeldet. {browser.Name} muss geschlossen sein.",
            Risk = Risk.Caution,
            BlockingProcesses = browser.Processes,
            Action = CleanerAction.BrowserCookies,
            Rules = [.. ProfileFiles(browser, "Cookies", "Network"), .. ProfileFiles(browser, "Cookies")],
        };
        yield return new()
        {
            Id = $"{prefix}.history",
            Category = Category.Browser,
            Group = browser.Name,
            Name = "Verlauf",
            Description = $"Besuchte Seiten, Suchbegriffe und die Liste der Downloads aller Profile. Lesezeichen und Passwörter bleiben. {browser.Name} muss geschlossen sein.",
            Risk = Risk.Caution,
            BlockingProcesses = browser.Processes,
            Action = CleanerAction.BrowserHistory,
            Rules = [.. ProfileFiles(browser, "History")],
        };
        yield return new()
        {
            Id = $"{prefix}.session",
            Category = Category.Browser,
            Group = browser.Name,
            Name = "Sitzung",
            Description = $"Die zuletzt geöffneten Tabs und Fenster – {browser.Name} stellt sie danach nicht mehr wieder her. Muss geschlossen sein.",
            Risk = Risk.Caution,
            BlockingProcesses = browser.Processes,
            Rules =
            [
                .. ProfileFiles(browser, "*", "Sessions"),
                .. ProfileFiles(browser, string.Join(';', ChromiumSessionFiles)),
            ],
        };
    }

    /// <summary>The cache folders of every profile on both systems.</summary>
    private static IEnumerable<FileRule> ChromiumCacheRules(ChromiumBrowser browser)
    {
        if (browser.SingleProfile)
        {
            // Opera: the one profile is the folder itself (newer versions add "Default" / "Profile *" below it); the cache lies in LocalAppData
            foreach (var profile in new[] { "", ChromiumProfiles + "/" })
            {
                yield return FileRule.Below(KnownFolder.LocalAppData, $"{browser.WindowsCache}/{profile}Cache", platform: OsPlatform.Windows);
                foreach (var folder in ChromiumCacheFolders.Skip(1))
                {
                    yield return FileRule.Below(browser.WindowsRoot, $"{browser.WindowsData}/{profile}{folder}", platform: OsPlatform.Windows);
                }
            }

            yield return FileRule.Below(KnownFolder.LibraryCaches, browser.MacCaches, platform: OsPlatform.MacOS);
            foreach (var folder in ChromiumCacheFolders.Skip(1))
            {
                yield return FileRule.Below(KnownFolder.ApplicationSupport, $"{browser.MacData}/{folder}", platform: OsPlatform.MacOS);
            }

            yield break;
        }

        foreach (var folder in ChromiumCacheFolders)
        {
            yield return FileRule.Below(browser.WindowsRoot, $"{browser.WindowsData}/{ChromiumProfiles}/{folder}", platform: OsPlatform.Windows);
        }

        yield return FileRule.Below(KnownFolder.LibraryCaches, $"{browser.MacCaches}/{ChromiumProfiles}/Cache", platform: OsPlatform.MacOS);
        yield return FileRule.Below(KnownFolder.LibraryCaches, $"{browser.MacCaches}/{ChromiumProfiles}/Code Cache", platform: OsPlatform.MacOS);
        foreach (var folder in ChromiumCacheFolders.Skip(1))
        {
            yield return FileRule.Below(KnownFolder.ApplicationSupport, $"{browser.MacData}/{ChromiumProfiles}/{folder}", platform: OsPlatform.MacOS);
        }
    }

    /// <summary>
    /// Files directly in every profile folder (or in its sub folder <paramref name="below"/>) on both systems: "Cookies", "History" … A pattern "*"
    /// takes every file of the sub folder (the "Sessions" folder).
    /// </summary>
    private static IEnumerable<FileRule> ProfileFiles(ChromiumBrowser browser, string pattern, string below = "")
    {
        var tail = below.Length > 0 ? "/" + below : "";
        var recursive = pattern == "*";
        if (browser.SingleProfile)
        {
            foreach (var profile in new[] { "", "/" + ChromiumProfiles })
            {
                yield return FileRule.Below(browser.WindowsRoot, $"{browser.WindowsData}{profile}{tail}", pattern, recursive, platform: OsPlatform.Windows);
                yield return FileRule.Below(KnownFolder.ApplicationSupport, $"{browser.MacData}{profile}{tail}", pattern, recursive, platform: OsPlatform.MacOS);
            }

            yield break;
        }

        yield return FileRule.Below(browser.WindowsRoot, $"{browser.WindowsData}/{ChromiumProfiles}{tail}", pattern, recursive, platform: OsPlatform.Windows);
        yield return FileRule.Below(KnownFolder.ApplicationSupport, $"{browser.MacData}/{ChromiumProfiles}{tail}", pattern, recursive, platform: OsPlatform.MacOS);
    }

    private static IEnumerable<CleanerDefinition> Firefox()
    {
        string[] processes = ["firefox"];
        const string windowsProfiles = "Mozilla/Firefox/Profiles/*";
        const string macProfiles = "Firefox/Profiles/*";
        return
        [
            new()
            {
                Id = "browser.firefox.cache",
                Category = Category.Browser,
                Group = "Mozilla Firefox",
                Name = "Cache",
                Description = "Zwischengespeicherte Seiten und Bilder aller Profile (cache2). Wird beim Surfen neu angelegt; Dateien in Verwendung bleiben.",
                SelectedByDefault = true,
                Recreatable = true,
                Rules =
                [
                    FileRule.Below(KnownFolder.LocalAppData, $"{windowsProfiles}/cache2", platform: OsPlatform.Windows),
                    FileRule.Below(KnownFolder.LocalAppData, $"{windowsProfiles}/startupCache", platform: OsPlatform.Windows),
                    FileRule.Below(KnownFolder.LibraryCaches, $"{macProfiles}/cache2", platform: OsPlatform.MacOS),
                ],
            },
            new()
            {
                Id = "browser.firefox.cookies",
                Category = Category.Browser,
                Group = "Mozilla Firefox",
                Name = "Cookies",
                Description = "Die Cookies aller Profile – außer denen der Domains unter „Cookies behalten“. Firefox muss geschlossen sein.",
                Risk = Risk.Caution,
                BlockingProcesses = processes,
                Action = CleanerAction.BrowserCookies,
                Rules =
                [
                    FileRule.Below(KnownFolder.RoamingAppData, windowsProfiles, "cookies.sqlite", recursive: false, platform: OsPlatform.Windows),
                    FileRule.Below(KnownFolder.ApplicationSupport, macProfiles, "cookies.sqlite", recursive: false, platform: OsPlatform.MacOS),
                ],
            },
            new()
            {
                Id = "browser.firefox.history",
                Category = Category.Browser,
                Group = "Mozilla Firefox",
                Name = "Verlauf",
                Description = "Besuchte Seiten aller Profile. Nur die Einträge des Verlaufs gehen – places.sqlite bleibt, mit allen Lesezeichen. Firefox muss geschlossen sein.",
                Risk = Risk.Caution,
                BlockingProcesses = processes,
                Action = CleanerAction.BrowserHistory,
                Rules =
                [
                    FileRule.Below(KnownFolder.RoamingAppData, windowsProfiles, "places.sqlite", recursive: false, platform: OsPlatform.Windows),
                    FileRule.Below(KnownFolder.ApplicationSupport, macProfiles, "places.sqlite", recursive: false, platform: OsPlatform.MacOS),
                ],
            },
            new()
            {
                Id = "browser.firefox.session",
                Category = Category.Browser,
                Group = "Mozilla Firefox",
                Name = "Sitzung",
                Description = "Die zuletzt geöffneten Tabs und Fenster – Firefox stellt sie danach nicht mehr wieder her. Muss geschlossen sein.",
                Risk = Risk.Caution,
                BlockingProcesses = processes,
                Rules =
                [
                    FileRule.Below(KnownFolder.RoamingAppData, windowsProfiles, "sessionstore.jsonlz4", recursive: false, platform: OsPlatform.Windows),
                    FileRule.Below(KnownFolder.RoamingAppData, $"{windowsProfiles}/sessionstore-backups", platform: OsPlatform.Windows),
                    FileRule.Below(KnownFolder.ApplicationSupport, macProfiles, "sessionstore.jsonlz4", recursive: false, platform: OsPlatform.MacOS),
                    FileRule.Below(KnownFolder.ApplicationSupport, $"{macProfiles}/sessionstore-backups", platform: OsPlatform.MacOS),
                ],
            },
        ];
    }

    private static IEnumerable<CleanerDefinition> Safari() =>
    [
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
        new()
        {
            Id = "browser.safari.history",
            Category = Category.Browser,
            Group = "Safari",
            Name = "Verlauf",
            Description = "Besuchte Seiten in Safari (History.db). Lesezeichen bleiben. Braucht „Festplattenvollzugriff“ für ThixCleaner; Safari muss geschlossen sein.",
            Platform = OsPlatform.MacOS,
            Risk = Risk.Caution,
            BlockingProcesses = ["Safari"],
            Action = CleanerAction.BrowserHistory,
            Rules = [FileRule.Below(KnownFolder.Library, "Safari", "History.db", recursive: false)],
        },
    ];

    // ---- Applications ---------------------------------------------------------------------------------------------

    private static IEnumerable<CleanerDefinition> Applications() =>
    [
        new()
        {
            Id = "app.teams.cache",
            Category = Category.Application,
            Group = "Microsoft Teams",
            Name = "Cache",
            Description = "Zwischenspeicher von Microsoft Teams (neu und klassisch). Teams legt ihn neu an; Dateien in Verwendung bleiben.",
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                .. new[] { "Cache", "Code Cache", "GPUCache" }.Select(folder =>
                    FileRule.Below(KnownFolder.LocalAppData, $"Packages/MSTeams_8wekyb3d8bbwe/LocalCache/Microsoft/MSTeams/EBWebView/*/{folder}", platform: OsPlatform.Windows)),
                .. new[] { "Cache", "Code Cache", "GPUCache", "Service Worker/CacheStorage" }.Select(folder =>
                    FileRule.Below(KnownFolder.RoamingAppData, $"Microsoft/Teams/{folder}", platform: OsPlatform.Windows)),
                FileRule.Below(KnownFolder.Containers, "com.microsoft.teams2/Data/Library/Caches", platform: OsPlatform.MacOS),
                .. new[] { "Cache", "Code Cache", "GPUCache" }.Select(folder =>
                    FileRule.Below(KnownFolder.ApplicationSupport, $"Microsoft/Teams/{folder}", platform: OsPlatform.MacOS)),
            ],
        },
        ElectronCache("app.discord.cache", "Discord", "discord", "discord", "Zwischenspeicher von Discord (Bilder, Skripte). Discord legt ihn neu an.", true),
        new()
        {
            Id = "app.slack.cache",
            Category = Category.Application,
            Group = "Slack",
            Name = "Cache",
            Description = "Zwischenspeicher von Slack. Slack legt ihn neu an; Dateien in Verwendung bleiben.",
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                .. ElectronFolders(KnownFolder.RoamingAppData, "Slack", OsPlatform.Windows),
                .. ElectronFolders(KnownFolder.ApplicationSupport, "Slack", OsPlatform.MacOS),
                FileRule.Below(KnownFolder.LibraryCaches, "com.tinyspeck.slackmacgap", platform: OsPlatform.MacOS),
                .. ElectronFolders(KnownFolder.Containers, "com.tinyspeck.slackmacgap/Data/Library/Application Support/Slack", OsPlatform.MacOS),
            ],
        },
        new()
        {
            Id = "app.spotify.cache",
            Category = Category.Application,
            Group = "Spotify",
            Name = "Cache",
            Description = "Zwischengespeicherte Titel und Bilder von Spotify. Gestreamte und offline gespeicherte Titel werden danach neu geladen.",
            Recreatable = true,
            Rules =
            [
                FileRule.Below(KnownFolder.LocalAppData, "Spotify/Storage", platform: OsPlatform.Windows),
                FileRule.Below(KnownFolder.LocalAppData, "Spotify/Data", platform: OsPlatform.Windows),
                // Spotify from the Microsoft Store
                FileRule.Below(KnownFolder.LocalAppData, "Packages/SpotifyAB.SpotifyMusic_zpdnekdrzrea0/LocalCache/Spotify/Data", platform: OsPlatform.Windows),
                FileRule.Below(KnownFolder.LibraryCaches, "com.spotify.client", platform: OsPlatform.MacOS),
            ],
        },
        new()
        {
            Id = "app.zoom.cache",
            Category = Category.Application,
            Group = "Zoom",
            Name = "Cache und Protokolle",
            Description = "Zwischenspeicher und Protokolle von Zoom. Aufzeichnungen und Chats bleiben.",
            SelectedByDefault = true,
            Recreatable = true,
            Rules =
            [
                FileRule.Below(KnownFolder.RoamingAppData, "Zoom/data/WebviewCache", platform: OsPlatform.Windows),
                FileRule.Below(KnownFolder.RoamingAppData, "Zoom/logs", platform: OsPlatform.Windows),
                FileRule.Below(KnownFolder.LibraryCaches, "us.zoom.xos", platform: OsPlatform.MacOS),
                FileRule.Below(KnownFolder.LibraryLogs, "zoom.us", platform: OsPlatform.MacOS),
            ],
        },
    ];

    /// <summary>The cache of an Electron app (Discord …) on both systems.</summary>
    private static CleanerDefinition ElectronCache(string id, string group, string windowsFolder, string macFolder, string description, bool selected) => new()
    {
        Id = id,
        Category = Category.Application,
        Group = group,
        Name = "Cache",
        Description = description,
        SelectedByDefault = selected,
        Recreatable = true,
        Rules =
        [
            .. ElectronFolders(KnownFolder.RoamingAppData, windowsFolder, OsPlatform.Windows),
            .. ElectronFolders(KnownFolder.ApplicationSupport, macFolder, OsPlatform.MacOS),
        ],
    };

    private static IEnumerable<FileRule> ElectronFolders(KnownFolder root, string folder, OsPlatform platform) =>
        new[] { "Cache", "Code Cache", "GPUCache", "Service Worker/CacheStorage" }.Select(cache => FileRule.Below(root, $"{folder}/{cache}", platform: platform));

    // ---- Developer ------------------------------------------------------------------------------------------------

    private static IEnumerable<CleanerDefinition> Developer() =>
    [
        Dev("dev.nuget", "NuGet", "HTTP-Cache", "Heruntergeladene Paketlisten und Pakete von NuGet (v3-cache). dotnet lädt sie bei Bedarf neu.",
        [
            FileRule.Below(KnownFolder.LocalAppData, "NuGet/v3-cache", platform: OsPlatform.Windows),
            FileRule.Below(KnownFolder.LocalAppData, "NuGet/plugins-cache", platform: OsPlatform.Windows),
            FileRule.Below(KnownFolder.Home, ".local/share/NuGet/v3-cache", platform: OsPlatform.MacOS),
            FileRule.Below(KnownFolder.Home, ".local/share/NuGet/http-cache", platform: OsPlatform.MacOS),
        ]),
        Dev("dev.npm", "npm", "Cache", "Der Paket-Cache von npm (_cacache). npm lädt Pakete bei Bedarf neu.",
        [
            FileRule.Below(KnownFolder.LocalAppData, "npm-cache/_cacache", platform: OsPlatform.Windows),
            FileRule.Below(KnownFolder.Home, ".npm/_cacache", platform: OsPlatform.MacOS),
        ]),
        Dev("dev.pip", "pip", "Cache", "Heruntergeladene Pakete von pip. pip lädt sie bei Bedarf neu.",
        [
            FileRule.Below(KnownFolder.LocalAppData, "pip/cache", platform: OsPlatform.Windows),
            FileRule.Below(KnownFolder.LibraryCaches, "pip", platform: OsPlatform.MacOS),
        ]),
        Dev("dev.yarn", "Yarn", "Cache", "Der Paket-Cache von Yarn (klassisch und Berry).",
        [
            FileRule.Below(KnownFolder.LocalAppData, "Yarn/Cache", platform: OsPlatform.Windows),
            // Yarn Berry's global cache: %LOCALAPPDATA%\Yarn\Berry\cache on Windows, ~/.yarn/berry/cache elsewhere
            FileRule.Below(KnownFolder.LocalAppData, "Yarn/Berry/cache", platform: OsPlatform.Windows),
            FileRule.Below(KnownFolder.LibraryCaches, "Yarn", platform: OsPlatform.MacOS),
            FileRule.Below(KnownFolder.Home, ".yarn/berry/cache", platform: OsPlatform.MacOS),
        ]),
        Dev("dev.vscode", "Visual Studio Code", "Caches und Protokolle", "Zwischenspeicher, übersetzte Erweiterungen und Protokolle von VS Code. Einstellungen und Erweiterungen bleiben.",
        [
            .. new[] { "Cache", "CachedData", "Code Cache", "GPUCache", "CachedExtensionVSIXs", "logs" }.Select(folder =>
                FileRule.Below(KnownFolder.RoamingAppData, $"Code/{folder}", removeEmptyFolders: true, platform: OsPlatform.Windows)),
            .. new[] { "Cache", "CachedData", "Code Cache", "GPUCache", "CachedExtensionVSIXs", "logs" }.Select(folder =>
                FileRule.Below(KnownFolder.ApplicationSupport, $"Code/{folder}", removeEmptyFolders: true, platform: OsPlatform.MacOS)),
            FileRule.Below(KnownFolder.LibraryCaches, "com.microsoft.VSCode.ShipIt", platform: OsPlatform.MacOS),
        ]),
        Dev("dev.xcode.deriveddata", "Xcode", "DerivedData", "Zwischenergebnisse der Builds von Xcode. Xcode baut sie beim nächsten Build neu.",
            [FileRule.Below(KnownFolder.Library, "Developer/Xcode/DerivedData", removeEmptyFolders: true)], OsPlatform.MacOS),
        Dev("dev.xcode.simulators", "Xcode", "Caches der Simulatoren", "Zwischenspeicher der iOS-Simulatoren (CoreSimulator/Caches). Die Simulatoren selbst bleiben.",
            [FileRule.Below(KnownFolder.Library, "Developer/CoreSimulator/Caches")], OsPlatform.MacOS),
        Dev("dev.homebrew", "Homebrew", "Cache", "Heruntergeladene Pakete von Homebrew. brew lädt sie bei Bedarf neu.",
            [FileRule.Below(KnownFolder.LibraryCaches, "Homebrew")], OsPlatform.MacOS),
        Dev("dev.cocoapods", "CocoaPods", "Cache", "Heruntergeladene Pods von CocoaPods.",
            [FileRule.Below(KnownFolder.LibraryCaches, "CocoaPods")], OsPlatform.MacOS),
    ];

    private static CleanerDefinition Dev(string id, string group, string name, string description, IReadOnlyList<FileRule> rules, OsPlatform? platform = null) => new()
    {
        Id = id,
        Category = Category.Developer,
        Group = group,
        Name = name,
        Description = description,
        Platform = platform,
        Recreatable = true,
        Rules = rules,
    };

    // ---- Thix apps ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The family twist: every Thix app keeps its data in LocalAppData\&lt;App&gt; (Windows) or ~/Library/Application Support/&lt;App&gt; (macOS) with
    /// logs/ and updates/ (their AppPaths). Only those two may go (SafetyGuard); ThixCleaner's own folder is never touched.
    /// </summary>
    private static IEnumerable<CleanerDefinition> ThixApps() =>
    [
        new()
        {
            Id = "thix.logs",
            Category = Category.ThixApps,
            Group = "Thix-Apps",
            Name = "Alte Protokolle",
            Description = "Protokolle der installierten Thix-Apps, die älter als 14 Tage sind. Ihre Daten und Einstellungen bleiben.",
            SelectedByDefault = true,
            Rules =
            [
                FileRule.Below(KnownFolder.LocalAppData, "Thix*/logs", minAge: TimeSpan.FromDays(14), platform: OsPlatform.Windows),
                FileRule.Below(KnownFolder.ApplicationSupport, "Thix*/logs", minAge: TimeSpan.FromDays(14), platform: OsPlatform.MacOS),
            ],
        },
        new()
        {
            Id = "thix.updates",
            Category = Category.ThixApps,
            Group = "Thix-Apps",
            Name = "Update-Reste",
            Description = "Liegengebliebene Update-Downloads der Thix-Apps (älter als einen Tag). Die Apps laden neue Updates selbst.",
            SelectedByDefault = true,
            Rules =
            [
                FileRule.Below(KnownFolder.LocalAppData, "Thix*/updates", minAge: OneDay, platform: OsPlatform.Windows),
                FileRule.Below(KnownFolder.ApplicationSupport, "Thix*/updates", minAge: OneDay, platform: OsPlatform.MacOS),
            ],
        },
    ];
}
