using ThixCleaner.Core.Business;
using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// The registry of "ANNA-PC" and the leftovers of "Annas MacBook Pro": besides what the base of the demo has (DemoMachine.Windows.cs, .Mac.cs),
/// more of every kind of problem – and next to them the cases the scan must leave alone (a variable that expands to a program that is there, a
/// program on a USB stick or a share, a host program, a shortcut whose target cannot be read, an app Spotlight finds elsewhere).
/// </summary>
public static partial class DemoMachine
{
    static partial void SeedRegistry(DemoBuilder demo)
    {
        if (!demo.IsWindows)
        {
            return;
        }

        const string appPaths = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        const string appPaths32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths";
        const string sharedDlls32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs";
        const string muiCache = RegistryScanService.MuiCacheKey;
        var profile = demo.Path(KnownFolder.UserProfile);
        var local = demo.Path(KnownFolder.LocalAppData);
        var programFiles = demo.Path(KnownFolder.ProgramFiles);

        // App Paths: iTunes went, 7-Zip is there (written with a variable)
        demo.StringValue(RegistryPath.Combine(appPaths32, "iTunes.exe"), "", @"C:\Program Files\iTunes\iTunes.exe");
        demo.Value(RegistryPath.Combine(appPaths, "7z.exe"), RegistryValue.ExpandString("", @"%ProgramFiles%\7-Zip\7z.exe"));

        // SharedDLLs (32-bit): a licence DLL of the old vendor
        demo.DWordValue(sharedDlls32, @"C:\Program Files (x86)\Common Files\OldVendor\license.dll", 2);

        // an old tool of the user: its uninstall entry and its updater at sign-in are left, the program is not
        var oldTool = MachinePath.Combine(local, @"Programs\OldTool");
        Program(demo, UserUninstallKey, "OldTool", "OldTool 2.4", "2.4.1", "OldVendor", oldTool, $"\"{MachinePath.Combine(oldTool, "unins000.exe")}\"", 48_000, "20240312");
        demo.StringValue(RunKey, "OldTool Updater", $"\"{MachinePath.Combine(oldTool, "updater.exe")}\" --silent");
        // never "missing": a host program, a program on a USB stick, a program that is there written with a variable
        demo.StringValue(RunKey, "Zeitplan-Hilfe", @"rundll32.exe C:\Program Files\OldVendor\helper.dll,Start");
        demo.StringValue(RunKey, "PortableSync", @"E:\Portable\Sync\sync.exe -tray");
        demo.Value(RunKey, RegistryValue.ExpandString("7-Zip Hilfe", @"%ProgramFiles%\7-Zip\7z.exe"));

        // MUI cache: installers and tools that are gone – and one on a share and one on a stick, which are never called missing
        foreach (var (program, name) in new[]
                 {
                     (MachinePath.Combine(profile, @"Downloads\Zoom_Installer.exe"), "Zoom Installer"),
                     (MachinePath.Combine(local, @"Temp\7zS4A1C\setup.exe"), "Setup"),
                     (@"D:\Tools\HWiNFO64.exe", "HWiNFO64"),
                     (@"\\NAS\Software\Setup.exe", "Setup"),
                     (@"E:\Portable\Firefox\FirefoxPortable.exe", "Firefox Portable"),
                 })
        {
            demo.StringValue(muiCache, program + ".FriendlyAppName", name);
        }

        demo.StringValue(muiCache, @"D:\Tools\HWiNFO64.exe.ApplicationCompany", "REALiX");
        demo.StringValue(muiCache, "@%SystemRoot%\\system32\\shell32.dll,-22072", "Systemsteuerung");

        // file extensions: a program that is gone, and one the machine knows
        demo.StringValue(@"HKCU\Software\Classes\.phototool", "", "PhotoTool.Image");
        demo.StringValue(@"HKCU\Software\Classes\.log", "", "txtfile");
        demo.StringValue(@"HKLM\SOFTWARE\Classes\.log", "", "txtfile");

        // shortcuts: on the desktop and in the Start menu, some pointing into nothing (the table stands in for reading the .lnk files)
        var desktop = demo.Path(KnownFolder.Desktop);
        var startMenu = demo.Path(KnownFolder.StartMenu, "Programs");
        var commonStartMenu = demo.Path(KnownFolder.CommonStartMenu, "Programs");
        foreach (var (shortcut, target) in new[]
                 {
                     (MachinePath.Combine(desktop, "Photoshop 2023.lnk"), @"C:\Program Files\Adobe\Adobe Photoshop 2023\Photoshop.exe"),
                     (MachinePath.Combine(desktop, "Steam.lnk"), @"C:\Program Files (x86)\Steam\steam.exe"),
                     (MachinePath.Combine(desktop, "VLC media player.lnk"), MachinePath.Combine(programFiles, @"VideoLAN\VLC\vlc.exe")),
                     (MachinePath.Combine(desktop, "Firefox.lnk"), MachinePath.Combine(programFiles, @"Mozilla Firefox\firefox.exe")),
                     (MachinePath.Combine(desktop, "Spiele (USB).lnk"), @"E:\Spiele\Launcher.exe"),
                     (MachinePath.Combine(desktop, "NAS.lnk"), @"\\NAS\Daten"),
                     (MachinePath.Combine(startMenu, @"OldTool\OldTool.lnk"), MachinePath.Combine(oldTool, "OldTool.exe")),
                     (MachinePath.Combine(startMenu, @"OldTool\OldTool deinstallieren.lnk"), MachinePath.Combine(oldTool, "unins000.exe")),
                     (MachinePath.Combine(startMenu, "7-Zip File Manager.lnk"), @"%ProgramFiles%\7-Zip\7z.exe"),
                     (MachinePath.Combine(commonStartMenu, @"iTunes\iTunes.lnk"), @"C:\Program Files\iTunes\iTunes.exe"),
                     (MachinePath.Combine(commonStartMenu, "Windows-Tools.lnk"), @"%windir%\system32\control.exe"),
                 })
        {
            demo.File(shortcut, 2 * KB, 200);
            ShortcutTargets.Define(demo.Files, shortcut, target);
        }

        // a shortcut whose target the shell cannot name (an installer's advertised shortcut): it has no entry in the table
        demo.File(MachinePath.Combine(commonStartMenu, "Acrobat Reader.lnk"), 3 * KB, 300);
    }

    static partial void SeedLeftovers(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            return;
        }

        var support = demo.Path(KnownFolder.ApplicationSupport);
        var caches = demo.Path(KnownFolder.LibraryCaches);
        var preferences = demo.Path(KnownFolder.Preferences);
        var containers = demo.Path(KnownFolder.Containers);
        var library = demo.Path(KnownFolder.Library);

        // the old photo tool left more than the base shows: web data, logs
        demo.Junk(MachinePath.Combine(library, "HTTPStorages", "com.oldvendor.PhotoTool"), 6, 3 * MB, "data{0}", 220, 300);
        demo.Junk(MachinePath.Combine(library, "WebKit", "com.oldvendor.PhotoTool", "WebsiteData"), 12, 18 * MB, "store{0}.db", 220, 300);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.LibraryLogs), "com.oldvendor.PhotoTool"), 8, 6 * MB, "PhotoTool-{0}.log", 220, 300);

        // WhatsApp (moved to the phone only): a big sandbox container
        demo.Junk(MachinePath.Combine(containers, "net.whatsapp.WhatsApp", "Data/Library/Application Support"), 60, 1300 * MB, "media{0}.bin", 90, 160);
        demo.Text(MachinePath.Combine(preferences, "net.whatsapp.WhatsApp.plist"), "<plist version=\"1.0\"><dict/></plist>", 90);
        demo.File(MachinePath.Combine(library, "Saved Application State", "net.whatsapp.WhatsApp.savedState", "windows.plist"), 40 * KB, 90);

        // Skype: caches, preferences, cookies
        demo.Junk(MachinePath.Combine(caches, "com.skype.skype"), 40, 210 * MB, "cache{0}", 150, 400);
        demo.Text(MachinePath.Combine(preferences, "com.skype.skype.plist"), "<plist version=\"1.0\"><dict/></plist>", 400);
        demo.File(MachinePath.Combine(library, "HTTPStorages", "com.skype.skype.binarycookies"), 12 * KB, 400);
        demo.Junk(MachinePath.Combine(support, "com.skype.skype"), 10, 35 * MB, "state{0}.db", 150, 400);

        // Zoom (us.zoom.xos): its preferences next to the cache of the base
        demo.Text(MachinePath.Combine(preferences, "us.zoom.xos.plist"), "<plist version=\"1.0\"><dict/></plist>", 60);

        // never leftovers: an app Spotlight finds outside the Applications folders, a helper of an installed app, Apple's own
        demo.Junk(MachinePath.Combine(caches, "com.readdle.PDFExpert-Mac"), 12, 40 * MB, "page{0}.cache", 1, 20);
        demo.Text(MachinePath.Combine(preferences, "com.readdle.PDFExpert-Mac.plist"), "<plist version=\"1.0\"><dict/></plist>", 2);
        demo.Answer("mdfind", CommandLine.Join([LeftoverService.SpotlightQuery("com.readdle.PDFExpert-Mac")]),
            "/Users/anna/Downloads/PDF Expert.app\n");
        demo.Junk(MachinePath.Combine(caches, "com.google.Chrome.helper"), 6, 12 * MB, "helper{0}", 1, 10);
        demo.Text(MachinePath.Combine(preferences, "com.apple.finder.plist"), "<plist version=\"1.0\"><dict/></plist>", 1);
    }
}
