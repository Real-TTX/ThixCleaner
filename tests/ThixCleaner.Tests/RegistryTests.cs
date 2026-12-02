using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// The registry cleaner (docs/DESIGN.md › Registry): every kind of problem is found on a registry and files in memory, the careful cases are never
/// reported (variables, quoted paths with arguments, host programs, the Windows folder, network paths, other drives, unreadable folders, Windows
/// Installer entries, known extensions …), the fix is one run with its backup (snapshot, registry.reg, the shortcut in items/) and the revert
/// puts everything back – HKLM through the elevated helper; the policies refuse, a problem that is gone by now is skipped, the demo computer
/// has every kind. The page: scan, confirmation, fix and revert on the demo computer. Nothing touches this computer.
/// </summary>
public sealed class RegistryTests : IDisposable
{
    private const string Run = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string MachineRun = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AppPaths = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string UserAppPaths = @"HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths";
    private const string SharedDlls = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string Uninstall = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UserUninstall = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Classes = @"HKCU\Software\Classes";
    private const string MuiCache = RegistryScanService.MuiCacheKey;

    private readonly TestData _data = new();

    public RegistryTests()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
        Files.AddDrive(new DriveSpace(@"C:\", "Windows", 500L << 30, 100L << 30));
        Files.AddDrive(new DriveSpace(@"D:\", "Daten", 900L << 30, 400L << 30));
        Files.AddDrive(new DriveSpace(@"E:\", "USB", 64L << 30, 10L << 30, IsRemovable: true));
        Files.AddFile(@"C:\Program Files\Present\present.exe", 1000);
        Files.AddFile(@"C:\Program Files\Present\present.dll", 1000);
        Files.AddFile(@"C:\Program Files\Common Files\Shared\shared.dll", 1000);
        Files.AddFile(@"C:\Windows\System32\notepad.exe", 1000);
        Files.AddFolder(@"C:\Users\Anna\AppData\Local\Programs");
        Files.AddFolder(@"C:\Users\Anna\Desktop");
        Files.AddFolder(@"D:\Tools");
    }

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static MemoryRegistry Registry => (MemoryRegistry)Machine.Registry;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    private static string Desktop => Machine.Paths[KnownFolder.Desktop]!;

    [Fact]
    public void Every_kind_of_problem_is_found_with_its_place_reason_risk_and_rights()
    {
        Registry.Seed(SharedDlls, RegistryValue.DWord(@"C:\Program Files\Common Files\Gone\gone.dll", 1));
        Registry.Seed(SharedDlls, RegistryValue.DWord(@"C:\Program Files\Common Files\Shared\shared.dll", 2));
        Registry.Seed($@"{AppPaths}\gone.exe", RegistryValue.String("", @"C:\Program Files\Gone\gone.exe"));
        Registry.Seed($@"{AppPaths}\present.exe", RegistryValue.String("", @"C:\Program Files\Present\present.exe"));
        Registry.Seed($@"{UserAppPaths}\tool.exe", RegistryValue.String("", @"""D:\Tools\Old\tool.exe"""));
        SeedProgram(UserUninstall, "OldTool", "OldTool 2", @"C:\Users\Anna\AppData\Local\Programs\OldTool", @"""C:\Users\Anna\AppData\Local\Programs\OldTool\unins000.exe""");
        SeedProgram(Uninstall, "Present", "Present", @"C:\Program Files\Present", @"C:\Program Files\Present\uninstall.exe");
        Registry.Seed(Run, RegistryValue.String("Gone", @"""C:\Program Files\Gone\gone.exe"" --tray"));
        Registry.Seed(MachineRun, RegistryValue.String("Gone Helper", @"C:\Program Files\Gone Helper\helper.exe /background"));
        Registry.Seed(Run, RegistryValue.String("Present", @"""C:\Program Files\Present\present.exe"" --tray"));
        Registry.Seed(MuiCache, RegistryValue.String(@"C:\Users\Anna\Downloads\Setup.exe.FriendlyAppName", "Setup"));
        Registry.Seed(MuiCache, RegistryValue.String(@"C:\Users\Anna\Downloads\Setup.exe.ApplicationCompany", "Vendor"));
        Registry.Seed(MuiCache, RegistryValue.String(@"C:\Program Files\Present\present.exe.FriendlyAppName", "Present"));
        Registry.SeedKey($@"{Classes}\.empty");
        Registry.Seed($@"{Classes}\.gone", RegistryValue.String("", "Gone.Document"));
        Registry.Seed($@"{Classes}\.gone\OpenWithProgids", RegistryValue.Binary("Gone.Other"));
        Files.AddFile(MachinePath.Combine(Desktop, "Gone.lnk"), 2048);
        ShortcutTargets.Define(Files, MachinePath.Combine(Desktop, "Gone.lnk"), @"C:\Program Files\Gone\gone.exe");
        Files.AddFile(MachinePath.Combine(Desktop, "Present.lnk"), 2048);
        ShortcutTargets.Define(Files, MachinePath.Combine(Desktop, "Present.lnk"), @"%ProgramFiles%\Present\present.exe");
        var commonStartMenu = Machine.Paths[KnownFolder.CommonStartMenu]!;
        Files.AddFile(MachinePath.Combine(commonStartMenu, @"Programs\Gone\Gone.lnk"), 2048);
        ShortcutTargets.Define(Files, MachinePath.Combine(commonStartMenu, @"Programs\Gone\Gone.lnk"), @"C:\Program Files\Gone\gone.exe");

        var issues = RegistryScanService.Scan();

        Assert.Equal(RegistryScanService.Types, issues.Select(issue => issue.Type).Distinct());
        var dll = Assert.Single(issues, issue => issue.Type == RegistryIssueType.MissingSharedDll);
        Assert.Equal((RegistryFix.RemoveValue, "gone.dll", Risk.Caution, true), (dll.Fix, dll.Name, dll.Risk, dll.RequiresAdmin));
        Assert.Equal([@"HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\tool.exe", $@"{AppPaths}\gone.exe"],
            issues.Where(issue => issue.Type == RegistryIssueType.InvalidAppPath).Select(issue => issue.Location).Order());
        Assert.Equal(@"D:\Tools\Old\tool.exe", issues.Single(issue => issue.Name == "tool.exe").Target);
        Assert.False(issues.Single(issue => issue.Name == "tool.exe").RequiresAdmin);
        var uninstall = Assert.Single(issues, issue => issue.Type == RegistryIssueType.ObsoleteUninstallEntry);
        Assert.Equal(("OldTool 2", RegistryFix.RemoveKey, false), (uninstall.Name, uninstall.Fix, uninstall.RequiresAdmin));
        Assert.Contains("Nicht mehr installiert", uninstall.Reason, StringComparison.Ordinal);
        Assert.Equal(["Gone", "Gone Helper"], issues.Where(issue => issue.Type == RegistryIssueType.InvalidStartupEntry).Select(issue => issue.Name));
        Assert.Equal(@"C:\Program Files\Gone Helper\helper.exe", issues.Single(issue => issue.Name == "Gone Helper").Target);
        Assert.True(issues.Single(issue => issue.Name == "Gone Helper").RequiresAdmin);
        Assert.Equal(2, issues.Count(issue => issue.Type == RegistryIssueType.MuiCacheEntry));
        Assert.Equal([".empty", ".gone"], issues.Where(issue => issue.Type == RegistryIssueType.UnusedFileExtension).Select(issue => issue.Name));
        Assert.All(issues.Where(issue => issue.Type == RegistryIssueType.UnusedFileExtension), issue => Assert.Equal(Risk.Caution, issue.Risk));
        var shortcuts = issues.Where(issue => issue.Type == RegistryIssueType.BrokenShortcut).ToList();
        Assert.Equal(2, shortcuts.Count);
        Assert.Equal([false, true], shortcuts.Select(issue => issue.RequiresAdmin).Order());
        Assert.All(shortcuts, issue => Assert.Equal((RegistryFix.RemoveFile, "Gone"), (issue.Fix, issue.Name)));
        Assert.All(issues, issue => Assert.False(string.IsNullOrWhiteSpace(issue.Reason)));
        Assert.Equal(issues.Count, issues.Select(issue => issue.Id).Distinct().Count());

        // a Mac has no registry
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        Assert.Throws<BusinessException>(() => RegistryScanService.Scan());
    }

    [Fact]
    public void What_is_not_certain_is_never_a_problem()
    {
        Files.NeedsAdmin(@"C:\Program Files\Locked");
        Files.AddLink(@"C:\Users\Anna\Linked", @"D:\Elsewhere");
        string[] commands =
        [
            @"%ProgramFiles%\Present\present.exe",                    // a variable that expands to a program that is there
            @"""C:\Program Files\Present\present.exe"" /min",         // quoted with arguments
            @"C:\Program Files\Present\present.exe --tray -x",         // unquoted with spaces and arguments
            @"rundll32.exe C:\Program Files\Gone\gone.dll,Start",      // a host program
            @"C:\Windows\System32\rundll32.exe C:\Gone\gone.dll,Run",  // a host program with its path
            @"%windir%\system32\gone.exe",                             // the Windows folder (a 32-bit entry sees another System32)
            @"C:\Windows\SysWOW64\gone.exe",
            @"\\server\share\gone.exe",                                // a network path
            @"E:\Portable\gone.exe",                                   // a removable drive
            @"Z:\Mapped\gone.exe",                                     // a drive this computer does not have
            @"%NOSUCHVARIABLE%\gone.exe",                              // an unknown variable
            "ctfmon.exe",                                              // a name Windows finds on its path
            @"C:\Program Files\Locked\gone.exe",                       // a folder that cannot be read
            @"C:\Users\Anna\Linked\gone.exe",                          // behind a link
            @"""C:\Program Files\Gone\gone.exe",                       // an open quote
            @"C:\Program Files\Gone\gone tool",                        // no program ending
        ];
        for (var index = 0; index < commands.Length; index++)
        {
            Registry.Seed(Run, RegistryValue.String($"Entry {index}", commands[index]));
            Registry.Seed($@"{AppPaths}\entry{index}.exe", RegistryValue.String("", commands[index]));
        }

        Registry.Seed(Run, RegistryValue.String("", @"C:\Gone\default.exe"));                                   // the default value of Run
        Registry.Seed(Run, RegistryValue.DWord("Number", 1));                                                    // no text
        Registry.Seed(SharedDlls, RegistryValue.DWord(@"C:\Windows\System32\gone.dll", 1));
        Registry.Seed(SharedDlls, RegistryValue.DWord(@"E:\gone.dll", 1));
        Registry.Seed(MuiCache, RegistryValue.String(@"@%SystemRoot%\system32\shell32.dll,-21787", "Ordner"));
        Registry.Seed(MuiCache, RegistryValue.String("LangID", "x"));
        Registry.Seed(MuiCache, RegistryValue.String(@"\\NAS\Setup.exe.FriendlyAppName", "Setup"));

        // uninstall entries of Windows Installer, a system component, an update, one without a name, one whose folder is there
        SeedProgram(Uninstall, "{11111111-2222-3333-4444-555555555555}", "Msi Program", @"C:\Program Files\Gone Msi", "MsiExec.exe /X{11111111-2222-3333-4444-555555555555}");
        SeedProgram(Uninstall, "Component", "Component", @"C:\Program Files\Gone Component", @"C:\Program Files\Gone Component\u.exe");
        Registry.Seed($@"{Uninstall}\Component", RegistryValue.DWord("SystemComponent", 1));
        SeedProgram(Uninstall, "Installer", "Installer", @"C:\Program Files\Gone Installer", @"C:\Program Files\Gone Installer\u.exe");
        Registry.Seed($@"{Uninstall}\Installer", RegistryValue.DWord("WindowsInstaller", 1));
        SeedProgram(Uninstall, "Update", "Update", @"C:\Program Files\Gone Update", @"C:\Program Files\Gone Update\u.exe");
        Registry.Seed($@"{Uninstall}\Update", RegistryValue.String("ParentKeyName", "Gone"));
        SeedProgram(Uninstall, "Nameless", "", @"C:\Program Files\Gone Nameless", @"C:\Program Files\Gone Nameless\u.exe");
        SeedProgram(Uninstall, "Folder There", "Folder There", @"C:\Program Files\Present", @"C:\Program Files\Present\gone-uninstall.exe");
        SeedProgram(Uninstall, "Icon There", "Icon There", "", @"C:\Program Files\Gone Icon\u.exe");
        Registry.Seed($@"{Uninstall}\Icon There", RegistryValue.String("DisplayIcon", @"C:\Program Files\Present\present.exe,0"));
        SeedProgram(Uninstall, "Uninstaller Folder There", "Uninstaller Folder There", "", @"C:\Program Files\Present\gone-uninstall.exe");

        // extensions the machine knows, the person chose a program for, with a type, a verb or a program that is there
        Registry.SeedKey($@"{Classes}\.known");
        Registry.Seed(@"HKLM\SOFTWARE\Classes\.known", RegistryValue.String("", "txtfile"));
        Registry.SeedKey($@"{Classes}\.chosen");
        Registry.Seed(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.chosen\UserChoice", RegistryValue.String("ProgId", "Gone.File"));
        Registry.SeedKey($@"{Classes}\.opened\OpenWithProgids");
        Registry.Seed(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.opened\OpenWithList", RegistryValue.String("a", "notepad.exe"));
        Registry.Seed(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.opened\OpenWithList", RegistryValue.String("MRUList", "a"));
        Registry.Seed($@"{Classes}\.typed", RegistryValue.String("Content Type", "text/plain"));
        Registry.Seed($@"{Classes}\.verb\shell\open\command", RegistryValue.String("", "notepad.exe %1"));
        Registry.Seed($@"{Classes}\.handled", RegistryValue.String("", "Present.File"));
        Registry.SeedKey($@"{Classes}\Present.File");
        Registry.SeedKey($@"{Classes}\.listed\OpenWithProgids");
        Registry.Seed($@"{Classes}\.listed\OpenWithProgids", RegistryValue.Binary("Present.File"));
        Registry.Seed($@"{Classes}\noextension", RegistryValue.String("", "x"));

        // shortcuts: a target that cannot be read, a folder that is there, a target in the Windows folder, on a share, a .url
        Files.AddFile(MachinePath.Combine(Desktop, "Advertised.lnk"), 2048);
        foreach (var (name, target) in new[] { ("Folder.lnk", @"C:\Program Files\Present"), ("Tool.lnk", @"%windir%\system32\gone.exe"), ("Share.lnk", @"\\NAS\Daten") })
        {
            Files.AddFile(MachinePath.Combine(Desktop, name), 2048);
            ShortcutTargets.Define(Files, MachinePath.Combine(Desktop, name), target);
        }

        Files.AddFile(MachinePath.Combine(Desktop, "Web.url"), 200);
        ShortcutTargets.Define(Files, MachinePath.Combine(Desktop, "Web.url"), @"C:\Gone\web.exe");
        Files.AddFile(MachinePath.Combine(Desktop, @"Ordner\Deep.lnk"), 2048);
        ShortcutTargets.Define(Files, MachinePath.Combine(Desktop, @"Ordner\Deep.lnk"), @"C:\Gone\deep.exe"); // the desktop is read at its top only

        var issues = RegistryScanService.Scan();

        Assert.Empty(issues.Select(issue => issue.Location));
        Assert.Equal(TargetState.Missing, ProgramPaths.StateOf(@"C:\Program Files\Gone\gone.exe"));
        Assert.Equal(TargetState.Unknown, ProgramPaths.StateOf(@"C:\Program Files\Locked\gone.exe"));
        Assert.Equal(@"C:\Program Files\Present\present.exe", ProgramPaths.ProgramOf(@"%ProgramFiles%\Present\present.exe --x"));
        Assert.Null(ProgramPaths.Expand(@"%NOSUCHVARIABLE%\x.exe"));
    }

    [Fact]
    public async Task Fixing_is_one_run_with_its_backup_and_the_revert_puts_values_keys_and_shortcuts_back_HKLM_through_the_helper()
    {
        Registry.Seed(Run, RegistryValue.String("Gone", @"""C:\Program Files\Gone\gone.exe"" --tray"));
        Registry.Seed(Run, RegistryValue.String("Present", @"""C:\Program Files\Present\present.exe"""));
        Registry.Seed(MuiCache, RegistryValue.String(@"C:\Users\Anna\Downloads\Setup.exe.FriendlyAppName", "Setup"));
        Registry.Seed($@"{Classes}\.gone", RegistryValue.String("", "Gone.Document"));
        Registry.Seed($@"{Classes}\.gone\OpenWithProgids", RegistryValue.Binary("Gone.Other"));
        Registry.Seed($@"{AppPaths}\gone.exe", RegistryValue.String("", @"C:\Program Files\Gone\gone.exe"));
        Registry.Seed($@"{AppPaths}\gone.exe", RegistryValue.String("Path", @"C:\Program Files\Gone"));
        var shortcut = MachinePath.Combine(Desktop, "Gone.lnk");
        Files.AddFile(shortcut, 2048);
        ShortcutTargets.Define(Files, shortcut, @"C:\Program Files\Gone\gone.exe");
        RunElevatedInProcess();

        var issues = RegistryScanService.Scan();
        Assert.Equal(5, issues.Count);
        Assert.Equal(1, RegistryFixService.NeedingElevation(issues));
        var plan = RegistryFixService.Plan(issues);
        Assert.False(plan.IsFinal);
        Assert.Equal(plan.TotalBytes, plan.BackupBytes);

        var run = await RegistryFixService.FixAsync(issues, plan);

        Assert.Equal((RunKind.Registry, RunOutcome.Completed, BackupState.Backed, 5), (run.Kind, run.Outcome, run.BackupState, run.ItemCount));
        var items = HistoryService.Items(run.Id);
        Assert.All(items, item => Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true }, item.Message));
        Assert.Equal(["registry.apppaths", "registry.extensions", "registry.muicache", "registry.shortcuts", "registry.startup"], items.Select(item => item.CleanerId).Order());
        Assert.Null(Registry.GetValue(Run, "Gone"));
        Assert.NotNull(Registry.GetValue(Run, "Present"));
        Assert.Empty(Registry.Values(MuiCache));
        Assert.False(Registry.KeyExists($@"{Classes}\.gone"));
        Assert.False(Registry.KeyExists($@"{AppPaths}\gone.exe"));
        Assert.False(Files.FileExists(shortcut));
        Assert.Contains(Commands.Calls, call => call.Elevated && call.Arguments[0] == ElevationService.JobArgument);

        var backup = BackupService.FolderOf(run)!;
        var reg = TestData.ReadRegFile(MachinePath.Combine(backup, "registry.reg"));
        Assert.StartsWith("Windows Registry Editor Version 5.00", reg, StringComparison.Ordinal);
        Assert.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\gone.exe]", reg, StringComparison.Ordinal);
        Assert.Contains(@"[HKEY_CURRENT_USER\Software\Classes\.gone\OpenWithProgids]", reg, StringComparison.Ordinal);
        Assert.Contains("\"Gone\"=\"\\\"C:\\\\Program Files\\\\Gone\\\\gone.exe\\\" --tray\"", reg, StringComparison.Ordinal);
        var file = items.Single(item => item.Kind == RunItemKind.File);
        Assert.True(Files.FileExists(MachinePath.Combine(backup, file.BackupPath)));

        // nothing is left to find – the revert brings it all back, HKLM through the helper (the system asks once)
        Assert.Empty(RegistryScanService.Scan());
        var reverted = await RegistryFixService.RevertAsync(run.Id);

        Assert.Equal(5, reverted.Restored);
        Assert.Empty(reverted.NeedsAdmin);
        Assert.Equal(BackupState.Restored, reverted.Run.BackupState);
        Assert.Equal("\"C:\\Program Files\\Gone\\gone.exe\" --tray", Registry.GetValue(Run, "Gone")!.Text);
        Assert.Equal("Setup", Registry.GetValue(MuiCache, @"C:\Users\Anna\Downloads\Setup.exe.FriendlyAppName")!.Text);
        Assert.NotNull(Registry.GetValue($@"{Classes}\.gone\OpenWithProgids", "Gone.Other"));
        Assert.Equal(@"C:\Program Files\Gone", Registry.GetValue($@"{AppPaths}\gone.exe", "Path")!.Text);
        Assert.True(Files.FileExists(shortcut));
        Assert.Equal(issues.Select(issue => issue.Id), RegistryScanService.Scan().Select(issue => issue.Id));
    }

    [Fact]
    public async Task HKLM_goes_through_the_elevated_job_and_a_declined_prompt_leaves_it_alone()
    {
        Registry.Seed(SharedDlls, RegistryValue.DWord(@"C:\Program Files\Common Files\Gone\gone.dll", 1));
        Registry.Seed(MachineRun, RegistryValue.String("Gone", @"C:\Program Files\Gone\gone.exe"));
        var issues = RegistryScanService.Scan();
        Assert.All(issues, issue => Assert.True(issue.RequiresAdmin));
        Assert.Equal(2, RegistryFixService.NeedingElevation(issues));

        // declined: both skipped with the reason, nothing changed
        Commands.Elevated = null;
        var declined = await RegistryFixService.FixAsync(issues);
        Assert.Equal(2, declined.SkippedCount);
        Assert.All(HistoryService.Items(declined.Id), item => Assert.Equal("Administratorrechte abgelehnt.", item.Message));
        Assert.Equal(2, RegistryScanService.Scan().Count);
        Assert.Single(Commands.Calls, call => call.Elevated);

        // accepted: one prompt for both, the helper removes them into the same backup
        RunElevatedInProcess();
        var run = await RegistryFixService.FixAsync(issues);
        Assert.Equal((2, 0), (run.ItemCount, run.SkippedCount));
        Assert.Equal(2, Commands.Calls.Count(call => call.Elevated));
        Assert.Null(Registry.GetValue(MachineRun, "Gone"));
        Assert.Contains(@"C:\\Program Files\\Common Files\\Gone\\gone.dll", TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(run)!, "registry.reg")), StringComparison.Ordinal);

        // already an administrator: no helper at all
        Registry.Seed(MachineRun, RegistryValue.String("Gone", @"C:\Program Files\Gone\gone.exe"));
        Files.IsElevated = Registry.IsElevated = true;
        Assert.Equal(0, RegistryFixService.NeedingElevation(RegistryScanService.Scan()));
        var direct = await RegistryFixService.FixAsync(RegistryScanService.Scan());
        Files.IsElevated = Registry.IsElevated = false;
        Assert.Equal(RunItemOutcome.Removed, HistoryService.Items(direct.Id).Single().Outcome);
        Assert.Equal(2, Commands.Calls.Count(call => call.Elevated));
    }

    [Fact]
    public async Task The_policies_refuse_in_the_business_layer_and_every_problem_is_read_again_before_it_is_fixed()
    {
        Registry.Seed(Run, RegistryValue.String("Gone", @"C:\Program Files\Gone\gone.exe"));
        Registry.Seed(Run, RegistryValue.String("Back", @"C:\Program Files\Back\back.exe"));
        SeedProgram(UserUninstall, "OldTool", "OldTool", @"C:\Users\Anna\AppData\Local\Programs\OldTool", @"C:\Users\Anna\AppData\Local\Programs\OldTool\u.exe");
        var issues = RegistryScanService.Scan();
        Assert.Equal(3, issues.Count);

        // DisableRegistryCleaner: nothing happens, not even a run
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableRegistryCleaner");
        Assert.False(AccessGuard.CanFixRegistry);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => RegistryFixService.FixAsync(issues));
        Assert.Contains("DisableRegistryCleaner", refused.Message, StringComparison.Ordinal);
        Assert.Empty(CleanerStore.Load<CleanRun>());
        Assert.Equal(3, RegistryScanService.Scan().Count);

        // DisableUninstall keeps the uninstall entry; a program that came back is no problem any more; a forged problem is refused
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableUninstall");
        Files.AddFile(@"C:\Program Files\Back\back.exe", 1000);
        Registry.Seed(@"HKCU\Software\Important", RegistryValue.String(@"C:\Gone\x.exe.FriendlyAppName", "keep"));
        var forged = new RegistryIssue
        {
            Type = RegistryIssueType.MuiCacheEntry,
            Fix = RegistryFix.RemoveValue,
            Key = @"HKCU\Software\Important",
            ValueName = @"C:\Gone\x.exe.FriendlyAppName",
        };
        var outsideRoot = new RegistryIssue { Type = RegistryIssueType.BrokenShortcut, Fix = RegistryFix.RemoveFile, Path = @"C:\Program Files\Present\present.exe", Root = @"C:\Program Files" };
        var run = await RegistryFixService.FixAsync([.. issues, forged, outsideRoot]);

        var items = HistoryService.Items(run.Id);
        Assert.Equal(5, items.Count);
        Assert.Single(items, item => item.Outcome == RunItemOutcome.Removed);
        Assert.Null(Registry.GetValue(Run, "Gone"));
        Assert.Contains("DisableUninstall", items.Single(item => item.CleanerId == "registry.uninstall").Message, StringComparison.Ordinal);
        Assert.Equal(3, items.Count(item => item.Message == "Kein Problem mehr – übersprungen."));
        Assert.NotNull(Registry.GetValue(Run, "Back"));
        Assert.NotNull(Registry.GetValue(@"HKCU\Software\Important", @"C:\Gone\x.exe.FriendlyAppName"));
        Assert.True(Files.FileExists(@"C:\Program Files\Present\present.exe"));
        Assert.True(Registry.KeyExists($@"{UserUninstall}\OldTool"));

        // nothing chosen, or a Mac
        await Assert.ThrowsAsync<BusinessException>(() => RegistryFixService.FixAsync([]));
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        await Assert.ThrowsAsync<BusinessException>(() => RegistryFixService.FixAsync(issues));
        Assert.Null(RegistryScanService.Recheck(issues[0]));
    }

    [Fact]
    public void The_demo_computer_has_every_kind_and_leaves_the_careful_cases_alone()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var issues = RegistryScanService.Scan();

        Assert.Equal(RegistryScanService.Types, issues.Select(issue => issue.Type).Distinct());
        Assert.InRange(issues.Count, 20, 40);
        string[] expected =
        [
            "OldTool.exe", "Photoshop.exe", "iTunes.exe", "Steam", "OldTool 2.4", "AdobeAAMUpdater-1.0", "iTunesHelper", "OldTool Updater",
            ".xyz2", ".oldproj", ".phototool", "Photoshop 2023", "OldTool", "iTunes", "HWiNFO64", "Zoom Installer", "shared.dll", "license.dll",
        ];
        Assert.All(expected, name => Assert.Contains(issues, issue => issue.Name == name));
        string[] neverReported = ["firefox.exe", "7z.exe", "Zeitplan-Hilfe", "PortableSync", "7-Zip Hilfe", "VLC media player", "Firefox", "Spiele (USB)", "NAS",
            "7-Zip File Manager", "Windows-Tools", "Acrobat Reader", "Firefox Portable", "msvcr120.dll", ".log", ".txt", "Mozilla Firefox (x64 de)", "OneDrive"];
        Assert.All(neverReported, name => Assert.DoesNotContain(issues, issue => issue.Name == name));
        Assert.DoesNotContain(issues, issue => issue.Target.StartsWith(@"\\", StringComparison.Ordinal) || issue.Target.StartsWith(@"E:\", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue is { Type: RegistryIssueType.BrokenShortcut, RequiresAdmin: true, Name: "iTunes" });
    }

    [Fact]
    public void The_shell_reads_the_target_of_a_real_shortcut_in_the_sandbox()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // a shortcut ThixCleaner writes itself, in the sandbox of this test (nothing else of this computer is read)
        var target = Path.Combine(_data.Sandbox, "Programm", "tool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "");
        var shortcut = Path.Combine(_data.Sandbox, "Tool.lnk");
        Core.Platform.Windows.ShellLink.Write(shortcut, target, Path.GetDirectoryName(target)!, "Tool", target);

        Assert.Equal(target, Core.Platform.Windows.ShellLink.ReadTarget(shortcut), ignoreCase: true);
        File.WriteAllText(Path.Combine(_data.Sandbox, "NoShortcut.lnk"), "not a shortcut");
        Assert.Null(Core.Platform.Windows.ShellLink.ReadTarget(Path.Combine(_data.Sandbox, "NoShortcut.lnk")));
    }

    [AvaloniaFact]
    public void The_page_scans_confirms_fixes_and_reverts_on_the_demo_computer()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var expected = RegistryScanService.Scan();
        var window = PageWindow.Open();
        window.Show(Section.Registry);
        PageWindow.Settle(window);
        var page = window.RegistryPage;
        Assert.Contains(RegistryPage.EmptyText, PageWindow.Texts(window));

        // the scan: every problem in the table, grouped by its kind; the safe ones chosen, "Vorsicht" not
        PageWindow.Click(page.ScanButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        Assert.Equal(expected.Select(issue => issue.Id), page.Issues.Select(issue => issue.Id));
        Assert.Equal(expected.Count, page.Table.Items.OfType<RegistryIssue>().Count());
        Assert.Equal(RegistryScanService.Types.Select(Texts.PluralOf), page.Table.Items.OfType<TableGroup>().Select(group => group.Title));
        var safe = expected.Where(issue => issue.Risk == Risk.Safe).Select(issue => issue.Id).Order().ToList();
        Assert.Equal(safe, page.Chosen.Order());
        Assert.Contains($"{expected.Count} Probleme · {safe.Count} ausgewählt", PageWindow.Texts(window));

        // the confirmation: how many, the backup, the prompt for administrator rights
        PageWindow.Click(page.FixButton);
        PageWindow.Settle(window);
        var texts = PageWindow.Texts(window);
        Assert.Contains($"{safe.Count} Probleme beheben", texts);
        Assert.Contains(texts, text => text.Contains("Windows fragt gleich einmal nach", StringComparison.Ordinal));
        Assert.True(page.ConfirmButton.IsVisible);

        // fixed in one run (HKLM through the helper of the demo), then put back
        PageWindow.Click(page.ConfirmButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        var run = Assert.IsType<CleanRun>(page.LastRun);
        Assert.Equal((RunKind.Registry, safe.Count, 0), (run.Kind, run.ItemCount, run.SkippedCount));
        Assert.Contains($"{safe.Count} Probleme behoben", PageWindow.Texts(window));
        Assert.True(page.UndoButton.IsVisible);
        PageWindow.Save(window, "registry-done");
        Assert.All(RegistryScanService.Scan(), issue => Assert.Equal(Risk.Caution, issue.Risk));

        PageWindow.Click(page.UndoButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        Assert.Equal($"{safe.Count} Einträge wiederhergestellt.", page.Message.Text);
        Assert.Equal(expected.Select(issue => issue.Id), page.Issues.Select(issue => issue.Id));

        // the policy: the page only shows
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableRegistryCleaner");
        window.Show(Section.Registry);
        PageWindow.Settle(window);
        Assert.Contains("DisableRegistryCleaner", page.Message.Text, StringComparison.Ordinal);
        Assert.False(page.FixButton.IsVisible);
        PageWindow.Save(window, "registry-policy");
        window.Close();
    }

    /// <summary>An uninstall entry with its name, install location and uninstaller.</summary>
    private static void SeedProgram(string uninstallKey, string keyName, string name, string location, string uninstall)
    {
        var key = $@"{uninstallKey}\{keyName}";
        Registry.Seed(key, RegistryValue.String("DisplayName", name));
        Registry.Seed(key, RegistryValue.String("InstallLocation", location));
        Registry.Seed(key, RegistryValue.String("UninstallString", uninstall));
    }

    /// <summary>The person accepts the prompt: the helper runs its job file here, with the rights of an administrator.</summary>
    private static void RunElevatedInProcess() => Commands.Elevated = (_, arguments) =>
    {
        Files.IsElevated = Registry.IsElevated = true;
        try
        {
            return new ProcessResult(ElevationService.ExecuteJobFile(arguments[1], arguments[2]), "", "");
        }
        finally
        {
            Files.IsElevated = Registry.IsElevated = false;
        }
    };
}

/// <summary>The main window for the tests of the pages Registry and App-Reste: open it, let it settle, click, wait for background work, read its texts.</summary>
internal static class PageWindow
{
    public static MainWindow Open()
    {
        SettingsService.Remember(settings => settings with { WindowWidth = 1360, WindowHeight = 860 });
        var window = new MainWindow { Width = 1360, Height = 860 };
        window.ShowFromTray();
        Settle(window);
        return window;
    }

    public static void Click(Button button)
    {
        Assert.True(button.IsVisible && button.IsEffectivelyEnabled, $"{(button.Content as IconLabel)?.Text} cannot be clicked");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Runs the dispatcher until the condition holds (background work), at most ten seconds.</summary>
    public static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Settle(window);
        }

        Assert.True(condition(), "The page did not finish in time.");
        Settle(window);
    }

    public static void Settle(Window window)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>Keeps a picture of the window when THIXCLEANER_SCREENSHOTS names a folder (as the UI tests do).</summary>
    public static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("THIXCLEANER_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            frame.Save(Path.Combine(folder, $"{name}.png"));
        }
    }

    /// <summary>Every text shown in the window (and the words of the notes).</summary>
    public static List<string> Texts(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text))
            : text.Text ?? "")];
}
