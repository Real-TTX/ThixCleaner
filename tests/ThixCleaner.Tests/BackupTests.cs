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
    public void A_backup_never_fills_its_drive_and_a_shortfall_is_answered_like_the_limit()
    {
        const long GB = 1024 * MB;

        // a machine that cannot tell its drive: only the limit counts
        Assert.Null(BackupService.SpaceForBackup());
        Assert.Null(BackupService.Plan([new BackupNeed(300 * MB)]).SpaceBytes);

        // a roomy drive: the limit of the settings is the smaller one, 1 GB always stays free
        Files.AddDrive(new DriveSpace(@"C:\", "Windows", 476 * GB, 61 * GB));
        Files.AddDrive(new DriveSpace(@"D:\", "Daten", 931 * GB, 0));
        var roomy = BackupService.Plan([new BackupNeed(300 * MB)]);
        Assert.Equal((60 * GB, 61 * GB, "Windows (C:)"), (roomy.SpaceBytes, roomy.FreeBytes, roomy.BackupDrive));
        Assert.False(roomy.IsShortOfSpace);
        Assert.Equal(300 * MB, roomy.BackupBytes);
        Assert.Contains("(höchstens", Texts.DoesNotFit(roomy), StringComparison.Ordinal);

        // 1,5 GB free: 512 MB may go into the backup – re-creatable things go without one first, the rest needs the person's decision
        Files.AddDrive(new DriveSpace(@"C:\", "Windows", 476 * GB, 1536 * MB));
        var plan = BackupService.Plan([new BackupNeed(100 * MB, Recreatable: true), new BackupNeed(600 * MB)]);
        Assert.True(plan.IsShortOfSpace);
        Assert.Equal(512 * MB, plan.SpaceBytes);
        Assert.Equal((100 * MB, 600 * MB, 0L), (plan.RecreatableOverLimitBytes, plan.OverLimitBytes, plan.BackupBytes));
        Assert.True(plan.NeedsDecision);
        Assert.EndsWith("passen nicht mehr in die Sicherung – auf „Windows (C:)“ sind nur noch 1,50 GB frei, und das Laufwerk darf nicht volllaufen.",
            Texts.DoesNotFit(plan), StringComparison.Ordinal);
        Assert.Contains("Ohne Sicherung fortfahren", Pages.ReviewSteps.OverLimitNote(plan), StringComparison.Ordinal);
        Assert.Equal("Laufwerk der Sicherung voll", Pages.ReviewSteps.OverLimitTitle(plan));
        Assert.Equal("Sicherung voll", Pages.ReviewSteps.OverLimitTitle(plan with { SpaceBytes = null }));

        // the run keeps to it: without the decision the document stays, the cache goes without a backup
        var cache = MachinePath.Combine(Temp, "Cache");
        Files.AddFile(MachinePath.Combine(cache, "a.bin"), 100 * MB);
        var document = MachinePath.Combine(Temp, "doc.pdf");
        Files.AddFile(document, 600 * MB);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = plan });
        var cacheItem = session.RemoveFolder(cache, Temp, ItemOptions.For("cache", recreatable: true));
        var refused = session.RemoveFile(document, Temp);
        var first = session.Complete();
        Assert.Equal((RunItemOutcome.Removed, false), (cacheItem.Outcome, cacheItem.BackedUp));
        Assert.Equal(RunItemOutcome.Skipped, refused.Outcome);
        Assert.Contains("auf „Windows (C:)“ war kein Platz mehr", refused.Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists(document));
        Assert.Contains("auf „Windows (C:)“ ist nur Platz für 512 MB", HistoryService.Protocol(first.Id), StringComparison.Ordinal);

        // the elevated helper's part of such a run names the drive the same way, never "die Grenze"
        session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = plan });
        var job = session.NewJob([]);
        Assert.Equal("Windows (C:)", job.BackupDriveName);
        var helper = RunSession.ForJob(job with { BackupBudget = 0 });
        var helperRefused = helper.RemoveFile(document, Temp);
        session.Complete();
        Assert.Equal(RunItemOutcome.Skipped, helperRefused.Outcome);
        Assert.Contains("auf „Windows (C:)“ war kein Platz mehr", helperRefused.Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists(document));

        // a scheduled run has no plan: its budget is the room of the drive too – what does not fit stays, nothing fills the drive
        var small = MachinePath.Combine(Temp, "small.pdf");
        Files.AddFile(small, 200 * MB);
        session = BackupService.BeginRun(new RunStart(RunKind.Clean, RunTrigger.Schedule));
        var smallItem = session.RemoveFile(small, Temp);
        var stays = session.RemoveFile(document, Temp);
        session.Complete();
        Assert.True(smallItem.BackedUp);
        Assert.Equal(RunItemOutcome.Skipped, stays.Outcome);

        // "Ohne Sicherung fortfahren": it goes, without a backup
        session = BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = plan, AllowWithoutBackup = true });
        var allowed = session.RemoveFile(document, Temp);
        session.Complete();
        Assert.Equal((RunItemOutcome.Removed, false), (allowed.Outcome, allowed.BackedUp));

        // under RequireBackup the choice is not offered and not taken
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        Assert.DoesNotContain("Ohne Sicherung fortfahren", Pages.ReviewSteps.OverLimitNote(plan), StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => BackupService.BeginRun(new RunStart(RunKind.Clean) { Plan = plan, AllowWithoutBackup = true }));
        AccessPolicy.UsePolicyReaderForTests(_ => false);

        // a small drive keeps 5 % of it free instead of 1 GB
        Files.AddDrive(new DriveSpace(@"C:\", "Stick", 8 * GB, 1 * GB));
        Assert.Equal(1 * GB - 8 * GB / 20, BackupService.SpaceForBackup()!.Value.Usable);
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
    public async Task Runs_reverts_and_the_release_of_backups_are_one_at_a_time_across_ThixCleaner_processes()
    {
        // a run of yesterday with its backup, and one of eight days ago whose backup expired an hour ago (not released yet)
        var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        CleanRun RunAt(DateTimeOffset at, string name)
        {
            AppClock.Pin(at);
            Files.AddFile(MachinePath.Combine(Temp, name), 10 * MB);
            var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
            session.RemoveFile(MachinePath.Combine(Temp, name), Temp);
            return session.Complete();
        }

        var recent = RunAt(now.AddDays(-1), "recent.tmp");
        var old = RunAt(now.AddDays(-8).AddHours(-1), "old.tmp");
        AppClock.Pin(now);
        BackupState StateOf(CleanRun run) => HistoryService.Get(run.Id)!.BackupState;
        Assert.Equal((BackupState.Backed, BackupState.Backed), (StateOf(recent), StateOf(old)));

        // another ThixCleaner process with the same data folder holds the lock (its run, its revert or its pruning)
        var other = new WorkLock(AppPaths.DataDirectory);
        var folders = Files.List(Machine.BackupFolder).Count();
        using (var held = other.TryTake("Reinigung"))
        {
            Assert.NotNull(held);
            Assert.True(WorkLock.Current.IsHeld);
            Assert.Null(WorkLock.Current.TryTake("Reinigung"));
            Assert.True(BackupService.IsAnyRunActive()); // the quick hint sees it too

            // nothing begins: no run row, no backup folder, nothing goes back, nothing is released
            var refused = Assert.Throws<RunBusyException>(() => BackupService.BeginRun(new RunStart(RunKind.Clean)));
            Assert.Equal(RunBusyException.Text, refused.Message);
            Assert.Equal(2, HistoryService.Runs(new RunQuery()).Total);
            Assert.Equal(folders, Files.List(Machine.BackupFolder).Count());
            Assert.False(BackupService.HasActiveRuns);
            Assert.Throws<RunBusyException>(() => RevertService.RevertRun(recent.Id));
            Assert.Throws<RunBusyException>(() => RevertService.RevertItems(recent.Id, [HistoryService.Items(recent.Id).Single().Id]));
            await Assert.ThrowsAsync<RunBusyException>(() => RevertService.RevertElevatedAsync(recent.Id, [HistoryService.Items(recent.Id).Single().Id]));
            Assert.False(Files.FileExists(MachinePath.Combine(Temp, "recent.tmp")));
            Assert.Throws<RunBusyException>(() => BackupService.DeleteBackup(recent.Id));
            Assert.Throws<RunBusyException>(() => HistoryActions.DeleteAllBackups());
            Assert.Throws<RunBusyException>(() => BackupService.Prune());
            Assert.Null(BackupService.PruneWhenIdle());
            BackupService.Housekeeping(); // the start of the app or "--clean": nothing now
            Assert.Equal((BackupState.Backed, BackupState.Backed), (StateOf(recent), StateOf(old)));
        }

        // its process ended: the lock is free again – the file stays and blocks nobody
        Assert.True(File.Exists(other.LockFile));
        Assert.Equal(Path.Combine(AppPaths.DataDirectory, WorkLock.FileName), WorkLock.Current.LockFile);
        Assert.False(WorkLock.Current.IsHeld);
        Assert.False(BackupService.IsAnyRunActive());
        Assert.Equal(1, BackupService.Prune().ExpiredRuns);
        Assert.Equal(BackupState.Expired, StateOf(old));

        // the other way round: while a run of this process is in progress, the other process cannot begin – nor a second run or a revert here
        Files.AddFile(MachinePath.Combine(Temp, "now.tmp"), MB);
        var running = BackupService.BeginRun(new RunStart(RunKind.Duplicates));
        Assert.Null(other.TryTake("--clean"));
        Assert.True(other.IsHeld);
        Assert.Throws<RunBusyException>(() => BackupService.BeginRun(new RunStart(RunKind.Clean)));
        Assert.Throws<RunBusyException>(() => RevertService.RevertRun(recent.Id));
        Assert.Throws<RunBusyException>(() => BackupService.DeleteBackup(recent.Id));
        running.RemoveFile(MachinePath.Combine(Temp, "now.tmp"), Temp);
        running.Complete(); // the run prunes under its own lock, then gives it back
        Assert.False(other.IsHeld);

        // a revert holds the lock the whole time – also while the system asks for the rights of the elevated helper
        var commands = (ScriptedCommandRunner)Machine.Commands;
        bool? otherCouldBeginDuringThePrompt = null;
        commands.Elevated = (_, _) =>
        {
            using var during = other.TryTake("--clean");
            otherCouldBeginDuringThePrompt = during is not null;
            return new ProcessResult(ICommandRunner.DeclinedExitCode, "", "");
        };
        var item = HistoryService.Items(recent.Id).Single();
        var declined = await RevertService.RevertElevatedAsync(recent.Id, [item.Id]);
        Assert.False(otherCouldBeginDuringThePrompt);
        Assert.Equal("Administratorrechte abgelehnt.", declined.Items.Single().Message);
        Assert.False(BackupService.IsAnyRunActive());

        // and when nothing else holds it, the revert goes
        Assert.Equal(1, RevertService.RevertRun(recent.Id).Restored);
        Assert.True(Files.FileExists(MachinePath.Combine(Temp, "recent.tmp")));
        AppClock.Pin(null);
    }

    [Fact]
    public async Task The_lock_of_a_real_other_process_refuses_a_run_and_goes_with_that_process_when_it_dies()
    {
        // a real process of its own holds work.lock of this data folder exclusively, as another ThixCleaner would: PowerShell on Windows (no sharing),
        // perl's flock on macOS (what .NET takes there for FileShare.None) – it touches nothing but that file in the test's own folder
        var lockFile = WorkLock.Current.LockFile;
        Directory.CreateDirectory(Path.GetDirectoryName(lockFile)!);
        File.WriteAllText(lockFile, "");
        var start = OperatingSystem.IsWindows()
            ? new System.Diagnostics.ProcessStartInfo("powershell")
            {
                ArgumentList =
                {
                    "-NoProfile", "-NonInteractive", "-EncodedCommand",
                    Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(
                        $"$f = [System.IO.File]::Open('{lockFile.Replace("'", "''")}', 'OpenOrCreate', 'ReadWrite', 'None'); " +
                        "[Console]::Out.WriteLine('held'); [Console]::Out.Flush(); Start-Sleep -Seconds 120")),
                },
            }
            : new System.Diagnostics.ProcessStartInfo("perl")
            {
                ArgumentList =
                {
                    "-e", "use Fcntl qw(:flock); open(my $f, '>>', $ARGV[0]) or die $!; flock($f, LOCK_EX) or die $!; $| = 1; print \"held\\n\"; sleep 120;",
                    lockFile,
                },
            };
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        System.Diagnostics.Process holder;
        try
        {
            holder = System.Diagnostics.Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // no PowerShell / perl here: nothing to hold the lock with
        }

        using (holder)
        {
            try
            {
                Assert.Equal("held", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)));
                Assert.True(WorkLock.Current.IsHeld);
                Assert.True(BackupService.IsAnyRunActive());
                Assert.Throws<RunBusyException>(() => BackupService.BeginRun(new RunStart(RunKind.Clean)));
                Assert.Throws<RunBusyException>(() => BackupService.Prune());

                // the process dies without letting go itself: the system does it for it
                holder.Kill(entireProcessTree: true);
                await holder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            }
            finally
            {
                if (!holder.HasExited)
                {
                    holder.Kill(entireProcessTree: true);
                }
            }
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (WorkLock.Current.IsHeld && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(50);
        }

        Assert.False(WorkLock.Current.IsHeld);
        BackupService.BeginRun(new RunStart(RunKind.Clean)).Complete();
        Assert.Equal(1, HistoryService.Runs(new RunQuery()).Total);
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
    public void Value_kinds_NET_cannot_read_go_raw_into_the_snapshot_registry_reg_and_back_and_a_key_that_cannot_be_read_whole_stays()
    {
        const string driver = @"HKCU\Software\OldVendor\Driver";
        RegistryValue[] raw =
        [
            RegistryValue.Raw("BigEndian", 5, 0, 0, 0, 42),
            RegistryValue.Raw("Link", 6, [.. System.Text.Encoding.Unicode.GetBytes(@"\Registry\Machine\Software\OldVendor")]),
            RegistryValue.Raw("Resources", 8, 1, 0, 0, 0, 2, 0),
            RegistryValue.Raw("Descriptor", 9, 5, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4),
            RegistryValue.Raw("Requirements", 10, 0x20, 0, 0, 0),
            RegistryValue.Raw("ShortDWord", 4, 7, 0),
            new RegistryValue { Name = "Nothing", Kind = RegistryKind.None, Bytes = [9] },
        ];
        foreach (var seeded in raw)
        {
            Registry.Seed(driver, seeded);
        }

        Registry.Seed(driver + @"\Parameters", RegistryValue.Raw("Interrupts", 9, 0xAB, 0xCD));
        Registry.Seed(@"HKCU\Software\OldVendor\Single", RegistryValue.Raw("Configuration Data", 9, 1, 2, 3));

        var session = BackupService.BeginRun(new RunStart(RunKind.Registry));
        var key = session.RemoveRegistryKey(driver, new ItemOptions { CleanerId = "registry.test" });
        var value = session.RemoveRegistryValue(@"HKCU\Software\OldVendor\Single", "Configuration Data", new ItemOptions { CleanerId = "registry.test" });
        var done = session.Complete();

        Assert.True(key is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true });
        Assert.True(value is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true });
        Assert.False(Registry.KeyExists(driver));
        var reg = TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(done)!, "registry.reg"));
        Assert.Contains("\"BigEndian\"=hex(5):00,00,00,2a", reg, StringComparison.Ordinal);
        Assert.Contains("\"Link\"=hex(6):5c,00,52,00", reg, StringComparison.Ordinal);
        Assert.Contains("\"Resources\"=hex(8):01,00,00,00,02,00", reg, StringComparison.Ordinal);
        Assert.Contains("\"Descriptor\"=hex(9):05,00", reg, StringComparison.Ordinal);
        Assert.Contains("\"Requirements\"=hex(a):20,00,00,00", reg, StringComparison.Ordinal);
        Assert.Contains("\"ShortDWord\"=hex(4):07,00", reg, StringComparison.Ordinal);
        Assert.Contains("\"Nothing\"=hex(0):09", reg, StringComparison.Ordinal);
        Assert.Contains("\"Interrupts\"=hex(9):ab,cd", reg, StringComparison.Ordinal);
        Assert.Contains("\"Configuration Data\"=hex(9):01,02,03", reg, StringComparison.Ordinal);

        // the journal keeps them (type number and bytes), the revert writes each back as it was
        var result = RevertService.RevertRun(done.Id);
        Assert.Equal(2, result.Restored);
        foreach (var expected in raw)
        {
            Assert.True(RegistrySnapshots.SameData(expected, Registry.GetValue(driver, expected.Name)), expected.Name);
        }

        Assert.Equal(9, Registry.GetValue(driver + @"\Parameters", "Interrupts")!.RawType);
        Assert.True(RegistrySnapshots.SameData(RegistryValue.Raw("Configuration Data", 9, 1, 2, 3), Registry.GetValue(@"HKCU\Software\OldVendor\Single", "Configuration Data")));
        Assert.False(RegistrySnapshots.SameData(RegistryValue.Raw("x", 8, 1), RegistryValue.Raw("x", 9, 1))); // the type counts

        // a value the key names but that cannot be read: never removed without a full snapshot – also when it lies in a sub key
        const string broken = @"HKCU\Software\OldVendor\Broken";
        Registry.Seed(broken, RegistryValue.String("Path", @"C:\OldVendor"));
        Registry.SeedUnreadable(broken + @"\Deep", "Mystery");
        Assert.Throws<IncompleteSnapshotException>(() => RegistrySnapshots.Take(Registry, broken));
        var refusing = BackupService.BeginRun(new RunStart(RunKind.Registry));
        var refused = refusing.RemoveRegistryKey(broken);
        refusing.Complete();
        Assert.Equal(RunItemOutcome.Skipped, refused.Outcome);
        Assert.Contains("„Mystery“", refused.Message, StringComparison.Ordinal);
        Assert.Contains("nicht entfernt", refused.Message, StringComparison.Ordinal);
        Assert.True(Registry.KeyExists(broken + @"\Deep"));
        Assert.Equal(@"C:\OldVendor", Registry.GetValue(broken, "Path")!.Text);
        Assert.Contains("Mystery", Registry.ValueNames(broken + @"\Deep"));
    }

    [Fact]
    public void A_registry_value_that_is_there_but_cannot_be_read_is_never_removed_written_over_or_reverted_over()
    {
        const string key = @"HKCU\Software\OldVendor\Settings";
        Registry.SeedUnreadable(key, "Mystery");
        Registry.Seed(key, RegistryValue.String("Path", @"C:\OldVendor"));

        var session = BackupService.BeginRun(new RunStart(RunKind.Registry));
        var removing = session.RemoveRegistryValue(key, "Mystery");
        var setting = session.SetRegistryValue(key, RegistryValue.DWord("Mystery", 1));
        var removed = session.RemoveRegistryValue(key, "Path");
        var run = session.Complete();

        // neither "Nicht mehr vorhanden" nor "no value before": it is there, its data cannot be kept, so it stays as it is
        Assert.True(removing is { Outcome: RunItemOutcome.Skipped, Revertible: false });
        Assert.Contains("„Mystery“", removing.Message, StringComparison.Ordinal);
        Assert.Contains("nicht lesen", removing.Message, StringComparison.Ordinal);
        Assert.True(setting is { Outcome: RunItemOutcome.Skipped, Revertible: false });
        Assert.Contains("nicht lesen", setting.Message, StringComparison.Ordinal);
        Assert.Contains("Mystery", Registry.ValueNames(key));
        Assert.Null(Registry.GetValue(key, "Mystery"));
        Assert.Equal(RunItemOutcome.Removed, removed.Outcome);

        // a value written since under the removed one's name that cannot be read is not "still gone": the way back leaves it
        Registry.SeedUnreadable(key, "Path");
        var result = RevertService.RevertRun(run.Id);
        var item = result.Items.Single(candidate => candidate.Id == removed.Id);
        Assert.Equal(RunItemOutcome.RestoreFailed, item.Outcome);
        Assert.Contains("Seit der Änderung verändert", item.Message, StringComparison.Ordinal);
        Assert.Null(Registry.GetValue(key, "Path"));
        Assert.Contains("Path", Registry.ValueNames(key));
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

    [Fact]
    public void A_folder_whose_removal_ends_in_the_middle_is_in_the_run_and_what_moved_comes_back()
    {
        var folder = MachinePath.Combine(Temp, "Fotos");
        for (var index = 0; index < 6; index++)
        {
            Files.AddFile(MachinePath.Combine(folder, $"IMG_{index}.jpg"), MB);
        }

        // the program dies while the fourth file moves (power loss, a kill): nothing after it is recorded by the program itself
        var moves = 0;
        Files.BeforeMove = (_, _) =>
        {
            if (++moves == 4)
            {
                throw new InvalidOperationException("the program ended");
            }
        };
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup));
        Assert.Throws<InvalidOperationException>(() => session.RemoveFolder(folder, Temp, ItemOptions.For("disk")));
        Files.BeforeMove = null;

        // the item was in the database before the first file moved
        var pending = Assert.Single(HistoryService.Items(session.RunId));
        Assert.True(pending is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true });

        BackupService.ForgetActiveRunsForTests(); // the program ended
        BackupService.CloseInterruptedRuns();
        var run = HistoryService.Get(session.RunId)!;
        var item = Assert.Single(HistoryService.Items(run.Id));
        Assert.Equal((3, 3 * MB), (item.FileCount, item.Bytes));
        Assert.Contains("Unterbrochen", item.Message, StringComparison.Ordinal);
        Assert.Equal((RunOutcome.Cancelled, BackupState.Backed, 3 * MB), (run.Outcome, run.BackupState, run.BackedUpBytes));
        // the backup describes itself again
        var journal = BackupService.ReadJournal(BackupService.FolderOf(run)!)!;
        Assert.Equal(RunOutcome.Cancelled, journal.Run!.Outcome);
        Assert.Single(journal.Items);
        Assert.Contains("Ende: Unterbrochen", Files.ReadAllText(MachinePath.Combine(BackupService.FolderOf(run)!, "log.txt")), StringComparison.Ordinal);

        Assert.Equal(1, RevertService.RevertRun(run.Id).Restored);
        Assert.Equal(6, Files.Enumerate(folder).Count(entry => entry.IsFile));
    }

    [Fact]
    public void Over_the_limit_a_folder_is_backed_up_while_the_limit_lasts_and_only_the_rest_goes_without_as_the_plan_said()
    {
        SettingsService.Update(settings => settings with { BackupMaxBytes = SettingsService.MinBackupBytes });
        var folder = MachinePath.Combine(Temp, "Projekt");
        for (var index = 0; index < 5; index++)
        {
            Files.AddFile(MachinePath.Combine(folder, $"teil{index}.bin"), 64 * MB);
        }

        var plan = BackupService.Plan([new BackupNeed(5 * 64 * MB, Divisible: true)]);
        Assert.Equal((256 * MB, 64 * MB), (plan.BackupBytes, plan.OverLimitBytes));
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup) { Plan = plan, AllowWithoutBackup = true });
        var item = session.RemoveFolder(folder, Temp, ItemOptions.For("disk"));
        var run = session.Complete();

        Assert.Equal(plan.BackupBytes, run.BackedUpBytes);
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true, FileCount: 4 });
        var direct = Assert.Single(session.Items, other => other.Id != item.Id);
        Assert.True(direct is { Outcome: RunItemOutcome.Removed, BackedUp: false, Revertible: false, FileCount: 1 });
        Assert.Equal(plan.OverLimitBytes, direct.Bytes);
        Assert.Equal(BackupState.Partial, run.BackupState);
        Assert.False(Files.FolderExists(folder));

        // what is in the backup comes back
        Assert.Equal(1, RevertService.RevertRun(run.Id).Restored);
        Assert.Equal(4, Files.Enumerate(folder).Count(entry => entry.IsFile));

        // a single file goes whole or not at all: the confirmation names all of it
        Assert.Equal(300 * MB, BackupService.Plan([new BackupNeed(300 * MB)]).OverLimitBytes);
    }

    [Fact]
    public void An_empty_folder_goes_into_the_backup_and_comes_back()
    {
        var empty = MachinePath.Combine(Temp, "Leer");
        Files.AddFolder(empty);
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup));
        var item = session.RemoveFolder(empty, Temp, ItemOptions.For("disk"));
        var run = session.Complete();
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true, FileCount: 0 });
        Assert.False(Files.FolderExists(empty));
        Assert.True(Files.FolderExists(MachinePath.Combine(BackupService.FolderOf(run)!, item.BackupPath)));

        var result = RevertService.RevertRun(run.Id);
        Assert.Equal(RunItemOutcome.Restored, Assert.Single(result.Items).Outcome);
        Assert.True(Files.FolderExists(empty));
    }

    [Fact]
    public void A_rule_removes_only_the_folders_it_emptied_that_are_old_enough_and_they_come_back()
    {
        var old = DateTimeOffset.UtcNow.AddDays(-10);
        Files.AddFolder(MachinePath.Combine(Temp, "Alt"), old);
        Files.AddFile(MachinePath.Combine(Temp, @"Alt\x.tmp"), 1000, old);
        Files.AddFolder(MachinePath.Combine(Temp, "Leer seit langem"), old);   // empty before the run: not this run's
        Files.AddFolder(MachinePath.Combine(Temp, "Gerade angelegt"));         // a program's fresh working folder
        Files.AddFile(MachinePath.Combine(Temp, @"Jung\y.tmp"), 1000, old);   // an old file in a folder made a minute ago (unpacked)
        Files.SetWritten(MachinePath.Combine(Temp, @"Jung\y.tmp"), old);

        var rule = FileRule.Below(KnownFolder.UserTemp, minAge: TimeSpan.FromDays(1), removeEmptyFolders: true);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var item = session.RemoveRuleMatches(rule, Temp, ItemOptions.For("win.system.temp"));
        var run = session.Complete();

        Assert.Equal(RunItemOutcome.Removed, item.Outcome);
        Assert.Equal(2, item.FileCount);
        Assert.False(Files.FolderExists(MachinePath.Combine(Temp, "Alt")));
        Assert.True(Files.FolderExists(MachinePath.Combine(Temp, "Leer seit langem")));
        Assert.True(Files.FolderExists(MachinePath.Combine(Temp, "Gerade angelegt")));
        Assert.True(Files.FolderExists(MachinePath.Combine(Temp, "Jung")));
        Assert.Contains("leerer Ordner entfernt", item.Message, StringComparison.Ordinal);

        Assert.Equal(1, RevertService.RevertRun(run.Id).Restored);
        Assert.True(Files.FileExists(MachinePath.Combine(Temp, @"Alt\x.tmp")));
        Assert.True(Files.FileExists(MachinePath.Combine(Temp, @"Jung\y.tmp")));
    }

    [Fact]
    public void A_file_copied_a_minute_ago_is_not_old_although_it_was_written_long_ago()
    {
        var old = DateTimeOffset.UtcNow.AddDays(-30);
        Files.AddFile(MachinePath.Combine(Temp, "alt.tmp"), 1000, old);
        Files.AddFile(MachinePath.Combine(Temp, @"Setup\payload.dll"), 1000, old);
        Files.CopyFile(MachinePath.Combine(Temp, @"Setup\payload.dll"), MachinePath.Combine(Temp, @"Setup\entpackt.dll")); // written long ago, here now
        var rule = FileRule.Below(KnownFolder.UserTemp, minAge: TimeSpan.FromDays(1));
        var matches = FileRules.Matches(rule, Temp).Select(entry => entry.Name).ToList();
        Assert.Contains("alt.tmp", matches);
        Assert.Contains("payload.dll", matches);
        Assert.DoesNotContain("entpackt.dll", matches);
    }

    [Fact]
    public void A_registry_value_or_key_written_again_since_the_fix_is_never_overwritten_by_the_revert()
    {
        const string run = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
        const string uninstall = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\OldTool";
        Registry.Seed(run, RegistryValue.String("OldTool", @"C:\Tools\old.exe"));
        Registry.Seed(uninstall, RegistryValue.String("UninstallString", @"C:\Tools\unins000.exe"));
        var session = BackupService.BeginRun(new RunStart(RunKind.Registry));
        session.RemoveRegistryValue(run, "OldTool");
        session.RemoveRegistryKey(uninstall);
        var done = session.Complete();

        // the program is installed again: the same names with new data
        Registry.Seed(run, RegistryValue.String("OldTool", @"C:\Tools\v2\new.exe"));
        Registry.Seed(uninstall, RegistryValue.String("UninstallString", @"C:\Tools\v2\unins000.exe"));
        var result = RevertService.RevertRun(done.Id);

        Assert.Equal(0, result.Restored);
        Assert.All(result.Items, item => Assert.True(item is { Outcome: RunItemOutcome.RestoreFailed, Revertible: false }, item.Message));
        Assert.All(result.Items, item => Assert.StartsWith("Seit der Änderung verändert", item.Message, StringComparison.Ordinal));
        Assert.Equal(@"C:\Tools\v2\new.exe", Registry.GetValue(run, "OldTool")!.Text);
        Assert.Equal(@"C:\Tools\v2\unins000.exe", Registry.GetValue(uninstall, "UninstallString")!.Text);
        Assert.Single(Registry.Values(uninstall));
    }

    [Fact]
    public void A_key_deleted_only_in_part_keeps_its_snapshot_and_the_revert_brings_the_deleted_part_back()
    {
        const string key = @"HKCU\Software\Classes\.oldproj";
        Registry.Seed(key, RegistryValue.String("", "Old.Project"));
        Registry.Seed(key + @"\A", RegistryValue.String("", "a"));
        Registry.Seed(key + @"\B", RegistryValue.String("", "b"));
        Registry.Seed(key + @"\Z", RegistryValue.String("", "z"));
        Registry.Protect(key + @"\Z");

        var session = BackupService.BeginRun(new RunStart(RunKind.Registry));
        var item = session.RemoveRegistryKey(key);
        var done = session.Complete();
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true }, item.Message);
        Assert.StartsWith("Teilweise entfernt", item.Message, StringComparison.Ordinal);
        Assert.False(Registry.KeyExists(key + @"\A"));
        Assert.True(Registry.KeyExists(key + @"\Z"));
        Assert.Contains(@"[HKEY_CURRENT_USER\Software\Classes\.oldproj\A]", TestData.ReadRegFile(MachinePath.Combine(BackupService.FolderOf(done)!, "registry.reg")),
            StringComparison.Ordinal);

        Assert.Equal(1, RevertService.RevertRun(done.Id).Restored);
        Assert.Equal("a", Registry.GetValue(key + @"\A", "")!.Text);
        Assert.Equal("b", Registry.GetValue(key + @"\B", "")!.Text);
    }

    [Fact]
    public void Other_names_of_registry_keys_and_the_policies_are_never_changed()
    {
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKU\S-1-5-21-1-2-3-1001\Software\Policies\Microsoft\x"));
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKCC\System\CurrentControlSet\x\y"));
        Assert.NotNull(SafetyGuard.CheckRegistryKey(@"HKCR\.xyz\shell\open"));
        Assert.NotNull(SafetyGuard.CheckRegistryValue(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA"));
        Assert.NotNull(SafetyGuard.CheckRegistryValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoRun"));
        Assert.NotNull(SafetyGuard.CheckRegistryValue(@"HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon", "Shell"));
        Assert.NotNull(SafetyGuard.CheckRegistryValue(@"HKLM\SOFTWARE\WOW6432Node\Policies\Vendor", "x"));
        Assert.Null(SafetyGuard.CheckRegistryValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "Steam"));
    }

    [Fact]
    public void Device_paths_shares_of_this_computer_and_links_above_a_chosen_folder_never_reach_a_protected_place()
    {
        var local = Machine.Paths[KnownFolder.LocalAppData]!;
        Assert.NotNull(SafetyGuard.CheckChosenFolder(@"\\?\" + MachinePath.Combine(local, "ThixCleaner")));
        Assert.NotNull(SafetyGuard.CheckChosenFolder(@"\\?\C:\Program Files"));
        Assert.NotNull(SafetyGuard.CheckChosenFolder(@"\\?\UNC\localhost\C$\Windows"));
        Assert.NotNull(SafetyGuard.CheckChosenFolder(@"\\localhost\C$\Windows"));
        Assert.NotNull(SafetyGuard.CheckChosenFolder(@"\\.\C:\Users"));
        Assert.NotNull(SafetyGuard.Check(@"\\?\C:\Users\Anna\AppData\Local\x\a.db", @"\\?\C:\Users\Anna\AppData\Local\x"));
        Assert.Null(SafetyGuard.CheckChosenFolder(@"\\nas\fotos\2024"));

        // a folder reached through a link: checked where it really is
        Files.AddFile(@"C:\Program Files\Vendor\app.exe", 1000);
        Files.AddLink(@"C:\Users\Anna\Programme", @"C:\Program Files");
        Assert.Null(SafetyGuard.CheckChosenFolder(@"C:\Users\Anna\Programme\Vendor"));
        Assert.Contains("Programmordner", SafetyGuard.CheckChosenRoot(@"C:\Users\Anna\Programme\Vendor"));
        Assert.Contains("Programmordner", DiskAnalyzerService.CheckFolder(@"C:\Users\Anna\Programme\Vendor"));
    }

    [Fact]
    public void The_helper_takes_only_the_catalogs_admin_rules_fixed_commands_and_the_registry_places_of_the_features()
    {
        var windowsTemp = Machine.Paths[KnownFolder.WindowsTemp]!;
        Files.AddFile(MachinePath.Combine(windowsTemp, "cbs.log"), MB, DateTimeOffset.UtcNow.AddDays(-5));
        var programData = Machine.Paths[KnownFolder.ProgramData]!;
        Files.AddFile(MachinePath.Combine(programData, @"Vendor\license.dat"), MB, DateTimeOffset.UtcNow.AddDays(-5));
        const string ifeo = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\notepad.exe";
        const string appPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Old.exe";
        Registry.Seed(appPath, RegistryValue.String("", @"C:\Old\old.exe"));
        Files.IsElevated = Registry.IsElevated = true;
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var job = ElevationService.CreateJob(session,
        [
            // a forged rule "everything of ProgramData" under the name of a cleaner that needs no rights, and one of an admin cleaner
            JobOperation.RemoveRuleMatches(FileRule.Below(KnownFolder.ProgramData), programData, ItemOptions.For("win.system.temp")),
            JobOperation.RemoveRuleMatches(FileRule.Below(KnownFolder.ProgramData), windowsTemp, ItemOptions.For("win.system.windowstemp")),
            JobOperation.RunCommand("x", @"C:\Users\Anna\winget.exe", ["install", "evil"], ItemOptions.For("x")),
            JobOperation.RunCommand("x", "ipconfig", ["/all"], ItemOptions.For("x")),
            JobOperation.SetRegistryValue(ifeo, RegistryValue.String("Debugger", @"C:\evil.exe"), ItemOptions.For("x")),
            JobOperation.RemoveRegistryKey(appPath, ItemOptions.For("registry.apppaths")),
        ]);
        var result = ElevationService.Execute(job);
        session.Complete();
        Files.IsElevated = Registry.IsElevated = false;

        Assert.True(Files.FileExists(MachinePath.Combine(programData, @"Vendor\license.dat")));
        Assert.False(Files.FileExists(MachinePath.Combine(windowsTemp, "cbs.log"))); // the catalog's rule of the Windows temp, not the job's
        Assert.Null(Registry.GetValue(ifeo, "Debugger"));
        Assert.False(Registry.KeyExists(appPath));
        Assert.Equal(4, result.Items.Count(item => item.Outcome == RunItemOutcome.Skipped));
        Assert.Empty(((ScriptedCommandRunner)Machine.Commands).Calls);
        Assert.False(ElevationService.IsJobRegistryKey(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"));
        Assert.True(ElevationService.IsJobRegistryKey(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\x"));
    }

    [Fact]
    public void At_the_features_places_administrator_rights_put_back_only_what_an_elevated_ThixCleaner_changed_there()
    {
        const string run = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string runOnce = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
        Registry.Seed(run, RegistryValue.String("Gone", @"C:\Program Files\Gone\gone.exe"));
        Registry.Seed(runOnce, RegistryValue.String("x", "y"));
        static RunItem Item(string cleanerId, RegistryItemData data) => new()
        {
            Kind = RunItemKind.RegistryValue,
            CleanerId = cleanerId,
            Location = data.Key,
            Outcome = RunItemOutcome.Removed,
            Revertible = true,
            BackedUp = true,
            Data = JsonSerializer.Serialize(data, CleanerStore.Json),
        };

        // the helper removes a startup entry: the change gets its receipt where only administrators write
        var session = BackupService.BeginRun(new RunStart(RunKind.Startup));
        Files.IsElevated = Registry.IsElevated = true;
        var removed = ElevationService.Execute(ElevationService.CreateJob(session,
        [
            JobOperation.RemoveRegistryValue(run, "Gone", ItemOptions.For("tweak.win.explorer.file-extensions")), // a place of the startup, not of a tweak
            JobOperation.RemoveRegistryValue(run, "Gone", ItemOptions.For(StartupService.CleanerId)),
        ]));
        var own = Assert.Single(removed.Items, item => item.Outcome == RunItemOutcome.Removed);
        Assert.Contains("so nicht", Assert.Single(removed.Items, item => item.Outcome == RunItemOutcome.Skipped).Message, StringComparison.Ordinal);
        Assert.Single(Registry.Values(HelperReceipts.Key));

        // a forged Restore: a Run value for every user (under a tweak's id and under the startup's own), one at RunOnce, a value it would delete
        // together with "its" key – none of them has a receipt; the helper's own change goes back, and its receipt with it
        var evil = new RegistryItemData { Key = run, ValueName = "Evil", Before = RegistryValue.String("Evil", @"C:\Users\Anna\AppData\Local\evil.exe") };
        var restored = ElevationService.Execute(ElevationService.CreateJob(session,
        [
            new JobOperation
            {
                Kind = JobOperationKind.Restore,
                Items =
                [
                    Item("tweak.win.explorer.file-extensions", evil),
                    Item(StartupService.CleanerId, evil),
                    Item(StartupService.CleanerId, evil with { Key = runOnce }),
                    Item(StartupService.CleanerId, new RegistryItemData { Key = runOnce, ValueName = "x", After = RegistryValue.String("x", "y"), CreatedKeys = [runOnce] }),
                    own,
                ],
            },
        ]));
        Files.IsElevated = Registry.IsElevated = false;
        session.Complete();

        Assert.Equal(4, restored.Items.Count(item => item.Outcome == RunItemOutcome.RestoreFailed));
        Assert.Contains(restored.Items, item => item.Message.Contains("fehlt der Beleg", StringComparison.Ordinal));
        Assert.Single(restored.Items, item => item.Outcome == RunItemOutcome.Restored);
        Assert.Null(Registry.GetValue(run, "Evil"));
        Assert.Null(Registry.GetValue(runOnce, "Evil"));
        Assert.Equal("y", Registry.GetValue(runOnce, "x")!.Text);
        Assert.Equal(@"C:\Program Files\Gone\gone.exe", Registry.GetValue(run, "Gone")!.Text);
        Assert.Empty(Registry.Values(HelperReceipts.Key));

        // a ThixCleaner run as administrator keeps the same rule: the journal is the user's, a forged item of it writes nothing below HKLM
        var forged = BackupService.BeginRun(new RunStart(RunKind.Startup));
        forged.Record(Item(StartupService.CleanerId, evil));
        var forgedRun = forged.Complete();
        Files.IsElevated = Registry.IsElevated = true;
        var reverted = RevertService.RevertRun(forgedRun.Id);
        Files.IsElevated = Registry.IsElevated = false;
        Assert.Equal(RunItemOutcome.RestoreFailed, Assert.Single(reverted.Items).Outcome);
        Assert.Null(Registry.GetValue(run, "Evil"));
    }

    [Fact]
    public void On_macOS_the_helper_gives_back_only_the_folders_it_made_never_recursively_and_never_a_file()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        var commands = (ScriptedCommandRunner)Machine.Commands;
        var app = MachinePath.Combine(Machine.Paths[KnownFolder.Applications]!, "Tool.app");
        Files.AddFile(MachinePath.Combine(app, "Contents/MacOS/Tool"), MB);
        Files.AddFile(MachinePath.Combine(app, "Contents/Info.plist"), 1000);
        var session = BackupService.BeginRun(new RunStart(RunKind.Programs));
        // a process of the user planted something in the backup already: it is never handed over
        Files.AddFile(MachinePath.Combine(session.BackupFolder, "items/planted/hardlink"), 10);
        var job = ElevationService.CreateJob(session,
            [JobOperation.RemoveFolder(app, Machine.Paths[KnownFolder.Applications]!, new ItemOptions { CleanerId = "programs.app", Kind = RunItemKind.Program })]);
        job = job with { OwnerUserId = 501 };
        Files.IsElevated = true;
        var result = ElevationService.Execute(job);
        Files.IsElevated = false;
        session.Complete();

        Assert.Contains(result.Items, item => item is { Outcome: RunItemOutcome.Removed, BackedUp: true });
        // no program: each folder opened without following a link and given its owner alone (the group and mode stay)
        Assert.Empty(commands.Calls);
        Assert.All(Files.OwnerChanges, change => Assert.True(change is { UserId: 501, GroupId: null, Mode: null }, change.ToString()));
        var folders = Files.OwnerChanges.Select(change => change.Folder).ToList();
        Assert.NotEmpty(folders);
        Assert.All(folders, folder => Assert.True(Files.FolderExists(folder), folder));
        Assert.All(folders, folder => Assert.Equal(501, Files.OwnerOf(folder)!.UserId));
        Assert.All(Files.Enumerate(session.BackupFolder).Where(entry => !entry.IsFolder), entry => Assert.NotEqual(501, Files.OwnerOf(entry.Path)?.UserId));
        // the deepest first: a folder handed to the user never lies on the way of one still to come (she could swap what is below it for a link)
        Assert.All(folders.Select((folder, index) => (Folder: folder, Index: index)),
            pair => Assert.DoesNotContain(folders.Take(pair.Index), earlier => MachinePath.IsInside(pair.Folder, earlier)));
        Assert.DoesNotContain(folders, folder => folder.Contains("planted", StringComparison.Ordinal));
        Assert.DoesNotContain(folders, folder => MachinePath.AreEqual(folder, MachinePath.Combine(session.BackupFolder, "items")));
    }

    [Fact]
    public async Task A_helper_that_ends_without_its_result_still_counts_what_it_did()
    {
        var windowsTemp = Machine.Paths[KnownFolder.WindowsTemp]!;
        Files.AddFile(MachinePath.Combine(windowsTemp, "cbs.log"), MB, DateTimeOffset.UtcNow.AddDays(-5));
        Files.NeedsAdmin(windowsTemp);
        var commands = (ScriptedCommandRunner)Machine.Commands;
        commands.Elevated = (_, arguments) =>
        {
            Files.IsElevated = true;
            try
            {
                ElevationService.ExecuteJobFile(arguments[1], arguments[2]);
            }
            finally
            {
                Files.IsElevated = false;
            }

            // the helper was ended before it wrote its result (a log-off, a kill): only what it wrote as it went is there
            Files.DeleteFile(arguments[1][..^".json".Length] + ".result.json");
            return new ProcessResult(-1, "", "beendet");
        };
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var job = ElevationService.CreateJob(session,
        [
            JobOperation.RemoveRuleMatches(CleanerCatalog.ById("win.system.windowstemp")!.Rules[0], windowsTemp, ItemOptions.For("win.system.windowstemp", recreatable: true)),
        ]);
        var result = await ElevationService.RunElevatedAsync(session, job);
        session.Complete();

        Assert.False(result.Completed);
        var item = Assert.Single(session.Items);
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true, FileCount: 1 }, item.Message);
    }

    [Fact]
    public void A_folder_put_back_in_part_as_the_user_asks_for_the_rights_for_the_rest()
    {
        var folder = MachinePath.Combine(Temp, "Setup");
        Files.AddFile(MachinePath.Combine(folder, "a.txt"), 1000);
        Files.AddFile(MachinePath.Combine(folder, @"System\b.txt"), 1000);
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup));
        var item = session.RemoveFolder(folder, Temp, ItemOptions.For("disk"));
        var run = session.Complete();
        Assert.Equal(2, item.FileCount);

        // meanwhile a part of the place needs administrator rights: a.txt goes back as the user, b.txt asks for the helper
        Files.NeedsAdmin(MachinePath.Combine(folder, "System"));
        var result = RevertService.RevertRun(run.Id);
        Assert.Equal([item.Id], result.NeedsAdmin);
        Assert.True(Files.FileExists(MachinePath.Combine(folder, "a.txt")));
        Assert.Contains("Administratorrechte", Assert.Single(result.Items).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Exclusions_and_patterns_with_umlauts_hold_for_the_decomposed_names_of_a_mac()
    {
        // the Finder keeps "Für" decomposed (u + U+0308), a typed exclusion is composed
        const string decomposed = "/Users/anna/Downloads/Für Steuer/Übersicht.pdf";
        var folder = new RemovalRules([new ExclusionRule { Value = "/Users/anna/Downloads/Für Steuer", Kind = ExclusionKind.Folder }], []);
        Assert.NotNull(SafetyGuard.ExclusionOf(decomposed, folder));
        Assert.NotNull(SafetyGuard.ExclusionOf(decomposed, new RemovalRules([], ["*Übersicht*"])));
        Assert.NotNull(SafetyGuard.ExclusionOf("/Users/anna/Downloads/Für Steuer/a.pdf",
            new RemovalRules([new ExclusionRule { Value = "/Users/anna/Downloads/Für Steuer", Kind = ExclusionKind.Folder }], [])));
        Assert.True(MachinePath.IsInside(decomposed, "/Users/anna/Downloads/Für Steuer"));
        Assert.Equal("Übersicht.pdf", MachinePath.Relative(decomposed, "/Users/anna/Downloads/Für Steuer"));
    }

    [Fact]
    public void An_app_is_removed_whole_or_not_at_all()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        var applications = Machine.Paths[KnownFolder.Applications]!;
        var app = MachinePath.Combine(applications, "Tool.app");
        Files.AddFile(MachinePath.Combine(app, "Contents/Info.plist"), 1000);
        Files.AddFile(MachinePath.Combine(app, "Contents/MacOS/Tool"), MB);
        Files.AddFile(MachinePath.Combine(app, "Contents/Resources/Zeta.icns"), 1000);
        Files.SetInUse(MachinePath.Combine(app, "Contents/Resources/Zeta.icns"));

        var session = BackupService.BeginRun(new RunStart(RunKind.Programs));
        var item = session.RemoveFolder(app, applications, new ItemOptions { CleanerId = "programs.app", KeepWhole = true });
        session.Complete();
        Assert.Equal(RunItemOutcome.Skipped, item.Outcome);
        Assert.Contains("nur ganz", item.Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists(MachinePath.Combine(app, "Contents/Info.plist")));
        Assert.True(Files.FileExists(MachinePath.Combine(app, "Contents/MacOS/Tool")));
        Assert.True(AccessPolicy.IsOn(1L) && AccessPolicy.IsOn(1.0) && AccessPolicy.IsOn(true) && !AccessPolicy.IsOn(1.5) && !AccessPolicy.IsOn(null));
    }

    [Fact]
    public void A_failed_release_never_releases_newer_backups_and_the_stuck_one_is_no_backup_any_more()
    {
        SettingsService.Update(settings => settings with { BackupMaxBytes = SettingsService.MinBackupBytes });
        CleanRun RunWith(string name, long bytes)
        {
            Files.AddFile(MachinePath.Combine(Temp, name), bytes);
            var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
            session.RemoveFile(MachinePath.Combine(Temp, name), Temp);
            return session.Complete();
        }

        var oldest = RunWith("a.bin", 120 * MB);
        AppClock.Pin(DateTimeOffset.Now.AddMinutes(1));
        var newer = RunWith("b.bin", 120 * MB);
        // a file of the oldest backup is open (a program opened it from "Sicherung öffnen")
        var stuck = Assert.Single(Files.Enumerate(BackupService.FolderOf(oldest)!), entry => entry.IsFile && entry.Name == "a.bin");
        Files.SetInUse(stuck.Path);
        AppClock.Pin(DateTimeOffset.Now.AddMinutes(2));
        RunWith("c.bin", 120 * MB);

        // over the limit: the oldest goes (half), it is no backup any more – the newer one stays revertible
        var released = HistoryService.Get(oldest.Id)!;
        Assert.False(released.HasBackup);
        Assert.Equal(0, released.BackedUpBytes);
        Assert.True(HistoryService.Get(newer.Id)!.HasBackup);
        Assert.False(RevertService.CanRevert(released));

        // the rest goes once the file is closed again
        Files.SetInUse(stuck.Path, inUse: false);
        BackupService.Prune();
        Assert.False(Files.FileExists(stuck.Path));
        Assert.Throws<BusinessException>(() => BackupService.DeleteBackup(oldest.Id));
    }
}
