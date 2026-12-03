using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// The foundation of the features: the store (profiles, exclusions, cookies, runs with their items; tombstones), the services with their checks
/// (ProfileService with "Standard", ExclusionService, CookieKeepService, SettingsService), the policies (LockConfiguration, RequireBackup,
/// DisableRegistryCleaner, DisableUninstall), the catalog and its tree, the history with filters and pages, and the samples with the demo history.
/// </summary>
public sealed class FoundationTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_store_keeps_profiles_exclusions_cookies_and_runs_with_their_items_and_leaves_tombstones()
    {
        var profile = ProfileService.Create(new ProfileInput { Name = "Abends", SelectedCleanerIds = ["browser.edge.cache"] });
        var exclusion = ExclusionService.Create(new ExclusionInput("*.kdbx", ExclusionKind.Pattern, "Passwörter"));
        var cookie = CookieKeepService.Create(new CookieKeepInput("https://www.GitHub.com/login"));
        Assert.Equal("github.com", cookie.Domain);
        Assert.Equal(["Standard", "Abends"], ProfileService.List().Select(item => item.Name));
        Assert.Equal("Passwörter", Assert.Single(ExclusionService.List()).Note);

        CleanerStore.Close(); // read back from the file
        Assert.Equal(["browser.edge.cache"], ProfileService.Get(profile.Id)!.SelectedCleanerIds);
        Assert.Equal(SyncState.Pending, ProfileService.Get(profile.Id)!.SyncState);
        Assert.Equal(SyncState.Synced, ProfileService.EnsureDefault().SyncState); // a fresh "Standard" does not go up by itself

        var updated = ProfileService.Update(profile.Id, ProfileInput.From(profile) with { Name = "Am Abend", Quiet = true });
        Assert.True(updated.Quiet);
        Assert.True(updated.UpdateDate >= profile.UpdateDate);

        ProfileService.Delete(profile.Id);
        ExclusionService.Delete(exclusion.Id);
        CookieKeepService.Delete(cookie.Id);
        Assert.Null(ProfileService.Get(profile.Id));
        Assert.Empty(ExclusionService.List());
        Assert.Empty(CookieKeepService.List());
        var tombstones = CleanerStore.Pending(10);
        Assert.Contains(tombstones, row => row.Kind == EntityKind.Profile && row.Id == profile.Id && row.IsDeleted);
        Assert.Contains(tombstones, row => row.Kind == EntityKind.Exclusion && row.IsDeleted);
        Assert.Contains(tombstones, row => row.Kind == EntityKind.CookieKeep && row.IsDeleted);

        // a run with its items (local only: never pending as an item)
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        ((MemoryFileSystem)Machine.Files).AddFile(MachinePath.Combine(temp, "a.tmp"), 1000);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { ProfileName = "Standard" });
        Assert.DoesNotContain(CleanerStore.Pending(100), row => row.Kind == EntityKind.Run); // a running run stays here
        var item = session.RemoveFile(MachinePath.Combine(temp, "a.tmp"), temp, ItemOptions.For("win.system.temp", recreatable: true));
        var run = session.Complete();
        CleanerStore.Close();
        var stored = HistoryService.Get(run.Id)!;
        Assert.Equal((RunOutcome.Completed, 1000L, 1), (stored.Outcome, stored.RemovedBytes, stored.ItemCount));
        var storedItem = Assert.Single(HistoryService.Items(run.Id));
        Assert.Equal((item.Id, item.Location, item.BackupPath, RunItemKind.File), (storedItem.Id, storedItem.Location, storedItem.BackupPath, storedItem.Kind));
        Assert.Equal(item, CleanerStore.FindItem(item.Id)! with { SyncState = item.SyncState });
        Assert.Contains(CleanerStore.Pending(100), row => row.Kind == EntityKind.Run && row.Id == run.Id);

        // a deleted run takes its items with it
        CleanerStore.Delete(EntityKind.Run, run.Id, AppClock.Stamp(), keepTombstone: true);
        Assert.Empty(HistoryService.Items(run.Id));
        Assert.Null(HistoryService.Get(run.Id));
    }

    [Fact]
    public void Standard_always_exists_cannot_be_deleted_or_renamed_and_is_the_defaults_of_the_catalog()
    {
        var standard = ProfileService.EnsureDefault();
        Assert.Equal(ProfileService.DefaultProfileId, standard.Id);
        Assert.True(standard.IsDefault);
        Assert.Throws<BusinessException>(() => ProfileService.Delete(standard.Id));
        var renamed = ProfileService.Update(standard.Id, ProfileInput.From(standard) with { Name = "Anders", Description = "Meins" });
        Assert.Equal(("Standard", "Meins"), (renamed.Name, renamed.Description));
        var cleaners = ProfileService.CleanersOf(renamed);
        Assert.Equal(CleanerCatalog.Defaults(Machine.Platform).Select(cleaner => cleaner.Id), cleaners.Select(cleaner => cleaner.Id));
        Assert.Equal(renamed.Name, ProfileService.ForThisDevice().Name);

        var chosen = ProfileService.Create(new ProfileInput { Name = "Nur Edge", SelectedCleanerIds = ["browser.edge.cache", "mac.system.trash"] });
        SettingsService.Update(settings => settings with { DefaultProfileId = chosen.Id });
        Assert.Equal(chosen.Id, ProfileService.ForThisDevice().Id);
        // a cleaner of the other system stays in the profile, but does not run here
        Assert.Equal(Machine.IsWindows ? ["browser.edge.cache"] : ["browser.edge.cache", "mac.system.trash"],
            ProfileService.CleanersOf(chosen).Select(cleaner => cleaner.Id).Order(StringComparer.Ordinal));
        ProfileService.Delete(chosen.Id);
        Assert.Null(SettingsService.Get().DefaultProfileId);
        Assert.Equal(ProfileService.DefaultProfileId, ProfileService.ForThisDevice().Id);
    }

    [Fact]
    public void The_services_check_what_a_person_enters_and_name_the_field()
    {
        ProfileService.Create(new ProfileInput { Name = "Abends" });
        Assert.Equal(nameof(ProfileInput.Name), Assert.Throws<BusinessException>(() => ProfileService.Create(new ProfileInput { Name = " " })).Field);
        Assert.Equal(nameof(ProfileInput.Name), Assert.Throws<BusinessException>(() => ProfileService.Create(new ProfileInput { Name = "abends" })).Field);
        Assert.Equal(nameof(ProfileInput.SelectedCleanerIds),
            Assert.Throws<BusinessException>(() => ProfileService.Create(new ProfileInput { Name = "X", SelectedCleanerIds = ["gibt.es.nicht"] })).Field);
        var system = Machine.IsWindows ? @"C:\Windows\System32" : "/System/Library";
        Assert.Equal(nameof(ProfileInput.IncludeFolders), Assert.Throws<BusinessException>(() =>
            ProfileService.Create(new ProfileInput { Name = "X", IncludeFolders = [new IncludeFolder { Path = system }] })).Field);
        Assert.Equal(nameof(ProfileInput.IncludeFolders), Assert.Throws<BusinessException>(() =>
            ProfileService.Create(new ProfileInput { Name = "X", IncludeFolders = [new IncludeFolder { Path = "relativ" }] })).Field);
        var downloads = Machine.Paths[KnownFolder.Downloads]!;
        var profile = ProfileService.Create(new ProfileInput
        {
            Name = "Downloads",
            IncludeFolders = [new IncludeFolder { Path = downloads + (Machine.IsWindows ? "\\" : "/"), Pattern = " ", MinAgeDays = 30 }],
            ExcludePatterns = ["*.kdbx", " ", "*.KDBX"],
            Schedule = new Schedule { Kind = ScheduleKind.Weekly, Time = new TimeOnly(10, 0), Weekday = DayOfWeek.Sunday },
        });
        Assert.Equal(downloads, profile.IncludeFolders[0].Path);
        Assert.Equal("*", profile.IncludeFolders[0].Pattern);
        Assert.Equal(["*.kdbx"], profile.ExcludePatterns);
        Assert.Equal(TimeSpan.FromDays(30), FileRules.FromIncludeFolder(profile.IncludeFolders[0]).MinAge);

        Assert.Equal(nameof(ExclusionInput.Value), Assert.Throws<BusinessException>(() => ExclusionService.Create(new ExclusionInput("*", ExclusionKind.Pattern))).Field);
        Assert.Equal(nameof(ExclusionInput.Value), Assert.Throws<BusinessException>(() => ExclusionService.Create(new ExclusionInput("Projekte", ExclusionKind.Folder))).Field);
        ExclusionService.Create(new ExclusionInput(downloads, ExclusionKind.Folder));
        Assert.Throws<BusinessException>(() => ExclusionService.Create(new ExclusionInput(downloads.ToUpperInvariant(), ExclusionKind.Folder)));
        Assert.NotNull(ExclusionService.Matching(MachinePath.Combine(downloads, "a.zip")));

        Assert.Equal(nameof(CookieKeepInput.Domain), Assert.Throws<BusinessException>(() => CookieKeepService.Create(new CookieKeepInput("kein domain"))).Field);
        Assert.Equal("xn--bcher-kva.de", CookieKeepService.NormalizeDomain("Bücher.de"));
        Assert.Equal("example.com", CookieKeepService.NormalizeDomain(".example.com:443"));
        CookieKeepService.Create(new CookieKeepInput("google.com"));
        Assert.Throws<BusinessException>(() => CookieKeepService.Create(new CookieKeepInput("www.google.com")));
        Assert.True(CookieKeepService.IsKept(".mail.google.com"));
        Assert.True(CookieKeepService.IsKept("google.com"));
        Assert.False(CookieKeepService.IsKept("notgoogle.com"));
        Assert.False(CookieKeepService.IsKept(".doubleclick.net"));

        Assert.Equal(nameof(AppSettings.BackupRetentionDays), Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { BackupRetentionDays = 0 })).Field);
        Assert.Equal(nameof(AppSettings.BackupMaxBytes), Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { BackupMaxBytes = 1024 })).Field);
        Assert.Equal(nameof(AppSettings.SmartCleaningThresholdMegabytes),
            Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { SmartCleaningThresholdMegabytes = 1 })).Field);
        Assert.Equal(nameof(AppSettings.DefaultProfileId), Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { DefaultProfileId = Guid.NewGuid() })).Field);
        var saved = SettingsService.Update(settings => settings with { BackupMode = BackupMode.Important, BackupRetentionDays = 14, CloseBrowsers = BrowserCloseMode.Skip });
        SettingsStore.Reset();
        Assert.Equal((BackupMode.Important, 14, BrowserCloseMode.Skip), (SettingsService.Get().BackupMode, SettingsService.Get().BackupRetentionDays, SettingsService.Get().CloseBrowsers));
        Assert.Equal(10 * AppSettings.GigaByte, saved.BackupMaxBytes);
        SettingsService.Remember(settings => settings with { LastSmartCleaningCheck = AppClock.Stamp() });
        Assert.NotNull(SettingsService.Get().LastSmartCleaningCheck);
    }

    [Fact]
    public void The_window_place_and_mode_are_remembered_and_a_strange_mode_is_normal()
    {
        Assert.Equal((null, null, "Normal"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));
        SettingsService.Remember(settings => settings with { WindowX = -1800, WindowY = 120, WindowMode = "Maximized" });
        SettingsStore.Reset();
        Assert.Equal((-1800, 120, "Maximized"), (SettingsService.Get().WindowX, SettingsService.Get().WindowY, SettingsService.Get().WindowMode));
        SettingsService.Remember(settings => settings with { WindowMode = "Minimized" });
        Assert.Equal("Normal", SettingsService.Get().WindowMode);
    }

    [Fact]
    public void The_policies_lock_the_configuration_fix_the_backup_and_switch_off_registry_fixes_and_uninstalling()
    {
        var profile = ProfileService.Create(new ProfileInput { Name = "Abends" });
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.False(AccessGuard.CanEditConfiguration);
        Assert.Throws<BusinessException>(() => ProfileService.Create(new ProfileInput { Name = "Neu" }));
        Assert.Throws<BusinessException>(() => ProfileService.Update(profile.Id, ProfileInput.From(profile)));
        Assert.Throws<BusinessException>(() => ProfileService.Delete(profile.Id));
        Assert.Throws<BusinessException>(() => ExclusionService.Create(new ExclusionInput("*.kdbx", ExclusionKind.Pattern)));
        Assert.Throws<BusinessException>(() => CookieKeepService.Create(new CookieKeepInput("google.com")));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { BackupRetentionDays = 3 }));
        // cleaning with them stays possible, and "Standard" is there
        Assert.NotNull(ProfileService.EnsureDefault());
        BackupService.BeginRun(new RunStart(RunKind.Clean)).Complete();

        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        Assert.True(AccessGuard.IsBackupModeFixed);
        Assert.False(AccessGuard.CanRemoveWithoutBackup);
        Assert.Throws<BusinessException>(() => AccessGuard.EnsureRemovalWithoutBackupAllowed());

        AccessPolicy.UsePolicyReaderForTests(name => name is "DisableRegistryCleaner" or "DisableUninstall");
        Assert.False(AccessGuard.CanFixRegistry);
        Assert.False(AccessGuard.CanUninstall);
        Assert.Throws<BusinessException>(() => AccessGuard.EnsureRegistryFixAllowed());
        Assert.Throws<BusinessException>(() => AccessGuard.EnsureUninstallAllowed());

        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        Assert.False(AccessGuard.CanFixRegistry);
        Assert.Throws<BusinessException>(() => AccessGuard.EnsureRegistryFixAllowed());
        var mac = BackupService.BeginRun(new RunStart(RunKind.Registry));
        Assert.Equal(RunItemOutcome.Skipped, mac.RemoveRegistryValue(@"HKCU\Software\X\Y", "z").Outcome);
        mac.Complete();
    }

    [Fact]
    public void The_catalog_gives_each_system_its_cleaners_with_its_rules_and_a_tree_of_categories_and_groups()
    {
        var windows = CleanerCatalog.For(OsPlatform.Windows);
        var mac = CleanerCatalog.For(OsPlatform.MacOS);
        Assert.Contains(windows, cleaner => cleaner.Id == "win.system.temp");
        Assert.DoesNotContain(windows, cleaner => cleaner.Id.StartsWith("mac.", StringComparison.Ordinal));
        Assert.Contains(mac, cleaner => cleaner.Id == "mac.system.trash");
        Assert.DoesNotContain(mac, cleaner => cleaner.Id.StartsWith("win.", StringComparison.Ordinal));
        var edgeOnWindows = CleanerCatalog.ById("browser.edge.cache", OsPlatform.Windows)!;
        var edgeOnMac = CleanerCatalog.ById("browser.edge.cache", OsPlatform.MacOS)!;
        Assert.All(edgeOnWindows.Rules, rule => Assert.Equal(KnownFolder.LocalAppData, rule.Root));
        Assert.All(edgeOnMac.Rules, rule => Assert.NotEqual(KnownFolder.LocalAppData, rule.Root));
        Assert.Null(CleanerCatalog.ById("mac.system.trash", OsPlatform.Windows));
        Assert.NotNull(CleanerCatalog.Find("mac.system.trash"));
        Assert.Equal(CleanerCatalog.All.Count, CleanerCatalog.All.Select(cleaner => cleaner.Id).Distinct().Count());
        Assert.All(CleanerCatalog.All, cleaner => Assert.False(string.IsNullOrWhiteSpace(cleaner.Description)));

        var tree = CleanerCatalog.Tree(OsPlatform.Windows);
        Assert.Equal([Category.System, Category.Browser], tree.Select(category => category.Category).Take(2));
        Assert.Equal(["Microsoft Edge", "Google Chrome"], tree[1].Groups.Select(group => group.Name).Take(2));
        Assert.Equal(windows.Count, tree.Sum(category => category.Groups.Sum(group => group.Cleaners.Count)));
        Assert.All(CleanerCatalog.Defaults(OsPlatform.MacOS), cleaner => Assert.True(cleaner.SelectedByDefault));
    }

    [Fact]
    public void The_history_filters_sorts_and_pages_runs_of_every_device_and_their_items()
    {
        AppClock.Pin(new DateTimeOffset(2026, 11, 30, 13, 32, 0, TimeSpan.Zero));
        Machine.UseDemo(OsPlatform.Windows);
        SampleData.Create();
        SampleData.Create(); // a second call changes nothing

        var all = HistoryService.Runs(new RunQuery());
        Assert.True(all.Total >= 7, $"{all.Total} runs");
        Assert.Equal(all.Runs.OrderByDescending(run => run.StartedAt).Select(run => run.Id), all.Runs.Select(run => run.Id));
        var remote = Assert.Single(HistoryService.Runs(new RunQuery { Local = false }).Runs);
        Assert.Equal((DemoMachine.MacComputerName, true), (remote.DeviceName, remote.IsRemote));
        Assert.Empty(HistoryService.Items(remote.Id));
        Assert.Throws<BusinessException>(() => RevertService.RevertRun(remote.Id));
        Assert.Equal([DemoMachine.WindowsComputerName, DemoMachine.MacComputerName], HistoryService.Devices());
        Assert.All(HistoryService.Runs(new RunQuery { Kind = RunKind.Clean }).Runs, run => Assert.Equal(RunKind.Clean, run.Kind));
        Assert.Contains(HistoryService.Runs(new RunQuery { Backup = BackupState.Expired }).Runs, run => run.Trigger == RunTrigger.Tray);
        Assert.Single(HistoryService.Runs(new RunQuery { Backup = BackupState.PartlyRestored }).Runs);
        Assert.Single(HistoryService.Runs(new RunQuery { Backup = BackupState.Partial }).Runs);
        Assert.NotEmpty(HistoryService.Runs(new RunQuery { Search = "nur browser" }).Runs);
        var paged = HistoryService.Runs(new RunQuery { PageSize = 3, Page = 1, Sort = RunSort.Largest });
        Assert.Equal((3, 1), (paged.Runs.Count, paged.Page));
        Assert.True(paged.PageCount >= 3);

        var morning = HistoryService.LastRun(RunKind.Clean)!;
        Assert.Equal(RunTrigger.Schedule, morning.Trigger);
        Assert.Equal(BackupState.Backed, morning.BackupState);
        Assert.Equal(morning.Id, HistoryService.LastRevertibleRun()!.Id);
        var items = HistoryService.Items(morning.Id, new ItemQuery { Outcome = RunItemOutcome.Skipped });
        Assert.Equal(2, items.Total); // the file in use and Edge's cookies
        Assert.Contains("Verwendung", HistoryService.Items(morning.Id, new ItemQuery { Search = "~DF0F31A2" }).Items.Single().Message, StringComparison.Ordinal);
        Assert.Contains("Ende:", HistoryService.Protocol(morning.Id), StringComparison.Ordinal);
        Assert.NotNull(HistoryService.BackupFolderOf(morning.Id));
        Assert.Contains("in der Sicherung bis", Texts.BackupLine(morning), StringComparison.Ordinal);

        var totals = HistoryService.Totals();
        Assert.Equal(totals.BackupBytes, BackupService.TotalBytes());
        Assert.True(totals.RemovedBytes > totals.BackupBytes);
        Assert.Equal(morning.BackupExpiresAt is null ? null : HistoryService.Runs(new RunQuery { Local = true }).Runs.Where(run => run.HasBackup).Min(run => run.BackupExpiresAt), totals.NextExpiry);

        // the whole morning goes back: the files are where they were
        var result = RevertService.RevertRun(morning.Id);
        Assert.True(result.Restored >= 5);
        Assert.Equal(BackupState.Restored, result.Run.BackupState);
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(Machine.Paths[KnownFolder.UserTemp]!, "{6F2A9C1B-3D4E-4F50-8A61-B72C83D94E05}", "~DF1.TMP")));
    }

    [Fact]
    public void The_samples_are_made_on_the_demo_of_both_systems_and_the_mac_has_leftovers_instead_of_registry_runs()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        SampleData.Create();
        Assert.Equal(["Standard", SampleData.ThoroughProfile, SampleData.BrowserProfile], ProfileService.List().Select(profile => profile.Name));
        Assert.Contains(ExclusionService.List(), exclusion => exclusion.Value == "/Users/anna/Documents/Projekte");
        Assert.Equal(4, CookieKeepService.List().Count);
        var runs = HistoryService.Runs(new RunQuery()).Runs;
        Assert.Contains(runs, run => run.Kind == RunKind.Leftovers);
        Assert.DoesNotContain(runs, run => run.Kind == RunKind.Registry);
        Assert.Equal(DemoMachine.WindowsComputerName, Assert.Single(runs, run => run.IsRemote).DeviceName);
        Assert.All(runs.Where(run => !run.IsRemote), run => Assert.Equal(DemoMachine.MacComputerName, run.DeviceName));
    }
}
