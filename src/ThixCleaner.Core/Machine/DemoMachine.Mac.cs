using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>The base of the macOS demo computer "Annas MacBook Pro" (/Users/anna): what every page finds.</summary>
public static partial class DemoMachine
{
    private static void SeedMac(DemoBuilder demo)
    {
        demo.Files.AddDrive(new DriveSpace("/", "Macintosh HD", 460 * GB, 88 * GB));
        demo.Files.AddDrive(new DriveSpace("/Volumes/Backup", "Backup", 1863 * GB, 1210 * GB, IsRemovable: true));
        SeedMacSystem(demo);
        SeedMacCaches(demo);
        SeedMacBrowsers(demo);
        SeedMacApplications(demo);
        SeedMacLeftovers(demo);
        SeedMacUserFiles(demo);
        demo.Running("Finder", "Dock", "Safari", "Google Chrome", "Spotify", "WindowServer");
        demo.Commands.Install("mdfind", "/usr/bin/mdfind");
        demo.Commands.Install("osascript", "/usr/bin/osascript");
        demo.Commands.Install("launchctl", "/bin/launchctl");
        demo.Commands.Install("brew", "/opt/homebrew/bin/brew");
    }

    private static void SeedMacSystem(DemoBuilder demo)
    {
        demo.File("/System/Library/CoreServices/SystemVersion.plist", 1 * KB, 300);
        demo.File("/usr/bin/zsh", 1300 * KB, 300);
        demo.File("/private/etc/hosts", 1 * KB, 300);
        demo.Junk("/Library/Caches/com.apple.iconservices.store", 40, 120 * MB, "{x}.isdata", 1, 200);
        demo.NeedsAdmin("/Library/Caches");
        demo.Junk("/Library/Logs/DiagnosticReports", 12, 30 * MB, "kernel-2026-11-{0}.panic", 1, 90);
        demo.NeedsAdmin("/Library/Logs");
        demo.Text("/Library/LaunchAgents/com.google.keystone.agent.plist", LaunchAgentPlist("com.google.keystone.agent",
            "/Library/Google/GoogleSoftwareUpdate/GoogleSoftwareUpdate.bundle/Contents/Resources/GoogleSoftwareUpdateAgent.app/Contents/MacOS/GoogleSoftwareUpdateAgent"), 120);
        demo.Text("/Library/LaunchDaemons/com.docker.vmnetd.plist", LaunchAgentPlist("com.docker.vmnetd", "/Library/PrivilegedHelperTools/com.docker.vmnetd"), 200);
        demo.NeedsAdmin("/Library/LaunchDaemons");

        var temp = demo.Path(KnownFolder.UserTemp);
        demo.Junk(temp, 80, 260 * MB, "tmp.{x}", 1, 30);
        demo.Junk(MachinePath.Combine(temp, "com.apple.Safari"), 20, 40 * MB, "WebKit{0}.tmp", 1, 10);
    }

    private static void SeedMacCaches(DemoBuilder demo)
    {
        var caches = demo.Path(KnownFolder.LibraryCaches);
        demo.Junk(MachinePath.Combine(caches, "com.spotify.client/Data"), 300, 900 * MB, "{x}{x}.file", 1, 120);
        demo.Junk(MachinePath.Combine(caches, "Homebrew/downloads"), 30, 1200 * MB, "{x}{x}--package-{0}.bottle.tar.gz", 5, 200);
        demo.Junk(MachinePath.Combine(caches, "com.microsoft.VSCode.ShipIt"), 3, 150 * MB, "update.{x}.zip", 10, 40);
        demo.Junk(MachinePath.Combine(caches, "CloudKit"), 30, 50 * MB, "{x}.db", 1, 60);
        demo.Junk(MachinePath.Combine(caches, "com.apple.helpd"), 40, 20 * MB, "{x}.cache", 10, 200);
        demo.Junk(MachinePath.Combine(caches, "pip/http-v2"), 120, 120 * MB, "{x}{x}", 1, 200);
        demo.Junk(MachinePath.Combine(caches, "Yarn/v6"), 400, 300 * MB, "npm-package-{0}.zip", 5, 300);
        demo.Junk(MachinePath.Combine(caches, "com.tinyspeck.slackmacgap/Cache.db"), 4, 90 * MB, "part{0}", 1, 20);
        demo.Junk(MachinePath.Combine(caches, "us.zoom.xos"), 20, 60 * MB, "{x}.dat", 1, 60);

        var logs = demo.Path(KnownFolder.LibraryLogs);
        demo.Junk(logs, 20, 30 * MB, "app-{0}.log", 1, 120);
        demo.Junk(MachinePath.Combine(logs, "Homebrew"), 15, 8 * MB, "install-{0}.log", 10, 200);
        demo.Junk(MachinePath.Combine(logs, "JetBrains/Rider2024.3"), 10, 60 * MB, "idea.{0}.log", 1, 60);
        demo.Junk(demo.Path(KnownFolder.DiagnosticReports), 18, 22 * MB, "Spotify-2026-11-{0}-101533.ips", 1, 90);

        var trash = demo.Path(KnownFolder.Trash);
        demo.File(MachinePath.Combine(trash, "Alte Präsentation.key"), 240 * MB, 12);
        demo.File(MachinePath.Combine(trash, "Screenshot 2026-10-02 um 10.14.33.png"), 3 * MB, 40);
        demo.File(MachinePath.Combine(trash, "Firefox 131.0.dmg"), 130 * MB, 50);
        demo.Junk(MachinePath.Combine(trash, "Urlaub alt"), 60, 380 * MB, "IMG_{0}.HEIC", 20, 20);
        demo.Text(MachinePath.Combine(trash, ".DS_Store"), "", 1);

        var developer = demo.Path(KnownFolder.Library, "Developer");
        demo.Junk(MachinePath.Combine(developer, "Xcode/DerivedData/ThixApp-abcdefghijklmnop"), 600, 6200 * MB, "obj{0}.o", 1, 60);
        demo.Junk(MachinePath.Combine(developer, "CoreSimulator/Caches/dyld"), 60, 2100 * MB, "{x}.dyld", 5, 120);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Home), ".npm/_cacache/content-v2/sha512"), 300, 500 * MB, "{x}{x}{x}", 1, 300);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Home), ".cocoapods/repos/trunk"), 200, 380 * MB, "Spec{0}.podspec.json", 30, 300);
    }

    private static void SeedMacBrowsers(DemoBuilder demo)
    {
        var caches = demo.Path(KnownFolder.LibraryCaches);
        var support = demo.Path(KnownFolder.ApplicationSupport);
        demo.Junk(MachinePath.Combine(caches, "com.apple.Safari/fsCachedData"), 400, 220 * MB, "{X}-{X}", 0.1, 30);
        demo.File(MachinePath.Combine(caches, "com.apple.Safari/Cache.db"), 80 * MB, 0.1);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Containers), "com.apple.Safari/Data/Library/Caches/com.apple.Safari"), 60, 70 * MB, "{x}", 0.5, 20);
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.Library), "Safari/History.db"), 12 * MB, 0.1);
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.Library), "Safari/Bookmarks.plist"), 300 * KB, 20);
        // Safari's data needs "Festplattenvollzugriff": without it nothing there can be read
        demo.NeedsAdmin(MachinePath.Combine(demo.Path(KnownFolder.Library), "Safari"));

        demo.Junk(MachinePath.Combine(caches, "Google/Chrome/Default/Cache/Cache_Data"), 500, 420 * MB, "f_{0}", 0.1, 30);
        demo.Junk(MachinePath.Combine(support, "Google/Chrome/Default/Code Cache/js"), 200, 110 * MB, "{x}{x}_0", 0.1, 30);
        demo.Junk(MachinePath.Combine(support, "Google/Chrome/Default/GPUCache"), 4, 8 * MB, "data_{0}", 0.1, 10);
        demo.Bytes(MachinePath.Combine(support, "Google/Chrome/Default/Cookies"), DemoBrowserData.ChromiumCookies(demo.Now, 11), 0.01);
        demo.Bytes(MachinePath.Combine(support, "Google/Chrome/Default/History"), DemoBrowserData.ChromiumHistory(demo.Now, 12), 0.01);
        demo.File(MachinePath.Combine(support, "Google/Chrome/Default/Login Data"), 64 * KB, 3);

        demo.Junk(MachinePath.Combine(caches, "Microsoft Edge/Default/Cache/Cache_Data"), 200, 150 * MB, "f_{0}", 0.5, 40);
        demo.Junk(MachinePath.Combine(support, "Microsoft Edge/Default/Code Cache/js"), 80, 40 * MB, "{x}{x}_0", 0.5, 40);
        demo.Bytes(MachinePath.Combine(support, "Microsoft Edge/Default/Cookies"), DemoBrowserData.ChromiumCookies(demo.Now, 15), 3);

        var firefox = MachinePath.Combine(support, "Firefox/Profiles/x9k2abcd.default-release");
        demo.Bytes(MachinePath.Combine(firefox, "cookies.sqlite"), DemoBrowserData.FirefoxCookies(demo.Now, 13), 0.5);
        demo.Bytes(MachinePath.Combine(firefox, "places.sqlite"), DemoBrowserData.FirefoxPlaces(demo.Now, 14), 0.5);
        demo.File(MachinePath.Combine(firefox, "logins.json"), 4 * KB, 30);
        demo.Junk(MachinePath.Combine(caches, "Firefox/Profiles/x9k2abcd.default-release/cache2/entries"), 600, 300 * MB, "{X}{X}{X}{X}{X}", 0.5, 45);
    }

    private static void SeedMacApplications(DemoBuilder demo)
    {
        var applications = demo.Path(KnownFolder.Applications);
        foreach (var (name, bundleId, version, bytes) in new[]
                 {
                     ("Google Chrome", "com.google.Chrome", "131.0.6778.86", 1200 * MB),
                     ("Firefox", "org.mozilla.firefox", "133.0", 420 * MB),
                     ("Spotify", "com.spotify.client", "1.2.52.442", 360 * MB),
                     ("Visual Studio Code", "com.microsoft.VSCode", "1.95.3", 600 * MB),
                     ("Slack", "com.tinyspeck.slackmacgap", "4.41.97", 480 * MB),
                     ("Xcode", "com.apple.dt.Xcode", "16.1", 12_400 * MB),
                 })
        {
            var bundle = MachinePath.Combine(applications, $"{name}.app");
            demo.Text(MachinePath.Combine(bundle, "Contents/Info.plist"), InfoPlist(bundleId, name, version, name), 30);
            demo.File(MachinePath.Combine(bundle, "Contents/MacOS", name), 2 * MB, 30);
            demo.Junk(MachinePath.Combine(bundle, "Contents/Frameworks"), 20, bytes, "Framework{0}.dylib", 30, 30);
        }

        // the owners of a Mac: Anna (501) is an administrator, /Applications belongs to root and admin, the apps of the App Store to root
        demo.Files.UserId = 501;
        demo.Files.SetOwner(applications, new UnixOwner(UnixOwner.RootUserId, UnixOwner.AdminGroupId, Convert.ToInt32("775", 8)));
        foreach (var name in new[] { "Slack", "Xcode" })
        {
            demo.Files.SetOwner(MachinePath.Combine(applications, $"{name}.app"), new UnixOwner(UnixOwner.RootUserId, UnixOwner.RootUserId, Convert.ToInt32("755", 8)), withContents: true);
        }

        demo.Commands.Install("chown", "/usr/sbin/chown");
        demo.Commands.Install("chmod", "/bin/chmod");

        var userApps = demo.Path(KnownFolder.UserApplications);
        demo.Text(MachinePath.Combine(userApps, "ThixDock.app/Contents/Info.plist"), InfoPlist("info.schmoldt.thixdock", "ThixDock", "0.1.42", "ThixDock"), 10);
        demo.File(MachinePath.Combine(userApps, "ThixDock.app/Contents/MacOS/ThixDock"), 90 * MB, 10);

        var agents = demo.Path(KnownFolder.LaunchAgents);
        demo.Text(MachinePath.Combine(agents, "com.spotify.webhelper.plist"), LaunchAgentPlist("com.spotify.webhelper",
            "/Applications/Spotify.app/Contents/MacOS/SpotifyWebHelper"), 60);
        demo.Text(MachinePath.Combine(agents, "com.google.keystone.agent.plist"), LaunchAgentPlist("com.google.keystone.agent",
            "/Users/anna/Library/Google/GoogleSoftwareUpdate/GoogleSoftwareUpdate.bundle/Contents/Resources/GoogleSoftwareUpdateAgent.app/Contents/MacOS/GoogleSoftwareUpdateAgent"), 90);
        demo.Text(MachinePath.Combine(agents, "info.schmoldt.thixcleaner.plist"), LaunchAgentPlist("info.schmoldt.thixcleaner",
            "/Applications/ThixCleaner.app/Contents/MacOS/ThixCleaner"), 2);
    }

    private static void SeedMacLeftovers(DemoBuilder demo)
    {
        foreach (var (bundleId, bytes) in new[] { ("com.oldvendor.PhotoTool", 340 * MB), ("com.example.Notes2", 45 * MB) })
        {
            demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.ApplicationSupport), bundleId), 30, bytes, "data{0}.bin", 200, 400);
            demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.LibraryCaches), bundleId), 20, bytes / 3, "cache{0}", 200, 400);
            demo.Text(MachinePath.Combine(demo.Path(KnownFolder.Preferences), $"{bundleId}.plist"), Plist(("LastWindow", "{{0, 0}, {800, 600}}")), 250);
            demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Containers), bundleId, "Data/Library"), 10, bytes / 4, "item{0}", 200, 400);
            demo.File(MachinePath.Combine(demo.Path(KnownFolder.Library), "Saved Application State", $"{bundleId}.savedState", "data.data"), 120 * KB, 300);
        }

        demo.Text(MachinePath.Combine(demo.Path(KnownFolder.LaunchAgents), "com.oldvendor.PhotoTool.helper.plist"),
            LaunchAgentPlist("com.oldvendor.PhotoTool.helper", "/Applications/PhotoTool.app/Contents/Library/LoginItems/PhotoToolHelper.app/Contents/MacOS/PhotoToolHelper"), 300);
        // the apps of Apple are never leftovers, even without their app
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.ApplicationSupport), "com.apple.TV"), 4, 2 * MB, "store{0}.db", 30, 60);
        demo.Answer("mdfind", "kMDItemCFBundleIdentifier", "");
        // Spotlight works: it finds the Finder (the control question of the leftovers)
        demo.Answer("mdfind", Business.CommandLine.Join([Business.LeftoverService.SpotlightQuery(Business.LeftoverService.SpotlightControlId)]),
            "/System/Library/CoreServices/Finder.app\n");
    }

    private static void SeedMacUserFiles(DemoBuilder demo)
    {
        var downloads = demo.Path(KnownFolder.Downloads);
        demo.File(MachinePath.Combine(downloads, "Docker.dmg"), 600 * MB, 120);
        demo.File(MachinePath.Combine(downloads, "googlechrome.dmg"), 230 * MB, 60);
        demo.File(MachinePath.Combine(downloads, "Firefox 133.0.dmg"), 130 * MB, 10);
        demo.File(MachinePath.Combine(downloads, "InstallAssistant.pkg"), 13_400 * MB, 45);
        demo.File(MachinePath.Combine(downloads, "Kontoauszug November.pdf"), 1 * MB, 3);
        demo.File(MachinePath.Combine(downloads, "IMG_2041.HEIC"), 3100 * KB, 60, sameAs: "IMG_2041");

        var pictures = demo.Path(KnownFolder.Pictures);
        for (var number = 2001; number <= 2060; number++)
        {
            demo.File(MachinePath.Combine(pictures, "Urlaub 2025", $"IMG_{number}.HEIC"), (2900 + number % 7 * 100) * KB, 140, sameAs: number == 2041 ? "IMG_2041" : null);
        }

        demo.File(MachinePath.Combine(pictures, "Import/IMG_2041.HEIC"), 3100 * KB, 100, sameAs: "IMG_2041");
        var documents = demo.Path(KnownFolder.Documents);
        demo.File(MachinePath.Combine(documents, "Bewerbung.pages"), 2 * MB, 120, sameAs: "Bewerbung");
        demo.File(MachinePath.Combine(documents, "Bewerbung Kopie.pages"), 2 * MB, 118, sameAs: "Bewerbung");
        demo.Junk(MachinePath.Combine(documents, "Rechnungen"), 36, 48 * MB, "Rechnung-2026-{0}.pdf", 5, 330);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Videos), "Hochzeit Lisa"), 5, 10_800 * MB, "Clip {0}.mov", 160, 160);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Music), "Music/Media.localized/Music"), 500, 3600 * MB, "Titel {0}.m4a", 300, 900);
        demo.Junk("/Volumes/Backup/Backups.backupdb/Annas MacBook Pro", 40, 600 * GB, "Sicherung {0}.sparsebundle", 1, 400);
    }
}
