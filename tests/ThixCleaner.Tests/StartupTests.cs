using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// "Autostart" (docs/DESIGN.md › Startup): the state of StartupApproved exactly like Task Manager, disabling / enabling / deleting through a run and the
/// way back on the registry in memory, shortcuts of the startup folders, machine-wide entries through the elevated helper, the scheduled tasks of
/// schtasks (German and English headers, read only), Windows command lines, the LaunchAgents of the macOS demo (bootout, the backup, bootstrap), the
/// login items through osascript (removed, added again by the way back), the backup modes and the policy RequireBackup, and the page.
/// </summary>
public sealed class StartupTests : IDisposable
{
    private const long MB = 1024 * 1024;
    private const string RunKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string MachineRunKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string MachineApprovedRun = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Spotify = @"C:\Users\Anna\AppData\Roaming\Spotify\Spotify.exe";

    private readonly TestData _data = new();

    public StartupTests() => Machine.Use(MachineContext.InMemory(OsPlatform.Windows));

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static MemoryRegistry Registry => (MemoryRegistry)Machine.Registry;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    [Fact]
    public async Task StartupApproved_tells_the_state_exactly_like_Task_Manager()
    {
        Files.AddFile(Spotify, 30 * MB);
        foreach (var name in new[] { "NoValue", "Two", "Six", "Three", "Seven" })
        {
            Registry.Seed(RunKey, RegistryValue.String(name, $"\"{Spotify}\" --{name}"));
        }

        var disabledAt = new DateTimeOffset(2026, 11, 4, 9, 30, 0, TimeSpan.Zero);
        Registry.Seed(ApprovedRun, RegistryValue.Binary("Two", 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        Registry.Seed(ApprovedRun, RegistryValue.Binary("Six", 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        Registry.Seed(ApprovedRun, StartupService.ApprovedValue("Three", enabled: false, disabledAt));
        Registry.Seed(ApprovedRun, RegistryValue.Binary("Seven", 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

        var list = await StartupService.ListAsync();

        StartupEntry Entry(string name) => list.Entries.Single(entry => entry.Name == name);
        Assert.True(Entry("NoValue").IsEnabled && Entry("Two").IsEnabled && Entry("Six").IsEnabled);
        Assert.False(Entry("Three").IsEnabled);
        Assert.False(Entry("Seven").IsEnabled);
        Assert.Equal(disabledAt, Entry("Three").DisabledAt);
        Assert.Null(Entry("Seven").DisabledAt);
        Assert.Equal(ApprovedRun, Entry("Two").ApprovedKey);
        Assert.Equal(Spotify, Entry("Two").ProgramPath);
        Assert.True(Entry("Two") is { ProgramExists: true, CanToggle: true, CanDelete: true, RequiresAdmin: false, Source: StartupSource.Run, Scope: InstallScope.User });
        Assert.Contains(list.Notes, note => note.Contains("schtasks", StringComparison.Ordinal));
        Assert.True(StartupService.IsEnabledValue(null));
        Assert.Equal([3, 0, 0, 0], StartupService.ApprovedValue("x", enabled: false, disabledAt).Bytes![..4]);
        Assert.Equal(new byte[12] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, StartupService.ApprovedValue("x", enabled: true, disabledAt).Bytes);
    }

    [Fact]
    public async Task Disabling_and_enabling_write_StartupApproved_in_a_run_and_the_revert_puts_the_value_back()
    {
        Files.AddFile(Spotify, 30 * MB);
        Registry.Seed(RunKey, RegistryValue.String("Spotify", $"\"{Spotify}\" --autostart"));
        var entry = (await StartupService.ListAsync()).Entries.Single();

        var disabled = await StartupService.DisableAsync(entry);

        Assert.True(disabled.Succeeded);
        Assert.False(StartupService.IsEnabledValue(Registry.GetValue(ApprovedRun, "Spotify")));
        Assert.Equal("Spotify", Registry.GetValue(RunKey, "Spotify") is { } run ? run.Name : null); // the command itself stays
        Assert.Equal(RunKind.Startup, disabled.Run.Kind);
        Assert.Equal("Autostart: „Spotify“ deaktiviert", disabled.Run.Summary);
        var item = Assert.Single(disabled.Items);
        Assert.True(item is { Kind: RunItemKind.StartupEntry, Outcome: RunItemOutcome.Removed, Revertible: true, BackedUp: true });
        Assert.False((await StartupService.ListAsync()).Entries.Single().IsEnabled);
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(entry));

        // the way back of the run: there was no value before – it goes again (enabled, like Task Manager without an entry)
        var reverted = RevertService.RevertRun(disabled.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Null(Registry.GetValue(ApprovedRun, "Spotify"));

        // disabled again, then "Aktivieren": 02 + zeros, its own run that can be undone too
        await StartupService.DisableAsync((await StartupService.ListAsync()).Entries.Single());
        var enabled = await StartupService.EnableAsync((await StartupService.ListAsync()).Entries.Single());
        Assert.True(enabled.Succeeded);
        Assert.Equal([2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], Registry.GetValue(ApprovedRun, "Spotify")!.Bytes);
        RevertService.RevertRun(enabled.Run.Id);
        Assert.False(StartupService.IsEnabledValue(Registry.GetValue(ApprovedRun, "Spotify")));
    }

    [Fact]
    public async Task Deleting_a_Run_value_moves_it_and_its_state_into_the_backup_and_the_revert_brings_both_back()
    {
        Registry.Seed(RunKey, RegistryValue.String("Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent"));
        Registry.Seed(ApprovedRun, StartupService.ApprovedValue("Steam", enabled: false, DateTimeOffset.UtcNow));
        var entry = (await StartupService.ListAsync()).Entries.Single();
        Assert.True(entry.IsProgramMissing);
        Assert.Equal(StartupImpact.None, entry.Impact);
        Assert.False(StartupService.PlanDelete(entry).IsFinal);

        var deleted = await StartupService.DeleteAsync(entry);

        Assert.True(deleted.Succeeded);
        Assert.Equal(2, deleted.Items.Count);
        Assert.Null(Registry.GetValue(RunKey, "Steam"));
        Assert.Null(Registry.GetValue(ApprovedRun, "Steam"));
        var reg = TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(deleted.Run)!, "registry.reg"));
        Assert.Contains("\"Steam\"=\"\\\"C:\\\\Program Files (x86)\\\\Steam\\\\steam.exe\\\" -silent\"", reg, StringComparison.Ordinal);
        Assert.Empty((await StartupService.ListAsync()).Entries);

        var reverted = RevertService.RevertRun(deleted.Run.Id);
        Assert.Equal(2, reverted.Restored);
        Assert.NotNull(Registry.GetValue(RunKey, "Steam"));
        Assert.False((await StartupService.ListAsync()).Entries.Single().IsEnabled);
    }

    [Fact]
    public async Task Under_Nothing_backed_up_a_deletion_is_final_and_RequireBackup_keeps_the_backup()
    {
        Registry.Seed(RunKey, RegistryValue.String("Tool", @"C:\Tools\tool.exe"));
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        var entry = (await StartupService.ListAsync()).Entries.Single();
        Assert.True(StartupService.PlanDelete(entry).IsFinal);

        var deleted = await StartupService.DeleteAsync(entry);
        Assert.True(deleted.Items.Single() is { Outcome: RunItemOutcome.Removed, Revertible: false, BackedUp: false });
        Assert.Contains("Ohne Sicherung", deleted.Items.Single().Message, StringComparison.Ordinal);

        // the policy RequireBackup makes the mode "All" whatever the setting says
        Registry.Seed(RunKey, RegistryValue.String("Tool", @"C:\Tools\tool.exe"));
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        var again = await StartupService.DeleteAsync((await StartupService.ListAsync()).Entries.Single());
        Assert.True(again.Items.Single() is { Revertible: true, BackedUp: true });
    }

    [Fact]
    public async Task A_shortcut_of_the_startup_folder_is_read_deleted_into_the_backup_and_restored()
    {
        var startup = Machine.Paths[KnownFolder.Startup]!;
        var shortcut = MachinePath.Combine(startup, "Notizen.lnk");
        Files.AddFile(@"C:\Windows\System32\notepad.exe", 360 * 1024);
        Files.AddFile(shortcut, 0, content: ShortcutFile.Build(@"C:\Windows\System32\notepad.exe", @"C:\Users\Anna\Desktop\Notizen.txt", @"C:\Users\Anna"));
        Files.AddText(MachinePath.Combine(startup, "desktop.ini"), "[.ShellClassInfo]");

        var entry = (await StartupService.ListAsync()).Entries.Single();

        Assert.Equal("Notizen", entry.Name);
        Assert.Equal(StartupSource.StartupFolder, entry.Source);
        Assert.Equal(@"C:\Windows\System32\notepad.exe", entry.ProgramPath);
        Assert.Equal("\"C:\\Windows\\System32\\notepad.exe\" C:\\Users\\Anna\\Desktop\\Notizen.txt", entry.Command);
        Assert.Equal("Microsoft Corporation", entry.Publisher);
        Assert.Equal(shortcut, StartupService.Reveal(entry));
        Assert.Empty(_data.Actions); // the demo / a test machine never opens a real folder

        var disabled = await StartupService.DisableAsync(entry);
        Assert.True(disabled.Succeeded);
        Assert.False(StartupService.IsEnabledValue(Registry.GetValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", "Notizen.lnk")));

        var deleted = await StartupService.DeleteAsync((await StartupService.ListAsync()).Entries.Single());
        Assert.True(deleted.Succeeded);
        Assert.False(Files.FileExists(shortcut));
        var file = deleted.Items.First(item => item.Kind == RunItemKind.StartupEntry);
        Assert.True(Files.FileExists(MachinePath.Combine(BackupService.FolderOf(deleted.Run)!, file.BackupPath)));

        RevertService.RevertRun(deleted.Run.Id);
        Assert.True(Files.FileExists(shortcut));
        Assert.Equal(@"C:\Windows\System32\notepad.exe", ShortcutFile.Read(Files.ReadAllBytes(shortcut))!.Path);
    }

    [Fact]
    public async Task Machine_wide_entries_go_through_the_elevated_helper_and_a_declined_prompt_changes_nothing()
    {
        Files.AddFile(@"C:\Program Files\Realtek\Audio\HDA\RtkAudUService64.exe", 1 * MB);
        Registry.Seed(MachineRunKey, RegistryValue.String("RtkAudUniversal", "\"C:\\Program Files\\Realtek\\Audio\\HDA\\RtkAudUService64.exe\" -background"));
        var entry = (await StartupService.ListAsync()).Entries.Single();
        Assert.True(entry is { RequiresAdmin: true, Scope: InstallScope.AllUsers, Publisher: "" });
        Assert.Equal(StartupImpact.Low, entry.Impact);

        var declined = await StartupService.DisableAsync(entry);
        Assert.False(declined.Succeeded);
        Assert.Equal("Administratorrechte abgelehnt.", declined.Problem);
        Assert.Null(Registry.GetValue(MachineApprovedRun, "RtkAudUniversal"));
        Assert.Equal("Autostart: „RtkAudUniversal“ nicht deaktiviert", declined.Run.Summary);

        AcceptElevation();
        var disabled = await StartupService.DisableAsync(entry);
        Assert.True(disabled.Succeeded, disabled.Problem);
        Assert.Contains(Commands.Calls, call => call.Elevated);
        Assert.False(StartupService.IsEnabledValue(Registry.GetValue(MachineApprovedRun, "RtkAudUniversal")));
        Assert.StartsWith("Deaktiviert", disabled.Items.Single().Message, StringComparison.Ordinal);

        // the way back of HKLM needs the rights again: as the user it names the item, the helper puts it back
        var asUser = RevertService.RevertRun(disabled.Run.Id);
        Assert.Single(asUser.NeedsAdmin);
        var elevated = await RevertService.RevertElevatedAsync(disabled.Run.Id, asUser.NeedsAdmin);
        Assert.Equal(1, elevated.Restored);
        Assert.Null(Registry.GetValue(MachineApprovedRun, "RtkAudUniversal"));

        var deleted = await StartupService.DeleteAsync((await StartupService.ListAsync()).Entries.Single());
        Assert.True(deleted.Succeeded);
        Assert.Null(Registry.GetValue(MachineRunKey, "RtkAudUniversal"));
    }

    [Fact]
    public async Task A_page_cannot_make_the_service_touch_anything_but_a_startup_entry()
    {
        Registry.Seed(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip", RegistryValue.String("Start", "1"));
        var forged = new StartupEntry
        {
            Id = "forged", Name = "Start", Source = StartupSource.Run, Location = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip", ValueName = "Start",
            CanToggle = true, CanDelete = true, ApprovedKey = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip",
        };
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(forged));
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(forged));
        var outside = forged with { Source = StartupSource.StartupFolder, Location = @"C:\Users\Anna\Documents", ValueName = "Bewerbung.docx" };
        Files.AddFile(@"C:\Users\Anna\Documents\Bewerbung.docx", 1000);
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(outside));
        Assert.NotNull(Registry.GetValue(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip", "Start"));
        Assert.True(Files.FileExists(@"C:\Users\Anna\Documents\Bewerbung.docx"));
    }

    [Fact]
    public void Schtasks_is_read_with_German_and_English_headers_one_task_with_its_log_on_trigger()
    {
        const string german = """"

            "HostName","Aufgabenname","Nächste Laufzeit","Status","Anmeldemodus","Letzte Laufzeit","Letztes Ergebnis","Autor","Auszuführende Aufgabe","Starten in","Kommentar","Status der geplanten Aufgabe","Leerlaufzeit","Energieverwaltung","Als Benutzer ausführen","x","y","Zeitplan","Zeitplantyp"
            "PC","\GoogleUpdateTaskMachineCore","N/V","Bereit","Nur interaktiv","N/V","0","Google LLC","""C:\Program Files (x86)\Google\Update\GoogleUpdate.exe"" /c","N/V","Hält Google, aktuell, mit ""Kommas""","Aktiviert","","","SYSTEM","","","","Täglich"
            "PC","\GoogleUpdateTaskMachineCore","N/V","Bereit","Nur interaktiv","N/V","0","Google LLC","""C:\Program Files (x86)\Google\Update\GoogleUpdate.exe"" /c","N/V","","Aktiviert","","","SYSTEM","","","","Bei Anmeldung"
            "HostName","Aufgabenname","Nächste Laufzeit","Status","Anmeldemodus","Letzte Laufzeit","Letztes Ergebnis","Autor","Auszuführende Aufgabe","Starten in","Kommentar","Status der geplanten Aufgabe","Leerlaufzeit","Energieverwaltung","Als Benutzer ausführen","x","y","Zeitplan","Zeitplantyp"
            "PC","\Zoom\Updater","N/V","Deaktiviert","Nur interaktiv","N/V","0","Zoom","C:\Zoom\ZoomUpdater.exe","N/V","N/V","Deaktiviert","","","Anna","","","","Bei Anmeldung"
            """";
        var tasks = ScheduledTaskOutput.Parse(german);
        Assert.Equal(2, tasks.Count);
        Assert.True(tasks[0] is { Name: "GoogleUpdateTaskMachineCore", StartsAtLogOn: true, IsEnabled: true, Author: "Google LLC", RunAs: "SYSTEM" });
        Assert.Equal("\"C:\\Program Files (x86)\\Google\\Update\\GoogleUpdate.exe\" /c", tasks[0].Command);
        Assert.True(tasks[1] is { Path: @"\Zoom\Updater", Name: "Updater", IsEnabled: false });

        // English, with the umlauts of a console code page mangled and without a header line of the known names: the positions decide
        const string english = """
            "HostName","TaskName","Next Run Time","Status","Logon Mode","Last Run Time","Last Result","Author","Task To Run","Start In","Comment","Scheduled Task State","Idle Time","Power Management","Run As User","x","y","Schedule","Schedule Type"
            "PC","\Adobe Acrobat Update Task","N/A","Ready","Interactive only","N/A","0","Adobe Systems Incorporated","C:\Program Files (x86)\Common Files\Adobe\ARM\1.0\AdobeARM.exe","N/A","N/A","Enabled","","","INTERACTIVE","","","","At logon time"
            "PC","\OneDrive Reporting Task","N/A","Ready","Interactive only","N/A","0","Microsoft","%localappdata%\OneDrive.exe /reporting","N/A","N/A","Enabled","","","Anna","","","","Daily"
            """;
        var englishTasks = ScheduledTaskOutput.Parse(english);
        Assert.True(englishTasks[0] is { Name: "Adobe Acrobat Update Task", StartsAtLogOn: true, IsEnabled: true });
        Assert.False(englishTasks[1].StartsAtLogOn);
        Assert.Equal("auszufhrendeaufgabe", ScheduledTaskOutput.Fold("Auszuf\u0081hrende Aufgabe"));
        Assert.True(ScheduledTaskOutput.IsLogOn("À l'ouverture de session"));

        // the localized "no author" is no author (the publisher then comes from the uninstall entry)
        const string withoutAuthor = """
            "HostName","Aufgabenname","Nächste Laufzeit","Status","Anmeldemodus","Letzte Laufzeit","Letztes Ergebnis","Autor","Auszuführende Aufgabe","Starten in","Kommentar","Status der geplanten Aufgabe","Leerlaufzeit","Energieverwaltung","Als Benutzer ausführen","x","y","Zeitplan","Zeitplantyp"
            "PC","\Matgate Agent","N/V","Bereit","Nur interaktiv","N/V","0","Nicht zutreffend","C:\Program Files\Matgate Agent\matgate-agent.exe","N/V","","Aktiviert","","","Nicht zutreffend","","","","Bei Anmeldung"
            """;
        Assert.True(ScheduledTaskOutput.Parse(withoutAuthor)[0] is { Author: "", RunAs: "" });
        Assert.Equal("", ScheduledTaskOutput.NotEmpty("N/A"));

        // schtasks writes the console's code page (850 on a German Windows): decoded as that, not as UTF-8
        var cp850 = new byte[] { (byte)'C', (byte)':', (byte)'\\', (byte)'J', 0x81, (byte)'r', (byte)'g', (byte)'e', (byte)'n', (byte)'\n' };
        Assert.Equal("C:\\Jürgen\n", ThixCleaner.Core.Infrastructure.ProcessRunner.Decode(cp850, oemCodePage: 850));
        Assert.Equal("C:\\Jürgen", ThixCleaner.Core.Infrastructure.ProcessRunner.Decode(System.Text.Encoding.UTF8.GetBytes("C:\\Jürgen"), oemCodePage: 850));
    }

    [Fact]
    public async Task ThixCleaners_own_autostart_is_only_shown_here_and_never_switched_or_deleted()
    {
        Registry.Seed(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            RegistryValue.String(AutostartService.ValueName, "\"C:\\Users\\Anna\\AppData\\Local\\Programs\\ThixCleaner\\ThixCleaner.exe\" --autostart"));
        var own = (await StartupService.ListAsync()).Entries.Single(entry => entry.ValueName == AutostartService.ValueName);
        Assert.True(own is { IsReadOnly: true, CanToggle: false, CanDelete: false });
        Assert.Contains("Einstellungen", own.ReadOnlyReason, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(own));
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(own));
        Assert.NotNull(Registry.GetValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", AutostartService.ValueName));

        // macOS: "launchctl bootout" of its own LaunchAgent would end the running ThixCleaner
        Machine.UseDemo(OsPlatform.MacOS);
        var agent = (await StartupService.ListAsync()).Entries.Single(entry => entry.Label == AutostartService.LaunchAgentLabel);
        Assert.True(agent is { IsReadOnly: true, CanToggle: false, CanDelete: false, RequiresAdmin: false });
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(agent));
        Assert.DoesNotContain(Commands.Calls, call => call.Program == "launchctl");
    }

    [Fact]
    public async Task Scheduled_tasks_that_start_at_log_on_are_shown_read_only_and_the_tasks_of_Windows_are_left_out()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var list = await StartupService.ListAsync();

        var tasks = list.Entries.Where(entry => entry.Source == StartupSource.ScheduledTask).ToList();
        Assert.Equal(["Adobe Acrobat Update Task", "GoogleUpdateTaskMachineCore{9C1B5D2A-7A44-4C5E-9E1B-2D4F1A0B6E31}", "Zoom Updater"], tasks.Select(task => task.Name).Order());
        Assert.All(tasks, task => Assert.True(task is { IsReadOnly: true, CanToggle: false, CanDelete: false }));
        Assert.DoesNotContain(list.Entries, entry => entry.Name == "StartupAppTask");
        var zoom = tasks.Single(task => task.Name == "Zoom Updater");
        Assert.True(zoom is { IsEnabled: false, IsProgramMissing: true, Scope: InstallScope.User });
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(zoom));
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(zoom));
        Assert.Equal("Google LLC", tasks.Single(task => task.Name.StartsWith("Google", StringComparison.Ordinal)).Publisher);

        // the demo's entries: RunOnce, a disabled 32-bit entry, the shortcuts of both folders with their targets, missing programs
        StartupEntry Entry(string name) => list.Entries.Single(entry => entry.Name == name);
        Assert.True(Entry("Uninstall 24.201.1006.0005") is { Source: StartupSource.RunOnce, CanToggle: false, CanDelete: true });
        Assert.True(Entry("iTunesHelper") is { IsEnabled: false, Is32Bit: true, IsProgramMissing: true });
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", Entry("iTunesHelper").ApprovedKey);
        Assert.True(Entry("Druckerhilfe") is { Scope: InstallScope.AllUsers, ProgramExists: true, RequiresAdmin: true });
        Assert.True(Entry("Spotify") is { IsEnabled: false, Publisher: "Spotify AB" });
        Assert.Equal("Matthias Schmoldt", Entry("ThixCleaner").Publisher);
        Assert.Equal(StartupImpact.Low, Entry("ThixCleaner").Impact);
        Assert.Equal(StartupImpact.High, Entry("OneDrive").Impact);
        Assert.Equal("Microsoft Corporation", Entry("SecurityHealth").Publisher);
        Assert.Equal(@"C:\Windows\system32\SecurityHealthSystray.exe", Entry("SecurityHealth").ProgramPath, ignoreCase: true);

        var summary = StartupService.Summary(list.Entries);
        Assert.Equal(list.Entries.Count, summary.Total);
        Assert.Equal(list.Entries.Count(entry => entry.IsEnabled), summary.Enabled);
        // five of the startup demo, "OldTool Updater" and "PortableSync" (on the USB stick E:) of the registry cleaner's demo
        Assert.Equal(["AdobeAAMUpdater-1.0", "com.squirrel.Teams.Teams", "iTunesHelper", "OldTool Updater", "PortableSync", "Steam", "Zoom Updater"],
            list.Entries.Where(entry => entry.IsProgramMissing).Select(entry => entry.Name).Order());
        Assert.Equal(7, summary.MissingProgram);
        Assert.Equal(summary, StartupService.Summary());
    }

    [Fact]
    public async Task Packaged_apps_are_listed_with_the_state_Windows_keeps_for_their_startup_task()
    {
        SeedPackages(
            Package("MSTeams", "TeamsTfwStartupTask", enabled: true, taskName: "Microsoft Teams", taskExecutable: "msteams_autostarter.exe"),
            Package("Microsoft.GamingApp", "Xbox.App.Tasks.FullTrustComponent", enabled: false, taskName: "Xbox", taskExecutable: "XboxPcTray.exe", state: 1),
            Package("Microsoft.WindowsTerminal", "StartTerminalOnLoginTask", enabled: false, taskName: "ms-resource:AppName", appName: "Terminal", state: 2),
            Package("Contoso.Locked", "LockedTask", enabled: true, taskName: "Gesperrt aus", state: 3),
            Package("Contoso.Forced", "ForcedTask", enabled: false, taskName: "Erzwungen an", state: 4),
            Package("Contoso.Odd", "OddTask", enabled: true, taskName: "Seltsam", stateValue: RegistryValue.String("State", "2")),
            Package("Contoso.Sneaky", @"..\..\Run", enabled: true, taskName: "Ausbrecher"),
            Package("Microsoft.WindowsCalculator", "", enabled: false, taskName: ""),
            Package("Contoso.NoManifest", "Task", enabled: true, taskName: "Ohne Manifest", writeManifest: false));

        var list = await StartupService.ListAsync();
        var packaged = list.Entries.Where(entry => entry.Source == StartupSource.PackagedApp).ToList();

        Assert.Equal(["Erzwungen an", "Gesperrt aus", "Microsoft Teams", "Seltsam", "Terminal", "Xbox"], packaged.Select(entry => entry.Name).Order());
        var teams = packaged.Single(entry => entry.Name == "Microsoft Teams");
        Assert.True(teams is
        {
            IsEnabled: true, TaskState: PackagedTaskState.Enabled, CanToggle: true, CanDelete: false, IsReadOnly: false, RequiresAdmin: false,
            Scope: InstallScope.User, PackageFamilyName: "MSTeams_8wekyb3d8bbwe", TaskId: "TeamsTfwStartupTask", ProgramExists: true, Publisher: "Microsoft Corporation",
            Impact: StartupImpact.High, ApprovedKey: null,
        });
        Assert.Equal(@"C:\Program Files\WindowsApps\MSTeams_1.0.0.0_x64__8wekyb3d8bbwe\msteams_autostarter.exe", teams.ProgramPath);
        Assert.Equal(teams.ProgramPath, teams.Command);
        Assert.Equal(StartupService.PackagedStateKey("MSTeams_8wekyb3d8bbwe", "TeamsTfwStartupTask"), teams.Location);
        Assert.Equal(@"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\MSTeams_8wekyb3d8bbwe\TeamsTfwStartupTask",
            teams.Location);
        Assert.Equal("PackagedApp|MSTeams_8wekyb3d8bbwe|TeamsTfwStartupTask", teams.Id);
        Assert.Null(StartupService.RevealPathOf(teams)); // WindowsApps does not open for the person

        Assert.True(packaged.Single(entry => entry.Name == "Xbox") is { IsEnabled: false, TaskState: PackagedTaskState.DisabledByUser, CanToggle: true });
        // the task's name is a resource of the package (not looked up on a machine in memory): the name of its app; the program of the application
        var terminal = packaged.Single(entry => entry.Name == "Terminal");
        Assert.True(terminal is { IsEnabled: true, TaskState: PackagedTaskState.Enabled });
        Assert.EndsWith(@"Microsoft.WindowsTerminal_1.0.0.0_x64__8wekyb3d8bbwe\App.exe", terminal.ProgramPath, StringComparison.Ordinal);
        Assert.True(packaged.Single(entry => entry.Name == "Gesperrt aus") is
            { IsEnabled: false, TaskState: PackagedTaskState.DisabledByPolicy, IsReadOnly: true, CanToggle: false, CanDelete: false });
        var forced = packaged.Single(entry => entry.Name == "Erzwungen an");
        Assert.True(forced is { IsEnabled: true, TaskState: PackagedTaskState.EnabledByPolicy, IsReadOnly: true, CanToggle: false });
        Assert.Contains("Richtlinie", forced.ReadOnlyReason, StringComparison.Ordinal);
        // a value that is no state of Windows: the manifest decides
        Assert.True(packaged.Single(entry => entry.Name == "Seltsam") is { IsEnabled: true, TaskState: PackagedTaskState.Enabled });
        Assert.Contains(Commands.Calls, call => call.Program == "powershell" && call.Arguments.SequenceEqual(AppPackages.ListArguments));

        // the parsers: one object instead of a list, no JSON, the publisher's common name (quoted, or none for a GUID), the listing's script
        Assert.Single(AppPackages.Parse("""{"name":"A","familyName":"A_1","fullName":"A_1.0_x64__1","location":"C:\\A","publisher":"CN=A"}"""));
        Assert.Empty(AppPackages.Parse("Get-AppxPackage : Der Begriff wurde nicht erkannt."));
        Assert.Equal("Anthropic, PBC", AppPackages.PublisherName("CN=\"Anthropic, PBC\", O=\"Anthropic, PBC\", L=San Francisco"));
        Assert.Equal("Microsoft Corporation", AppPackages.PublisherName("CN=Microsoft Corporation, O=Microsoft Corporation, C=US"));
        Assert.Equal("", AppPackages.PublisherName("CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B"));
        Assert.Null(AppPackages.ReadManifest("<Package><Properties /></Package>"));
        const string withBom = "﻿<Package><Applications><Application Executable=\"a.exe\"><Extensions><Extension Category=\"windows.startupTask\">" +
                               "<StartupTask TaskId=\"T\" Enabled=\"true\" /></Extension></Extensions></Application></Applications></Package>";
        Assert.Equal("a.exe", AppPackages.ReadManifest(withBom)!.StartupTasks.Single().Executable);
        Assert.Equal("T", AppPackages.ReadManifest(System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes(withBom[1..])).ToArray())!
            .StartupTasks.Single().TaskId);
        Assert.Contains("Get-AppxPackage", AppPackages.ListScript, StringComparison.Ordinal);
        Assert.Equal(["-NoProfile", "-NonInteractive", "-EncodedCommand"], AppPackages.ListArguments.Take(3));
        Assert.Equal(AppPackages.ListScript, System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(AppPackages.ListArguments[3])));
        Assert.Equal(["ms-resource://Microsoft.WindowsTerminal/Resources/AppName", "ms-resource://Microsoft.WindowsTerminal/AppName"],
            ThixCleaner.Core.Platform.Windows.PackageResources.Candidates("Microsoft.WindowsTerminal", "ms-resource:AppName"));
        Assert.Equal(["ms-resource://Contoso.App/Strings/Name"], ThixCleaner.Core.Platform.Windows.PackageResources.Candidates("Contoso.App", "ms-resource:/Strings/Name"));

        // without PowerShell: a note, the rest of the list stays
        Commands.Missing("powershell");
        var without = await StartupService.ListAsync();
        Assert.DoesNotContain(without.Entries, entry => entry.Source == StartupSource.PackagedApp);
        Assert.Contains(without.Notes, note => note.Contains("PowerShell", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_packaged_apps_task_is_switched_only_through_its_State_value_and_the_revert_puts_it_back_but_never_deleted()
    {
        SeedPackages(
            Package("MSTeams", "TeamsTfwStartupTask", enabled: true, taskName: "Microsoft Teams", taskExecutable: "msteams_autostarter.exe"),
            Package("Microsoft.GamingApp", "Xbox.App.Tasks.FullTrustComponent", enabled: false, taskName: "Xbox", taskExecutable: "XboxPcTray.exe", state: 1),
            Package("Contoso.Locked", "LockedTask", enabled: true, taskName: "Gesperrt aus", state: 3));
        var teamsKey = StartupService.PackagedStateKey("MSTeams_8wekyb3d8bbwe", "TeamsTfwStartupTask");
        var xboxKey = StartupService.PackagedStateKey("Microsoft.GamingApp_8wekyb3d8bbwe", "Xbox.App.Tasks.FullTrustComponent");
        async Task<StartupEntry> Entry(string name) => (await StartupService.ListAsync()).Entries.Single(entry => entry.Name == name);

        // "Deaktivieren": State 1 (off by the person, like Task Manager) – nothing else is written
        var disabled = await StartupService.DisableAsync(await Entry("Microsoft Teams"));
        Assert.True(disabled.Succeeded);
        Assert.Equal("Autostart: „Microsoft Teams“ deaktiviert", disabled.Run.Summary);
        Assert.Equal(1, Registry.GetValue(teamsKey, StartupService.PackagedStateValue)!.Number);
        Assert.Equal(RegistryKind.DWord, Registry.GetValue(teamsKey, StartupService.PackagedStateValue)!.Kind);
        Assert.Equal([StartupService.PackagedStateValue], Registry.ValueNames(teamsKey));
        var item = Assert.Single(disabled.Items);
        Assert.True(item is { Kind: RunItemKind.StartupEntry, Outcome: RunItemOutcome.Removed, Revertible: true, BackedUp: true, CleanerId: StartupService.CleanerId });
        Assert.Equal($@"{teamsKey}\State", item.Location);
        // Verlauf names the item by its task – the value's own name "State" is the same for every packaged task
        Assert.Equal(("Microsoft Teams", RegistryPath.Normalize(teamsKey)), Texts.NameOf(item));
        Assert.Equal("Microsoft Teams", Texts.NameOf(HistoryService.Items(disabled.Run.Id).Single()).Name);
        Assert.True((await Entry("Microsoft Teams")) is { IsEnabled: false, TaskState: PackagedTaskState.DisabledByUser });
        await Assert.ThrowsAsync<BusinessException>(async () => await StartupService.DisableAsync(await Entry("Microsoft Teams")));

        // the way back: there was no value – it goes again (the manifest's "on" decides once more)
        var reverted = await StartupService.RevertAsync(disabled.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Null(Registry.GetValue(teamsKey, StartupService.PackagedStateValue));
        Assert.True((await Entry("Microsoft Teams")).IsEnabled);

        // "Aktivieren" of a task switched off in Task Manager: 1 → 2, and back to 1
        var enabled = await StartupService.EnableAsync(await Entry("Xbox"));
        Assert.True(enabled.Succeeded);
        Assert.Equal(2, Registry.GetValue(xboxKey, StartupService.PackagedStateValue)!.Number);
        RevertService.RevertRun(enabled.Run.Id);
        Assert.Equal(1, Registry.GetValue(xboxKey, StartupService.PackagedStateValue)!.Number);

        // never deleted (it belongs to its app); a policy's state is only shown
        var deleting = await Assert.ThrowsAsync<BusinessException>(async () => await StartupService.DeleteAsync(await Entry("Xbox")));
        Assert.Contains("nur aktivieren und deaktivieren", deleting.Message, StringComparison.Ordinal);
        var locked = await Entry("Gesperrt aus");
        var policy = await Assert.ThrowsAsync<BusinessException>(() => StartupService.EnableAsync(locked));
        Assert.Contains("Richtlinie", policy.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.EnableAsync(locked with { IsReadOnly = false, CanToggle = true }));
        Assert.Equal(3, Registry.GetValue(StartupService.PackagedStateKey("Contoso.Locked_8wekyb3d8bbwe", "LockedTask"), StartupService.PackagedStateValue)!.Number);

        // a page cannot make the service write anywhere else: the task is read again and only its own key is written
        Registry.Seed(RunKey, RegistryValue.String("Tool", @"C:\Tools\tool.exe"));
        var forged = (await Entry("Xbox")) with { Id = "PackagedApp|Contoso.Gone_1|Task", Location = RunKey, ValueName = "Tool", PackageFamilyName = @"..\..\Run" };
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(forged));
        var redirected = (await Entry("Xbox")) with { Location = RunKey, ValueName = "Tool", PackageFamilyName = @"..\..\..\Run", TaskId = "Tool" };
        var result = await StartupService.EnableAsync(redirected);
        Assert.Equal($@"{xboxKey}\State", result.Items.Single().Location);
        Assert.Equal(2, Registry.GetValue(xboxKey, StartupService.PackagedStateValue)!.Number);
        Assert.Equal(@"C:\Tools\tool.exe", Registry.GetValue(RunKey, "Tool")!.Text);
    }

    [Fact]
    public async Task A_packaged_apps_state_that_cannot_be_read_is_never_written_over_and_never_takes_the_list_with_it()
    {
        SeedPackages(
            Package("MSTeams", "TeamsTfwStartupTask", enabled: true, taskName: "Microsoft Teams", taskExecutable: "msteams_autostarter.exe"),
            Package("Contoso.Hidden", "HiddenTask", enabled: true, taskName: "Versteckt"));
        Registry.Seed(RunKey, RegistryValue.String("Tool", @"C:\Tools\tool.exe"));
        var teamsKey = StartupService.PackagedStateKey("MSTeams_8wekyb3d8bbwe", "TeamsTfwStartupTask");

        // a value "State" that is there but cannot be read: the manifest's "on" is shown, but "Deaktivieren" never writes over it – the way back would
        // take it for "no value before" and delete it, and its data were gone
        Registry.SeedUnreadable(teamsKey, StartupService.PackagedStateValue);
        var teams = (await StartupService.ListAsync()).Entries.Single(entry => entry.Name == "Microsoft Teams");
        var result = await StartupService.DisableAsync(teams);
        Assert.False(result.Succeeded);
        var skipped = Assert.Single(result.Items);
        Assert.Equal(RunItemOutcome.Skipped, skipped.Outcome);
        Assert.Contains("nicht lesen", skipped.Message, StringComparison.Ordinal);
        Assert.Equal("Autostart: „Microsoft Teams“ nicht deaktiviert", result.Run.Summary);
        Assert.Null(Registry.GetValue(teamsKey, StartupService.PackagedStateValue));
        Assert.Contains(StartupService.PackagedStateValue, Registry.ValueNames(teamsKey));

        // a task whose state key may not be read: a note, the rest of the list stays
        var hiddenKey = StartupService.PackagedStateKey("Contoso.Hidden_8wekyb3d8bbwe", "HiddenTask");
        Machine.Use(Machine.Current with { Registry = new DeniedKey(Registry, hiddenKey) });
        var list = await StartupService.ListAsync();
        Assert.Contains(list.Entries, entry => entry.Name == "Microsoft Teams");
        Assert.Contains(list.Entries, entry => entry.Name == "Tool");
        Assert.DoesNotContain(list.Entries, entry => entry.Name == "Versteckt");
        Assert.Contains(list.Notes, note => note.Contains("„Contoso.Hidden“", StringComparison.Ordinal));
    }

    /// <summary>The registry in memory with one key that may not be read (a strict ACL): every access to it is denied.</summary>
    private sealed class DeniedKey(IRegistry inner, string denied) : IRegistry
    {
        public bool KeyExists(string key) => inner.KeyExists(Check(key));

        public IReadOnlyList<string> SubKeyNames(string key) => inner.SubKeyNames(Check(key));

        public IReadOnlyList<RegistryValue> Values(string key) => inner.Values(Check(key));

        public IReadOnlyList<string> ValueNames(string key) => inner.ValueNames(Check(key));

        public RegistryValue? GetValue(string key, string name) => inner.GetValue(Check(key), name);

        public void SetValue(string key, RegistryValue value) => inner.SetValue(Check(key), value);

        public bool DeleteValue(string key, string name) => inner.DeleteValue(Check(key), name);

        public void CreateKey(string key) => inner.CreateKey(Check(key));

        public bool DeleteKey(string key) => inner.DeleteKey(Check(key));

        private string Check(string key) =>
            RegistryPath.IsAtOrInside(key, denied) ? throw new UnauthorizedAccessException($"Zugriff verweigert: {key}") : key;
    }

    /// <summary>The packages of Get-AppxPackage (the answer of PowerShell), their manifests, programs and states.</summary>
    private static void SeedPackages(params PackageSeed[] packages)
    {
        var json = new List<Dictionary<string, string>>();
        foreach (var package in packages)
        {
            var familyName = $"{package.Name}_8wekyb3d8bbwe";
            var fullName = $"{package.Name}_1.0.0.0_x64__8wekyb3d8bbwe";
            var folder = $@"C:\Program Files\WindowsApps\{fullName}";
            json.Add(new()
            {
                ["name"] = package.Name, ["familyName"] = familyName, ["fullName"] = fullName, ["location"] = folder,
                ["publisher"] = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
            });
            if (package.WriteManifest)
            {
                // like the manifests of real packages: UTF-8 with its byte order mark
                Files.AddFile(MachinePath.Combine(folder, "AppxManifest.xml"), 0,
                    content: [.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(package.Manifest)]);
            }

            Files.AddFile(MachinePath.Combine(folder, package.TaskExecutable.Length > 0 ? package.TaskExecutable : "App.exe"), 3 * MB);
            if (package.StateValue is { } value && package.TaskId.Length > 0)
            {
                Registry.Seed(StartupService.PackagedStateKey(familyName, package.TaskId), value);
            }
        }

        // a framework or a package without a folder never reaches the list (the script leaves them out); a broken JSON row is skipped
        json.Add(new() { ["name"] = "Broken", ["familyName"] = "", ["location"] = "" });
        Commands.Answer("powershell", CommandLine.Join(AppPackages.ListArguments), JsonSerializer.Serialize(json));
    }

    private static PackageSeed Package(string name, string taskId, bool enabled, string taskName, string taskExecutable = "", string appName = "",
        int? state = null, RegistryValue? stateValue = null, bool writeManifest = true)
    {
        var extension = taskId.Length == 0 ? "" : $"""
            <Extensions>
              <uap5:Extension Category="windows.startupTask"{(taskExecutable.Length > 0 ? $" Executable=\"{taskExecutable}\"" : "")} EntryPoint="Windows.FullTrustApplication">
                <uap5:StartupTask TaskId="{System.Security.SecurityElement.Escape(taskId)}" Enabled="{(enabled ? "true" : "false")}" DisplayName="{taskName}" />
              </uap5:Extension>
            </Extensions>
            """;
        var manifest = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5">
              <Identity Name="{name}" Publisher="CN=Microsoft Corporation" Version="1.0.0.0" />
              <Properties><DisplayName>ms-resource:AppStoreName</DisplayName><PublisherDisplayName>Microsoft Corporation</PublisherDisplayName></Properties>
              <Applications>
                <Application Id="App" Executable="App.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="{(appName.Length > 0 ? appName : "ms-resource:AppName")}" />
                  {extension}
                </Application>
              </Applications>
            </Package>
            """;
        var value = stateValue ?? (state is { } number ? RegistryValue.DWord(StartupService.PackagedStateValue, number) : null);
        return new PackageSeed(name, taskId, taskExecutable, manifest, value, writeManifest);
    }

    private sealed record PackageSeed(string Name, string TaskId, string TaskExecutable, string Manifest, RegistryValue? StateValue, bool WriteManifest);

    [Fact]
    public void Windows_command_lines_are_split_and_expanded_on_the_machine()
    {
        Files.AddFile(@"C:\Windows\System32\rundll32.exe", 70 * 1024);
        Assert.Equal((@"C:\Program Files\x\a.exe", "--background"), WindowsCommand.Split("\"C:\\Program Files\\x\\a.exe\" --background"));
        Assert.Equal((@"C:\Program Files (x86)\Steam\uninstall.exe", "-silent /x"), WindowsCommand.Split(@"C:\Program Files (x86)\Steam\uninstall.exe -silent /x"));
        Assert.Equal(("MsiExec.exe", "/I{AC76BA86-7AD7-1031-7B44-AC0F074E4100}"), WindowsCommand.Split("MsiExec.exe /I{AC76BA86-7AD7-1031-7B44-AC0F074E4100}"));
        Assert.Equal(@"C:\Windows\system32\SecurityHealthSystray.exe", WindowsCommand.ProgramPath(@"%windir%\system32\SecurityHealthSystray.exe"));
        Assert.Equal(@"C:\Users\Anna\AppData\Local\x.exe", WindowsCommand.ProgramPath("\"%LOCALAPPDATA%\\x.exe\" /a"));
        Assert.Equal(@"C:\Windows\System32\rundll32.exe", WindowsCommand.ProgramPath("rundll32.exe shell32.dll,Control_RunDLL"));
        Assert.Null(WindowsCommand.ProgramPath("unknown.exe /x"));
        Assert.Equal("%NOSUCHTHING%\\x", WindowsCommand.Expand("%NOSUCHTHING%\\x"));
        Assert.True(WindowsCommand.IsSystemProgram("MsiExec.exe"));
        Assert.Null(ShortcutFile.Read([1, 2, 3]));
        Assert.Null(ShortcutFile.Read(new byte[2048]));
    }

    [Fact]
    public async Task A_LaunchAgent_is_disabled_into_the_backup_with_bootout_and_enabled_again_with_bootstrap()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var commands = Commands;
        var plist = "/Users/anna/Library/LaunchAgents/com.spotify.webhelper.plist";
        var list = await StartupService.ListAsync();
        var agent = list.Entries.Single(entry => entry.FilePath == plist);
        Assert.True(agent is { Name: "SpotifyWebHelper", Label: "com.spotify.webhelper", Publisher: "Spotify", ProgramExists: true, CanToggle: true, IsEnabled: true });
        Assert.True(list.Entries.Single(entry => entry.Name == "PhotoToolHelper").IsProgramMissing);
        Assert.All(list.Entries.Where(entry => entry.Scope == InstallScope.AllUsers), entry => Assert.True(entry.IsReadOnly));
        Assert.Contains(list.Notes, note => note.Contains("LaunchDaemons", StringComparison.Ordinal));

        var disabled = await StartupService.DisableAsync(agent);

        Assert.True(disabled.Succeeded, disabled.Problem);
        Assert.False(Files.FileExists(plist));
        var item = disabled.Items.Single();
        Assert.True(item is { Kind: RunItemKind.StartupEntry, BackedUp: true, Revertible: true, CleanerId: StartupService.LaunchAgentCleanerId });
        Assert.True(Files.FileExists(MachinePath.Combine(BackupService.FolderOf(disabled.Run)!, item.BackupPath)));
        Assert.Contains(commands.Calls, call => call.Program == "launchctl" && call.CommandLine == $"launchctl bootout gui/501 {plist}");

        var shown = (await StartupService.ListAsync()).Entries.Single(entry => entry.Id == agent.Id);
        Assert.True(shown is { IsEnabled: false, CanToggle: true, CanDelete: false });
        Assert.Equal(item.Id, shown.BackupItemId);
        Assert.Equal(disabled.Run.BackupExpiresAt, shown.BackupExpiresAt);
        Assert.EndsWith("com.spotify.webhelper.plist", StartupService.RevealPathOf(shown), StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(shown));

        var enabled = await StartupService.EnableAsync(shown);

        Assert.True(enabled.Succeeded, enabled.Problem);
        Assert.True(Files.FileExists(plist));
        Assert.Contains(commands.Calls, call => call.CommandLine == $"launchctl bootstrap gui/501 {plist}");
        Assert.True((await StartupService.ListAsync()).Entries.Single(entry => entry.Id == agent.Id).IsEnabled);

        // deleted, then reverted from the history: the plist is back
        var deleted = await StartupService.DeleteAsync((await StartupService.ListAsync()).Entries.Single(entry => entry.Id == agent.Id));
        Assert.False(Files.FileExists(plist));
        RevertService.RevertRun(deleted.Run.Id);
        Assert.True(Files.FileExists(plist));
    }

    [Fact]
    public async Task Login_items_are_listed_removed_and_added_again_through_osascript()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        Commands.Answer("osascript", "-l JavaScript",
            """[{"name":"Spotify","path":"/Applications/Spotify.app","hidden":false},{"name":"Notes \"Pro\", 2","path":"/Applications/Notes Pro.app","hidden":true}]""");
        Files.AddText("/Applications/Spotify.app/Contents/Info.plist", DemoMachine.InfoPlist("com.spotify.client", "Spotify", "1.2", "Spotify"));
        Files.AddFile("/Applications/Spotify.app/Contents/MacOS/Spotify", 300 * MB);

        var list = await StartupService.ListAsync();
        var spotify = list.Entries.Single(entry => entry.Name == "Spotify");
        Assert.True(spotify is { Source: StartupSource.LoginItem, ProgramExists: true, Publisher: "Spotify", Impact: StartupImpact.High, CanToggle: true });
        var notes = list.Entries.Single(entry => entry.Source == StartupSource.LoginItem && entry.Hidden);
        Assert.True(notes.IsProgramMissing);

        var disabled = await StartupService.DisableAsync(spotify);

        Assert.True(disabled.Succeeded, disabled.Problem);
        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(["-e", "tell application \"System Events\" to delete login item \"Spotify\""]));
        var item = disabled.Items.Single();
        Assert.True(item is { BackedUp: true, Revertible: true, BackupPath: "" });
        Assert.Equal("loginItem", JsonSerializer.Deserialize<StartupItemData>(item.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Entry);

        // osascript still lists it (the answer is fixed), and the disabled one from the journal: "Aktivieren" adds it again
        var shown = (await StartupService.ListAsync()).Entries.Single(entry => entry.BackupItemId == item.Id);
        Assert.False(shown.IsEnabled);
        var enabled = await StartupService.EnableAsync(shown);
        Assert.True(enabled.Succeeded, enabled.Problem);
        Assert.Contains(Commands.Calls, call => call.Arguments.SequenceEqual(
            ["-e", "tell application \"System Events\" to make login item at end with properties {path:\"/Applications/Spotify.app\", hidden:false}"]));

        // deleted (name with quotes and a comma) and reverted from the history: the handler of the way back adds it again
        var deleted = await StartupService.DeleteAsync(notes);
        Assert.Contains(Commands.Calls, call => call.Arguments.Last() == "tell application \"System Events\" to delete login item \"Notes \\\"Pro\\\", 2\"");
        var reverted = RevertService.RevertRun(deleted.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Contains(Commands.Calls, call => call.Arguments.Last().Contains("path:\"/Applications/Notes Pro.app\", hidden:true", StringComparison.Ordinal));

        // deleted while System Events answered; then macOS refuses the Apple events (no permission for System Events, -1743)
        var kept = await StartupService.DeleteAsync(spotify);
        Assert.True(kept.Succeeded, kept.Problem);
        const string refusedEvent = "execution error: Not authorized to send Apple events to System Events. (-1743)";
        Commands.Answer("osascript", "-e", "", exitCode: 1, error: refusedEvent);

        // a failing delete is a failed item, nothing is kept to put back; its message names the switch, not osascript's words
        var failed = await StartupService.DeleteAsync(spotify);
        Assert.True(failed.Items.Single() is { Outcome: RunItemOutcome.Failed, Revertible: false });
        Assert.Contains("-1743", failed.Problem, StringComparison.Ordinal);
        Assert.Contains("Datenschutz & Sicherheit › Automation", failed.Problem, StringComparison.Ordinal);

        // the list says the same, and so does the way back of the login item deleted before
        Commands.Answer("osascript", "-l JavaScript -e", "", exitCode: 1, error: refusedEvent); // longer than the list answer above: it wins
        Assert.Contains((await StartupService.ListAsync()).Notes, note => note.Contains("Automation bei ThixCleaner „System Events“ einschalten", StringComparison.Ordinal));
        var refused = RevertService.RevertRun(kept.Run.Id);
        Assert.Equal(0, refused.Restored);
        Assert.Contains(refused.Items, item => item.Outcome == RunItemOutcome.RestoreFailed && item.Message.Contains("Automation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Disabling_on_macOS_needs_the_backup_and_the_read_only_places_are_refused()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        var list = await StartupService.ListAsync();
        var agent = list.Entries.Single(entry => entry.Label == "com.google.keystone.agent" && entry.Scope == InstallScope.User);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => StartupService.DisableAsync(agent));
        Assert.Contains("Nichts sichern", refused.Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists(agent.FilePath!));

        var system = list.Entries.Single(entry => entry.Label == "com.google.keystone.agent" && entry.Scope == InstallScope.AllUsers);
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(system));
        await Assert.ThrowsAsync<BusinessException>(() => StartupService.DeleteAsync(system with { IsReadOnly = false, CanDelete = true }));
        Assert.True(Files.FileExists(system.FilePath!));

        // deleting under "Nichts sichern" is final
        var deleted = await StartupService.DeleteAsync(agent);
        Assert.True(deleted.Items.Single() is { Outcome: RunItemOutcome.Removed, BackedUp: false, Revertible: false });
    }

    [AvaloniaFact]
    public async Task Deleting_the_backups_on_macOS_says_that_a_disabled_startup_entry_goes_for_good()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var agent = (await StartupService.ListAsync()).Entries.Single(entry => entry.FilePath == "/Users/anna/Library/LaunchAgents/com.spotify.webhelper.plist");
        Assert.Equal(0, StartupService.DisabledInBackupCount());
        var disabled = await StartupService.DisableAsync(agent);
        Assert.Equal(1, StartupService.DisabledInBackupCount());
        Assert.Equal(1, StartupService.DisabledInBackupCount(disabled.Run.Id));
        Assert.Equal(0, StartupService.DisabledInBackupCount(Guid.NewGuid()));

        // "Sicherungen freigeben" of the overview and "Alle Sicherungen löschen" of the settings say it ("Aktivieren" lives only in the backup)
        const string loss = "1 deaktivierter Autostart-Eintrag verschwindet dann endgültig – „Aktivieren“ geht danach nicht mehr.";
        Assert.Contains(loss, OverviewPage.ReleaseQuestion(HistoryService.Totals()), StringComparison.Ordinal);
        var view = new Pages.Settings.BackupSettingsView();
        var questions = new List<Confirmation>();
        view.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(false);
        };
        await view.DeleteAllBackupsAsync();
        Assert.Contains(loss, Assert.Single(questions).Message, StringComparison.Ordinal);
        Assert.True(HistoryService.Get(disabled.Run.Id)!.HasBackup); // "Nein": nothing went

        // on Windows a disabled entry stays in StartupApproved: nothing to say
        Machine.UseDemo(OsPlatform.Windows);
        Assert.Equal(0, StartupService.DisabledInBackupCount());
    }

    [AvaloniaFact]
    public async Task A_listing_of_the_packages_that_is_no_JSON_is_a_note_on_the_page_never_an_empty_list_without_a_word()
    {
        // PowerShell in the Constrained Language Mode refuses the script of the listing: an error (or nothing) instead of JSON
        const string refusal = "Es kann keine Methode aufgerufen werden. Methodenaufrufe werden nur für Kerntypen in diesem Sprachmodus unterstützt.\r\n" +
                               "In Zeile:7 Zeichen:1\r\n+ [regex]::Replace($json, '[^\\x00-\\x7F]', { param($match) '\\u{0:x4}' -f [int][char]$match.Value })";
        foreach (var output in new[] { refusal, "" })
        {
            Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
            Registry.Seed(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", RegistryValue.String("Tool", @"C:\Tools\tool.exe"));
            Commands.Answer("powershell", CommandLine.Join(AppPackages.ListArguments), output);
            var list = await StartupService.ListAsync();
            Assert.DoesNotContain(list.Entries, entry => entry.Source == StartupSource.PackagedApp);
            Assert.Contains(StartupService.PackagesUnreadableNote, list.Notes);
            Assert.NotEmpty(list.Entries); // the Run keys, the startup folders and the scheduled tasks stay
        }

        Assert.False(AppPackages.TryParse(refusal, out _));
        Assert.False(AppPackages.TryParse("", out _));
        Assert.True(AppPackages.TryParse("[]", out var none));
        Assert.Empty(none); // a list without packages is a list, no note

        var page = new StartupPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        await page.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.Message.IsVisible);
        Assert.Contains("App-Pakete konnten nicht gelesen werden", page.Message.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_page_lists_filters_and_shows_the_detail_of_an_entry_and_disables_it()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new StartupPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        await page.LoadAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(page.Entries.Count, page.Table.Items.Count);
        Assert.Contains(page.Table.Items.Cast<StartupEntry>(), entry => entry.Source == StartupSource.ScheduledTask);

        page.ShowEntry("Discord");
        Assert.True(page.IsDetailShown);
        Assert.Equal("Discord Inc.", page.Detail.Facts.ValueOf("Herausgeber"));
        Assert.Equal("Deaktivieren", ((Controls.IconLabel)page.Detail.ToggleButton.Content!).Text);
        await StartupService.DisableAsync(page.Detail.Entry!);
        await page.LoadAsync();
        Assert.Equal("Aktivieren", ((Controls.IconLabel)page.Detail.ToggleButton.Content!).Text);
        Assert.StartsWith("Deaktiviert seit", page.Detail.Facts.ValueOf("Status"), StringComparison.Ordinal);

        page.ShowEntry("Zoom Updater");
        Assert.False(page.Detail.ToggleButton.IsVisible);
        Assert.False(page.Detail.DeleteButton.IsVisible);
        Assert.Contains("Aufgabenplanung", page.Detail.Message.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_page_shows_the_packaged_apps_of_the_demo_under_their_own_source_switchable_but_never_deleted()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new StartupPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        await page.LoadAsync();
        Dispatcher.UIThread.RunJobs();

        page.Toolbar.FilterIndex = 4;
        Dispatcher.UIThread.RunJobs();
        var rows = page.Table.Items.Cast<StartupEntry>().ToList();
        Assert.Equal(["Microsoft Teams", "Xbox"], rows.Select(entry => entry.Name));
        Assert.All(rows, entry => Assert.Equal(StartupSource.PackagedApp, entry.Source));
        Assert.True(rows[0] is { IsEnabled: true, Publisher: "Microsoft Corporation", Impact: StartupImpact.High });
        Assert.True(rows[1] is { IsEnabled: false, TaskState: PackagedTaskState.DisabledByUser });
        Assert.DoesNotContain(page.Entries, entry => entry.Name == "Rechner"); // a package without a startup task

        page.ShowEntry("Xbox");
        Assert.True(page.IsDetailShown);
        Assert.Equal("App-Paket", page.Detail.Facts.ValueOf("Quelle"));
        Assert.Equal("Microsoft.GamingApp_8wekyb3d8bbwe", page.Detail.Facts.ValueOf("Paket"));
        Assert.Equal("Xbox.App.Tasks.FullTrustComponent", page.Detail.Facts.ValueOf("Startaufgabe"));
        Assert.Equal("Deaktiviert (vom Benutzer)", page.Detail.Facts.ValueOf("Status"));
        Assert.True(page.Detail.ToggleButton.IsVisible);
        Assert.Equal("Aktivieren", ((Controls.IconLabel)page.Detail.ToggleButton.Content!).Text);
        Assert.False(page.Detail.DeleteButton.IsVisible);

        await StartupService.EnableAsync(page.Detail.Entry!);
        await page.LoadAsync();
        Assert.Equal("Aktiviert", page.Detail.Facts.ValueOf("Status"));
        Assert.Equal("Deaktivieren", ((Controls.IconLabel)page.Detail.ToggleButton.Content!).Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task After_deleting_an_entry_the_page_offers_its_way_back_and_its_run()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new StartupPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1400, Height = 800 };
        window.Show();
        await page.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.UndoButton.IsVisible);
        Assert.False(page.HistoryButton.IsVisible);

        var discord = page.Entries.Single(entry => entry.Name == "Discord");
        var questions = new List<Confirmation>();
        page.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        await page.DeleteAsync(discord);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Rückgängig machen", Assert.Single(questions).Message, StringComparison.Ordinal);
        Assert.DoesNotContain(page.Entries, entry => entry.Id == discord.Id);
        // the entry left the list: "Rückgängig machen" and "Im Verlauf ansehen" stand right there
        Assert.True(page.UndoButton.IsVisible);
        Assert.True(page.HistoryButton.IsVisible);

        await page.UndoAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(page.Entries, entry => entry.Id == discord.Id);
        Assert.EndsWith("wiederhergestellt.", page.Message.Text, StringComparison.Ordinal);
        Assert.False(page.UndoButton.IsVisible);
        window.Close();
    }

    private static void AcceptElevation()
    {
        var files = Files;
        var registry = Registry;
        Commands.Elevated = (_, arguments) =>
        {
            files.IsElevated = registry.IsElevated = true;
            try
            {
                return new ProcessResult(ElevationService.ExecuteJobFile(arguments[1], arguments[2]), "", "");
            }
            finally
            {
                files.IsElevated = registry.IsElevated = false;
            }
        };
    }
}
