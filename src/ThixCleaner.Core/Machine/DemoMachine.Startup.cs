using System.Text;
using ThixCleaner.Core.Business;
using static ThixCleaner.Core.Machines.DemoBuilder;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// "Autostart", "Programme", "Software-Updates" on the demo computers: real shortcuts in the startup folders, RunOnce, a disabled 32-bit entry, the
/// scheduled tasks schtasks tells (German header), the login items of System Events; more uninstall entries (an orphaned one, hidden system
/// components and updates, ThixCleaner itself), app bundles with leftovers; what winget (a German table with a shortened name), Homebrew and mas answer.
/// </summary>
public static partial class DemoMachine
{
    private const string UserRunOnceKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Machine32ApprovedKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string UserFolderApprovedKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    private const string CommonFolderApprovedKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    static partial void SeedStartup(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            SeedWindowsStartupExtras(demo);
        }
        else
        {
            SeedMacStartup(demo);
        }
    }

    static partial void SeedPrograms(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            SeedWindowsProgramExtras(demo);
        }
        else
        {
            SeedMacPrograms(demo);
        }
    }

    static partial void SeedUpdates(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            demo.Commands.Install("winget", demo.Path(KnownFolder.LocalAppData, @"Microsoft\WindowsApps\winget.exe"));
            demo.Answer("winget", "upgrade --include-unknown", WingetUpgradeTable());
            demo.Answer("winget", "upgrade --id", "Gefunden: Paket [Id] Version\r\nDer Installer-Hash wurde erfolgreich überprüft.\r\nPaketinstallation wird gestartet...\r\nErfolgreich installiert\r\n");
            return;
        }

        demo.Answer("brew", "outdated --json=v2", """
            {
              "formulae": [
                { "name": "git", "installed_versions": ["2.47.0"], "current_version": "2.47.1", "pinned": false, "pinned_version": null },
                { "name": "node", "installed_versions": ["23.1.0"], "current_version": "23.3.0", "pinned": false, "pinned_version": null },
                { "name": "python@3.12", "installed_versions": ["3.12.7"], "current_version": "3.12.8", "pinned": true, "pinned_version": "3.12.7" }
              ],
              "casks": [
                { "name": "firefox", "installed_versions": ["133.0"], "current_version": "133.0.3" },
                { "name": "visual-studio-code", "installed_versions": ["1.95.3"], "current_version": "1.96.0" }
              ]
            }
            """);
        demo.Answer("brew", "upgrade", "==> Upgrading 1 outdated package:\n==> Pouring …\n");
        demo.Commands.Install("mas", "/opt/homebrew/bin/mas");
        demo.Answer("mas", "outdated", "497799835 Xcode (16.1 -> 16.2)\n803453959 Slack for Desktop (4.41.97 -> 4.41.105)\n");
        demo.Answer("mas", "upgrade", "==> Downloading Xcode\n==> Installed Xcode\n");
    }

    // ---- Windows ----------------------------------------------------------------------------------------------------

    private static void SeedWindowsStartupExtras(DemoBuilder demo)
    {
        var windows = demo.Path(KnownFolder.Windows);
        var local = demo.Path(KnownFolder.LocalAppData);
        demo.File(MachinePath.Combine(windows, @"System32\notepad.exe"), 360 * KB, 400);
        demo.File(MachinePath.Combine(local, @"Microsoft\OneDrive\24.226.1110.0004\OneDriveSetup.exe"), 52 * MB, 9);

        // the shortcuts of the startup folders are real ones (their target is read like on a real computer)
        demo.Bytes(MachinePath.Combine(demo.Path(KnownFolder.Startup), "Notizen.lnk"),
            ShortcutFile.Build(MachinePath.Combine(windows, @"System32\notepad.exe"), "\"" + demo.Path(KnownFolder.Desktop, "Notizen.txt") + "\""), 120);
        var canon = @"C:\Program Files\Canon\Druckerhilfe\CNMNPUT.exe";
        demo.File(canon, 3 * MB, 400);
        demo.Bytes(MachinePath.Combine(demo.Path(KnownFolder.CommonStartup), "Druckerhilfe.lnk"), ShortcutFile.Build(canon, "/background"), 400);
        demo.Text(MachinePath.Combine(demo.Path(KnownFolder.Startup), "desktop.ini"), "[.ShellClassInfo]\r\n", 400);

        demo.StringValue(UserRunOnceKey, "Uninstall 24.201.1006.0005",
            $"{MachinePath.Combine(local, @"Microsoft\OneDrive\24.226.1110.0004\OneDriveSetup.exe")} /uninstall /silent");

        byte[] enabled = [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var disabled = new byte[12];
        disabled[0] = 3;
        BitConverter.GetBytes(demo.Ago(61).ToFileTime()).CopyTo(disabled, 4);
        demo.Value(Machine32ApprovedKey, RegistryValue.Binary("iTunesHelper", disabled));
        demo.Value(UserFolderApprovedKey, RegistryValue.Binary("Notizen.lnk", enabled));
        demo.Value(CommonFolderApprovedKey, RegistryValue.Binary("Druckerhilfe.lnk", enabled));

        demo.File(@"C:\Program Files (x86)\Google\Update\GoogleUpdate.exe", 160 * KB, 30);
        demo.File(@"C:\Program Files (x86)\Common Files\Adobe\ARM\1.0\AdobeARM.exe", 1200 * KB, 200);
        demo.Answer("schtasks", "/query", ScheduledTasksCsv());
        SeedPackagedApps(demo);
    }

    /// <summary>
    /// The packaged apps of Get-AppxPackage with their manifests: the new Teams starts with Windows (State 2), the Xbox app was switched off in Task
    /// Manager (State 1), the calculator has no startup task.
    /// </summary>
    private static void SeedPackagedApps(DemoBuilder demo)
    {
        const string apps = @"C:\Program Files\WindowsApps";
        const string microsoft = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
        (string Name, string FamilyName, string FullName, string Manifest, string? Program, long Bytes, int? State)[] packages =
        [
            ("MSTeams", "MSTeams_8wekyb3d8bbwe", "MSTeams_24295.605.3225.8804_x64__8wekyb3d8bbwe",
                PackageManifest("MSTeams", "Microsoft Teams", "MSTeams", "ms-teams.exe", "desktop", "TeamsTfwStartupTask", "true", "Microsoft Teams", "msteams_autostarter.exe"),
                "msteams_autostarter.exe", 420 * KB, 2),
            ("Microsoft.GamingApp", "Microsoft.GamingApp_8wekyb3d8bbwe", "Microsoft.GamingApp_2411.1001.12.0_x64__8wekyb3d8bbwe",
                PackageManifest("Microsoft.GamingApp", "Xbox", "Microsoft.Xbox.App", "XboxPcApp.exe", "uap5", "Xbox.App.Tasks.FullTrustComponent", "false", "Xbox", "XboxPcTray.exe"),
                "XboxPcTray.exe", 2 * MB, 1),
            ("Microsoft.WindowsCalculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe", "Microsoft.WindowsCalculator_11.2410.0.0_x64__8wekyb3d8bbwe",
                PackageManifest("Microsoft.WindowsCalculator", "Rechner", "App", "CalculatorApp.exe", "", "", "", "", ""), null, 0, null),
        ];

        var json = new StringBuilder("[");
        foreach (var (name, familyName, fullName, manifest, program, bytes, state) in packages)
        {
            var folder = MachinePath.Combine(apps, fullName);
            json.Append(json.Length > 1 ? "," : "").Append(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["name"] = name, ["familyName"] = familyName, ["fullName"] = fullName, ["location"] = folder, ["publisher"] = microsoft,
            }));
            // like the manifests of real packages: UTF-8 with its byte order mark
            demo.Bytes(MachinePath.Combine(folder, AppPackages.ManifestName), [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(manifest)], 20);
            if (program is not null)
            {
                demo.File(MachinePath.Combine(folder, program), bytes, 20);
            }

            if (state is { } number && ManifestTaskId(manifest) is { } taskId)
            {
                demo.DWordValue(StartupService.PackagedStateKey(familyName, taskId), StartupService.PackagedStateValue, number);
            }
        }

        demo.Commands.Install("powershell", MachinePath.Combine(demo.Path(KnownFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe"));
        demo.Answer("powershell", CommandLine.Join(AppPackages.ListArguments), json.Append(']').ToString());
    }

    /// <summary>An AppxManifest.xml with one application and – when <paramref name="taskId"/> is given – its startup task in the namespace <paramref name="prefix"/>.</summary>
    private static string PackageManifest(string identity, string displayName, string appId, string appExecutable, string prefix, string taskId, string enabled,
        string taskName, string taskExecutable)
    {
        var extension = taskId.Length == 0 ? ""
            : $"""
                      <Extensions>
                        <{prefix}:Extension Category="windows.startupTask" Executable="{taskExecutable}" EntryPoint="Windows.FullTrustApplication">
                          <{prefix}:StartupTask TaskId="{taskId}" Enabled="{enabled}" DisplayName="{taskName}" />
                        </{prefix}:Extension>
                      </Extensions>
              """;
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5" xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10">
              <Identity Name="{identity}" Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US" Version="1.0.0.0" />
              <Properties>
                <DisplayName>{displayName}</DisplayName>
                <PublisherDisplayName>Microsoft Corporation</PublisherDisplayName>
              </Properties>
              <Applications>
                <Application Id="{appId}" Executable="{appExecutable}" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="{displayName}" Description="{displayName}" BackgroundColor="transparent" />
            {extension}
                </Application>
              </Applications>
            </Package>
            """;
    }

    private static string? ManifestTaskId(string manifest) => AppPackages.ReadManifest(manifest)?.StartupTasks.FirstOrDefault()?.TaskId;

    /// <summary>What "schtasks /query /fo csv /v" says on a German Windows: the header before every folder, one row per trigger.</summary>
    private static string ScheduledTasksCsv()
    {
        string[] header =
        [
            "HostName", "Aufgabenname", "Nächste Laufzeit", "Status", "Anmeldemodus", "Letzte Laufzeit", "Letztes Ergebnis", "Autor", "Auszuführende Aufgabe",
            "Starten in", "Kommentar", "Status der geplanten Aufgabe", "Leerlaufzeit", "Energieverwaltung", "Als Benutzer ausführen",
            "Geplante Aufgabe löschen, falls nicht erneut geplant", "Aufgabe beenden, falls sie X Std. und X Min. ausgeführt wird", "Zeitplan", "Zeitplantyp",
            "Startzeit", "Startdatum", "Enddatum", "Tage", "Monate", "Wiederholen: Alle", "Wiederholen: Bis: Zeit", "Wiederholen: Bis: Dauer",
            "Wiederholen: Beenden, falls aktiv",
        ];
        string Row(string name, string status, string author, string command, string state, string runAs, string type) => Csv(
        [
            "ANNA-PC", name, "N/V", status, "Nur interaktiv", "30.11.2026 08:02:11", "0", author, command, "N/V", "N/V", state, "Deaktiviert", "",
            runAs, "Deaktiviert", "72:00:00", "Planungsdaten sind in diesem Format nicht verfügbar.", type, "N/V", "N/V", "N/V", "N/V", "N/V", "N/V", "N/V",
            "N/V", "N/V",
        ]);

        var text = new StringBuilder("\r\n");
        text.Append(Csv(header));
        text.Append(Row(@"\GoogleUpdateTaskMachineCore{9C1B5D2A-7A44-4C5E-9E1B-2D4F1A0B6E31}", "Bereit", "Google LLC",
            "\"C:\\Program Files (x86)\\Google\\Update\\GoogleUpdate.exe\" /c", "Aktiviert", "SYSTEM", "Bei Anmeldung"));
        text.Append(Row(@"\GoogleUpdateTaskMachineCore{9C1B5D2A-7A44-4C5E-9E1B-2D4F1A0B6E31}", "Bereit", "Google LLC",
            "\"C:\\Program Files (x86)\\Google\\Update\\GoogleUpdate.exe\" /c", "Aktiviert", "SYSTEM", "Täglich"));
        text.Append(Row(@"\Adobe Acrobat Update Task", "Bereit", "Adobe Systems Incorporated",
            "C:\\Program Files (x86)\\Common Files\\Adobe\\ARM\\1.0\\AdobeARM.exe", "Aktiviert", "INTERAKTIV", "Bei Anmeldung"));
        text.Append(Row(@"\OneDrive Reporting Task-S-1-5-21-3623811015-3361044348-30300820-1001", "Bereit", "Microsoft Corporation",
            "%localappdata%\\Microsoft\\OneDrive\\OneDriveStandaloneUpdater.exe /reporting", "Aktiviert", "Anna", "Täglich"));
        text.Append(Row(@"\Zoom Updater", "Deaktiviert", "Zoom Video Communications, Inc.",
            "C:\\Users\\Anna\\AppData\\Roaming\\Zoom\\bin\\ZoomUpdater.exe /autoupdate", "Deaktiviert", "Anna", "Bei Anmeldung"));
        text.Append("\r\n");
        text.Append(Csv(header));
        text.Append(Row(@"\Microsoft\Windows\Application Experience\StartupAppTask", "Bereit", "Microsoft Corporation",
            "%windir%\\system32\\rundll32.exe Startupscan.dll,SusRunTask", "Aktiviert", "Anna", "Bei Anmeldung"));
        return text.ToString();
    }

    private static string Csv(IEnumerable<string> fields) => string.Join(',', fields.Select(field => "\"" + field.Replace("\"", "\"\"") + "\"")) + "\r\n";

    private static void SeedWindowsProgramExtras(DemoBuilder demo)
    {
        var local = demo.Path(KnownFolder.LocalAppData);
        var programFiles = demo.Path(KnownFolder.ProgramFiles);
        // the vendor's uninstallers start through the shell (PowerShell Start-Process); the demo's answers "done"
        demo.Commands.Install("powershell", MachinePath.Combine(demo.Path(KnownFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe"));
        demo.File(MachinePath.Combine(programFiles, @"VideoLAN\VLC\uninstall.exe"), 190 * KB, 300);
        demo.File(MachinePath.Combine(programFiles, @"Common Files\Microsoft Shared\ClickToRun\OfficeClickToRun.exe"), 12 * MB, 30);
        demo.File(@"C:\Program Files (x86)\Adobe\Acrobat Reader DC\Reader\AcroRd32.exe", 3 * MB, 160);
        demo.File(MachinePath.Combine(local, @"Programs\Microsoft VS Code\unins000.exe"), 3 * MB, 10);
        demo.File(MachinePath.Combine(local, @"Programs\ThixCleaner\ThixCleaner.exe"), 42 * MB, 1);

        Program(demo, UserUninstallKey, "ThixCleaner", "ThixCleaner", "1.0.0", "Matthias Schmoldt", MachinePath.Combine(local, @"Programs\ThixCleaner"),
            $"\"{MachinePath.Combine(local, @"Programs\ThixCleaner\ThixCleaner.exe")}\" --uninstall", 43_000, "20261129");

        var chrome = MachinePath.Combine(programFiles, @"Google\Chrome\Application");
        demo.File(MachinePath.Combine(chrome, "chrome.exe"), 3 * MB, 12);
        demo.File(MachinePath.Combine(chrome, @"131.0.6778.86\Installer\setup.exe"), 6 * MB, 12);
        Program(demo, UninstallKey, "Google Chrome", "Google Chrome", "131.0.6778.86", "Google LLC", chrome,
            $"\"{MachinePath.Combine(chrome, @"131.0.6778.86\Installer\setup.exe")}\" --uninstall --channel=stable --system-level --verbose-logging", 560_000, "20261118");

        var notepad = MachinePath.Combine(programFiles, "Notepad++");
        demo.File(MachinePath.Combine(notepad, "notepad++.exe"), 6 * MB, 50);
        demo.File(MachinePath.Combine(notepad, "uninstall.exe"), 260 * KB, 50);
        Program(demo, UninstallKey, "Notepad++", "Notepad++ (64-bit x64)", "8.7.1", "Notepad++ Team", notepad,
            MachinePath.Combine(notepad, "uninstall.exe"), 15_000, "20261010");
        demo.StringValue(RegistryPath.Combine(UninstallKey, "Notepad++"), "QuietUninstallString", $"\"{MachinePath.Combine(notepad, "uninstall.exe")}\" /S");

        var realtek = MachinePath.Combine(programFiles, @"Realtek\Audio\HDA");
        var realtekSetup = @"C:\Program Files (x86)\InstallShield Installation Information\{F132AF7F-7BCA-4EDE-8A7C-958108FE7DBC}\setup.exe";
        demo.File(realtekSetup, 1200 * KB, 400);
        Program(demo, UninstallKey, "{F132AF7F-7BCA-4EDE-8A7C-958108FE7DBC}", "Realtek High Definition Audio Driver", "6.0.9549.1", "Realtek Semiconductor Corp.",
            realtek, $"\"{realtekSetup}\" -runfromtemp -l0x0407 -removeonly", 42_000, "20250214");

        var redistributable = @"C:\ProgramData\Package Cache\{5af95fd8-a22e-458f-acee-c61bd787178e}\VC_redist.x64.exe";
        demo.File(redistributable, 25 * MB, 120);
        Program(demo, Uninstall32Key, "{5af95fd8-a22e-458f-acee-c61bd787178e}", "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.40.33810", "14.40.33810.0",
            "Microsoft Corporation", "", $"\"{redistributable}\" /uninstall", 20_500, "20260420");

        // the entry of a program whose folder was deleted by hand: "Eintrag entfernen"
        Program(demo, Uninstall32Key, "OldTool_is1", "OldTool 2.1", "2.1.0", "OldVendor GmbH", @"C:\Program Files (x86)\OldTool\",
            "\"C:\\Program Files (x86)\\OldTool\\unins000.exe\"", 38_000, "20230305");

        // hidden: a component of the system and an update of a program
        Program(demo, UninstallKey, "{1FC1A6C2-576E-489A-9B4A-92D21F542136}", "Microsoft Update Health Tools", "5.72.0.0", "Microsoft Corporation", "",
            "MsiExec.exe /X{1FC1A6C2-576E-489A-9B4A-92D21F542136}", 1_100, "20260301");
        demo.DWordValue(RegistryPath.Combine(UninstallKey, "{1FC1A6C2-576E-489A-9B4A-92D21F542136}"), "SystemComponent", 1);
        var update = RegistryPath.Combine(UninstallKey, "{90160000-0011-0000-1000-0000000FF1CE}_Office16.PROPLUS_{KB5002623}");
        demo.StringValue(update, "DisplayName", "Sicherheitsupdate für Microsoft Office 2016 (KB5002623)");
        demo.StringValue(update, "ParentKeyName", "Office16.PROPLUS");
        demo.StringValue(update, "ReleaseType", "Security Update");
    }

    /// <summary>"winget upgrade" on a German Windows: progress first, the table (a name shortened with "…"), the count, a second table of packages that need explicit targeting.</summary>
    private static string WingetUpgradeTable()
    {
        (string Name, string Id, string Version, string Available)[] rows =
        [
            ("Mozilla Firefox (x64 de)", "Mozilla.Firefox.de", "133.0", "133.0.3"),
            ("7-Zip 24.08 (x64)", "7zip.7zip", "24.08", "24.09"),
            ("VLC media player", "VideoLAN.VLC", "3.0.20", "3.0.21"),
            ("Microsoft Visual Studio Code (User)", "Microsoft.VisualStudioCode", "1.95.3", "1.96.0"),
            ("Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.40.33810", "Microsoft.VCRedist.2015+.x64", "14.40.33810.0", "14.42.34433.0"),
            ("Spotify", "Spotify.Spotify", "Unbekannt", "1.2.53.440"),
        ];
        var text = new StringBuilder("   - \r   \\ \r   | \r   / \r                                                                                                                        \r");
        text.Append(Table(rows, nameWidth: 42)).Append("6 Aktualisierungen verfügbar.\r\n\r\n");
        text.Append("Die folgenden Pakete haben ein Upgrade verfügbar, erfordern jedoch eine explizite Ausrichtung für das Upgrade:\r\n");
        text.Append(Table([("Discord", "Discord.Discord", "1.0.9172", "1.0.9175")], nameWidth: 8));
        return text.ToString();
    }

    private static string Table(IReadOnlyList<(string Name, string Id, string Version, string Available)> rows, int nameWidth)
    {
        static string Fit(string text, int width) => text.Length > width ? text[..(width - 1)] + "…" : text.PadRight(width);
        var idWidth = Math.Max(2, rows.Max(row => row.Id.Length)) + 1;
        var versionWidth = Math.Max(7, rows.Max(row => row.Version.Length)) + 1;
        var availableWidth = Math.Max(9, rows.Max(row => row.Available.Length)) + 1;
        var header = Fit("Name", nameWidth + 1) + "ID".PadRight(idWidth) + "Version".PadRight(versionWidth) + "Verfügbar".PadRight(availableWidth) + "Quelle";
        var text = new StringBuilder(header).Append("\r\n").Append(new string('-', header.Length + 2)).Append("\r\n");
        foreach (var (name, id, version, available) in rows)
        {
            text.Append(Fit(name, nameWidth)).Append(' ').Append(id.PadRight(idWidth)).Append(version.PadRight(versionWidth)).Append(available.PadRight(availableWidth))
                .Append("winget\r\n");
        }

        return text.ToString();
    }

    // ---- macOS ------------------------------------------------------------------------------------------------------

    private static void SeedMacStartup(DemoBuilder demo)
    {
        demo.File("/Applications/Spotify.app/Contents/MacOS/SpotifyWebHelper", 6 * MB, 30);
        demo.File(demo.Path(KnownFolder.Library,
            "Google/GoogleSoftwareUpdate/GoogleSoftwareUpdate.bundle/Contents/Resources/GoogleSoftwareUpdateAgent.app/Contents/MacOS/GoogleSoftwareUpdateAgent"), 900 * KB, 90);
        demo.File("/Library/Google/GoogleSoftwareUpdate/GoogleSoftwareUpdate.bundle/Contents/Resources/GoogleSoftwareUpdateAgent.app/Contents/MacOS/GoogleSoftwareUpdateAgent",
            900 * KB, 120);
        demo.Text(MachinePath.Combine(demo.Path(KnownFolder.LaunchAgents), "com.microsoft.update.agent.plist"),
            LaunchAgentPlist("com.microsoft.update.agent", "/Library/Application Support/Microsoft/MAU2.0/Microsoft AutoUpdate.app/Contents/MacOS/Microsoft Update Assistant.app/Contents/MacOS/Microsoft Update Assistant"), 200);
        demo.Answer("osascript", "-l JavaScript", """
            [{"name":"Spotify","path":"/Applications/Spotify.app","hidden":false},{"name":"Slack","path":"/Applications/Slack.app","hidden":true},{"name":"Dropbox","path":"/Applications/Dropbox.app","hidden":false},{"name":"ThixDock","path":"/Users/anna/Applications/ThixDock.app","hidden":true}]
            """);
    }

    private static void SeedMacPrograms(DemoBuilder demo)
    {
        foreach (var (folder, name, bundleId, version, bytes) in new[]
                 {
                     ("/Applications", "ThixCleaner", "info.schmoldt.thixcleaner", "1.0.0", 48 * MB),
                     ("/Applications", "Safari", "com.apple.Safari", "18.1", 30 * MB),
                     ("/Applications", "zoom.us", "us.zoom.xos", "6.2.11", 310 * MB),
                     ("/Applications/Adobe Acrobat DC", "Adobe Acrobat", "com.adobe.Acrobat.Pro", "24.004.20220", 1900 * MB),
                 })
        {
            var bundle = MachinePath.Combine(folder, $"{name}.app");
            demo.Text(MachinePath.Combine(bundle, "Contents/Info.plist"), InfoPlist(bundleId, name, version, name), 40);
            demo.File(MachinePath.Combine(bundle, "Contents/MacOS", name), 2 * MB, 40);
            demo.Junk(MachinePath.Combine(bundle, "Contents/Frameworks"), 8, bytes, "Framework{0}.dylib", 40, 40);
        }

        var library = demo.Path(KnownFolder.Library);
        foreach (var (bundleId, support) in new[] { ("com.spotify.client", 120 * MB), ("com.tinyspeck.slackmacgap", 260 * MB), ("org.mozilla.firefox", 0L), ("us.zoom.xos", 45 * MB) })
        {
            demo.Text(MachinePath.Combine(library, "Preferences", $"{bundleId}.plist"), Plist(("NSWindow Frame main", "100 100 1200 800")), 20);
            demo.File(MachinePath.Combine(library, "Saved Application State", $"{bundleId}.savedState", "windows.plist"), 40 * KB, 2);
            demo.Junk(MachinePath.Combine(library, "HTTPStorages", bundleId), 3, 2 * MB, "httpstorage{0}.db", 1, 30);
            if (support > 0)
            {
                demo.Junk(MachinePath.Combine(library, "Application Support", bundleId), 12, support, "data{0}.bin", 1, 60);
            }
        }
    }
}
