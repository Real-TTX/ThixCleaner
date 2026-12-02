using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// "Reinigung" on the demo computer: what every cleaner of the catalog finds besides the base of DemoMachine.Windows.cs / .Mac.cs – the other
/// browsers of the Chromium family (Brave, Vivaldi, Opera, Opera GX – on the Mac with their apps) with caches, real cookie and history databases and sessions, the sessions of
/// Edge, Chrome and Firefox, Yarn, Teams, Discord and VS Code where the base has none, the recent items of macOS, the logs and update leftovers of
/// the Thix apps on the Mac, and the programs of the DNS cache and the clipboard (they only answer).
/// </summary>
public static partial class DemoMachine
{
    static partial void SeedClean(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            SeedCleanWindows(demo);
        }
        else
        {
            SeedCleanMac(demo);
        }
    }

    private static void SeedCleanWindows(DemoBuilder demo)
    {
        var local = demo.Path(KnownFolder.LocalAppData);
        var roaming = demo.Path(KnownFolder.RoamingAppData);
        var seed = 40;
        foreach (var (profile, cache, bytes) in new[]
                 {
                     (MachinePath.Combine(local, @"BraveSoftware\Brave-Browser\User Data\Default"), (string?)null, 180 * MB),
                     (MachinePath.Combine(local, @"Vivaldi\User Data\Default"), null, 95 * MB),
                     (MachinePath.Combine(roaming, @"Opera Software\Opera Stable"), MachinePath.Combine(local, @"Opera Software\Opera Stable\Cache"), 140 * MB),
                     (MachinePath.Combine(roaming, @"Opera Software\Opera GX Stable"), MachinePath.Combine(local, @"Opera Software\Opera GX Stable\Cache"), 230 * MB),
                 })
        {
            ChromiumProfile(demo, profile, cache ?? MachinePath.Combine(profile, "Cache"), bytes, seed);
            seed += 2;
        }

        foreach (var profile in new[] { @"Microsoft\Edge\User Data\Default", @"Microsoft\Edge\User Data\Profile 1", @"Google\Chrome\User Data\Default" })
        {
            Sessions(demo, MachinePath.Combine(local, profile));
        }

        var firefox = MachinePath.Combine(roaming, @"Mozilla\Firefox\Profiles\k3x9q2ab.default-release");
        demo.File(MachinePath.Combine(firefox, "sessionstore.jsonlz4"), 420 * KB, 0.5);
        demo.Junk(MachinePath.Combine(firefox, "sessionstore-backups"), 3, 1200 * KB, "recovery{0}.jsonlz4", 0.2, 3);

        demo.Junk(MachinePath.Combine(local, @"Yarn\Cache\v6"), 260, 190 * MB, "npm-package-{0}-{x}.zip", 3, 200);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Recent), "CustomDestinations"), 6, 300 * KB, "{x}{x}.customDestinations-ms", 2, 60);
        demo.Junk(MachinePath.Combine(roaming, @"Zoom\logs"), 8, 12 * MB, "zoom_{0}.log", 2, 40);

        demo.Commands.Install("ipconfig", @"C:\Windows\System32\ipconfig.exe");
        demo.Answer("ipconfig", "/flushdns", "Windows-IP-Konfiguration\r\n\r\nDer DNS-Auflösungscache wurde geleert.");
        demo.Commands.Install("cmd", @"C:\Windows\System32\cmd.exe");
    }

    private static void SeedCleanMac(DemoBuilder demo)
    {
        var support = demo.Path(KnownFolder.ApplicationSupport);
        var caches = demo.Path(KnownFolder.LibraryCaches);
        var seed = 60;
        foreach (var (profile, cache, bytes) in new[]
                 {
                     (MachinePath.Combine(support, "BraveSoftware/Brave-Browser/Default"), MachinePath.Combine(caches, "BraveSoftware/Brave-Browser/Default/Cache"), 150 * MB),
                     (MachinePath.Combine(support, "Vivaldi/Default"), MachinePath.Combine(caches, "Vivaldi/Default/Cache"), 80 * MB),
                     (MachinePath.Combine(support, "com.operasoftware.Opera"), MachinePath.Combine(caches, "com.operasoftware.Opera"), 120 * MB),
                     (MachinePath.Combine(support, "com.operasoftware.OperaGX"), MachinePath.Combine(caches, "com.operasoftware.OperaGX"), 160 * MB),
                 })
        {
            ChromiumProfile(demo, profile, cache, bytes, seed);
            seed += 2;
        }

        var edge = MachinePath.Combine(support, "Microsoft Edge/Default");
        demo.Bytes(MachinePath.Combine(edge, "History"), DemoBrowserData.ChromiumHistory(demo.Now, seed++), 3);
        Sessions(demo, edge);
        Sessions(demo, MachinePath.Combine(support, "Google/Chrome/Default"));
        var firefox = MachinePath.Combine(support, "Firefox/Profiles/x9k2abcd.default-release");
        demo.File(MachinePath.Combine(firefox, "sessionstore.jsonlz4"), 380 * KB, 0.5);
        demo.Junk(MachinePath.Combine(firefox, "sessionstore-backups"), 2, 900 * KB, "recovery{0}.jsonlz4", 0.2, 3);

        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Containers), "com.microsoft.teams2/Data/Library/Caches/com.microsoft.teams2"), 120, 210 * MB, "{x}{x}", 0.5, 30);
        demo.Junk(MachinePath.Combine(support, "discord/Cache/Cache_Data"), 180, 160 * MB, "f_{0}", 0.5, 40);
        demo.Junk(MachinePath.Combine(support, "discord/Code Cache/js"), 60, 40 * MB, "{x}{x}_0", 0.5, 40);
        demo.Junk(MachinePath.Combine(support, "Code/Cache/Cache_Data"), 90, 70 * MB, "f_{0}", 0.5, 30);
        demo.Junk(MachinePath.Combine(support, "Code/logs/20261128T091512"), 10, 30 * MB, "renderer{0}.log", 2, 2);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Home), ".local/share/NuGet/v3-cache"), 160, 900 * MB, "{x}{x}${0}.dat", 1, 200);
        demo.Junk(MachinePath.Combine(caches, "CocoaPods/Pods/Release"), 80, 240 * MB, "Pod{0}.zip", 10, 200);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.LibraryLogs), "zoom.us"), 6, 9 * MB, "zoom_{0}.log", 2, 40);

        var recent = MachinePath.Combine(support, "com.apple.sharedfilelist");
        foreach (var name in new[] { "RecentDocuments", "RecentApplications", "RecentServers", "RecentHosts" })
        {
            demo.File(MachinePath.Combine(recent, $"com.apple.LSSharedFileList.{name}.sfl3"), 6 * KB, 1);
        }

        demo.Junk(MachinePath.Combine(recent, "com.apple.LSSharedFileList.ApplicationRecentDocuments"), 14, 120 * KB, "com.apple.app{0}.sfl3", 1, 60);

        // the Thix apps keep their data in Application Support: logs and update leftovers may go, their databases never
        foreach (var (app, database) in new[] { ("ThixDock", "dock.db"), ("ThixFlash", "flash.db") })
        {
            var folder = MachinePath.Combine(support, app);
            demo.File(MachinePath.Combine(folder, database), 5 * MB, 0.1);
            demo.Junk(MachinePath.Combine(folder, "logs"), 20, 14 * MB, app.ToLowerInvariant() + "-202610{0}.log", 1, 60);
        }

        demo.File(MachinePath.Combine(support, "ThixDock/updates/ThixDock-0.1.40-osx-arm64.zip"), 68 * MB, 21);

        // the browsers of these profiles are installed (their data is no app leftover)
        foreach (var (name, bundleId, version) in new[]
                 {
                     ("Brave Browser", "com.brave.Browser", "1.73.91"), ("Vivaldi", "com.vivaldi.Vivaldi", "7.0.3495.18"),
                     ("Opera", "com.operasoftware.Opera", "115.0.5322.68"), ("Opera GX", "com.operasoftware.OperaGX", "114.0.5282.235"),
                 })
        {
            var bundle = MachinePath.Combine(demo.Path(KnownFolder.Applications), $"{name}.app");
            demo.Text(MachinePath.Combine(bundle, "Contents/Info.plist"), InfoPlist(bundleId, name, version, name), 60);
            demo.File(MachinePath.Combine(bundle, "Contents/MacOS", name), 2 * MB, 60);
        }

        demo.Commands.Install("dscacheutil", "/usr/bin/dscacheutil");
        demo.Commands.Install("killall", "/usr/bin/killall");
    }

    /// <summary>A profile of a Chromium browser: its caches, real cookie and history databases, a session, and what a cleaner never takes.</summary>
    private static void ChromiumProfile(DemoBuilder demo, string profile, string cache, long cacheBytes, int seed)
    {
        demo.Junk(MachinePath.Combine(cache, "Cache_Data"), 160, cacheBytes, "f_{0}", 0.1, 30);
        demo.Junk(MachinePath.Combine(profile, "Code Cache/js"), 80, cacheBytes / 4, "{x}{x}_0", 0.1, 30);
        demo.Junk(MachinePath.Combine(profile, "GPUCache"), 3, 4 * MB, "data_{0}", 0.1, 10);
        var cookies = demo.IsWindows ? MachinePath.Combine(profile, "Network/Cookies") : MachinePath.Combine(profile, "Cookies");
        demo.Bytes(cookies, DemoBrowserData.ChromiumCookies(demo.Now, seed), 0.5);
        demo.Bytes(MachinePath.Combine(profile, "History"), DemoBrowserData.ChromiumHistory(demo.Now, seed + 1), 0.5);
        demo.File(MachinePath.Combine(profile, "Login Data"), 48 * KB, 5);
        demo.Text(MachinePath.Combine(profile, "Bookmarks"), "{\"roots\":{\"bookmark_bar\":{\"children\":[]}}}", 30);
        Sessions(demo, profile);
    }

    /// <summary>The "Sessions" folder of a Chromium profile (the tabs it would restore).</summary>
    private static void Sessions(DemoBuilder demo, string profile)
    {
        demo.File(MachinePath.Combine(profile, "Sessions", $"Session_1338{demo.Random.Next(10_000_000, 99_999_999)}"), 380 * KB, 0.3);
        demo.File(MachinePath.Combine(profile, "Sessions", $"Tabs_1338{demo.Random.Next(10_000_000, 99_999_999)}"), 24 * KB, 0.3);
    }
}
