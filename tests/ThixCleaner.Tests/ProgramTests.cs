using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// "Programme" (docs/DESIGN.md › Programs): the uninstall entries of both registry views and both hives (system components and updates hidden), an
/// orphaned entry removed into the backup and written back, the vendor's uninstaller started through the shell and recorded as final (declined, a
/// restart), the policy DisableUninstall, ThixCleaner itself protected; the apps of the macOS demo with their leftovers, uninstalled into the backup
/// (the bundle through the elevated helper) and reverted, a running app and an app of macOS refused; and the page.
/// </summary>
public sealed class ProgramTests : IDisposable
{
    private const string Uninstall = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UserUninstall = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly TestData _data = new();

    public ProgramTests()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
        // "missing" is certain only on a fixed drive of the machine (ProgramPaths)
        Files.AddDrive(new DriveSpace(@"C:\", "Windows", 500L * 1024 * 1024 * 1024, 100L * 1024 * 1024 * 1024));
        Files.AddFolder(Machine.Paths[KnownFolder.LocalAppData]!);
    }

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static MemoryRegistry Registry => (MemoryRegistry)Machine.Registry;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    [Fact]
    public async Task Uninstall_entries_of_both_views_are_read_and_system_components_and_updates_are_hidden()
    {
        Files.AddFile(@"C:\Program Files\Mozilla Firefox\uninstall\helper.exe", 1024);
        Entry(Uninstall, "Mozilla Firefox 133.0 (x64 de)", ("DisplayName", "Mozilla Firefox (x64 de)"), ("Publisher", "Mozilla"), ("DisplayVersion", "133.0"),
            ("InstallDate", "20261105"), ("InstallLocation", @"C:\Program Files\Mozilla Firefox"), ("UninstallString", "\"C:\\Program Files\\Mozilla Firefox\\uninstall\\helper.exe\""));
        Registry.Seed(RegistryPath.Combine(Uninstall, "Mozilla Firefox 133.0 (x64 de)"), RegistryValue.DWord("EstimatedSize", 245_000));
        Entry(Uninstall32, "{AC76BA86}", ("DisplayName", "Adobe Acrobat Reader"), ("UninstallString", "MsiExec.exe /I{AC76BA86}"), ("InstallLocation", @"C:\Program Files (x86)\Adobe\"));
        Entry(UserUninstall, "Spotify", ("DisplayName", "Spotify"), ("UninstallString", "\"C:\\Users\\Anna\\AppData\\Roaming\\Spotify\\Spotify.exe\" /uninstall"),
            ("InstallLocation", @"%APPDATA%\Spotify"));
        Files.AddFile(@"C:\Users\Anna\AppData\Roaming\Spotify\Spotify.exe", 30_000_000);
        Entry(Uninstall, "{Component}", ("DisplayName", "Microsoft Update Health Tools"), ("UninstallString", "MsiExec.exe /X{Component}"));
        Registry.Seed(RegistryPath.Combine(Uninstall, "{Component}"), RegistryValue.DWord("SystemComponent", 1));
        Entry(Uninstall, "KB5002623", ("DisplayName", "Sicherheitsupdate für Office (KB5002623)"), ("ParentKeyName", "Office16.PROPLUS"));
        Entry(Uninstall, "Hotfix", ("DisplayName", "Hotfix für Windows"), ("ReleaseType", "Hotfix"));
        Entry(Uninstall, "NoName", ("UninstallString", @"C:\x\unins000.exe"));

        var programs = await ProgramService.ListAsync();

        Assert.Equal(["Adobe Acrobat Reader", "Mozilla Firefox (x64 de)", "Spotify"], programs.Select(program => program.Name));
        var firefox = programs.Single(program => program.Name.StartsWith("Mozilla", StringComparison.Ordinal));
        Assert.True(firefox is { Publisher: "Mozilla", Version: "133.0", Scope: InstallScope.AllUsers, Is32Bit: false, UninstallerExists: true,
            InstallLocationExists: true, IsOrphaned: false, CanUninstall: true, CanRemoveEntry: false });
        Assert.Equal(245_000L * 1024, firefox.SizeBytes);
        Assert.Equal(new DateTime(2026, 11, 5), firefox.InstallDate!.Value.Date);
        Assert.Equal(RegistryPath.Combine(Uninstall, "Mozilla Firefox 133.0 (x64 de)"), firefox.RegistryKey);
        var adobe = programs.Single(program => program.Name.StartsWith("Adobe", StringComparison.Ordinal));
        Assert.True(adobe is { Is32Bit: true, UninstallerExists: null, InstallLocationExists: false, IsOrphaned: false, CanUninstall: true });
        var spotify = programs.Single(program => program.Name == "Spotify");
        Assert.True(spotify is { Scope: InstallScope.User, InstallLocationExists: true, SizeBytes: null, InstallDate: null });
        Assert.Equal(@"C:\Users\Anna\AppData\Roaming\Spotify", ProgramService.RevealPathOf(spotify));
        Assert.Equal(@"C:\Users\Anna\AppData\Roaming\Spotify", ProgramService.Reveal(spotify));
        Assert.Empty(_data.Actions);
        Assert.Contains((@"C:\Program Files\Mozilla Firefox", "Mozilla"), ProgramService.PublisherFolders());
    }

    [Fact]
    public async Task An_orphaned_entry_is_removed_into_the_backup_and_the_revert_writes_it_back()
    {
        Entry(UserUninstall, "OldTool_is1", ("DisplayName", "OldTool 2.1"), ("Publisher", "OldVendor"), ("InstallLocation", @"C:\Users\Anna\AppData\Local\OldTool\"),
            ("UninstallString", "\"C:\\Users\\Anna\\AppData\\Local\\OldTool\\unins000.exe\""));
        var key = RegistryPath.Combine(UserUninstall, "OldTool_is1");
        var orphan = (await ProgramService.ListAsync()).Single();
        Assert.True(orphan is { IsOrphaned: true, CanRemoveEntry: true, CanUninstall: false, UninstallerExists: false, InstallLocationExists: false });
        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.UninstallAsync(orphan));
        Assert.False(ProgramService.PlanRemoveEntry(orphan).IsFinal);

        var removed = await ProgramService.RemoveEntryAsync(orphan);

        Assert.True(removed.Succeeded, removed.Problem);
        Assert.False(Registry.KeyExists(key));
        var item = removed.Items.Single();
        Assert.True(item is { Kind: RunItemKind.Program, CleanerId: ProgramService.EntryCleanerId, Revertible: true, BackedUp: true });
        Assert.Equal(RunKind.Programs, removed.Run.Kind);
        Assert.Equal("Programme: Eintrag „OldTool 2.1“ entfernt", removed.Run.Summary);
        var reg = TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(removed.Run)!, "registry.reg"));
        Assert.Contains(@"[HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\OldTool_is1]", reg, StringComparison.Ordinal);
        Assert.Empty(await ProgramService.ListAsync());

        var reverted = RevertService.RevertRun(removed.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Equal("OldTool 2.1", Registry.GetValue(key, "DisplayName")!.Text);
        Assert.Equal("OldVendor", Registry.GetValue(key, "Publisher")!.Text);
    }

    [Fact]
    public async Task An_installed_programs_entry_is_not_removed_DisableUninstall_refuses_everything_and_ThixCleaner_is_protected()
    {
        Files.AddFile(@"C:\Program Files\7-Zip\Uninstall.exe", 1024);
        Entry(Uninstall, "7-Zip", ("DisplayName", "7-Zip 24.08"), ("UninstallString", "\"C:\\Program Files\\7-Zip\\Uninstall.exe\""), ("InstallLocation", @"C:\Program Files\7-Zip"));
        Entry(UserUninstall, "ThixCleaner", ("DisplayName", "ThixCleaner"), ("UninstallString", "\"C:\\Users\\Anna\\AppData\\Local\\Programs\\ThixCleaner\\ThixCleaner.exe\" --uninstall"));
        Files.AddFile(@"C:\Users\Anna\AppData\Local\Programs\ThixCleaner\ThixCleaner.exe", 1024);
        Entry(UserUninstall, "Gone", ("DisplayName", "Gone"), ("UninstallString", @"C:\Gone\unins000.exe"));
        var programs = await ProgramService.ListAsync();
        var sevenZip = programs.Single(program => program.Name.StartsWith("7-Zip", StringComparison.Ordinal));
        var self = programs.Single(program => program.Name == "ThixCleaner");
        var gone = programs.Single(program => program.Name == "Gone");

        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.RemoveEntryAsync(sevenZip));
        Assert.True(self is { IsProtected: true, CanUninstall: false, CanRemoveEntry: false });
        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.UninstallAsync(self));

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableUninstall");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => ProgramService.UninstallAsync(sevenZip));
        Assert.Contains("DisableUninstall", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.RemoveEntryAsync(gone));
        Assert.True(Registry.KeyExists(gone.RegistryKey));
        Assert.Empty(Commands.Calls);
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);
    }

    [Fact]
    public async Task Uninstall_starts_the_vendors_uninstaller_through_the_shell_and_records_it_as_final()
    {
        Files.AddFile(@"C:\Program Files\Mozilla Firefox\uninstall\helper.exe", 1024);
        Entry(Uninstall, "Firefox", ("DisplayName", "Mozilla Firefox"), ("UninstallString", "\"C:\\Program Files\\Mozilla Firefox\\uninstall\\helper.exe\" /S"),
            ("InstallLocation", @"C:\Program Files\Mozilla Firefox"));
        Entry(Uninstall, "Reader", ("DisplayName", "It's Reader"), ("UninstallString", "MsiExec.exe /X{AC76BA86-7AD7}"));
        Commands.Install("powershell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
        var firefox = (await ProgramService.ListAsync()).Single(program => program.Name == "Mozilla Firefox");
        Assert.True(ProgramService.PlanUninstall(firefox).IsFinal);

        var result = await ProgramService.UninstallAsync(firefox);

        var call = Commands.Calls.Single(call => call.Program == "powershell");
        Assert.Equal(["-NoProfile", "-NonInteractive", "-EncodedCommand"], call.Arguments.Take(3));
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(call.Arguments[3]));
        Assert.Contains("Start-Process -FilePath 'C:\\Program Files\\Mozilla Firefox\\uninstall\\helper.exe' -ArgumentList '/S' -Wait -PassThru", script, StringComparison.Ordinal);
        Assert.Contains("exit 1223", script, StringComparison.Ordinal);
        var item = result.Items.Single();
        Assert.True(item is { Kind: RunItemKind.Program, Outcome: RunItemOutcome.Removed, Revertible: false, BackedUp: false, CleanerId: ProgramService.UninstallCleanerId });
        Assert.Contains("endgültig", item.Message, StringComparison.Ordinal);
        Assert.Equal("Programme: „Mozilla Firefox“ deinstalliert", result.Run.Summary);
        Assert.False(RevertService.CanRevert(result.Run));

        // a quote in a name is no problem for the script, MsiExec has no path; the prompt declined: nothing happened, the run says so
        var reader = (await ProgramService.ListAsync()).Single(program => program.Name == "It's Reader");
        Assert.True(reader is { UninstallerExists: null, CanUninstall: true });
        Commands.Answer("powershell", "-NoProfile", "", exitCode: ICommandRunner.DeclinedExitCode);
        var declined = await ProgramService.UninstallAsync(reader);
        Assert.False(declined.Succeeded);
        Assert.StartsWith("Administratorrechte abgelehnt", declined.Problem, StringComparison.Ordinal);
        Assert.Contains("-FilePath 'MsiExec.exe' -ArgumentList '/X{AC76BA86-7AD7}'",
            Encoding.Unicode.GetString(Convert.FromBase64String(Commands.Calls.Last().Arguments[3])), StringComparison.Ordinal);

        // MSI's 3010: done, a restart finishes it
        Commands.Answer("powershell", "-NoProfile -NonInteractive", "", exitCode: 3010); // the longest answer wins
        var restart = await ProgramService.UninstallAsync(reader);
        Assert.True(restart.Succeeded);
        Assert.Contains("Neustart", restart.Items.Single().Message, StringComparison.Ordinal);

        // a failing uninstaller is a failed item with its message
        Commands.Answer("powershell", "-NoProfile -NonInteractive -EncodedCommand", "", exitCode: 1, error: "Das Deinstallieren wurde abgebrochen.");
        var failed = await ProgramService.UninstallAsync(reader);
        Assert.Equal(RunItemOutcome.Failed, failed.Items.Single().Outcome);
        Assert.Contains("abgebrochen", failed.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mac_app_goes_with_its_leftovers_into_the_backup_and_the_revert_brings_everything_back()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var programs = await ProgramService.ListAsync();
        Assert.Contains(programs, program => program.Name == "Adobe Acrobat" && program.BundlePath == "/Applications/Adobe Acrobat DC/Adobe Acrobat.app");
        Assert.True(programs.Single(program => program.Name == "ThixDock") is { Scope: InstallScope.User, Version: "0.1.42", BundleId: "info.schmoldt.thixdock" });
        var slack = programs.Single(program => program.Name == "Slack");
        Assert.True(slack is { BundleId: "com.tinyspeck.slackmacgap", Version: "4.41.97", Scope: InstallScope.AllUsers, CanUninstall: true, Publisher: "Tinyspeck" });
        Assert.True(slack.SizeBytes > 400 * 1024 * 1024);

        var leftovers = ProgramService.LeftoversOf(slack);
        Assert.Equal(
            ["/Users/anna/Library/Application Support/com.tinyspeck.slackmacgap", "/Users/anna/Library/Caches/com.tinyspeck.slackmacgap",
                "/Users/anna/Library/HTTPStorages/com.tinyspeck.slackmacgap", "/Users/anna/Library/Preferences/com.tinyspeck.slackmacgap.plist",
                "/Users/anna/Library/Saved Application State/com.tinyspeck.slackmacgap.savedState"],
            leftovers.Select(leftover => leftover.Path).Order(StringComparer.Ordinal));
        var plan = ProgramService.PlanUninstall(slack);
        Assert.False(plan.IsFinal);
        Assert.Equal(slack.SizeBytes + leftovers.Sum(leftover => leftover.Bytes), plan.TotalBytes);

        var result = await ProgramService.UninstallAsync(slack, plan);

        Assert.True(result.Succeeded, result.Problem);
        Assert.False(Files.FolderExists(slack.BundlePath));
        Assert.All(leftovers, leftover => Assert.Null(Files.Info(leftover.Path)));
        Assert.Contains(Commands.Calls, call => call.Elevated); // a bundle in /Applications goes through the elevated helper
        var bundle = result.Items.Single(item => item.Kind == RunItemKind.Program);
        Assert.True(bundle is { BackedUp: true, Revertible: true, CleanerId: ProgramService.AppCleanerId });
        Assert.StartsWith("Deinstalliert", bundle.Message, StringComparison.Ordinal);
        Assert.Equal(5, result.Items.Count(item => item.CleanerId == ProgramService.LeftoverCleanerId));
        Assert.Equal("Programme: „Slack“ deinstalliert (mit 5 Resten)", result.Run.Summary);
        Assert.DoesNotContain(await ProgramService.ListAsync(), program => program.Name == "Slack");

        // the bundle belonged to root: it goes back through the elevated helper, which gives the folders it made again their owner and mode
        var reverted = await ProgramService.RevertAsync(result.Run.Id);
        Assert.Equal(6, reverted.Restored);
        Assert.True(Files.FileExists("/Applications/Slack.app/Contents/Info.plist"));
        var toRoot = Commands.Calls.Where(call => call.Program == "/usr/sbin/chown" && call.Arguments is ["-h", "0:0", ..]).SelectMany(call => call.Arguments.Skip(2)).ToList();
        Assert.Contains("/Applications/Slack.app", toRoot);
        Assert.Contains("/Applications/Slack.app/Contents/Frameworks", toRoot);
        Assert.Contains(Commands.Calls, call => call.Program == "/bin/chmod" && call.Arguments is ["-h", "0755", ..] && call.Arguments.Contains("/Applications/Slack.app"));
        Assert.All(leftovers, leftover => Assert.NotNull(Files.Info(leftover.Path)));
        Assert.Contains(await ProgramService.ListAsync(), program => program.Name == "Slack");
    }

    [Fact]
    public async Task A_running_app_an_app_of_macOS_ThixCleaner_and_a_forged_path_are_not_uninstalled()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var programs = await ProgramService.ListAsync();
        var spotify = programs.Single(program => program.Name == "Spotify");
        var running = await Assert.ThrowsAsync<BusinessException>(() => ProgramService.UninstallAsync(spotify));
        Assert.Contains("läuft noch", running.Message, StringComparison.Ordinal);

        var safari = programs.Single(program => program.Name == "Safari");
        Assert.True(safari is { IsProtected: true, CanUninstall: false });
        Assert.Empty(ProgramService.LeftoversOf(safari));
        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.UninstallAsync(safari));
        Assert.True(programs.Single(program => program.Name == "ThixCleaner").IsProtected);
        Assert.False(programs.Single(program => program.Name == "Xcode").IsProtected); // an app of Apple from the App Store

        var forged = spotify with { Id = "/Users/anna/Documents", BundlePath = "/Users/anna/Documents", Executable = "" };
        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.UninstallAsync(forged));
        await Assert.ThrowsAsync<BusinessException>(() => ProgramService.RemoveEntryAsync(spotify));
        Assert.True(Files.FolderExists("/Users/anna/Documents"));
        Assert.True(Files.FolderExists("/Applications/Spotify.app"));

        // over the limit of the backup: without the person's "Ohne Sicherung fortfahren" the app stays
        SettingsService.Update(settings => settings with { BackupMaxBytes = SettingsService.MinBackupBytes });
        var xcode = programs.Single(program => program.Name == "Xcode");
        var plan = ProgramService.PlanUninstall(xcode);
        Assert.True(plan.NeedsDecision);
        var kept = await ProgramService.UninstallAsync(xcode, plan);
        Assert.False(kept.Succeeded);
        Assert.True(Files.FolderExists(xcode.BundlePath));
        Assert.Equal("Programme: „Xcode“ nicht deinstalliert", kept.Run.Summary);
    }

    [AvaloniaFact]
    public async Task The_page_lists_filters_the_orphans_and_shows_the_detail()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new ProgramsPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        await page.LoadAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(page.Programs.Count, page.Table.Items.Count);
        Assert.DoesNotContain(page.Programs, program => program.Name.StartsWith("Sicherheitsupdate", StringComparison.Ordinal) || program.Name == "Microsoft Update Health Tools");
        // OldTool 2.1 (all users) and Steam are orphans of the demo, OldTool 2.4 (this user) one of the registry cleaner's demo
        Assert.Equal(["OldTool 2.1", "OldTool 2.4", "Steam"], page.Programs.Where(program => program.IsOrphaned).Select(program => program.Name));

        page.ShowProgram("OldTool 2.1");
        Assert.True(page.IsDetailShown);
        Assert.True(page.Detail.RemoveEntryButton.IsVisible);
        Assert.False(page.Detail.UninstallButton.IsVisible);
        Assert.Equal("Fehlt", page.Detail.Facts.ValueOf("Deinstallationsprogramm"));

        page.ShowProgram("Mozilla Firefox (x64 de)");
        Assert.True(page.Detail.UninstallButton.IsVisible);
        Assert.False(page.Detail.RemoveEntryButton.IsVisible);
        Assert.Equal("Mozilla", page.Detail.Facts.ValueOf("Herausgeber"));
        Assert.Null(page.Detail.Facts.ValueOf("Bundle-ID"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task After_removing_an_orphaned_entry_the_page_offers_its_way_back_and_its_run()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new ProgramsPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1400, Height = 800 };
        window.Show();
        await page.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.UndoButton.IsVisible);

        var steam = page.Programs.Single(program => program.Name == "Steam");
        page.Confirm = _ => Task.FromResult(true);
        await page.RemoveEntryAsync(steam);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(page.Programs, program => program.Name == "Steam");
        Assert.True(page.UndoButton.IsVisible);
        Assert.True(page.HistoryButton.IsVisible);

        await page.UndoAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(page.Programs, program => program.Name == "Steam");
        Assert.EndsWith("wiederhergestellt.", page.Message.Text, StringComparison.Ordinal);
        Assert.False(page.UndoButton.IsVisible);
        window.Close();
    }

    private static void Entry(string root, string keyName, params (string Name, string Value)[] values)
    {
        foreach (var (name, value) in values)
        {
            Registry.Seed(RegistryPath.Combine(root, keyName), RegistryValue.String(name, value));
        }
    }
}
