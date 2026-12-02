using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>The base of the Windows demo computer "ANNA-PC" (C:\Users\Anna): what every page finds.</summary>
public static partial class DemoMachine
{
    public const string WindowsUserSid = "S-1-5-21-3623811015-3361044348-30300820-1001";

    private const string RunKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string MachineRunKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Machine32RunKey = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string MachineApprovedKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string UninstallKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32Key = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UserUninstallKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall";

    private static void SeedWindows(DemoBuilder demo)
    {
        demo.Files.AddDrive(new DriveSpace(@"C:\", "Windows", 476 * GB, 61 * GB));
        demo.Files.AddDrive(new DriveSpace(@"D:\", "Daten", 931 * GB, 412 * GB));
        SeedWindowsSystem(demo);
        SeedWindowsTemp(demo);
        SeedWindowsBrowsers(demo);
        SeedWindowsApplications(demo);
        SeedWindowsRecycleBin(demo);
        SeedWindowsUserFiles(demo);
        SeedWindowsPrograms(demo);
        SeedWindowsRegistryIssues(demo);
        SeedWindowsStartup(demo);
        demo.Running("explorer", "msedge", "OneDrive", "Spotify", "Discord", "svchost", "SecurityHealthSystray");
    }

    private static void SeedWindowsSystem(DemoBuilder demo)
    {
        var windows = demo.Path(KnownFolder.Windows);
        foreach (var file in new[] { "kernel32.dll", "ntdll.dll", "user32.dll", "msvcr120.dll", "SecurityHealthSystray.exe" })
        {
            demo.File(MachinePath.Combine(windows, "System32", file), 2 * MB, 400);
        }

        demo.Text(MachinePath.Combine(windows, @"System32\drivers\etc\hosts"), "# Copyright (c) 1993-2009 Microsoft Corp.\r\n127.0.0.1 localhost\r\n", 400);
        demo.File(MachinePath.Combine(windows, @"WinSxS\amd64_microsoft-windows-shell32_31bf3856ad364e35\shell32.dll"), 8 * MB, 400);
        demo.File(MachinePath.Combine(windows, @"Prefetch\EXPLORER.EXE-D5E97654.pf"), 60 * KB, 1);
        demo.Junk(MachinePath.Combine(windows, "Temp"), 64, 640 * MB, "CBS{0}.log", 3, 60);
        demo.File(MachinePath.Combine(windows, @"Temp\MpCmdRun.log"), 2 * MB, 1);
        demo.NeedsAdmin(MachinePath.Combine(windows, "Temp"));
        demo.Junk(MachinePath.Combine(windows, @"SoftwareDistribution\Download"), 36, 2300 * MB, "{x}{x}{x}{x}", 10, 45);
        demo.NeedsAdmin(MachinePath.Combine(windows, "SoftwareDistribution"));
        var delivery = MachinePath.Combine(windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");
        demo.Junk(delivery, 24, 900 * MB, "{x}{x}{x}{x}{x}", 5, 40);
        demo.NeedsAdmin(MachinePath.Combine(windows, "ServiceProfiles"));
        demo.File(MachinePath.Combine(windows, @"Minidump\112526-9781-01.dmp"), 1200 * KB, 5);
        demo.File(MachinePath.Combine(windows, @"Minidump\101926-8843-01.dmp"), 1100 * KB, 42);
        demo.NeedsAdmin(MachinePath.Combine(windows, "Minidump"));
        demo.File(MachinePath.Combine(windows, "MEMORY.DMP"), 1640 * MB, 5);
        demo.NeedsAdmin(MachinePath.Combine(windows, "MEMORY.DMP"));
        var wer = demo.Path(KnownFolder.ProgramData, @"Microsoft\Windows\WER");
        demo.Junk(MachinePath.Combine(wer, $@"ReportArchive\Kernel_141_{demo.Hex(8)}"), 4, 60 * MB, "WER{0}.tmp.dmp", 5, 50);
        demo.Junk(MachinePath.Combine(wer, $@"ReportQueue\AppCrash_explorer.exe_{demo.Hex(8)}"), 3, 45 * MB, "Report{0}.wer", 2, 20);
        demo.NeedsAdmin(wer);
    }

    private static void SeedWindowsTemp(DemoBuilder demo)
    {
        var temp = demo.Path(KnownFolder.UserTemp);
        demo.Junk(temp, 120, 180 * MB, "~DF{X}.TMP", 2, 40);
        demo.Junk(temp, 30, 60 * MB, "MSI{x}.LOG", 5, 90);
        demo.File(MachinePath.Combine(temp, "chrome_installer.log"), 2 * MB, 12);
        demo.Junk(MachinePath.Combine(temp, "vs_setup_bootstrapper_202611051432"), 18, 140 * MB, "vs_setup_{0}.dll", 25, 25);
        demo.Junk(MachinePath.Combine(temp, @"7zS4A1C\setup"), 6, 24 * MB, "file{0}.dat", 20, 21);
        demo.Junk(MachinePath.Combine(temp, @"NVIDIA Corporation\NV_Cache"), 40, 310 * MB, "{x}.toc", 3, 30);
        demo.Junk(MachinePath.Combine(temp, "WinGet"), 8, 95 * MB, "Firefox_Setup_133.0_{0}.exe", 9, 30);
        // fresh files (younger than a day: the temp cleaner leaves them) and one a program still holds
        demo.Junk(temp, 25, 40 * MB, "~wrs{X}.tmp", 0.05, 0.9);
        demo.File(MachinePath.Combine(temp, "~DF8A21C3.TMP"), 12 * MB, 6);
        demo.InUse(MachinePath.Combine(temp, "~DF8A21C3.TMP"));

        var local = demo.Path(KnownFolder.LocalAppData);
        var explorer = MachinePath.Combine(local, @"Microsoft\Windows\Explorer");
        demo.File(MachinePath.Combine(explorer, "thumbcache_256.db"), 120 * MB, 0.2);
        demo.InUse(MachinePath.Combine(explorer, "thumbcache_256.db"));
        demo.File(MachinePath.Combine(explorer, "thumbcache_96.db"), 31 * MB, 3);
        demo.File(MachinePath.Combine(explorer, "thumbcache_1280.db"), 84 * MB, 3);
        demo.File(MachinePath.Combine(explorer, "thumbcache_idx.db"), 1 * MB, 0.2);
        demo.File(MachinePath.Combine(explorer, "iconcache_32.db"), 2 * MB, 0.2);
        demo.Junk(MachinePath.Combine(local, $@"Microsoft\Windows\WER\ReportArchive\AppCrash_Spotify.exe_{demo.Hex(8)}"), 3, 45 * MB, "Report{0}.wer", 10, 40);
        demo.File(MachinePath.Combine(local, @"CrashDumps\Discord.exe.14820.dmp"), 210 * MB, 9);
        demo.File(MachinePath.Combine(local, @"CrashDumps\explorer.exe.8812.dmp"), 95 * MB, 33);
        demo.Junk(MachinePath.Combine(local, "D3DSCache"), 30, 380 * MB, "{x}{x}.idx", 2, 60);
        demo.Junk(MachinePath.Combine(local, @"NVIDIA\DXCache"), 45, 610 * MB, "{x}_{0}.bin", 2, 60);
        var recent = demo.Path(KnownFolder.Recent);
        demo.Junk(recent, 60, 120 * KB, "Dokument {0}.lnk", 1, 200);
        demo.Junk(MachinePath.Combine(recent, "AutomaticDestinations"), 24, 3 * MB, "{x}{x}.automaticDestinations-ms", 1, 100);

        // the Thix apps: old logs and update downloads may go, their databases never
        foreach (var (app, database) in new[] { ("ThixDock", "dock.db"), ("ThixFlash", "flash.db"), ("ThixScribe", "scribe.db") })
        {
            var folder = MachinePath.Combine(local, app);
            demo.File(MachinePath.Combine(folder, database), 6 * MB, 0.1);
            demo.Text(MachinePath.Combine(folder, "settings.json"), "{}", 2);
            demo.Junk(MachinePath.Combine(folder, "logs"), 24, 18 * MB, app.ToLowerInvariant() + "-202610{0}.log", 1, 60);
        }

        demo.File(MachinePath.Combine(local, @"ThixDock\updates\ThixDockSetup-0.1.40.exe"), 74 * MB, 21);
        demo.File(MachinePath.Combine(local, @"ThixFlash\updates\ThixFlashSetup-1.13.2.exe"), 41 * MB, 35);
    }

    private static void SeedWindowsBrowsers(DemoBuilder demo)
    {
        var local = demo.Path(KnownFolder.LocalAppData);
        var roaming = demo.Path(KnownFolder.RoamingAppData);
        var seed = 1;
        foreach (var (userData, profiles, cacheBytes) in new[]
                 {
                     (MachinePath.Combine(local, @"Microsoft\Edge\User Data"), new[] { "Default", "Profile 1" }, 410 * MB),
                     (MachinePath.Combine(local, @"Google\Chrome\User Data"), new[] { "Default" }, 520 * MB),
                 })
        {
            foreach (var profile in profiles)
            {
                var folder = MachinePath.Combine(userData, profile);
                var share = profile == "Default" ? 1.0 : 0.3;
                demo.Junk(MachinePath.Combine(folder, @"Cache\Cache_Data"), 600, (long)(cacheBytes * share), "f_{0}", 0.1, 30);
                demo.File(MachinePath.Combine(folder, @"Cache\Cache_Data\index"), 256 * KB, 0.01);
                demo.Junk(MachinePath.Combine(folder, @"Code Cache\js"), 220, (long)(120 * MB * share), "{x}{x}_0", 0.1, 30);
                demo.Junk(MachinePath.Combine(folder, @"Code Cache\wasm"), 20, (long)(15 * MB * share), "{x}{x}_0", 1, 30);
                demo.Junk(MachinePath.Combine(folder, "GPUCache"), 4, 8 * MB, "data_{0}", 0.1, 10);
                demo.Junk(MachinePath.Combine(folder, $@"Service Worker\CacheStorage\{demo.Hex(16).ToLowerInvariant()}"), 60, (long)(160 * MB * share), "{x}_0", 1, 60);
                demo.Bytes(MachinePath.Combine(folder, @"Network\Cookies"), DemoBrowserData.ChromiumCookies(demo.Now, seed++), 0.01);
                demo.Bytes(MachinePath.Combine(folder, "History"), DemoBrowserData.ChromiumHistory(demo.Now, seed++), 0.01);
                demo.File(MachinePath.Combine(folder, "Login Data"), 64 * KB, 3);
                demo.File(MachinePath.Combine(folder, "Web Data"), 180 * KB, 3);
                demo.Text(MachinePath.Combine(folder, "Bookmarks"), "{\"roots\":{\"bookmark_bar\":{\"children\":[]}}}", 20);
            }
        }

        // Edge runs: the file it writes into is in use
        demo.InUse(MachinePath.Combine(local, @"Microsoft\Edge\User Data\Default\Cache\Cache_Data\index"));

        var firefox = MachinePath.Combine(roaming, @"Mozilla\Firefox\Profiles\k3x9q2ab.default-release");
        demo.Bytes(MachinePath.Combine(firefox, "cookies.sqlite"), DemoBrowserData.FirefoxCookies(demo.Now, seed++), 0.5);
        demo.Bytes(MachinePath.Combine(firefox, "places.sqlite"), DemoBrowserData.FirefoxPlaces(demo.Now, seed), 0.5);
        demo.File(MachinePath.Combine(firefox, "formhistory.sqlite"), 192 * KB, 2);
        demo.File(MachinePath.Combine(firefox, "logins.json"), 4 * KB, 30);
        demo.File(MachinePath.Combine(firefox, "key4.db"), 288 * KB, 30);
        demo.Text(MachinePath.Combine(roaming, @"Mozilla\Firefox\profiles.ini"), "[Profile0]\r\nName=default-release\r\nIsRelative=1\r\nPath=Profiles/k3x9q2ab.default-release\r\nDefault=1\r\n", 200);
        var firefoxCache = MachinePath.Combine(local, @"Mozilla\Firefox\Profiles\k3x9q2ab.default-release");
        demo.Junk(MachinePath.Combine(firefoxCache, @"cache2\entries"), 900, 350 * MB, "{X}{X}{X}{X}{X}", 0.5, 45);
        demo.Junk(MachinePath.Combine(firefoxCache, "startupCache"), 3, 9 * MB, "startupCache.{0}.little", 1, 5);
    }

    private static void SeedWindowsApplications(DemoBuilder demo)
    {
        var local = demo.Path(KnownFolder.LocalAppData);
        var roaming = demo.Path(KnownFolder.RoamingAppData);
        demo.Junk(MachinePath.Combine(roaming, @"discord\Cache\Cache_Data"), 300, 260 * MB, "f_{0}", 0.5, 40);
        demo.Junk(MachinePath.Combine(roaming, @"discord\Code Cache\js"), 120, 80 * MB, "{x}{x}_0", 0.5, 40);
        demo.Junk(MachinePath.Combine(local, @"Spotify\Storage"), 400, 1100 * MB, "{x}{x}.file", 1, 120);
        demo.Junk(MachinePath.Combine(local, @"Spotify\Data"), 120, 450 * MB, "{x}.file", 1, 120);
        demo.Junk(MachinePath.Combine(local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Cache\Cache_Data"), 260, 300 * MB, "f_{0}", 0.5, 30);
        demo.Junk(MachinePath.Combine(roaming, @"Slack\Cache\Cache_Data"), 150, 120 * MB, "f_{0}", 0.5, 30);
        demo.Junk(MachinePath.Combine(roaming, @"Zoom\data\WebviewCache"), 40, 60 * MB, "{x}", 1, 60);
        demo.Junk(MachinePath.Combine(local, @"NuGet\v3-cache"), 220, 1400 * MB, "{x}{x}${0}.dat", 1, 200);
        demo.Junk(MachinePath.Combine(local, @"npm-cache\_cacache\content-v2\sha512"), 500, 640 * MB, "{x}{x}{x}", 1, 300);
        demo.Junk(MachinePath.Combine(local, @"pip\cache\http-v2"), 120, 210 * MB, "{x}{x}", 1, 200);
        demo.Junk(MachinePath.Combine(roaming, @"Code\Cache\Cache_Data"), 120, 90 * MB, "f_{0}", 0.5, 30);
        demo.Junk(MachinePath.Combine(roaming, $@"Code\CachedData\{demo.Hex(40).ToLowerInvariant()}"), 80, 300 * MB, "{x}{x}.code", 3, 90);
        demo.Junk(MachinePath.Combine(roaming, @"Code\logs\20261128T091512"), 12, 40 * MB, "renderer{0}.log", 2, 2);
    }

    private static void SeedWindowsRecycleBin(DemoBuilder demo)
    {
        var bin = MachinePath.Combine(demo.Path(KnownFolder.RecycleBin), WindowsUserSid);
        var profile = demo.Path(KnownFolder.UserProfile);
        demo.Text(MachinePath.Combine(bin, "desktop.ini"), "[.ShellClassInfo]\r\nCLSID={645FF040-5081-101B-9F08-00AA002F954E}\r\n", 300);
        var entries = new (string Id, string Original, long Bytes, double Age, bool Folder)[]
        {
            ("XK3J2P", @"Documents\Rechnung-2024-11.pdf", 4 * MB, 12, false),
            ("8F2KQ1", @"Downloads\Treiber-Archiv.zip", 380 * MB, 6, false),
            ("A2B3C4", @"Pictures\Urlaubsfotos alt", 210 * MB, 20, true),
            ("Q9W8E7", @"Desktop\Entwurf Präsentation.pptx", 18 * MB, 3, false),
        };
        foreach (var (id, original, bytes, age, folder) in entries)
        {
            var originalPath = MachinePath.Combine(profile, original);
            var extension = folder ? "" : MachinePath.GetExtension(original);
            var data = MachinePath.Combine(bin, $"$R{id}{extension}");
            if (folder)
            {
                demo.Junk(data, 40, bytes, "IMG_{0}.jpg", age, age);
            }
            else
            {
                demo.File(data, bytes, age);
            }

            demo.Bytes(MachinePath.Combine(bin, $"$I{id}{extension}"), RecycleBinInfo(originalPath, bytes, demo.Ago(age)), age);
        }

        // the recycle bin of another account: only an administrator could look into it
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.RecycleBin), @"S-1-5-18\$RZZZZZZ.log"), 2 * MB, 40);
        demo.NeedsAdmin(MachinePath.Combine(demo.Path(KnownFolder.RecycleBin), "S-1-5-18"));
    }

    private static void SeedWindowsUserFiles(DemoBuilder demo)
    {
        var downloads = demo.Path(KnownFolder.Downloads);
        demo.File(MachinePath.Combine(downloads, "Win11_24H2_German_x64.iso"), 5800 * MB, 70);
        demo.File(MachinePath.Combine(downloads, "VSCodeUserSetup-x64-1.95.3.exe"), 98 * MB, 40);
        demo.File(MachinePath.Combine(downloads, "ChromeSetup.exe"), 1400 * KB, 90);
        demo.File(MachinePath.Combine(downloads, "Firefox Installer.exe"), 350 * KB, 25);
        demo.File(MachinePath.Combine(downloads, "Fotos-Export.zip"), 1900 * MB, 25);
        demo.File(MachinePath.Combine(downloads, "Steuererklärung 2025.pdf"), 2 * MB, 14);
        demo.File(MachinePath.Combine(downloads, "IMG_2041.jpg"), 4200 * KB, 60, sameAs: "IMG_2041");
        demo.File(MachinePath.Combine(downloads, "Trauung (1).mp4"), 2100 * MB, 40, sameAs: "Trauung");

        var documents = demo.Path(KnownFolder.Documents);
        demo.File(MachinePath.Combine(documents, "Bewerbung.docx"), 380 * KB, 120, sameAs: "Bewerbung");
        demo.File(MachinePath.Combine(documents, "Kopie von Bewerbung.docx"), 380 * KB, 118, sameAs: "Bewerbung");
        demo.Junk(MachinePath.Combine(documents, "Rechnungen"), 36, 48 * MB, "Rechnung-2026-{0}.pdf", 5, 330);
        demo.Junk(MachinePath.Combine(documents, @"Projekte\Website"), 140, 210 * MB, "datei{0}.html", 2, 200);
        demo.File(MachinePath.Combine(documents, "Passwörter.kdbx"), 90 * KB, 4);

        var pictures = demo.Path(KnownFolder.Pictures);
        for (var number = 2001; number <= 2060; number++)
        {
            var name = $"IMG_{number}.jpg";
            demo.File(MachinePath.Combine(pictures, "Urlaub 2025", name), (3800 + number % 7 * 100) * KB, 140, sameAs: number is 2041 or 2042 ? $"IMG_{number}" : null);
        }

        demo.File(MachinePath.Combine(pictures, @"Import\IMG_2041.jpg"), 4200 * KB, 100, sameAs: "IMG_2041");
        demo.File(MachinePath.Combine(pictures, @"Import\IMG_2042.jpg"), 4200 * KB, 100, sameAs: "IMG_2042");
        demo.Junk(MachinePath.Combine(pictures, "Screenshots"), 80, 160 * MB, "Screenshot 2026-11-{0} 101533.png", 1, 300);

        var videos = demo.Path(KnownFolder.Videos);
        foreach (var (name, size) in new[] { ("Trauung.mp4", 2100 * MB), ("Feier.mp4", 3400 * MB), ("Rede.mp4", 900 * MB), ("Tanz.mp4", 1800 * MB), ("Fotobox.mp4", 2600 * MB) })
        {
            demo.File(MachinePath.Combine(videos, "Hochzeit Lisa", name), size, 160, sameAs: name == "Trauung.mp4" ? "Trauung" : null);
        }

        demo.Junk(MachinePath.Combine(videos, @"Captures"), 14, 3100 * MB, "Aufnahme {0}.mp4", 5, 200);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Music), @"iTunes\iTunes Media\Music"), 600, 4100 * MB, "Titel {0}.m4a", 300, 900);
        demo.Text(MachinePath.Combine(demo.Path(KnownFolder.Desktop), "Notizen.txt"), "Einkaufen: Milch, Brot\r\n", 2);
        demo.File(@"D:\Backups\ANNA-PC 2026-10.vhdx", 180 * GB, 50);
        demo.Junk(@"D:\Filme", 22, 96 * GB, "Film {0}.mkv", 100, 900);
    }

    private static void SeedWindowsPrograms(DemoBuilder demo)
    {
        var programFiles = demo.Path(KnownFolder.ProgramFiles);
        var local = demo.Path(KnownFolder.LocalAppData);
        var roaming = demo.Path(KnownFolder.RoamingAppData);
        demo.File(MachinePath.Combine(programFiles, @"Mozilla Firefox\firefox.exe"), 650 * KB, 25);
        demo.Junk(MachinePath.Combine(programFiles, @"Mozilla Firefox\browser"), 30, 240 * MB, "omni{0}.ja", 25, 25);
        demo.File(MachinePath.Combine(programFiles, @"Mozilla Firefox\uninstall\helper.exe"), 1 * MB, 25);
        demo.File(MachinePath.Combine(programFiles, @"7-Zip\7z.exe"), 550 * KB, 200);
        demo.File(MachinePath.Combine(programFiles, @"7-Zip\Uninstall.exe"), 15 * KB, 200);
        demo.File(MachinePath.Combine(programFiles, @"VideoLAN\VLC\vlc.exe"), 1 * MB, 300);
        demo.Junk(MachinePath.Combine(programFiles, @"VideoLAN\VLC\plugins"), 300, 160 * MB, "lib{0}_plugin.dll", 300, 300);
        demo.Junk(MachinePath.Combine(programFiles, @"Microsoft Office\root\Office16"), 400, 1600 * MB, "module{0}.dll", 30, 30);
        demo.File(MachinePath.Combine(programFiles, @"Realtek\Audio\HDA\RtkAudUService64.exe"), 1 * MB, 400);
        demo.File(MachinePath.Combine(local, @"Programs\Microsoft VS Code\Code.exe"), 160 * MB, 10);
        demo.File(MachinePath.Combine(local, @"Programs\ThixCleaner\ThixCleaner.exe"), 42 * MB, 1);
        demo.File(MachinePath.Combine(local, @"Microsoft\OneDrive\OneDrive.exe"), 4 * MB, 20);
        demo.File(MachinePath.Combine(roaming, @"Spotify\Spotify.exe"), 30 * MB, 15);
        demo.File(MachinePath.Combine(local, @"Discord\Update.exe"), 1 * MB, 30);
        demo.File(MachinePath.Combine(local, @"Discord\app-1.0.9172\Discord.exe"), 140 * MB, 8);

        Program(demo, UninstallKey, "Mozilla Firefox 133.0 (x64 de)", "Mozilla Firefox (x64 de)", "133.0", "Mozilla", MachinePath.Combine(programFiles, "Mozilla Firefox"),
            $"\"{MachinePath.Combine(programFiles, @"Mozilla Firefox\uninstall\helper.exe")}\"", 245_000, "20261105");
        Program(demo, UninstallKey, "7-Zip", "7-Zip 24.08 (x64)", "24.08", "Igor Pavlov", MachinePath.Combine(programFiles, "7-Zip"),
            $"\"{MachinePath.Combine(programFiles, @"7-Zip\Uninstall.exe")}\"", 5_600, "20260512");
        Program(demo, UninstallKey, "VLC media player", "VLC media player", "3.0.20", "VideoLAN", MachinePath.Combine(programFiles, @"VideoLAN\VLC"),
            $"\"{MachinePath.Combine(programFiles, @"VideoLAN\VLC\uninstall.exe")}\"", 168_000, "20260202");
        Program(demo, UninstallKey, "O365BusinessRetail - de-de", "Microsoft 365 Apps for business - de-de", "16.0.18129.20158", "Microsoft Corporation",
            MachinePath.Combine(programFiles, "Microsoft Office"),
            $"\"{MachinePath.Combine(programFiles, @"Common Files\Microsoft Shared\ClickToRun\OfficeClickToRun.exe")}\" scenario=install scenariosubtype=ARP", 1_640_000, "20260110");
        Program(demo, Uninstall32Key, "Steam", "Steam", "2.10.91.91", "Valve Corporation", @"C:\Program Files (x86)\Steam", @"C:\Program Files (x86)\Steam\uninstall.exe", 0, "20250301");
        Program(demo, Uninstall32Key, "{AC76BA86-7AD7-1031-7B44-AC0F074E4100}", "Adobe Acrobat Reader DC - Deutsch", "24.004.20220", "Adobe",
            @"C:\Program Files (x86)\Adobe\Acrobat Reader DC\", "MsiExec.exe /I{AC76BA86-7AD7-1031-7B44-AC0F074E4100}", 520_000, "20250618");
        Program(demo, UserUninstallKey, "Spotify", "Spotify", "1.2.52.442", "Spotify AB", MachinePath.Combine(roaming, "Spotify"),
            $"\"{MachinePath.Combine(roaming, @"Spotify\Spotify.exe")}\" /uninstall", 310_000, "20261115");
        Program(demo, UserUninstallKey, "Discord", "Discord", "1.0.9172", "Discord Inc.", MachinePath.Combine(local, "Discord"),
            $"\"{MachinePath.Combine(local, @"Discord\Update.exe")}\" --uninstall", 420_000, "20261122");
        Program(demo, UserUninstallKey, "{771FD6B0-FA20-440A-A002-3B3BAC16DC50}_is1", "Microsoft Visual Studio Code (User)", "1.95.3", "Microsoft Corporation",
            MachinePath.Combine(local, @"Programs\Microsoft VS Code\"), $"\"{MachinePath.Combine(local, @"Programs\Microsoft VS Code\unins000.exe")}\"", 380_000, "20261120");
    }

    private static void Program(DemoBuilder demo, string uninstallKey, string keyName, string name, string version, string publisher, string location,
        string uninstall, int sizeKilobytes, string installDate)
    {
        var key = RegistryPath.Combine(uninstallKey, keyName);
        demo.StringValue(key, "DisplayName", name);
        demo.StringValue(key, "DisplayVersion", version);
        demo.StringValue(key, "Publisher", publisher);
        demo.StringValue(key, "InstallLocation", location);
        demo.StringValue(key, "UninstallString", uninstall);
        demo.StringValue(key, "InstallDate", installDate);
        if (sizeKilobytes > 0)
        {
            demo.DWordValue(key, "EstimatedSize", sizeKilobytes);
        }
    }

    private static void SeedWindowsRegistryIssues(DemoBuilder demo)
    {
        var programFiles = demo.Path(KnownFolder.ProgramFiles);
        const string appPaths = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        demo.StringValue(RegistryPath.Combine(appPaths, "firefox.exe"), "", MachinePath.Combine(programFiles, @"Mozilla Firefox\firefox.exe"));
        demo.StringValue(RegistryPath.Combine(appPaths, "firefox.exe"), "Path", MachinePath.Combine(programFiles, "Mozilla Firefox"));
        demo.StringValue(RegistryPath.Combine(appPaths, "OldTool.exe"), "", @"C:\Program Files\OldTool\OldTool.exe");
        demo.StringValue(RegistryPath.Combine(appPaths, "Photoshop.exe"), "", @"C:\Program Files\Adobe\Adobe Photoshop 2023\Photoshop.exe");

        const string sharedDlls = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs";
        demo.DWordValue(sharedDlls, @"C:\Program Files\Common Files\OldVendor\shared.dll", 1);
        demo.DWordValue(sharedDlls, @"C:\Program Files (x86)\Common Files\Adobe\OOBE\PDApp\core\PDApp.dll", 1);
        demo.DWordValue(sharedDlls, @"C:\Windows\System32\msvcr120.dll", 3);

        const string muiCache = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        demo.StringValue(muiCache, MachinePath.Combine(programFiles, @"Mozilla Firefox\firefox.exe") + ".FriendlyAppName", "Firefox");
        demo.StringValue(muiCache, MachinePath.Combine(demo.Path(KnownFolder.Downloads), "OldSetup.exe") + ".FriendlyAppName", "Old Setup");
        demo.StringValue(muiCache, @"C:\Program Files (x86)\Steam\steam.exe.FriendlyAppName", "Steam");

        demo.Key(@"HKCU\Software\Classes\.xyz2");
        demo.StringValue(@"HKCU\Software\Classes\.oldproj", "", "OldProject.Document");
        demo.StringValue(@"HKCU\Software\Classes\.txt", "", "txtfile");
        demo.StringValue(@"HKLM\SOFTWARE\Classes\txtfile\shell\open\command", "", @"%SystemRoot%\system32\NOTEPAD.EXE %1");
        demo.StringValue(@"HKCU\Software\OldVendor\PhotoTool", "InstallPath", @"C:\Program Files\OldVendor\PhotoTool");
    }

    private static void SeedWindowsStartup(DemoBuilder demo)
    {
        var local = demo.Path(KnownFolder.LocalAppData);
        var roaming = demo.Path(KnownFolder.RoamingAppData);
        demo.StringValue(RunKey, "OneDrive", $"\"{MachinePath.Combine(local, @"Microsoft\OneDrive\OneDrive.exe")}\" /background");
        demo.StringValue(RunKey, "Spotify", $"\"{MachinePath.Combine(roaming, @"Spotify\Spotify.exe")}\" --autostart --minimized");
        demo.StringValue(RunKey, "Discord", $"\"{MachinePath.Combine(local, @"Discord\Update.exe")}\" --processStart Discord.exe");
        demo.StringValue(RunKey, "Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent");
        demo.StringValue(RunKey, "com.squirrel.Teams.Teams", $"{MachinePath.Combine(local, @"Microsoft\Teams\Update.exe")} --processStart \"Teams.exe\" --process-start-args \"--system-initiated\"");
        demo.StringValue(RunKey, "ThixCleaner", $"\"{MachinePath.Combine(local, @"Programs\ThixCleaner\ThixCleaner.exe")}\" --autostart");
        demo.Value(MachineRunKey, RegistryValue.ExpandString("SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe"));
        demo.StringValue(MachineRunKey, "RtkAudUniversal", "\"C:\\Program Files\\Realtek\\Audio\\HDA\\RtkAudUService64.exe\" -background");
        demo.StringValue(MachineRunKey, "AdobeAAMUpdater-1.0", "\"C:\\Program Files (x86)\\Common Files\\Adobe\\OOBE\\PDApp\\UWA\\UpdaterStartupUtility.exe\"");
        demo.StringValue(Machine32RunKey, "iTunesHelper", "\"C:\\Program Files\\iTunes\\iTunesHelper.exe\"");

        // StartupApproved like Task Manager writes it: 02 = enabled, 03 = disabled (with the time it was disabled)
        byte[] enabled = [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var disabled = new byte[12];
        disabled[0] = 3;
        BitConverter.GetBytes(demo.Ago(26).ToFileTime()).CopyTo(disabled, 4);
        demo.Value(ApprovedKey, RegistryValue.Binary("OneDrive", enabled));
        demo.Value(ApprovedKey, RegistryValue.Binary("Spotify", disabled));
        demo.Value(ApprovedKey, RegistryValue.Binary("Discord", enabled));
        demo.Value(ApprovedKey, RegistryValue.Binary("ThixCleaner", enabled));
        demo.Value(MachineApprovedKey, RegistryValue.Binary("SecurityHealth", enabled));
        demo.Value(MachineApprovedKey, RegistryValue.Binary("RtkAudUniversal", enabled));

        demo.File(MachinePath.Combine(demo.Path(KnownFolder.Startup), "Notizen.lnk"), 2 * KB, 120);
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.CommonStartup), "Druckerhilfe.lnk"), 2 * KB, 400);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.StartMenu), "Programs"), 12, 30 * KB, "Programm {0}.lnk", 20, 400);
    }
}
