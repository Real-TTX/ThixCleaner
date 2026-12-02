using System.Text.Json;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// The golden rule (docs/DESIGN.md): SafetyGuard refuses every protected place (each rule), the backup modes All / Important / None, the limit of
/// the backup with "re-creatable first" and the pre-check of the confirmation, pruning by days and by size, deleting a backup, the registry in a
/// run (snapshot, registry.reg, the way back), the elevated helper run as a job file (declined, executed in-process with the rights of an
/// administrator, merged, a changed job refused, the way back of items that need administrator rights) and a run the program ended in the middle
/// of. Everything on a machine in memory.
/// </summary>
public sealed class BackupTests : IDisposable
{
    private const long MB = 1024 * 1024;

    private readonly TestData _data = new();

    public BackupTests() => Machine.Use(MachineContext.InMemory(OsPlatform.Windows));

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static MemoryRegistry Registry => (MemoryRegistry)Machine.Registry;

    private static string Temp => Machine.Paths[KnownFolder.UserTemp]!;

    [Fact]
    public void SafetyGuard_refuses_every_protected_place_on_Windows()
    {
        var temp = Temp;
        var local = Machine.Paths[KnownFolder.LocalAppData]!;
        Assert.Null(SafetyGuard.Check(MachinePath.Combine(temp, "a.tmp"), temp));
        Assert.Contains("nicht vollständig", SafetyGuard.Check(@"Temp\a.tmp", temp));
        Assert.Contains("„..“", SafetyGuard.Check(temp + @"\..\..\Documents\a.txt", temp));
        Assert.Contains("Liegt nicht in", SafetyGuard.Check(@"C:\Users\Anna\Documents\a.txt", temp));
        Assert.Contains("Liegt nicht in", SafetyGuard.Check(temp, temp));
        Assert.Contains("Laufwerk", SafetyGuard.ProtectionOf(@"D:\"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check(@"C:\Users\Anna\Documents", @"C:\Users\Anna"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check(@"C:\Users\Anna\Downloads", @"C:\Users\Anna"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check(@"C:\ProgramData", @"C:\"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check(@"C:\Users\Anna\AppData", @"C:\Users\Anna"));
        Assert.Contains("eines Benutzers", SafetyGuard.Check(@"C:\Users\Bob", @"C:\Users"));
        Assert.Contains("Systemordner von Windows", SafetyGuard.Check(@"C:\Windows\System32\kernel32.dll", @"C:\Windows"));
        Assert.Contains("Systemordner von Windows", SafetyGuard.Check(@"C:\Windows\SysWOW64\a.dll", @"C:\Windows"));
        Assert.Contains("Systemordner von Windows", SafetyGuard.Check(@"C:\Windows\WinSxS\x\a.dll", @"C:\Windows"));
        Assert.Contains("Systemordner von Windows", SafetyGuard.Check(@"C:\Windows\Installer\a.msi", @"C:\Windows"));
        Assert.Null(SafetyGuard.Check(@"C:\Windows\Temp\cbs.log", @"C:\Windows\Temp"));
        Assert.Null(SafetyGuard.Check(@"C:\Windows\SoftwareDistribution\Download\x", @"C:\Windows\SoftwareDistribution\Download"));
        Assert.Null(SafetyGuard.Check(@"C:\Windows\MEMORY.DMP", @"C:\Windows"));
        Assert.Contains("Programmordner", SafetyGuard.Check(@"C:\Program Files\App\x.dll", @"C:\Program Files\App"));
        Assert.Contains("Programmordner", SafetyGuard.Check(@"C:\Program Files (x86)\Steam\steam.exe", @"C:\Program Files (x86)"));
        Assert.Contains("ThixCleaner", SafetyGuard.Check(MachinePath.Combine(Machine.Paths.BackupFolder, "x", "a.txt"), Machine.Paths.DataFolder));
        Assert.Contains("ThixDock", SafetyGuard.Check(MachinePath.Combine(local, @"ThixDock\dock.db"), local));
        Assert.Null(SafetyGuard.Check(MachinePath.Combine(local, @"ThixDock\logs\thixdock-20261001.log"), local));
        Assert.Null(SafetyGuard.Check(MachinePath.Combine(local, @"ThixDock\updates\ThixDockSetup.exe"), local));

        // links: a path behind one is refused, the root as a link too; the link itself may go
        Files.AddFolder(@"C:\Windows\Temp");
        Files.AddLink(MachinePath.Combine(temp, "Junction"), @"C:\Windows");
        Assert.Contains("Verknüpfung", SafetyGuard.Check(MachinePath.Combine(temp, @"Junction\System32\x.dll"), temp));
        Assert.Null(SafetyGuard.Check(MachinePath.Combine(temp, "Junction"), temp));
        Assert.Contains("Verknüpfung", SafetyGuard.Check(MachinePath.Combine(temp, @"Junction\x"), MachinePath.Combine(temp, "Junction")));

        // exclusions: global (folder, file, pattern) and the patterns of a profile
        var rules = new RemovalRules(
        [
            new ExclusionRule { Value = MachinePath.Combine(temp, "Keep"), Kind = ExclusionKind.Folder },
            new ExclusionRule { Value = MachinePath.Combine(temp, "one.tmp"), Kind = ExclusionKind.File },
            new ExclusionRule { Value = "*.kdbx", Kind = ExclusionKind.Pattern },
        ], ["node_modules"]);
        Assert.Contains("Ausgenommen", SafetyGuard.Check(MachinePath.Combine(temp, @"Keep\deep\a.tmp"), temp, rules));
        Assert.Contains("Ausgenommen", SafetyGuard.Check(MachinePath.Combine(temp, "ONE.tmp"), temp, rules));
        Assert.Contains("Ausgenommen", SafetyGuard.Check(MachinePath.Combine(temp, "Passwörter.kdbx"), temp, rules));
        Assert.Contains("Ausgenommen", SafetyGuard.Check(MachinePath.Combine(temp, @"web\node_modules\x.js"), temp, rules));
        Assert.Null(SafetyGuard.Check(MachinePath.Combine(temp, "two.tmp"), temp, rules));
        Assert.Throws<BusinessException>(() => SafetyGuard.EnsureRemovable(@"C:\Windows\System32\a.dll", @"C:\Windows"));

        // the registry
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip"));
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKCU\Software"));
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run"));
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"));
        Assert.Null(SafetyGuard.CheckRegistryKey(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam"));
        Assert.Null(SafetyGuard.CheckRegistryKey(@"HKCU\Software\Classes\.xyz2"));
        Assert.Null(SafetyGuard.CheckRegistryValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "Steam"));
        Assert.NotNull(SafetyGuard.CheckRegistryValue(@"HKLM\SOFTWARE\Policies\ThixCleaner", "RequireBackup"));
        Assert.NotNull(SafetyGuard.CheckRegistryValue(@"HKCU\Software", "x"));
    }

    [Fact]
    public void SafetyGuard_refuses_the_system_folders_of_macOS_and_a_refusal_becomes_a_skipped_item()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        Assert.Contains("macOS", SafetyGuard.Check("/System/Library/CoreServices/Finder.app/x", "/System/Library"));
        Assert.Contains("macOS", SafetyGuard.Check("/usr/local/bin/brew", "/usr/local"));
        Assert.Contains("macOS", SafetyGuard.Check("/private/etc/hosts", "/private/etc"));
        Assert.Null(SafetyGuard.Check("/private/var/folders/7x/abc/T/tmp.1", "/private/var/folders/7x/abc/T"));
        Assert.Null(SafetyGuard.Check("/Users/anna/Library/Caches/com.spotify.client/x", "/Users/anna/Library/Caches"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check("/Users/anna/Library", "/Users/anna"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check("/Applications", "/"));
        Assert.Null(SafetyGuard.Check("/Applications/PhotoTool.app", "/Applications"));
        Assert.Contains("Ordner des Systems", SafetyGuard.Check("/Library", "/"));
        Assert.Null(SafetyGuard.Check("/Library/Caches/com.vendor/x", "/Library/Caches"));

        Files.AddFile("/System/Library/x.plist", 10);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var item = session.RemoveFile("/System/Library/x.plist", "/System/Library");
        session.Complete();
        Assert.Equal(RunItemOutcome.Skipped, item.Outcome);
        Assert.Contains("macOS", item.Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists("/System/Library/x.plist"));
    }

    [Theory]
    [InlineData(BackupMode.All)]
    [InlineData(BackupMode.Important)]
    [InlineData(BackupMode.None)]
    public void The_backup_mode_decides_what_goes_into_the_backup(BackupMode mode)
    {
        SettingsService.Update(settings => settings with { BackupMode = mode });
        var cache = MachinePath.Combine(Temp, "Cache");
        Files.AddFile(MachinePath.Combine(cache, "a.bin"), 100 * MB);
        var downloads = Machine.Paths[KnownFolder.Downloads]!;
        Files.AddFile(MachinePath.Combine(downloads, "old.iso"), 300 * MB);
        var plan = BackupService.Plan([new BackupNeed(100 * MB, Recreatable: true), new BackupNeed(300 * MB)]);

        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = plan });
        var cacheItem = session.RemoveFolder(cache, Temp, ItemOptions.For("win.system.temp", recreatable: true));
        var isoItem = session.RemoveFile(MachinePath.Combine(downloads, "old.iso"), downloads, ItemOptions.For("disk"));
        var run = session.Complete();

        Assert.Equal(RunItemOutcome.Removed, cacheItem.Outcome);
        Assert.Equal(RunItemOutcome.Removed, isoItem.Outcome);
        Assert.False(Files.FolderExists(cache));
        Assert.Equal(400 * MB, run.RemovedBytes);
        switch (mode)
        {
            case BackupMode.All:
                Assert.True(cacheItem.BackedUp && isoItem.BackedUp);
                Assert.Equal((BackupState.Backed, 400 * MB), (run.BackupState, run.BackedUpBytes));
                Assert.Equal(400 * MB, plan.BackupBytes);
                break;
            case BackupMode.Important:
                Assert.False(cacheItem.BackedUp || cacheItem.Revertible);
                Assert.Contains("neu", cacheItem.Message, StringComparison.Ordinal);
                Assert.True(isoItem.BackedUp);
                Assert.Equal((BackupState.Partial, 300 * MB), (run.BackupState, run.BackedUpBytes));
                Assert.Equal((300 * MB, 100 * MB), (plan.BackupBytes, plan.DirectBytes));
                break;
            default:
                Assert.False(cacheItem.BackedUp || isoItem.BackedUp || isoItem.Revertible);
                Assert.Equal(BackupState.None, run.BackupState);
                Assert.Null(run.BackupExpiresAt);
                Assert.True(plan.IsFinal);
                Assert.False(Files.FolderExists(MachinePath.Combine(BackupService.FolderOf(run)!, "items")));
                Assert.True(Files.FileExists(MachinePath.Combine(BackupService.FolderOf(run)!, "log.txt")));
                break;
        }
    }

    [Fact]
    public void Over_the_limit_recreatable_things_go_without_backup_first_and_the_rest_needs_the_persons_decision()
    {
        SettingsService.Update(settings => settings with { BackupMaxBytes = SettingsService.MinBackupBytes });
        var limit = SettingsService.MinBackupBytes;

        var fits = BackupService.Plan([new BackupNeed(200 * MB, Recreatable: true), new BackupNeed(200 * MB)]);
        Assert.Equal((200 * MB, 200 * MB, 0L), (fits.BackupBytes, fits.RecreatableOverLimitBytes, fits.OverLimitBytes));
        Assert.True(fits.RecreatableWithoutBackup);
        Assert.False(fits.NeedsDecision);

        // a single file goes into the backup whole or not at all: the confirmation names all of it
        var tooBig = BackupService.Plan([new BackupNeed(100 * MB, Recreatable: true), new BackupNeed(300 * MB)]);
        Assert.True(tooBig.NeedsDecision);
        Assert.Equal(300 * MB, tooBig.OverLimitBytes);
        Assert.Equal(0, tooBig.BackupBytes);

        // a folder is backed up file by file while the limit lasts: only the rest is over it
        var folder = BackupService.Plan([new BackupNeed(100 * MB, Recreatable: true), new BackupNeed(300 * MB, Divisible: true)]);
        Assert.Equal((limit, 300 * MB - limit), (folder.BackupBytes, folder.OverLimitBytes));

        // re-creatable first: the cache goes without a backup, the document fits
        var cache = MachinePath.Combine(Temp, "Cache");
        Files.AddFile(MachinePath.Combine(cache, "a.bin"), 200 * MB);
        Files.AddFile(MachinePath.Combine(Temp, "doc.pdf"), 200 * MB);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = fits });
        var cacheItem = session.RemoveFolder(cache, Temp, ItemOptions.For("cache", recreatable: true));
        var docItem = session.RemoveFile(MachinePath.Combine(Temp, "doc.pdf"), Temp);
        session.Complete();
        Assert.False(cacheItem.BackedUp);
        Assert.True(docItem.BackedUp);

        // too big and no decision: what does not fit stays where it is
        Files.AddFile(MachinePath.Combine(Temp, "big.iso"), 300 * MB);
        session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = tooBig });
        var refused = session.RemoveFile(MachinePath.Combine(Temp, "big.iso"), Temp);
        session.Complete();
        Assert.Equal(RunItemOutcome.Skipped, refused.Outcome);
        Assert.Contains("Grenze", refused.Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists(MachinePath.Combine(Temp, "big.iso")));

        // "Ohne Sicherung fortfahren": it goes, without a backup
        session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = tooBig, AllowWithoutBackup = true });
        var allowed = session.RemoveFile(MachinePath.Combine(Temp, "big.iso"), Temp);
        session.Complete();
        Assert.Equal(RunItemOutcome.Removed, allowed.Outcome);
        Assert.False(allowed.BackedUp);

        // the policy RequireBackup: always "All", never without a backup
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        Assert.Equal(BackupMode.All, AccessGuard.EffectiveBackupMode);
        Assert.Throws<BusinessException>(() => BackupService.BeginRun(new RunStart(RunKind.Clean) { AllowWithoutBackup = true }));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { BackupMode = BackupMode.None }));
        var strict = BackupService.Plan([new BackupNeed(100 * MB, Recreatable: true), new BackupNeed(300 * MB)]);
        Assert.Equal(0, strict.RecreatableOverLimitBytes);
    }

    [Fact]
    public void Backups_expire_after_their_days_and_the_oldest_go_when_all_together_are_over_the_limit()
    {
        var now = new DateTimeOffset(2026, 11, 30, 13, 32, 0, TimeSpan.Zero);
        var runs = new List<CleanRun>();
        foreach (var (days, size) in new[] { (10, 100 * MB), (2, 150 * MB), (1, 200 * MB) })
        {
            AppClock.Pin(now.AddDays(-days));
            var file = MachinePath.Combine(Temp, $"run-{days}.bin");
            Files.AddFile(file, size);
            var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
            session.RemoveFile(file, Temp);
            runs.Add(session.Complete());
        }

        // the first one expired by its days when the second one ended
        AppClock.Pin(now);
        Assert.Equal(BackupState.Expired, HistoryService.Get(runs[0].Id)!.BackupState);
        Assert.False(Files.FolderExists(MachinePath.Combine(BackupService.FolderOf(runs[0])!, "items")));
        Assert.True(Files.FileExists(MachinePath.Combine(BackupService.FolderOf(runs[0])!, "journal.json")));
        Assert.Contains("abgelaufen", HistoryService.Protocol(runs[0].Id), StringComparison.Ordinal);
        Assert.All(HistoryService.Items(runs[0].Id), item => Assert.False(item.Revertible));
        Assert.Equal(350 * MB, BackupService.TotalBytes());

        // the limit gets smaller: the oldest goes first
        SettingsService.Update(settings => settings with { BackupMaxBytes = SettingsService.MinBackupBytes });
        var pruned = BackupService.Prune();
        Assert.Equal(new PruneResult(1, 150 * MB, 0), pruned);
        Assert.Equal(BackupState.Expired, HistoryService.Get(runs[1].Id)!.BackupState);
        Assert.Equal(BackupState.Backed, HistoryService.Get(runs[2].Id)!.BackupState);
        Assert.Equal(200 * MB, BackupService.TotalBytes());
        Assert.Throws<BusinessException>(() => RevertService.RevertRun(runs[1].Id));

        // much later: the last expires, the old protocols go with their folders
        AppClock.Pin(now.AddDays(100));
        var late = BackupService.Prune();
        Assert.Equal(1, late.ExpiredRuns);
        Assert.Equal(3, late.RemovedFolders);
        Assert.Empty(Machine.Files.List(Machine.BackupFolder));
        Assert.Equal(3, HistoryService.Runs(new RunQuery()).Total);
    }

    [Fact]
    public void Deleting_a_backup_frees_its_space_at_once_and_the_run_can_no_longer_be_reverted()
    {
        Files.AddFile(MachinePath.Combine(Temp, "a.tmp"), 10 * MB);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        session.RemoveFile(MachinePath.Combine(Temp, "a.tmp"), Temp);
        var run = session.Complete();
        Assert.True(RevertService.CanRevert(run));

        var deleted = BackupService.DeleteBackup(run.Id);
        Assert.Equal((BackupState.Deleted, 0L), (deleted.BackupState, deleted.BackedUpBytes));
        Assert.False(Files.FolderExists(MachinePath.Combine(BackupService.FolderOf(run)!, "items")));
        Assert.Contains("gelöscht", Assert.Throws<BusinessException>(() => RevertService.RevertRun(run.Id)).Message, StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => BackupService.DeleteBackup(run.Id));
        Assert.Equal(0, BackupService.TotalBytes());
    }

    [Fact]
    public void Registry_values_and_keys_are_snapshotted_written_into_registry_reg_and_written_back_by_the_revert()
    {
        const string run = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
        const string approved = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string extension = @"HKCU\Software\Classes\.xyz2";
        const string appPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\OldTool.exe";
        Registry.Seed(run, RegistryValue.String("Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent"));
        Registry.Seed(approved, RegistryValue.Binary("Spotify", 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        Registry.Seed(extension, RegistryValue.String("", "OldProject.Document"));
        Registry.Seed(extension + @"\OpenWithProgids", RegistryValue.Binary("OldProject.Document"));
        Registry.Seed(appPath, RegistryValue.String("", @"C:\Program Files\OldTool\OldTool.exe"));

        var session = BackupService.BeginRun(new RunStart(RunKind.Registry));
        var value = session.RemoveRegistryValue(run, "Steam", new ItemOptions { CleanerId = "registry.run" });
        var key = session.RemoveRegistryKey(extension, new ItemOptions { CleanerId = "registry.extensions" });
        var disabled = session.SetRegistryValue(approved, RegistryValue.Binary("Spotify", 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8),
            new ItemOptions { Kind = RunItemKind.StartupEntry });
        var added = session.SetRegistryValue(approved, RegistryValue.Binary("Discord", 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        var denied = session.RemoveRegistryKey(appPath);
        var system = session.RemoveRegistryValue(@"HKLM\SYSTEM\CurrentControlSet\Control", "x");
        var done = session.Complete();

        Assert.True(value is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true });
        Assert.Equal(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Steam", value.Location);
        Assert.Equal(RunItemOutcome.Removed, key.Outcome);
        Assert.Equal(RunItemKind.StartupEntry, disabled.Kind);
        Assert.Equal(RunItemOutcome.Removed, added.Outcome);
        Assert.Equal((RunItemOutcome.Skipped, RevertService.AdminNeeded), (denied.Outcome, denied.Message));
        Assert.Equal(RunItemOutcome.Skipped, system.Outcome);
        Assert.Null(Registry.GetValue(run, "Steam"));
        Assert.False(Registry.KeyExists(extension));
        Assert.Equal(3, Registry.GetValue(approved, "Spotify")!.Bytes![0]);
        Assert.Equal(BackupState.Backed, done.BackupState); // skipped items do not count

        var reg = TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(done)!, "registry.reg"));
        Assert.Contains(@"[HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run]", reg, StringComparison.Ordinal);
        Assert.Contains("\"Steam\"=", reg, StringComparison.Ordinal);
        Assert.Contains(@"[HKEY_CURRENT_USER\Software\Classes\.xyz2\OpenWithProgids]", reg, StringComparison.Ordinal);
        Assert.Contains("\"Spotify\"=hex:02,00", reg, StringComparison.Ordinal);

        var result = RevertService.RevertRun(done.Id);
        Assert.Equal(4, result.Restored);
        Assert.Equal("\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", Registry.GetValue(run, "Steam")!.Text);
        Assert.Equal("OldProject.Document", Registry.GetValue(extension, "")!.Text);
        Assert.True(Registry.KeyExists(extension + @"\OpenWithProgids"));
        Assert.Equal(2, Registry.GetValue(approved, "Spotify")!.Bytes![0]);
        Assert.Null(Registry.GetValue(approved, "Discord"));
        Assert.Equal(BackupState.Restored, result.Run.BackupState);
    }

    [Fact]
    public async Task The_elevated_helper_runs_its_job_file_into_the_same_backup_and_the_run_takes_its_items()
    {
        var windowsTemp = Machine.Paths[KnownFolder.WindowsTemp]!;
        Files.AddFile(MachinePath.Combine(windowsTemp, "CBS1.log"), 30 * MB, DateTimeOffset.UtcNow.AddDays(-10));
        Files.AddFile(MachinePath.Combine(windowsTemp, @"DISM\dism.log"), 20 * MB, DateTimeOffset.UtcNow.AddDays(-10));
        Files.NeedsAdmin(windowsTemp);
        const string appPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\OldTool.exe";
        Registry.Seed(appPath, RegistryValue.String("", @"C:\Program Files\OldTool\OldTool.exe"));
        var commands = (ScriptedCommandRunner)Machine.Commands;
        commands.Answer("ipconfig", "/flushdns", "Der DNS-Auflösungscache wurde geleert.");
        var rule = CleanerCatalog.ById("win.system.windowstemp")!.Rules[0];
        JobOperation[] operations =
        [
            JobOperation.RemoveRuleMatches(rule, windowsTemp, ItemOptions.For("win.system.windowstemp", recreatable: true)),
            JobOperation.RemoveRegistryKey(appPath, ItemOptions.For("registry.apppaths")),
            JobOperation.RunCommand("DNS-Cache geleert", "ipconfig", ["/flushdns"], ItemOptions.For("win.system.dns")),
            JobOperation.RunCommand("Etwas anderes", "cmd", ["/c", "del", "x"], ItemOptions.For("evil")),
        ];

        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        Assert.False(Machine.IsElevated);
        Assert.True(AccessGuard.NeedsElevation(requiresAdmin: true));

        // the person declines the prompt: every operation is skipped
        var declined = await ElevationService.RunElevatedAsync(session, ElevationService.CreateJob(session, operations));
        Assert.True(declined.Declined);
        Assert.Equal(4, session.Items.Count(item => item.Message == "Administratorrechte abgelehnt."));
        Assert.True(Files.FileExists(MachinePath.Combine(windowsTemp, "CBS1.log")));

        // accepted: the helper runs here, with the rights of an administrator, from its job file
        commands.Elevated = (_, arguments) =>
        {
            Files.IsElevated = Registry.IsElevated = true;
            try
            {
                Assert.Equal(ElevationService.JobArgument, arguments[0]);
                return new ProcessResult(ElevationService.ExecuteJobFile(arguments[1], arguments[2]), "", "");
            }
            finally
            {
                Files.IsElevated = Registry.IsElevated = false;
            }
        };
        var job = ElevationService.CreateJob(session, operations);
        var result = await ElevationService.RunElevatedAsync(session, job);
        var run = session.Complete();

        Assert.True(result.Completed, result.Error);
        var files = Assert.Single(result.Items, item => item.Kind == RunItemKind.Files);
        Assert.True(files is { Outcome: RunItemOutcome.Removed, BackedUp: true, FileCount: 2 });
        Assert.Equal(50 * MB, files.Bytes);
        Assert.False(Registry.KeyExists(appPath));
        Assert.Contains(result.Items, item => item is { Kind: RunItemKind.Command, Outcome: RunItemOutcome.Removed, Location: "DNS-Cache geleert" });
        Assert.Contains(result.Items, item => item.Outcome == RunItemOutcome.Skipped && item.Message.Contains("darf nicht", StringComparison.Ordinal));
        Assert.Contains(commands.Calls, call => call.Elevated);
        // the helper runs the fixed program with the fixed arguments, never what a job names
        Assert.Contains(commands.Calls, call => call is { Program: @"C:\Windows\System32\ipconfig.exe", Elevated: false });
        var backup = BackupService.FolderOf(run)!;
        Assert.True(Files.FileExists(MachinePath.Combine(backup, "jobs", $"{job.JobId:N}.json")));
        Assert.True(Files.FileExists(MachinePath.Combine(backup, "jobs", $"{job.JobId:N}.result.json")));
        Assert.True(Files.FileExists(MachinePath.Combine(backup, files.BackupPath, @"DISM\dism.log")));
        Assert.Equal(4 + 4, run.ItemCount);
        Assert.Equal(BackupService.ReadJournal(backup)!.Items.Count, run.ItemCount);
        Assert.Equal(8, HistoryService.Items(run.Id).Count);

        // the way back of the Windows temp needs the rights again: as the user it fails with the reason, the helper puts it back
        commands.Elevated = null;
        var asUser = RevertService.RevertItems(run.Id, [files.Id]);
        Assert.Equal([files.Id], asUser.NeedsAdmin);
        Assert.Equal(RevertService.AdminNeeded, asUser.Items.Single().Message);
        commands.Elevated = (_, arguments) =>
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
        var elevated = await RevertService.RevertElevatedAsync(run.Id, asUser.NeedsAdmin);
        Assert.Equal(1, elevated.Restored);
        Files.IsElevated = true;
        Assert.True(Files.FileExists(MachinePath.Combine(windowsTemp, @"DISM\dism.log")));
        Files.IsElevated = false;
        Assert.Equal(BackupState.PartlyRestored, elevated.Run.BackupState);
    }

    [Fact]
    public void A_job_file_changed_after_the_prompt_or_outside_a_backup_is_refused_and_a_job_survives_its_json()
    {
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var job = ElevationService.CreateJob(session,
        [
            JobOperation.RemoveRuleMatches(FileRule.Below(KnownFolder.WindowsTemp, "Logs", "*.log;*.etl", minAge: TimeSpan.FromDays(14)), @"C:\Windows\Temp\Logs",
                ItemOptions.For("x")),
            JobOperation.SetRegistryValue(@"HKLM\SOFTWARE\x\y\z", RegistryValue.Binary("v", 3, 0, 255), ItemOptions.For("y")),
        ]);
        var json = JsonSerializer.Serialize(job, CleanerStore.Json);
        var back = JsonSerializer.Deserialize<ElevationJob>(json, CleanerStore.Json)!;
        Assert.Equal(TimeSpan.FromDays(14), back.Operations[0].Rule!.MinAge);
        Assert.Equal("*.log;*.etl", back.Operations[0].Rule!.FilePattern);
        Assert.Equal([3, 0, 255], back.Operations[1].Value!.Bytes);
        Assert.Equal(job.BackupFolder, back.BackupFolder);

        var file = MachinePath.Combine(job.BackupFolder, "jobs", "changed.json");
        Machine.Files.WriteAllText(file, json);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
        Machine.Files.WriteAllText(file, json.Replace("Logs", "System32", StringComparison.Ordinal));
        Assert.Equal(1, ElevationService.ExecuteJobFile(file, hash));
        Assert.Contains("verändert", Machine.Files.ReadAllText(MachinePath.Combine(job.BackupFolder, "jobs", "changed.result.json")), StringComparison.Ordinal);

        var outside = @"C:\Users\Anna\job.json";
        var foreign = JsonSerializer.Serialize(job with { BackupFolder = @"C:\Users\Anna" }, CleanerStore.Json);
        Machine.Files.WriteAllText(outside, foreign);
        Assert.Equal(1, ElevationService.ExecuteJobFile(outside, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(foreign)))));
        session.Complete();
    }

    [Fact]
    public void A_run_the_program_ended_in_the_middle_of_is_closed_as_cancelled_with_what_it_did()
    {
        Files.AddFile(MachinePath.Combine(Temp, "a.tmp"), 5 * MB);
        Files.AddFile(MachinePath.Combine(Temp, "b.tmp"), 7 * MB);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        session.RemoveFile(MachinePath.Combine(Temp, "a.tmp"), Temp);
        session.RemoveFile(MachinePath.Combine(Temp, "b.tmp"), Temp);
        Assert.Equal(RunOutcome.Running, HistoryService.Get(session.RunId)!.Outcome);
        Assert.Equal(2, HistoryService.Items(session.RunId).Count); // every item is in the database at once

        BackupService.ForgetActiveRunsForTests(); // the program ended
        BackupService.CloseInterruptedRuns();
        var run = HistoryService.Get(session.RunId)!;
        Assert.Equal((RunOutcome.Cancelled, BackupState.Backed, 12 * MB), (run.Outcome, run.BackupState, run.BackedUpBytes));
        Assert.StartsWith("Unterbrochen", run.Summary, StringComparison.Ordinal);
        Assert.Equal(2, RevertService.RevertRun(run.Id).Restored);
        Assert.True(Files.FileExists(MachinePath.Combine(Temp, "b.tmp")));
    }
}
