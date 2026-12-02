using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// "Speicher" and "Duplikate" on the demo computer: big folders and files of every category (videos, an ISO, installers, archives, a game in the
/// program folder, the page file), a junction / symbolic link that is never entered, a folder that cannot be read, and duplicates – copies of the
/// holiday photos, a contract three times, files with the same name but another content, files of the same size but another content, a hidden copy.
/// </summary>
public static partial class DemoMachine
{
    static partial void SeedDisk(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            SeedWindowsDisk(demo);
        }
        else
        {
            SeedMacDisk(demo);
        }
    }

    static partial void SeedDuplicates(DemoBuilder demo)
    {
        var pictures = demo.Path(KnownFolder.Pictures);
        var documents = demo.Path(KnownFolder.Documents);
        var downloads = demo.Path(KnownFolder.Downloads);
        var extension = demo.IsWindows ? "jpg" : "HEIC";
        var baseSize = demo.IsWindows ? 3800 : 2900;

        // the holiday photos get a content of their own (the base seed made them unique by path) – and copies of a dozen of them
        for (var number = 2001; number <= 2060; number++)
        {
            if (number is 2041 or 2042)
            {
                continue; // the base seed made these two duplicates already
            }

            var size = (baseSize + number % 7 * 100) * KB;
            demo.File(MachinePath.Combine(pictures, "Urlaub 2025", $"IMG_{number}.{extension}"), size, 140, sameAs: $"urlaub-{number}");
            if (number <= 2012)
            {
                demo.File(MachinePath.Combine(pictures, "Urlaub 2025 Kopie", $"IMG_{number}.{extension}"), size, 21, sameAs: $"urlaub-{number}");
            }

            if (number is 2005 or 2006 or 2007)
            {
                demo.File(MachinePath.Combine(downloads, $"IMG_{number}.{extension}"), size, 48, sameAs: $"urlaub-{number}");
            }
        }

        // a hidden copy (skipped while "Versteckte überspringen" is on)
        demo.File(MachinePath.Combine(pictures, ".Vorschau", $"IMG_2001.{extension}"), (baseSize + 2001 % 7 * 100) * KB, 20, sameAs: "urlaub-2001",
            attributes: FileAttributes.Hidden);
        demo.Files.AddFolder(MachinePath.Combine(pictures, ".Vorschau"), demo.Ago(20), FileAttributes.Hidden);

        // a contract three times, an old copy of the application
        demo.File(MachinePath.Combine(documents, "Verträge", "Mietvertrag.pdf"), 2400 * KB, 300, sameAs: "Mietvertrag");
        demo.File(MachinePath.Combine(downloads, "Mietvertrag.pdf"), 2400 * KB, 90, sameAs: "Mietvertrag");
        demo.File(MachinePath.Combine(downloads, "Mietvertrag (1).pdf"), 2400 * KB, 30, sameAs: "Mietvertrag");
        demo.File(MachinePath.Combine(documents, "Präsentation Q3.pptx"), 18 * MB, 70, sameAs: "Praesentation");
        demo.File(MachinePath.Combine(downloads, "Präsentation Q3.pptx"), 18 * MB, 65, sameAs: "Praesentation");

        // the same name, another content (only the criterion "Name" takes them) – the same size, another content (only "Größe" takes them)
        demo.File(MachinePath.Combine(documents, "Lebenslauf.pdf"), 1300 * KB, 200, sameAs: "Lebenslauf-alt");
        demo.File(MachinePath.Combine(downloads, "Lebenslauf.pdf"), 1450 * KB, 12, sameAs: "Lebenslauf-neu");
        demo.File(MachinePath.Combine(pictures, "Scans", "Scan_001.png"), 6 * MB, 80, sameAs: "Scan-1");
        demo.File(MachinePath.Combine(pictures, "Scans", "Scan_002.png"), 6 * MB, 80, sameAs: "Scan-2");

        // a link inside the pictures (never followed)
        demo.Link(MachinePath.Combine(pictures, demo.IsWindows ? "OneDrive-Bilder" : "iCloud-Bilder"),
            demo.IsWindows ? @"C:\Users\Anna\OneDrive\Bilder" : "/Users/anna/Library/Mobile Documents/com~apple~CloudDocs/Bilder");
    }

    private static void SeedWindowsDisk(DemoBuilder demo)
    {
        var profile = demo.Path(KnownFolder.UserProfile);
        var videos = demo.Path(KnownFolder.Videos);
        var downloads = demo.Path(KnownFolder.Downloads);
        var documents = demo.Path(KnownFolder.Documents);

        demo.Junk(MachinePath.Combine(videos, "Urlaub Kroatien"), 9, 14_600 * MB, "GX01000{0}.MP4", 120, 125);
        demo.File(MachinePath.Combine(downloads, "ubuntu-24.04.1-desktop-amd64.iso"), 5900 * MB, 95);
        demo.File(MachinePath.Combine(downloads, "Adobe_Premiere_Pro_Installer.exe"), 2100 * MB, 130);
        demo.File(MachinePath.Combine(downloads, "Office_Setup_x64.exe"), 7 * MB, 160);
        demo.File(MachinePath.Combine(downloads, "GoogleDriveSetup.msi"), 300 * MB, 210);
        demo.File(MachinePath.Combine(documents, "Handy-Sicherung 2024.zip"), 11_800 * MB, 330);
        demo.Junk(MachinePath.Combine(documents, "Steuer 2025"), 24, 380 * MB, "Beleg-{0}.pdf", 20, 60);
        demo.File(MachinePath.Combine(profile, @"AppData\Local\Docker\wsl\disk\docker_data.vhdx"), 38 * GB, 2);
        // a game of GOG Galaxy (not Steam: Steam's folder is gone on purpose – its uninstall entry, Run value and shortcut are orphans of the demo)
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.ProgramFilesX86), @"GOG Galaxy\Games\Cyberpunk 2077\archive\pc\content"), 24, 64 * GB,
            "basegame_{0}.archive", 200, 200);
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.ProgramFilesX86), @"GOG Galaxy\GalaxyClient.exe"), 4 * MB, 30);

        // the page file and the hibernation file: in use, system files – never removed
        demo.File(@"C:\pagefile.sys", 8 * GB, 0.5, attributes: FileAttributes.Hidden | FileAttributes.System);
        demo.InUse(@"C:\pagefile.sys");
        demo.File(@"C:\hiberfil.sys", 12_700 * MB, 0.5, attributes: FileAttributes.Hidden | FileAttributes.System);
        demo.InUse(@"C:\hiberfil.sys");
        demo.Files.AddFolder(@"C:\System Volume Information", demo.Ago(400), FileAttributes.Hidden | FileAttributes.System);
        demo.NeedsAdmin(@"C:\System Volume Information");

        // a junction to the films on D: (listed, never entered)
        demo.Link(MachinePath.Combine(videos, "Filme auf D"), @"D:\Filme");
    }

    private static void SeedMacDisk(DemoBuilder demo)
    {
        var home = demo.Path(KnownFolder.Home);
        var downloads = demo.Path(KnownFolder.Downloads);
        var documents = demo.Path(KnownFolder.Documents);

        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Videos), "Urlaub Kroatien"), 9, 14_600 * MB, "GX01000{0}.MP4", 120, 125);
        demo.File(MachinePath.Combine(downloads, "ubuntu-24.04.1-desktop-arm64.iso"), 5600 * MB, 95);
        demo.File(MachinePath.Combine(downloads, "Install Adobe Premiere Pro.dmg"), 2100 * MB, 130);
        demo.File(MachinePath.Combine(documents, "iPhone-Sicherung 2024.zip"), 11_800 * MB, 330);
        demo.Junk(MachinePath.Combine(documents, "Steuer 2025"), 24, 380 * MB, "Beleg-{0}.pdf", 20, 60);
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.Containers), "com.docker.docker/Data/vms/0/data/Docker.raw"), 38 * GB, 2);
        // Docker Desktop is installed (its container is no app leftover)
        demo.Text(MachinePath.Combine(demo.Path(KnownFolder.Applications), "Docker.app/Contents/Info.plist"), InfoPlist("com.docker.docker", "Docker", "4.36.0", "Docker"), 40);
        demo.File(MachinePath.Combine(demo.Path(KnownFolder.Applications), "Docker.app/Contents/MacOS/Docker"), 2 * MB, 40);
        demo.Junk(MachinePath.Combine(demo.Path(KnownFolder.Library), "Developer/Xcode/iOS DeviceSupport/iPhone15,2 18.1 (22B83)/Symbols"), 40, 6800 * MB,
            "dyld_shared_cache_{0}", 60, 60);

        // macOS itself takes its space on the system volume (counted, never removable)
        demo.File("/System/Library/dyld/dyld_shared_cache_arm64e", 4300 * MB, 300);
        demo.File("/System/Library/dyld/dyld_shared_cache_x86_64", 3100 * MB, 300);
        demo.File("/System/Library/Fonts/Apple Color Emoji.ttc", 190 * MB, 300);

        // the sleep image: a system file in a protected tree
        demo.File("/private/var/vm/sleepimage", 8 * GB, 0.5, attributes: FileAttributes.System);
        demo.NeedsAdmin("/private/var/vm");

        // a symbolic link to the projects on the backup volume (listed, never entered)
        demo.Link(MachinePath.Combine(home, "Projekte"), "/Volumes/Backup/Projekte");
    }
}
