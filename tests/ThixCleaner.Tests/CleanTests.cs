using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Dialogs;

namespace ThixCleaner.Tests;

/// <summary>
/// "Reinigung" (docs/DESIGN.md): the analysis (counts, each file once when two cleaners find it), the clean through one run with journal and
/// backup and its revert, the recycle bin with its original places, cookies kept by domain and the Firefox history without its bookmarks on real
/// SQLite files in a sandbox, a running browser skipped, an administrator cleaner through the elevated job, BackupMode "Important", the health
/// check, the schedule and the command line. On the demo computers of both systems, in memory, or in a sandbox – never on this computer.
/// </summary>
public sealed class CleanTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    private static ScanResult ScanOf(params string[] ids) =>
        ScanService.Scan(new ScanRequest { Cleaners = [.. ids.Select(id => CleanerCatalog.ById(id) ?? throw new InvalidOperationException(id))] });

    // ---- The analysis ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_analysis_counts_each_file_once_for_the_most_specific_cleaner()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var caches = Machine.Paths[KnownFolder.LibraryCaches]!;
        var chromeFolder = MachinePath.Combine(caches, "Google/Chrome");
        var all = Machine.Files.Enumerate(caches).Where(entry => entry.IsFile).ToList();
        var chrome = all.Where(entry => MachinePath.IsInside(entry.Path, chromeFolder)).ToList();
        Assert.NotEmpty(chrome);

        // the caches of the cleaners that are not chosen (Chrome, Homebrew, Spotify …) are left alone: unticked before the analysis as after it
        static bool SparedIn(ScanResult scan, FileEntry entry) => scan.Spared.Any(root => MachinePath.IsInside(entry.Path, root));
        var alone = ScanOf("mac.system.caches");
        Assert.All(chrome, entry => Assert.True(SparedIn(alone, entry), entry.Path));
        Assert.Contains(alone.Spared, root => MachinePath.AreEqual(root, Machine.Paths.Resolve(KnownFolder.LibraryCaches, "Homebrew")!));
        Assert.Contains(alone.Spared, root => MachinePath.AreEqual(root, Machine.Paths.Resolve(KnownFolder.LibraryCaches, "com.spotify.client")!));
        Assert.Equal(all.Count(entry => !SparedIn(alone, entry)), alone.Find("mac.system.caches")!.Files);
        Assert.Equal(all.Where(entry => !SparedIn(alone, entry)).Sum(entry => entry.Length), alone.TotalBytes);

        var both = ScanOf("mac.system.caches", "browser.chrome.cache", "dev.homebrew");
        var chromeFinding = both.Find("browser.chrome.cache")!;
        Assert.True(chromeFinding.Files >= chrome.Count);
        Assert.DoesNotContain(both.Spared, root => MachinePath.IsAtOrInside(root, chromeFolder));
        Assert.Equal(all.Count(entry => !SparedIn(both, entry)) - chrome.Count - both.Find("dev.homebrew")!.Files, both.Find("mac.system.caches")!.Files);
        // each file once: the total is the same as the user caches (without the spared ones) plus what the browser has outside of them
        var outside = chromeFinding.Locations.Where(location => !MachinePath.IsInside(location.Path, caches)).Sum(location => location.Files);
        Assert.Equal(all.Count(entry => !SparedIn(both, entry)) + outside, both.TotalFiles);
        Assert.Equal(FindingState.Ready, chromeFinding.State);

        // a cancelled analysis returns what it has
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.True(ScanService.Scan(new ScanRequest { Cleaners = [CleanerCatalog.ById("mac.system.caches")!] }, cancellationToken: cancel.Token).Cancelled);

        // progress comes as the places are read
        var reports = new List<ScanProgress>();
        ScanService.Scan(new ScanRequest { Cleaners = [CleanerCatalog.ById("mac.system.caches")!, CleanerCatalog.ById("browser.chrome.cache")!] },
            new SynchronousProgress<ScanProgress>(reports.Add));
        Assert.True(reports.Count >= 3);
        Assert.Equal(reports[^1].Total, reports[^1].Done);
    }

    [Fact]
    public void The_analysis_finds_the_admin_cleaners_without_reading_them_and_safari_without_full_disk_access()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var scan = ScanOf("win.system.windowstemp", "win.system.memorydumps", "win.system.dns", "win.system.recyclebin");
        var temp = scan.Find("win.system.windowstemp")!;
        Assert.Equal(FindingState.NeedsAdmin, temp.State);
        Assert.True(temp.HasUnreadable);
        Assert.True(temp.CanClean);
        Assert.True(scan.Find("win.system.memorydumps")!.Bytes > 1000L * 1024 * 1024); // MEMORY.DMP can be seen, not moved
        Assert.True(scan.Find("win.system.dns")!.CanClean);
        var bin = scan.Find("win.system.recyclebin")!;
        Assert.Equal(4, bin.Locations.Count); // the four of this user; the account of the system cannot be read
        Assert.Contains(bin.Locations, location => location.OriginalPath == @"C:\Users\Anna\Documents\Rechnung-2024-11.pdf" && location.CompanionPath.Length > 0);

        Machine.UseDemo(OsPlatform.MacOS);
        ((MemoryProcessList)Machine.Processes).Stop("Safari");
        var safari = ScanOf("browser.safari.history").Find("browser.safari.history")!;
        Assert.Equal(FindingState.NoAccess, safari.State);
        Assert.False(safari.CanClean);
    }

    // ---- The clean, its backup and the way back -----------------------------------------------------------------

    [Fact]
    public async Task A_clean_goes_through_one_run_with_journal_and_backup_and_the_revert_puts_everything_back()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        var before = Machine.Files.Enumerate(temp).Where(entry => entry.IsFile).Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bin = MachinePath.Combine(Machine.Paths[KnownFolder.RecycleBin]!, DemoMachine.WindowsUserSid);
        var scan = ScanOf("win.system.temp", "win.system.recyclebin", "win.system.crashdumps");
        var preview = CleanService.Preview(scan);
        Assert.Equal(scan.TotalBytes, preview.Bytes);
        Assert.Equal(preview.Bytes, preview.Plan.TotalBytes);
        Assert.Equal(preview.Bytes, preview.Plan.BackupBytes);
        Assert.Empty(preview.Final);
        Assert.NotNull(preview.BackupUntil);

        var progress = new List<RunProgress>();
        var result = await CleanService.CleanAsync(scan, new CleanOptions { Plan = preview.Plan, Progress = new SynchronousProgress<RunProgress>(progress.Add) });
        var run = result.Run;
        Assert.Equal(RunOutcome.Completed, run.Outcome);
        Assert.Equal(BackupState.Backed, run.BackupState);
        Assert.True(run.RemovedBytes > 400L * 1024 * 1024, Ui(run.RemovedBytes));
        Assert.NotEmpty(progress);
        // the file in use stays and is counted
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(temp, "~DF8A21C3.TMP")));
        Assert.Contains(result.Items, item => item.Message.Contains("in Verwendung", StringComparison.Ordinal));
        // the recycle bin is empty (but its desktop.ini), every entry knows where it was
        Assert.Equal(["desktop.ini"], Machine.Files.List(bin).Select(entry => entry.Name));
        Assert.Contains(result.Items, item => item.Data.Contains("Rechnung-2024-11.pdf", StringComparison.Ordinal));

        // the journal and the backup describe the run
        var folder = BackupService.FolderOf(run)!;
        var journal = BackupService.ReadJournal(folder)!;
        Assert.Equal(run.Id, journal.Run!.Id);
        Assert.Equal(result.Items.Count, journal.Items.Count);
        Assert.Contains("Ende:", Machine.Files.ReadAllText(MachinePath.Combine(folder, "log.txt")), StringComparison.Ordinal);
        Assert.Equal(run.Id, HistoryService.LastRevertibleRun()!.Id);

        var revert = RevertService.RevertRun(run.Id);
        Assert.Equal(0, revert.Failed);
        Assert.Equal(BackupState.Restored, revert.Run.BackupState);
        var after = Machine.Files.Enumerate(temp).Where(entry => entry.IsFile).Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(before.SetEquals(after));
        Assert.Equal(9, Machine.Files.List(bin).Count()); // desktop.ini + four $R + four $I
    }

    [Fact]
    public async Task Backup_mode_important_removes_the_recreatable_directly_and_backs_up_the_rest()
    {
        Machine.UseDemo(OsPlatform.Windows);
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.Important });
        var scan = ScanOf("win.system.shadercache", "win.system.crashdumps");
        var preview = CleanService.Preview(scan);
        Assert.Equal(scan.Find("win.system.shadercache")!.Bytes, preview.Plan.DirectBytes);
        Assert.Equal(scan.Find("win.system.crashdumps")!.Bytes, preview.Plan.BackupBytes);

        var result = await CleanService.CleanAsync(scan, new CleanOptions { Plan = preview.Plan });
        Assert.All(result.Items.Where(item => item.CleanerId == "win.system.shadercache" && item.Outcome == RunItemOutcome.Removed),
            item => Assert.False(item.BackedUp));
        Assert.All(result.Items.Where(item => item.CleanerId == "win.system.crashdumps" && item.Outcome == RunItemOutcome.Removed),
            item => Assert.True(item.BackedUp));
        Assert.Equal(BackupState.Partial, result.Run.BackupState);

        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        var final = CleanService.Preview(ScanOf("win.system.thumbnails"));
        Assert.True(final.Plan.IsFinal);
        Assert.Single(final.Final);
        Assert.Null(final.BackupUntil);
    }

    [Fact]
    public async Task The_trash_of_macos_goes_into_the_backup_and_back_into_the_trash_and_the_dns_cache_is_flushed_as_administrator()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var trash = Machine.Paths[KnownFolder.Trash]!;
        var names = Machine.Files.List(trash).Select(entry => entry.Name).Order().ToList();
        var scan = ScanOf("mac.system.trash", "mac.system.dns", "mac.system.clipboard");
        Assert.Equal(4, scan.Find("mac.system.trash")!.Locations.Count); // .DS_Store stays
        Assert.Equal(FindingState.NeedsAdmin, scan.Find("mac.system.dns")!.State);
        var preview = CleanService.Preview(scan);
        Assert.Equal(2, preview.Final.Count);
        Assert.Single(preview.NeedsAdmin);

        var result = await CleanService.CleanAsync(scan);
        Assert.Equal([".DS_Store"], Machine.Files.List(trash).Select(entry => entry.Name));
        Assert.Contains(Commands.Calls, call => call.Elevated);
        Assert.Contains(result.Items, item => item is { Kind: RunItemKind.Command, Outcome: RunItemOutcome.Removed } && item.Location == "DNS-Cache geleert");
        Assert.Contains(result.Items, item => item is { Kind: RunItemKind.Command, Outcome: RunItemOutcome.Removed } && item.Location == "Zwischenablage geleert");
        Assert.Contains(Commands.Calls, call => call.Program == "osascript" && call.Arguments.Contains("set the clipboard to \"\""));
        Assert.Equal(BackupState.Backed, result.Run.BackupState);

        RevertService.RevertRun(result.Run.Id);
        Assert.Equal(names, Machine.Files.List(trash).Select(entry => entry.Name).Order().ToList());
    }

    [Fact]
    public async Task An_administrator_cleaner_goes_through_one_elevated_job_and_a_quiet_run_skips_it()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var windowsTemp = Machine.Paths[KnownFolder.WindowsTemp]!;
        var scan = ScanOf("win.system.windowstemp", "win.system.updatecache", "win.system.temp");

        var quiet = await CleanService.CleanAsync(scan, new CleanOptions { Quiet = true });
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);
        Assert.Equal(2, quiet.Items.Count(item => item.Message.Contains("Administratorrechte", StringComparison.Ordinal)));

        var result = await CleanService.CleanAsync(ScanOf("win.system.windowstemp", "win.system.updatecache"));
        Assert.Single(Commands.Calls, call => call.Elevated);
        var removed = result.Items.Where(item => item.Outcome == RunItemOutcome.Removed).ToList();
        Assert.Equal(2, removed.Count);
        Assert.All(removed, item => Assert.True(item.BackedUp));
        Assert.True(result.Run.RemovedBytes > 2000L * 1024 * 1024);
        Files.IsElevated = true;
        Assert.DoesNotContain(Machine.Files.Enumerate(windowsTemp), entry => entry.Name.StartsWith("CBS", StringComparison.Ordinal));
        Files.IsElevated = false;
        Assert.True(Machine.Files.FolderExists(MachinePath.Combine(BackupService.FolderOf(result.Run)!, "jobs")));

        // declined: skipped with the reason
        Commands.Elevated = null;
        var declined = await CleanService.CleanAsync(ScanOf("win.system.memorydumps"));
        Assert.All(declined.Items, item => Assert.Equal("Administratorrechte abgelehnt.", item.Message));
    }

    [Fact]
    public async Task A_place_below_a_folder_that_may_not_even_be_looked_at_needs_administrator_rights_instead_of_failing_the_analysis()
    {
        // like a real computer: below C:\Windows\ServiceProfiles nothing can even be looked at without the rights (lstat throws)
        Machine.UseDemo(OsPlatform.Windows);
        Files.DeniesLookupsBelowDenied = true;
        var everything = ScanService.Scan(new ScanRequest { Cleaners = CleanerCatalog.For(OsPlatform.Windows) });
        var delivery = everything.Find("win.system.deliveryoptimization")!;
        Assert.Equal(FindingState.NeedsAdmin, delivery.State);
        Assert.True(delivery.HasUnreadable);

        // the clean gives the place to the elevated helper, which looks again with the rights
        var result = await CleanService.CleanAsync(ScanOf("win.system.deliveryoptimization"));
        Assert.Single(Commands.Calls, call => call.Elevated);
        var item = Assert.Single(result.Items, item => item.CleanerId == "win.system.deliveryoptimization");
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true }, item.Message);
        Assert.Throws<UnauthorizedAccessException>(() => Machine.Files.Info(MachinePath.Combine(Machine.Paths[KnownFolder.Windows]!,
            @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")));
        Assert.Contains("Kein Zugriff", DiskAnalyzerService.CheckFolder(MachinePath.Combine(Machine.Paths[KnownFolder.Windows]!,
            @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")));
    }

    // ---- Browsers -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_running_browser_is_skipped_with_the_reason_and_its_cache_is_cleaned_anyway()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var cookies = Machine.Paths.Resolve(KnownFolder.LocalAppData, @"Microsoft\Edge\User Data\Default\Network\Cookies")!;
        var original = Machine.Files.ReadAllBytes(cookies);
        var scan = ScanOf("browser.edge.cache", "browser.edge.cookies", "browser.edge.history");
        Assert.Equal(FindingState.Blocked, scan.Find("browser.edge.cookies")!.State);
        Assert.Equal("msedge", scan.Find("browser.edge.cookies")!.BlockingProcess);
        Assert.Equal(2, CleanService.Preview(scan).Skipped.Count);

        var result = await CleanService.CleanAsync(scan);
        Assert.Equal(original, Machine.Files.ReadAllBytes(cookies));
        Assert.Equal(2, result.Items.Count(item => item.Message.StartsWith("Microsoft Edge läuft", StringComparison.Ordinal)));
        Assert.Contains(result.Items, item => item is { CleanerId: "browser.edge.cache", Outcome: RunItemOutcome.Removed });

        // closed now: the analysis looks again and the cookies can go
        ((MemoryProcessList)Machine.Processes).Stop("msedge");
        var refreshed = ScanService.Refresh(scan);
        Assert.Equal(FindingState.Ready, refreshed.Find("browser.edge.cookies")!.State);
        Assert.True(refreshed.Find("browser.edge.cookies")!.Entries > 0);
    }

    [Fact]
    public async Task Cookies_of_kept_domains_stay_in_a_real_database_and_the_revert_brings_the_rest_back()
    {
        var platform = UseSandbox();
        var profile = platform == OsPlatform.Windows
            ? Machine.Paths.Resolve(KnownFolder.LocalAppData, @"Google\Chrome\User Data\Default")!
            : Machine.Paths.Resolve(KnownFolder.ApplicationSupport, "Google/Chrome/Default")!;
        var database = platform == OsPlatform.Windows ? Path.Combine(profile, "Network", "Cookies") : Path.Combine(profile, "Cookies");
        Write(database, DemoBrowserData.ChromiumCookies(DateTimeOffset.UtcNow, 7));
        Write(Path.Combine(profile, "Login Data"), [1, 2, 3]);
        CookieKeepService.Create(new CookieKeepInput("google.com"));
        CookieKeepService.Create(new CookieKeepInput("https://www.github.com/login"));
        var hosts = Hosts(database, "SELECT host_key FROM cookies");
        var kept = hosts.Count(host => CookieKeepService.IsKept(host));
        Assert.True(kept > 0 && kept < hosts.Count);

        var scan = ScanOf("browser.chrome.cookies");
        var finding = scan.Find("browser.chrome.cookies")!;
        Assert.Equal((hosts.Count - kept, kept), (finding.Entries, finding.Kept));
        Assert.Equal(new FileInfo(database).Length, CleanService.NeedsOf(scan).Single().Bytes);

        var result = await CleanService.CleanAsync(scan);
        var item = Assert.Single(result.Items);
        Assert.Equal((RunItemKind.DatabaseRows, RunItemOutcome.Removed, true), (item.Kind, item.Outcome, item.BackedUp));
        Assert.Equal(hosts.Count - kept, item.FileCount);
        Assert.Contains("behalten", item.Message, StringComparison.Ordinal);
        var left = Hosts(database, "SELECT host_key FROM cookies");
        Assert.Equal(kept, left.Count);
        Assert.All(left, host => Assert.True(host.EndsWith("google.com", StringComparison.Ordinal) || host.EndsWith("github.com", StringComparison.Ordinal), host));
        Assert.True(File.Exists(Path.Combine(profile, "Login Data")));

        RevertService.RevertRun(result.Run.Id);
        Assert.Equal(hosts.Count, Hosts(database, "SELECT host_key FROM cookies").Count);
    }

    [Fact]
    public async Task The_firefox_history_goes_with_sql_and_the_bookmarks_stay_in_places_sqlite()
    {
        var platform = UseSandbox();
        var profile = platform == OsPlatform.Windows
            ? Machine.Paths.Resolve(KnownFolder.RoamingAppData, @"Mozilla\Firefox\Profiles\ab12cd34.default-release")!
            : Machine.Paths.Resolve(KnownFolder.ApplicationSupport, "Firefox/Profiles/ab12cd34.default-release")!;
        var places = Path.Combine(profile, "places.sqlite");
        Write(places, DemoBrowserData.FirefoxPlaces(DateTimeOffset.UtcNow, 3));
        var bookmarks = Hosts(places, "SELECT title FROM moz_bookmarks WHERE type = 1 ORDER BY position");
        Assert.Equal(3, bookmarks.Count);
        var visits = int.Parse(Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_historyvisits")), System.Globalization.CultureInfo.InvariantCulture);
        var sites = int.Parse(Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_places")), System.Globalization.CultureInfo.InvariantCulture);

        // a database the browser has not closed (its write-ahead log) is left alone
        Write(places + "-wal", [1, 2, 3, 4]);
        var open = await CleanService.CleanAsync(ScanOf("browser.firefox.history"));
        Assert.Contains("noch geöffnet", Assert.Single(open.Items).Message, StringComparison.Ordinal);
        File.Delete(places + "-wal");

        var scan = ScanOf("browser.firefox.history");
        Assert.Equal(14, scan.Find("browser.firefox.history")!.Entries);
        var result = await CleanService.CleanAsync(scan);
        Assert.Equal(RunItemOutcome.Removed, Assert.Single(result.Items).Outcome);
        Assert.True(File.Exists(places));
        Assert.Equal("0", Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_historyvisits")));
        Assert.Equal(bookmarks, Hosts(places, "SELECT title FROM moz_bookmarks WHERE type = 1"));
        Assert.Equal("3", Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_places")));
        Assert.Equal("3", Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_places p JOIN moz_bookmarks b ON b.fk = p.id")));
        Assert.Equal("0", Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_places WHERE visit_count > 0 OR last_visit_date IS NOT NULL")));

        // days later: the person bookmarked a new page and visited it (the new place and visit take ids the cleaned history had)
        Execute(places, """
            INSERT INTO moz_places (url, title, rev_host, visit_count, last_visit_date, guid) VALUES ('https://neu.example/', 'Neu', 'elpmaxe.uen.', 1, 1, 'NEWPLACE0001');
            INSERT INTO moz_historyvisits (from_visit, place_id, visit_date, visit_type, session) VALUES (0, (SELECT id FROM moz_places WHERE guid = 'NEWPLACE0001'), 1, 1, 0);
            INSERT INTO moz_bookmarks (type, fk, parent, position, title, guid) VALUES (1, (SELECT id FROM moz_places WHERE guid = 'NEWPLACE0001'), 2, 9, 'Neues Lesezeichen', 'NEWBOOKMARK1');
            """);

        // the browser crashed meanwhile (its write-ahead log is left): the revert does not put anything under it
        Write(places + "-wal", [1, 2, 3, 4]);
        var refused = RevertService.RevertRun(result.Run.Id);
        Assert.Contains("noch geöffnet", Assert.Single(refused.Items).Message, StringComparison.Ordinal);
        Assert.True(Assert.Single(refused.Items).Revertible);
        File.Delete(places + "-wal");

        // the revert puts the removed history back into the database as it is now: the new bookmark and its visit stay
        var reverted = RevertService.RevertRun(result.Run.Id);
        Assert.Equal(1, reverted.Restored);
        Assert.Equal([.. bookmarks, "Neues Lesezeichen"], Hosts(places, "SELECT title FROM moz_bookmarks WHERE type = 1 ORDER BY position"));
        Assert.Equal("https://neu.example/", Assert.Single(Hosts(places, "SELECT p.url FROM moz_places p JOIN moz_bookmarks b ON b.fk = p.id WHERE b.title = 'Neues Lesezeichen'")));
        Assert.Equal("1", Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_historyvisits v JOIN moz_places p ON p.id = v.place_id WHERE p.url = 'https://neu.example/'")));
        Assert.Equal(visits + 1, int.Parse(Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_historyvisits")), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(sites + 1, int.Parse(Assert.Single(Hosts(places, "SELECT COUNT(DISTINCT url) FROM moz_places")), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("0", Assert.Single(Hosts(places, "SELECT COUNT(*) FROM moz_historyvisits WHERE place_id NOT IN (SELECT id FROM moz_places)")));
        // the database as it was before the revert stays in the backup
        Assert.Contains(Directory.EnumerateFiles(BackupService.FolderOf(reverted.Run)!, "*", SearchOption.AllDirectories),
            file => Path.GetFileName(file).StartsWith("vor der Wiederherstellung", StringComparison.Ordinal));
    }

    // ---- Profiles, health check, schedule, command line ---------------------------------------------------------------

    [Fact]
    public async Task A_profile_run_cleans_its_cleaners_its_own_folders_and_honours_its_patterns()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var downloads = Machine.Paths[KnownFolder.Downloads]!;
        Files.AddFile(MachinePath.Combine(downloads, @"Reste\a.tmp"), 1000, DateTimeOffset.UtcNow.AddDays(-20));
        Files.AddFile(MachinePath.Combine(downloads, @"Reste\b.tmp"), 1000, DateTimeOffset.UtcNow.AddDays(-1));
        Files.AddFile(MachinePath.Combine(downloads, @"Reste\keep.kdbx"), 1000, DateTimeOffset.UtcNow.AddDays(-20));
        var profile = ProfileService.Create(new ProfileInput
        {
            Name = "Test",
            SelectedCleanerIds = ["win.system.crashdumps", "mac.system.trash"],
            IncludeFolders = [new IncludeFolder { Path = MachinePath.Combine(downloads, "Reste"), Pattern = "*.tmp;*.kdbx", MinAgeDays = 7 }],
            ExcludePatterns = ["*.kdbx"],
        });
        var result = await CleanService.RunProfileAsync(profile, RunTrigger.Schedule, quiet: true);
        Assert.Equal(("Test", RunTrigger.Schedule), (result.Run.ProfileName, result.Run.Trigger));
        Assert.False(Machine.Files.FileExists(MachinePath.Combine(downloads, @"Reste\a.tmp")));
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(downloads, @"Reste\b.tmp")));
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(downloads, @"Reste\keep.kdbx")));
        Assert.Contains(result.Items, item => item.CleanerId == ScanService.OwnFoldersId);
        Assert.Contains(result.Items, item => item.CleanerId == "win.system.crashdumps");
    }

    [Fact]
    public async Task Only_what_was_chosen_is_cleaned_even_when_a_wider_folder_holds_more()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var chrome = Machine.Paths.Resolve(KnownFolder.LibraryCaches, "Google/Chrome")!;
        var scan = ScanOf("mac.system.caches", "browser.chrome.cache");
        var chosen = scan.Only(["mac.system.caches"]);
        Assert.Contains(chosen.Spared, path => MachinePath.IsAtOrInside(path, chrome));
        await CleanService.CleanAsync(chosen);
        Assert.Contains(Machine.Files.Enumerate(chrome), entry => entry.IsFile);
        // the caches of cleaners that were never chosen stay too (Homebrew, Spotify's offline titles …)
        Assert.Contains(Machine.Files.Enumerate(Machine.Paths.Resolve(KnownFolder.LibraryCaches, "Homebrew")!), entry => entry.IsFile);
        Assert.Contains(Machine.Files.Enumerate(Machine.Paths.Resolve(KnownFolder.LibraryCaches, "com.spotify.client")!), entry => entry.IsFile);

        // only the user caches chosen, before the analysis: the same
        Machine.UseDemo(OsPlatform.MacOS);
        await CleanService.CleanAsync(ScanOf("mac.system.caches"));
        Assert.Contains(Machine.Files.Enumerate(chrome), entry => entry.IsFile);
        Assert.Contains(Machine.Files.Enumerate(Machine.Paths.Resolve(KnownFolder.LibraryCaches, "Homebrew")!), entry => entry.IsFile);
    }

    [Theory]
    [InlineData(OsPlatform.Windows)]
    [InlineData(OsPlatform.MacOS)]
    public async Task The_health_check_reads_four_areas_and_all_clean_takes_only_the_safe_part(OsPlatform platform)
    {
        Machine.UseDemo(platform);
        SampleData.Create();
        var report = HealthCheckService.Check();
        Assert.Equal(HealthState.Attention, report.Privacy.State);
        Assert.True(report.Privacy.Count > 50, report.Privacy.Headline);
        Assert.Contains("Cookies", report.Privacy.Detail, StringComparison.Ordinal);
        Assert.True(report.Space.Bytes > 100L * 1024 * 1024);
        // Geschwindigkeit: the startup entries (heavy ones and some whose program is gone); Sicherheit: nobody searched for updates yet
        var startup = StartupService.Summary();
        Assert.Equal(HealthState.Attention, report.Speed.State);
        Assert.Equal(startup.Enabled, report.Speed.Count);
        Assert.Contains("ohne Programm", report.Speed.Detail, StringComparison.Ordinal);
        Assert.Equal(HealthState.NotChecked, report.Security.State);
        Assert.Equal("Nicht geprüft", report.Security.Headline);
        Assert.All(report.SafeCleanerIds, id => Assert.Equal(Risk.Safe, CleanerCatalog.ById(id)!.Risk));
        Assert.Equal(report.Space.Bytes, report.SafePart.TotalBytes);

        var result = await HealthCheckService.CleanAllAsync(report);
        Assert.Equal(RunTrigger.HealthCheck, result.Run.Trigger);
        Assert.DoesNotContain(result.Items, item => item.Kind == RunItemKind.DatabaseRows);

        // after a search for updates the check names the outdated programs of that search (it never searches itself)
        var updates = await SoftwareUpdateService.CheckAsync();
        var calls = Commands.Calls.Count;
        var after = HealthCheckService.Check();
        Assert.True(after.Space.Bytes < report.Space.Bytes / 4);
        Assert.Equal((HealthState.Attention, updates.Programs.Count), (after.Security.State, after.Security.Count));
        Assert.Equal($"{updates.Programs.Count} Updates", after.Security.Headline);
        Assert.DoesNotContain(Commands.Calls.Skip(calls), call => MachinePath.GetFileName(call.Program) is "winget" or "winget.exe" or "brew" or "mas");
    }

    [Fact]
    public void The_security_of_the_health_check_is_the_last_search_for_updates_or_says_what_is_missing()
    {
        var winget = new UpdateToolState { Tool = UpdateTool.Winget, IsAvailable = true, Path = @"C:\winget.exe" };
        var never = HealthCheckService.SecurityOf(null, [winget]);
        Assert.Equal((HealthState.NotChecked, "Nicht geprüft"), (never.State, never.Headline));
        Assert.Contains("Software-Updates", never.Detail, StringComparison.Ordinal);

        var missing = HealthCheckService.SecurityOf(null, [winget with { IsAvailable = false, Path = null }]);
        Assert.Equal((HealthState.NotChecked, "Nicht verfügbar"), (missing.State, missing.Headline));
        Assert.StartsWith("winget ist nicht installiert", missing.Detail, StringComparison.Ordinal);

        var checkedAt = AppClock.Now.AddDays(-2);
        var current = HealthCheckService.SecurityOf(new UpdateCheck { CheckedAt = checkedAt, Tools = [winget] }, [winget]);
        Assert.Equal((HealthState.Good, "Aktuell"), (current.State, current.Headline));

        var programs = new[] { "Firefox", "Git", "Node.js", "VLC" }
            .Select(name => new OutdatedProgram { Tool = UpdateTool.Winget, Id = name, Name = name, InstalledVersion = "1.0", AvailableVersion = "1.1" }).ToList();
        var outdated = HealthCheckService.SecurityOf(new UpdateCheck { CheckedAt = checkedAt, Programs = programs, Tools = [winget] }, [winget]);
        Assert.Equal((HealthState.Attention, "4 Updates", 4), (outdated.State, outdated.Headline, outdated.Count));
        Assert.Equal($"Gesucht am {GermanText.Date(checkedAt)}: Firefox, Git und 2 weitere", outdated.Detail);
        Assert.Contains("VLC: 1.0 → 1.1", outdated.Lines);
    }

    [Fact]
    public async Task The_schedule_is_due_once_at_its_time_and_a_missed_run_once_after_the_start()
    {
        DateTimeOffset Local(int day, int hour, int minute = 0) => new(new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Local));
        var daily = new Schedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(7, 0) };
        var weekly = new Schedule { Kind = ScheduleKind.Weekly, Time = new TimeOnly(10, 0), Weekday = DayOfWeek.Sunday };
        var changed = Local(1, 0);

        Assert.Equal(Local(2, 7), ScheduleService.LastDue(daily, Local(2, 7, 30)));
        Assert.Equal(Local(1, 7), ScheduleService.LastDue(daily, Local(2, 6, 59)));
        Assert.Equal(Local(3, 7), ScheduleService.NextDue(daily, Local(2, 7, 30)));
        // 29.11.2026 and 6.12.2026 are Sundays
        Assert.Equal(new DateTimeOffset(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Local)), ScheduleService.LastDue(weekly, Local(2, 12)));
        Assert.Equal(Local(6, 10), ScheduleService.LastDue(weekly, Local(6, 10)));
        Assert.Equal(Local(6, 10), ScheduleService.NextDue(weekly, Local(2, 12)));
        Assert.Null(ScheduleService.LastDue(new Schedule { Kind = ScheduleKind.AtLogin }, Local(2, 12)));

        Assert.True(ScheduleService.IsDue(daily, Local(2, 7, 1), lastRun: Local(1, 7), changed));
        Assert.False(ScheduleService.IsDue(daily, Local(2, 7, 1), lastRun: Local(2, 7), changed));
        Assert.False(ScheduleService.IsDue(daily, Local(2, 6, 0), lastRun: Local(1, 7), changed));
        // missed for three days: due once (only the last moment counts), and not before the profile existed
        Assert.True(ScheduleService.IsDue(daily, Local(5, 9), lastRun: Local(1, 7), changed));
        Assert.False(ScheduleService.IsDue(daily, Local(5, 9), lastRun: Local(5, 8), changed));
        Assert.False(ScheduleService.IsDue(daily, Local(2, 9), lastRun: null, changedAt: Local(2, 8)));

        // with the store: "Bei der Anmeldung" only at the log-in, a run of the profile ends what is due
        AppClock.Pin(Local(2, 9));
        var login = ProfileService.Create(new ProfileInput { Name = "Anmeldung", Schedule = new Schedule { Kind = ScheduleKind.AtLogin } });
        AppClock.Pin(Local(1, 6));
        var morning = ProfileService.Create(new ProfileInput { Name = "Morgens", Schedule = daily, SelectedCleanerIds = ["win.system.crashdumps"] });
        AppClock.Pin(Local(2, 9));
        Assert.Equal(["Morgens"], ScheduleService.DueRuns(Local(2, 9)).Select(due => due.Profile.Name));
        Assert.True(ScheduleService.DueRuns(Local(2, 9)).Single().Missed);
        Assert.Equal(["Anmeldung", "Morgens"], ScheduleService.DueRuns(Local(2, 9), atLogin: true).Select(due => due.Profile.Name).Order());
        await CleanService.RunProfileAsync(morning, RunTrigger.Schedule, quiet: true);
        Assert.Empty(ScheduleService.DueRuns(Local(2, 9, 5)));
        Assert.Single(ScheduleService.DueRuns(Local(3, 7, 1)));
        Assert.NotNull(login);

        // the smart cleaning: at most daily
        Assert.True(ScheduleService.IsSmartCheckDue(Local(2, 9)));
        Assert.NotNull(ScheduleService.SmartCheck(Local(2, 9)));
        Assert.Null(ScheduleService.SmartCheck(Local(2, 20)));
        Assert.True(ScheduleService.IsSmartCheckDue(Local(3, 9, 1)));
    }

    [Fact]
    public void The_command_line_cleans_a_profile_of_the_demo_and_prints_the_health_check()
    {
        Machine.UseDemo(OsPlatform.Windows);
        SampleData.Create();
        var output = new StringWriter();
        Assert.Equal(0, CleanCommand.Run([CleanCommand.CleanArgument, "standard"], output));
        var text = output.ToString();
        Assert.Contains("Profil „Standard“", text, StringComparison.Ordinal);
        Assert.Contains("bereinigt", text, StringComparison.Ordinal);
        Assert.Contains("in der Sicherung", text, StringComparison.Ordinal);
        var run = HistoryService.Runs(new RunQuery()).Runs.Single(candidate => candidate.Trigger == RunTrigger.CommandLine);
        Assert.Equal("Standard", run.ProfileName);

        var unknown = new StringWriter();
        Assert.Equal(2, CleanCommand.Run([CleanCommand.CleanArgument, "Gibt es nicht"], unknown));
        Assert.Contains("„Gründlich“", unknown.ToString(), StringComparison.Ordinal);

        var health = new StringWriter();
        Assert.Equal(0, CleanCommand.Run([CleanCommand.HealthCheckArgument], health));
        Assert.Contains("Datenschutz", health.ToString(), StringComparison.Ordinal);
        Assert.Contains("Sicherheit: Nicht geprüft", health.ToString(), StringComparison.Ordinal);
        Assert.Contains("Geschwindigkeit: ", health.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Geschwindigkeit: Nicht geprüft", health.ToString(), StringComparison.Ordinal);
        Assert.True(CleanCommand.IsRequested(["--clean"]));
        Assert.False(CleanCommand.IsRequested(["--tray"]));
    }

    [Fact]
    public void An_unexpected_error_of_the_command_line_goes_to_stderr_and_its_log_never_into_the_windows_problem_report()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var demo = Machine.Current;

        // --health-check: the analysis breaks – exit code 1, the message on stderr, the whole error in the log of the command line
        Machine.Use(demo with { Files = new BrokenFiles(demo.Files, nameof(IFileSystem.Enumerate)) });
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(CleanCommand.ErrorExitCode, CleanCommand.Run([CleanCommand.HealthCheckArgument], output, error));
        Assert.Contains("Unerwarteter Fehler", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Platte kaputt", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Platte kaputt", output.ToString(), StringComparison.Ordinal);
        var log = Assert.Single(Directory.GetFiles(AppPaths.LogDirectory, ProblemReports.CommandLineLogPrefix + "*.log"));
        Assert.Contains(log, error.ToString(), StringComparison.Ordinal);
        var logged = File.ReadAllText(log);
        Assert.Contains("--health-check", logged, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: Platte kaputt", logged, StringComparison.Ordinal);
        Assert.Contains("   at ", logged, StringComparison.Ordinal); // with its stack
        Assert.Empty(Directory.GetFiles(AppPaths.LogDirectory, "crash-*.txt"));
        Assert.Empty(ProblemReports.TakeUnseen());

        // --clean: the run that was cleaning ends "mit Fehlern" with the error in its protocol, the command line ends with 1
        Machine.Use(demo with { Files = new BrokenFiles(demo.Files, nameof(IFileSystem.MoveFile)) });
        var cleanError = new StringWriter();
        Assert.Equal(CleanCommand.ErrorExitCode, CleanCommand.Run([CleanCommand.CleanArgument], new StringWriter(), cleanError));
        Assert.Contains("Platte kaputt", cleanError.ToString(), StringComparison.Ordinal);
        var run = HistoryService.Runs(new RunQuery()).Runs.Single(candidate => candidate.Trigger == RunTrigger.CommandLine);
        Assert.Equal(RunOutcome.CompletedWithErrors, run.Outcome);
        Assert.Contains("Fehler: Platte kaputt", HistoryService.Protocol(run.Id), StringComparison.Ordinal);
        Assert.Contains("--clean", File.ReadAllText(log), StringComparison.Ordinal);
        Assert.Empty(ProblemReports.TakeUnseen());

        // an error on another thread (the handler of InstallCrashHandling) is told the same way
        var otherThread = new StringWriter();
        Assert.Equal(CleanCommand.ErrorExitCode, CleanCommand.ReportCrash(new InvalidOperationException("Faden gerissen"), [CleanCommand.CleanArgument], otherThread));
        Assert.Contains("Faden gerissen", otherThread.ToString(), StringComparison.Ordinal);
        Assert.Contains("Faden gerissen", File.ReadAllText(log), StringComparison.Ordinal);
        Assert.Empty(ProblemReports.TakeUnseen());
    }

    [Fact]
    public async Task A_real_second_ThixCleaner_process_on_the_demo_computer_waits_for_the_lock_and_ends_with_the_exit_code_busy()
    {
        // the program of this build as its own process ("dotnet ThixCleaner.dll"), on the DEMO computer with a data folder of this test – never on
        // this computer: the health check (it only reads) must name the demo computer first, else nothing else is started
        var program = Path.Combine(AppContext.BaseDirectory, "ThixCleaner.dll");
        if (!File.Exists(program) || !File.Exists(Path.ChangeExtension(program, ".runtimeconfig.json")))
        {
            return;
        }

        var folder = Path.Combine(_data.Folder, "second-process");
        Directory.CreateDirectory(folder);
        // the other process speaks the language of its settings (else the system's – English on a CI runner): German, as this test reads
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{ "Language": "de" }""");
        var demo = OperatingSystem.IsMacOS() ? DemoMachine.MacComputerName : DemoMachine.WindowsComputerName;
        var health = await RunThixCleanerAsync(program, folder, CleanCommand.HealthCheckArgument);
        Assert.True(health.ExitCode == 0, health.Output);
        Assert.Contains($"Zustandsprüfung von {demo}", health.Output, StringComparison.Ordinal);

        // this process holds the lock of that data folder (a run in the window): the other one cleans nothing and says why
        using (new WorkLock(folder).TryTake("Reinigung") ?? throw new InvalidOperationException("The lock of the test's own folder is taken."))
        {
            var clean = await RunThixCleanerAsync(program, folder, CleanCommand.CleanArgument);
            Assert.True(clean.ExitCode == CleanCommand.BusyExitCode, clean.Output);
            Assert.Contains($"ThixCleaner reinigt {demo}", clean.Output, StringComparison.Ordinal);
            Assert.Contains(RunBusyException.Text, clean.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("bereinigt", clean.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_failure_before_a_run_has_its_session_leaves_no_run_in_progress_and_no_lock_behind()
    {
        // a database that fails as a clean begins (a table gone – what a locked or damaged database answers): after the analysis, before any file
        Machine.UseDemo(OsPlatform.Windows);
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        var files = Machine.Files.Enumerate(temp).Where(entry => entry.IsFile).Select(entry => entry.Path).ToList();
        var scan = ScanOf("win.system.temp");
        Assert.True(scan.TotalBytes > 0);
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs); // the database is there with every table
        void Drop(EntityKind kind)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = AppPaths.DatabaseFile, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP TABLE {EntityKinds.Table(kind)}";
            command.ExecuteNonQuery();
        }

        void NothingInProgress()
        {
            Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);
            Assert.False(BackupService.HasActiveRuns); // an update would wait for it forever
            Assert.False(WorkLock.Current.IsHeld); // every run, revert and pruning of every process would be refused until a restart
            Assert.False(BackupService.IsAnyRunActive()); // the schedule would wait for ever, "--clean" would end "busy"
            Assert.All(files, file => Assert.True(Machine.Files.FileExists(file), file));
        }

        // the kept cookies of the clean
        Drop(EntityKind.CookieKeep);
        await Assert.ThrowsAsync<SqliteException>(() => CleanService.CleanAsync(scan));
        NothingInProgress();

        // the exclusions every run reads as it begins
        Drop(EntityKind.Exclusion);
        Assert.Throws<SqliteException>(() => BackupService.BeginRun(new RunStart(RunKind.Clean)));
        NothingInProgress();
    }

    /// <summary>
    /// "dotnet ThixCleaner.dll &lt;argument&gt;" as a process of its own: THIXCLEANER_DEMO (the demo computer of this system) and THIXCLEANER_DATA_DIR
    /// (<paramref name="folder"/>); its exit code and what it wrote. Killed after a minute.
    /// </summary>
    private static async Task<(int ExitCode, string Output)> RunThixCleanerAsync(string program, string folder, string argument)
    {
        var host = Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? path
            : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet
            : "dotnet";
        var start = new System.Diagnostics.ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        start.ArgumentList.Add(program);
        start.ArgumentList.Add(argument);
        start.Environment[Machine.DemoVariable] = OperatingSystem.IsMacOS() ? "mac" : "windows";
        start.Environment[AppPaths.DataDirectoryVariable] = folder;
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await output + await error);
    }

    /// <summary>
    /// The files of a machine, one member of which fails with an error nobody expects (InvalidOperationException) – or, with <paramref name="instead"/>,
    /// does that first and then works (something another process does in the middle of an analysis).
    /// </summary>
    internal sealed class BrokenFiles(IFileSystem inner, string brokenMember, Action? instead = null) : IFileSystem
    {
        public FileEntry? Info(string path) => inner.Info(path);

        public bool FileExists(string path) => inner.FileExists(path);

        public bool FolderExists(string path) => inner.FolderExists(path);

        public IEnumerable<FileEntry> List(string folder) => Check(nameof(List)) ?? inner.List(folder);

        public IEnumerable<FileEntry> Enumerate(string folder, bool recursive = true, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default) =>
            Check(nameof(Enumerate)) ?? inner.Enumerate(folder, recursive, onError, cancellationToken);

        public long SizeOf(string path, CancellationToken cancellationToken = default) => inner.SizeOf(path, cancellationToken);

        public void CreateFolder(string path) => inner.CreateFolder(path);

        public void MoveFile(string source, string target)
        {
            Check(nameof(MoveFile));
            inner.MoveFile(source, target);
        }

        public void CopyFile(string source, string target, bool overwrite = false) => inner.CopyFile(source, target, overwrite);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public bool DeleteEmptyFolder(string path) => inner.DeleteEmptyFolder(path);

        public void DeleteFolder(string path) => inner.DeleteFolder(path);

        public Stream OpenRead(string path) => inner.OpenRead(path);

        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);

        public string ReadAllText(string path) => inner.ReadAllText(path);

        public void WriteAllBytes(string path, byte[] bytes) => inner.WriteAllBytes(path, bytes);

        public void WriteAllText(string path, string text) => inner.WriteAllText(path, text);

        public void AppendAllText(string path, string text) => inner.AppendAllText(path, text);

        public IReadOnlyList<DriveSpace> Drives() => inner.Drives();

        public string? FinalPath(string path) => inner.FinalPath(path);

        private IEnumerable<FileEntry>? Check(string member)
        {
            if (member != brokenMember)
            {
                return null;
            }

            if (instead is null)
            {
                throw new InvalidOperationException("Platte kaputt");
            }

            instead();
            return null;
        }
    }

    [Fact]
    public async Task The_backups_can_be_released_at_once()
    {
        Machine.UseDemo(OsPlatform.Windows);
        await CleanService.CleanAsync(ScanOf("win.system.crashdumps"));
        Assert.True(BackupService.TotalBytes() > 0);
        Assert.True(CleanService.ReleaseBackups() > 0);
        Assert.Equal(0, BackupService.TotalBytes());
        Assert.Null(HistoryService.LastRevertibleRun());
    }

    [Fact]
    public void The_original_path_of_a_recycle_bin_entry_is_read_in_both_formats()
    {
        Assert.Equal(@"C:\Users\Anna\a.txt", ScanService.OriginalPathOf(DemoMachine.RecycleBinInfo(@"C:\Users\Anna\a.txt", 10, DateTimeOffset.UtcNow)));
        var version1 = new byte[24 + 520];
        BitConverter.GetBytes(1L).CopyTo(version1, 0);
        System.Text.Encoding.Unicode.GetBytes(@"D:\Alt\b.doc").CopyTo(version1, 24);
        Assert.Equal(@"D:\Alt\b.doc", ScanService.OriginalPathOf(version1));
        Assert.Equal("", ScanService.OriginalPathOf([1, 2, 3]));
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------

    /// <summary>Real files: this system's layout below the sandbox (never this computer's own folders).</summary>
    private OsPlatform UseSandbox()
    {
        var platform = OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OsPlatform.Windows;
        Machine.Use(new MachineContext
        {
            Platform = platform,
            Files = new PhysicalFileSystem(),
            Registry = new MemoryRegistry(),
            Processes = new MemoryProcessList(),
            Commands = new ScriptedCommandRunner(),
            Paths = KnownPaths.ForSandbox(_data.Sandbox, platform),
        });
        return platform;
    }

    private static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static void Execute(string database, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> Hosts(string database, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }

        return values;
    }

    private static string Ui(long bytes) => GermanText.Size(bytes);

    /// <summary>Progress that reports on the calling thread (Progress&lt;T&gt; posts to the synchronization context).</summary>
    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

/// <summary>
/// The UI of "Reinigung" and "Übersicht" on the demo computers: two cleaner trees on one page, the clean page from the analysis over the
/// confirmation to the result and its revert (both systems, light and dark), the overview's check and "Alles bereinigen", the notification with
/// "Rückgängig". THIXCLEANER_SCREENSHOTS keeps the pictures (the macOS demo can only be looked at this way on Windows).
/// </summary>
public sealed class CleanUiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXCLEANER_SCREENSHOTS");

    [AvaloniaFact]
    public void Two_cleaner_trees_on_one_page_choose_independently_and_a_group_chooses_all_or_none()
    {
        using var data = new TestData();
        var first = new CleanerTree(OsPlatform.Windows);
        var second = new CleanerTree(OsPlatform.MacOS);
        Grid.SetColumn(second, 1);
        var window = new Window { Width = 900, Height = 900, Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { first, second } } };
        window.Show();
        var changes = 0;
        first.SelectionChanged += (_, _) => changes++;

        first.SelectedIds = ["win.system.temp", "mac.system.trash"];
        Assert.Equal(["win.system.temp"], first.SelectedIds);
        Assert.Empty(second.SelectedIds);
        Assert.Equal(0, changes);
        Assert.Contains("mac.system.trash", second.AllIds);
        Assert.DoesNotContain("win.system.temp", second.AllIds);

        first.CheckBoxOf("win.system.recyclebin")!.IsChecked = true;
        Assert.True(first.IsSelected("win.system.recyclebin"));
        Assert.Equal(1, changes);
        Assert.Null(first.GroupBoxOf("Windows")!.IsChecked); // some of the group

        var edge = CleanerCatalog.For(OsPlatform.Windows).Where(cleaner => cleaner.Group == "Microsoft Edge").Select(cleaner => cleaner.Id).ToList();
        Click(first.GroupBoxOf("Microsoft Edge")!);
        Assert.All(edge, id => Assert.True(first.IsSelected(id)));
        Assert.True(first.GroupBoxOf("Microsoft Edge")!.IsChecked);
        Click(first.GroupBoxOf("Microsoft Edge")!);
        Assert.All(edge, id => Assert.False(first.IsSelected(id)));
        Assert.False(second.IsSelected("browser.edge.cache"));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(OsPlatform.Windows)]
    [InlineData(OsPlatform.MacOS)]
    public void The_clean_page_analyses_confirms_cleans_and_reverts_on_the_demo(OsPlatform platform)
    {
        using var data = new TestData();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Machine.UseDemo(platform);
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            window.Show(Section.Clean);
            Settle(window);
            var page = window.CleanPage;
            Assert.True(page.AnalyseButton.IsVisible);
            Assert.NotEmpty(page.Tree.SelectedIds);
            page.Choose([.. page.Tree.SelectedIds, "browser.chrome.cookies", "browser.firefox.history", platform == OsPlatform.Windows ? "win.system.dns" : "mac.system.dns"]);

            _ = page.AnalyseAsync();
            WaitUntil(window, () => page.Scan is not null);
            Assert.NotEmpty(page.Table.Items);
            Assert.True(page.CleanButton.IsEnabled);
            var groups = page.Table.Items.OfType<TableGroup>().Count();
            page.Toolbar.Search.Text = "Firefox";
            Settle(window);
            // the search finds the cleaners and the places (the user caches of macOS hold Firefox's cache too)
            Assert.Contains(page.Table.Items.OfType<TableGroup>(), group => group.Title.Contains("Firefox", StringComparison.Ordinal));
            Assert.True(page.Table.Items.OfType<TableGroup>().Count() < groups);
            page.Toolbar.Search.Text = "";
            Settle(window);
            Save(window, $"clean-{platform}-{theme}");

            _ = page.CleanAsync();
            Settle(window);
            var sheet = CleanConfirmSheet.Current(page.Host)!;
            Assert.True(sheet.Preview.Bytes > 0);
            Assert.NotEmpty(sheet.Preview.Final); // the DNS cache
            Save(window, $"clean-confirm-{platform}-{theme}");
            Press(sheet.ConfirmButton!);
            WaitUntil(window, () => page.Result is not null);
            Assert.EndsWith("bereinigt", page.Result!.Headline.Text, StringComparison.Ordinal);
            Assert.True(page.UndoButton.IsEnabled);
            Save(window, $"clean-done-{platform}-{theme}");

            Press(page.UndoButton);
            WaitUntil(window, () => page.Message.IsVisible);
            Assert.StartsWith("Wiederhergestellt", page.Message.Text, StringComparison.Ordinal);
            Assert.False(page.UndoButton.IsEnabled);
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }

    [AvaloniaTheory]
    [InlineData(OsPlatform.Windows)]
    [InlineData(OsPlatform.MacOS)]
    public void The_overview_checks_shows_the_four_tiles_and_cleans_the_safe_part(OsPlatform platform)
    {
        using var data = new TestData();
        Machine.UseDemo(platform);
        var window = Open();
        var page = window.OverviewPage;
        Assert.True(page.CheckButton.IsVisible);
        Assert.False(page.CleanAllButton.IsVisible);
        Assert.False(page.ReleaseButton.IsEnabled);

        page.StartCheck();
        WaitUntil(window, () => page.Report is not null);
        Assert.Contains("lassen sich sicher bereinigen", page.HeroTitle, StringComparison.Ordinal);
        Assert.True(page.CleanAllButton.IsVisible);
        Assert.Equal(4, page.Tiles.Count);
        Assert.Contains("Ansehen empfohlen", AutomationProperties.GetName(page.Tiles[2]), StringComparison.Ordinal);
        Assert.Contains("Nicht geprüft", AutomationProperties.GetName(page.Tiles[3]), StringComparison.Ordinal);
        Save(window, $"overview-{platform}");

        _ = page.CleanAllAsync();
        Settle(window);
        var sheet = CleanConfirmSheet.Current(page.Host)!;
        Assert.Empty(sheet.Preview.Final);
        Press(sheet.ConfirmButton!);
        WaitUntil(window, () => page.HeroTitle.EndsWith("bereinigt", StringComparison.Ordinal));
        Assert.Equal(RunTrigger.HealthCheck, HistoryService.LastRun()!.Trigger);
        Assert.True(page.ReleaseButton.IsEnabled);
        Save(window, $"overview-cleaned-{platform}");

        // the notification of a run: "Rückgängig" puts it back
        var run = HistoryService.LastRun()!;
        var toast = Scheduler.NotifyCleaned(App.Instance, run);
        Settle(toast);
        Assert.Contains("bereinigt", toast.Title, StringComparison.Ordinal);
        var undo = toast.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Rückgängig"));
        Press(undo);
        Assert.Equal(BackupState.Restored, HistoryService.Get(run.Id)!.BackupState);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(BackupMode.None)]
    [InlineData(BackupMode.Important)]
    public void The_overview_promises_only_what_the_backup_mode_keeps_also_without_the_question(BackupMode mode)
    {
        using var data = new TestData();
        Machine.UseDemo(OsPlatform.Windows);
        SettingsService.Update(settings => settings with { BackupMode = mode, ConfirmBeforeCleaning = false });
        var window = Open();
        var page = window.OverviewPage;
        page.StartCheck();
        WaitUntil(window, () => page.Report is not null);

        // with the question switched off the hero is the only text before the clean: it follows the plan
        Assert.DoesNotContain("Tage in die Sicherung", page.HeroText, StringComparison.Ordinal);
        Assert.DoesNotContain("alles kommt", page.HeroText, StringComparison.Ordinal);
        if (mode == BackupMode.None)
        {
            Assert.Contains("endgültig, nichts kommt in die Sicherung", page.HeroText, StringComparison.Ordinal);
            Assert.True(page.HeroSaysFinal);
        }
        else
        {
            Assert.True(page.HeroText.Contains("direkt entfernt", StringComparison.Ordinal) || page.HeroText.Contains("endgültig", StringComparison.Ordinal), page.HeroText);
        }

        // "Alles bereinigen" at once: the result and the notification never say "Alles liegt" for a run that is not all in the backup
        _ = page.CleanAllAsync();
        WaitUntil(window, () => page.HeroTitle.EndsWith("bereinigt", StringComparison.Ordinal));
        var run = HistoryService.LastRun()!;
        Assert.NotEqual(BackupState.Backed, run.BackupState);
        Assert.DoesNotContain("Alles liegt", page.HeroText, StringComparison.Ordinal);
        Assert.DoesNotContain("lles liegt", Texts.CleanedText(run), StringComparison.Ordinal);
        if (run.BackupState == BackupState.Partial)
        {
            Assert.Contains("Der Rest ging ohne Sicherung", Texts.CleanedText(run), StringComparison.Ordinal);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void The_confirmation_says_alles_only_when_nothing_is_final_and_a_final_line_is_no_green_restore()
    {
        using var data = new TestData();
        Machine.UseDemo(OsPlatform.Windows);
        var window = Open();
        var host = window.CleanPage.Host;

        // files and the DNS cache: the backup line says "Alles andere", the "Endgültig" line names the DNS cache; the tray asks the same
        var mixed = CleanService.Preview(ScanService.Scan(new ScanRequest { Cleaners = [CleanerCatalog.ById("win.system.temp")!, CleanerCatalog.ById("win.system.dns")!] }));
        Assert.StartsWith("Alles andere kommt zuerst in die Sicherung", Texts.BackupOf(mixed), StringComparison.Ordinal);
        Assert.Contains("Endgültig – lässt sich nicht zurückholen: Windows – DNS-Cache", Tray.TrayIcon.CleanNowQuestion("Standard", mixed), StringComparison.Ordinal);
        _ = CleanConfirmSheet.ShowAsync(host, () => mixed);
        Settle(window);
        var sheet = CleanConfirmSheet.Current(host)!;
        Assert.Equal("restore", sheet.BackupLine.Children.OfType<MatDesktop.MatIcon>().Single().Icon);
        sheet.Decide(CleanDecision.Cancel);

        // only what cannot be kept: no "Alles", an alert instead of the green restore mark
        var final = CleanService.Preview(ScanService.Scan(new ScanRequest { Cleaners = [CleanerCatalog.ById("win.system.dns")!, CleanerCatalog.ById("win.system.clipboard")!] }));
        Assert.Equal("Nichts davon lässt sich sichern – das ist endgültig.", Texts.BackupOf(final));
        _ = CleanConfirmSheet.ShowAsync(host, () => final);
        Settle(window);
        sheet = CleanConfirmSheet.Current(host)!;
        Assert.Equal("alert", sheet.BackupLine.Children.OfType<MatDesktop.MatIcon>().Single().Icon);
        sheet.Decide(CleanDecision.Cancel);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_scheduled_run_that_cannot_start_is_tried_once_per_due_moment_not_every_minute()
    {
        using var data = new TestData();
        DateTimeOffset Local(int day, int hour, int minute = 0) => new(new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Local));
        AppClock.Pin(Local(1, 6));
        ProfileService.Create(new ProfileInput
        {
            Name = "Morgens",
            Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(7, 0) },
            SelectedCleanerIds = ["win.system.crashdumps"],
            Quiet = true,
        });
        AppClock.Pin(Local(2, 9));
        // the backup folder cannot be made (a file stands in its way, as on a broken data folder): the run fails before its row exists
        var files = (MemoryFileSystem)Machine.Files;
        files.AddFile(Machine.BackupFolder, 1);
        using var scheduler = new Scheduler(App.Instance, atLogin: false);

        await scheduler.RunDueAsync();
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);
        Assert.False(BackupService.HasActiveRuns); // nothing stays "in progress" (an update would wait for it)

        // a minute later the profile is still due (no run row) – but this due moment was tried: no new analysis every minute
        files.DeleteFile(Machine.BackupFolder);
        AppClock.Pin(Local(2, 9, 1));
        await scheduler.RunDueAsync();
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);

        // the next due moment runs again
        AppClock.Pin(Local(3, 7, 1));
        await scheduler.RunDueAsync();
        Assert.Equal(RunTrigger.Schedule, Assert.Single(HistoryService.Runs(new RunQuery()).Runs).Trigger);
        AppClock.Pin(null);
    }

    [AvaloniaFact]
    public async Task A_scheduled_run_waits_while_another_run_is_in_progress_and_runs_at_the_next_tick()
    {
        using var data = new TestData();
        DateTimeOffset Local(int day, int hour, int minute = 0) => new(new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Local));
        AppClock.Pin(Local(1, 6));
        foreach (var (name, kind) in new[] { ("Morgens", ScheduleKind.Daily), ("Anmeldung", ScheduleKind.AtLogin) })
        {
            ProfileService.Create(new ProfileInput
            {
                Name = name,
                Schedule = new Schedule { Kind = kind, Time = new TimeOnly(7, 0) },
                SelectedCleanerIds = ["win.system.crashdumps"],
                Quiet = true,
            });
        }

        AppClock.Pin(Local(2, 9));
        using var scheduler = new Scheduler(App.Instance, atLogin: true);
        List<string> Scheduled() => [.. HistoryService.Runs(new RunQuery()).Runs.Where(run => run.Trigger == RunTrigger.Schedule).Select(run => run.ProfileName).Order()];

        // another run is in progress (the window, "--clean" of a task): nothing starts – and nothing is lost, "Bei der Anmeldung" waits too
        var other = BackupService.BeginRun(new RunStart(RunKind.Duplicates));
        await scheduler.RunDueAsync();
        Assert.Empty(Scheduled());
        Assert.True(scheduler.IsWaiting);
        Assert.True(scheduler.IsBusy); // an automatic update still waits for "Bei der Anmeldung"
        AppClock.Pin(Local(2, 9, 1));
        await scheduler.RunDueAsync();
        Assert.Empty(Scheduled());

        // the other run is done: both run at the next tick, each once
        other.Complete();
        AppClock.Pin(Local(2, 9, 2));
        await scheduler.RunDueAsync();
        Assert.Equal(["Anmeldung", "Morgens"], Scheduled());
        Assert.False(scheduler.IsWaiting);
        Assert.False(scheduler.IsBusy);
        AppClock.Pin(Local(2, 9, 3));
        await scheduler.RunDueAsync();
        Assert.Equal(2, Scheduled().Count);
        AppClock.Pin(null);
    }

    [AvaloniaFact]
    public async Task The_tray_waits_while_a_run_is_in_progress_and_says_so()
    {
        using var data = new TestData();
        using var tray = new Tray.TrayIcon(App.Instance);
        string StateOf() => tray.Menu.Build().Single(entry => entry.Role == MatDesktop.MatTrayRole.State).Text;
        bool IsEnabled(string text) => tray.Menu.Build().Single(entry => entry.Role == MatDesktop.MatTrayRole.Own && entry.Text == text).IsEnabled;
        Assert.Equal("Bereit", StateOf());
        Assert.True(IsEnabled("Jetzt reinigen"));

        var other = BackupService.BeginRun(new RunStart(RunKind.Clean, RunTrigger.CommandLine));
        tray.Update();
        Assert.Equal("Ein Lauf ist im Gange", StateOf());
        Assert.False(IsEnabled("Jetzt reinigen"));
        Assert.False(IsEnabled("Letzten Lauf rückgängig machen"));

        // chosen from a menu that was open before the run began: nothing is analysed, asked or cleaned
        tray.Confirm = _ => throw new InvalidOperationException("No question while another run is in progress.");
        await tray.CleanNowAsync();
        Assert.Single(HistoryService.Runs(new RunQuery()).Runs);

        other.Complete();
        tray.Update();
        Assert.Equal("Bereit", StateOf());
        Assert.True(IsEnabled("Jetzt reinigen"));
    }

    [AvaloniaFact]
    public async Task The_menu_the_tray_shows_follows_a_run_by_itself_and_never_stays_disabled_after_it()
    {
        using var data = new TestData();
        using var tray = new Tray.TrayIcon(App.Instance);
        tray.Confirm = _ => throw new InvalidOperationException("No question while another run is in progress.");
        // what the system shows: on Windows the menu of the last refresh – nobody calls Update here
        List<NativeMenuItem> Shown() => [.. tray.ShownMenu.Items.OfType<NativeMenuItem>()];
        string ShownState() => Shown()[1].Header ?? "";
        bool ShownEnabled(string text) => Shown().Single(item => item.Header == text).IsEnabled;
        Assert.Equal("Bereit", ShownState());
        Assert.False(ShownEnabled("Letzten Lauf rückgängig machen")); // nothing to revert yet

        // a run of this process begins (the window, the schedule): the menu says so without being opened
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        ((MemoryFileSystem)Machine.Files).AddFile(MachinePath.Combine(temp, "old.tmp"), 1024);
        var other = BackupService.BeginRun(new RunStart(RunKind.Clean));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Ein Lauf ist im Gange", ShownState());
        Assert.False(ShownEnabled("Jetzt reinigen"));

        // "Jetzt reinigen" chosen from a menu built before: refused; when the run ends, the menu is ready again – not stuck disabled
        await tray.CleanNowAsync();
        other.RemoveFile(MachinePath.Combine(temp, "old.tmp"), temp);
        other.Complete();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Bereit", ShownState());
        Assert.True(ShownEnabled("Jetzt reinigen"));
        Assert.True(ShownEnabled("Letzten Lauf rückgängig machen")); // the run just ended can go back

        // a disposed tray no longer listens
        tray.Dispose();
        BackupService.BeginRun(new RunStart(RunKind.Duplicates)).Complete();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task The_menu_the_tray_shows_is_ready_again_when_a_revert_or_a_release_of_backups_on_another_thread_ends()
    {
        using var data = new TestData();
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        var files = (MemoryFileSystem)Machine.Files;
        CleanRun CleanAt(DateTimeOffset at, string name)
        {
            AppClock.Pin(at);
            files.AddFile(MachinePath.Combine(temp, name), 1024);
            var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
            session.RemoveFile(MachinePath.Combine(temp, name), temp);
            return session.Complete();
        }

        // a clean of yesterday, and one of ten days ago whose backup expired (not released yet)
        var now = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        var recent = CleanAt(now.AddDays(-1), "recent.tmp");
        CleanAt(now.AddDays(-10), "old.tmp");
        AppClock.Pin(now);
        using var tray = new Tray.TrayIcon(App.Instance);
        List<NativeMenuItem> Shown() => [.. tray.ShownMenu.Items.OfType<NativeMenuItem>()];
        string ShownState() => Shown()[1].Header ?? "";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Bereit", ShownState());

        // the work on another thread is held at its first change of data – it still holds the lock of runs and reverts then, so the refresh of that
        // change rightly shows "Ein Lauf ist im Gange"; nobody opens the menu or waits for the tray's watch of 30 seconds
        var uiThread = Environment.CurrentManagedThreadId;
        var holdNext = 0;
        using var reached = new SemaphoreSlim(0);
        using var goOn = new SemaphoreSlim(0);
        void HoldFirstChange(object? sender, DataChange change)
        {
            if (Environment.CurrentManagedThreadId != uiThread && change.Kind == EntityKind.Run && Interlocked.Exchange(ref holdNext, 0) == 1)
            {
                reached.Release();
                goOn.Wait(TimeSpan.FromSeconds(30));
            }
        }

        async Task FollowsAsync<T>(Func<T> work)
        {
            Interlocked.Exchange(ref holdNext, 1);
            var running = Task.Run(work);
            Assert.True(await reached.WaitAsync(TimeSpan.FromSeconds(30)));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Ein Lauf ist im Gange", ShownState());
            goOn.Release();
            await running;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Bereit", ShownState());
            Assert.True(Shown().Single(item => item.Header == "Jetzt reinigen").IsEnabled);
        }

        DataEvents.Changed += HoldFirstChange;
        try
        {
            // a revert as Speicher, Duplikate and App-Reste do it (and the helper's part of every revert): on another thread
            await FollowsAsync(() => RevertService.RevertRun(recent.Id));
            Assert.True(files.FileExists(MachinePath.Combine(temp, "recent.tmp")));

            // the release of expired backups every hour (and the housekeeping at the start)
            await FollowsAsync(BackupService.PruneWhenIdle);
            Assert.Equal(1, HistoryService.Runs(new RunQuery()).Runs.Count(run => run.BackupState == BackupState.Expired));
        }
        finally
        {
            DataEvents.Changed -= HoldFirstChange;
            goOn.Release();
            AppClock.Pin(null);
        }
    }

    [AvaloniaFact]
    public async Task A_run_of_another_ThixCleaner_process_holds_the_schedule_the_tray_and_the_pruning()
    {
        using var data = new TestData();
        // real files below the test's folder, seen as this computer's: only there a run's running.lock tells another process that it is alive.
        // Nothing here cleans – the registry, the processes and the programs stay in memory.
        var platform = OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OsPlatform.Windows;
        Machine.Use(new MachineContext
        {
            Platform = platform,
            Files = new PhysicalFileSystem(),
            Registry = new MemoryRegistry(),
            Processes = new MemoryProcessList(),
            Commands = new ScriptedCommandRunner(),
            Paths = KnownPaths.ForSandbox(data.Sandbox, platform),
            IsThisComputer = true,
        });
        DateTimeOffset Local(int day, int hour) => new(new DateTime(2026, 12, day, hour, 0, 0, DateTimeKind.Local));
        AppClock.Pin(Local(1, 6));
        ProfileService.Create(new ProfileInput
        {
            Name = "Morgens",
            Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(7, 0) },
            SelectedCleanerIds = ["win.system.crashdumps"],
            Quiet = true,
        });
        AppClock.Pin(Local(2, 9));

        // "--clean" of a task cleans in another process: its row says "Läuft", its lock is held there
        var other = new CleanRun
        {
            Kind = RunKind.Clean,
            Trigger = RunTrigger.CommandLine,
            StartedAt = AppClock.Stamp(),
            DeviceName = Machine.ComputerName,
            Outcome = RunOutcome.Running,
            BackupFolder = "20261202-090000-0a1b2c3d",
        };
        var folder = BackupService.FolderOf(other)!;
        Directory.CreateDirectory(folder);
        CleanerStore.Save(other, SyncState.LocalOnly);

        // the tray was there before: what it shows (on Windows the menu of its last refresh) follows the other process by its watch
        using var tray = new Tray.TrayIcon(App.Instance);
        List<NativeMenuItem> Shown() => [.. tray.ShownMenu.Items.OfType<NativeMenuItem>()];
        Assert.Equal("Bereit", Shown()[1].Header);
        using (new FileStream(Path.Combine(folder, RunLock.FileName), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(BackupService.IsAnyRunActive());
            Assert.Null(BackupService.PruneWhenIdle());

            using var scheduler = new Scheduler(App.Instance, atLogin: false);
            await scheduler.RunDueAsync();
            Assert.True(scheduler.IsWaiting);
            Assert.Equal(other.Id, Assert.Single(HistoryService.Runs(new RunQuery()).Runs).Id);

            await tray.WatchAsync();
            Assert.Equal("Ein Lauf ist im Gange", Shown()[1].Header);
            Assert.All(Shown().Where(entry => entry.Header is "Jetzt reinigen" or "Letzten Lauf rückgängig machen"), entry => Assert.False(entry.IsEnabled));
        }

        // its process let go of the lock: the backups may be tidied up again, and the tray is ready
        Assert.False(BackupService.IsAnyRunActive());
        Assert.NotNull(BackupService.PruneWhenIdle());
        await tray.WatchAsync();
        Assert.Equal("Bereit", Shown()[1].Header);
        Assert.True(Shown().Single(entry => entry.Header == "Jetzt reinigen").IsEnabled);
        AppClock.Pin(null);
    }

    [AvaloniaFact]
    public async Task The_schedule_releases_expired_backups_every_hour_but_never_while_a_run_or_a_revert_is_in_progress()
    {
        using var data = new TestData();
        var start = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        AppClock.Pin(start.AddDays(-8));
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        ((MemoryFileSystem)Machine.Files).AddFile(MachinePath.Combine(temp, "old.tmp"), 1024);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        session.RemoveFile(MachinePath.Combine(temp, "old.tmp"), temp);
        var old = session.Complete();
        BackupState StateOf() => HistoryService.Get(old.Id)!.BackupState;
        Assert.Equal(BackupState.Backed, StateOf()); // its 7 days ended yesterday

        // the start of the app released what was due: the schedule looks again an hour later
        AppClock.Pin(start);
        using var scheduler = new Scheduler(App.Instance, atLogin: false);
        await scheduler.PruneAsync();
        Assert.Equal(BackupState.Backed, StateOf());

        // an hour later – but a run is in progress: nothing is released under it
        AppClock.Pin(start + Scheduler.PruneInterval);
        BackupService.BeginRun(new RunStart(RunKind.Duplicates));
        await scheduler.PruneAsync();
        Assert.Equal(BackupState.Backed, StateOf());
        BackupService.ForgetActiveRunsForTests(); // its process ended

        // a revert is in progress: the same
        using (BackupService.BeginRevert(Guid.NewGuid()))
        {
            await scheduler.PruneAsync();
            Assert.Equal(BackupState.Backed, StateOf());
        }

        await scheduler.PruneAsync();
        Assert.Equal(BackupState.Expired, StateOf());
        AppClock.Pin(null);
    }

    [AvaloniaFact]
    public async Task A_run_another_process_began_during_the_analysis_wins_the_lock_and_the_schedule_the_command_line_the_tray_and_the_window_wait()
    {
        using var data = new TestData();
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows)); // a cleaner and a folder of Windows, also on a Mac
        DateTimeOffset Local(int day, int hour, int minute = 0) => new(new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Local));
        AppClock.Pin(Local(1, 6));
        ProfileService.Create(new ProfileInput
        {
            Name = "Morgens",
            Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = new TimeOnly(7, 0) },
            SelectedCleanerIds = ["win.system.crashdumps"],
            Quiet = true,
        });
        var files = (MemoryFileSystem)Machine.Files;
        var dump = MachinePath.Combine(Machine.Paths[KnownFolder.LocalAppData]!, "CrashDumps", "app.dmp");
        files.AddFile(dump, 4096);
        AppClock.Pin(Local(2, 9));

        // another ThixCleaner process with this data folder ("--clean" of a task, a second lock holder): it begins its run while this process
        // analyses – after every look this process took
        var other = new WorkLock(AppPaths.DataDirectory);
        IDisposable? held = null;
        var beginsDuringAnalysis = true;
        var memory = Machine.Current;
        Machine.Use(memory with
        {
            Files = new CleanTests.BrokenFiles(memory.Files, nameof(IFileSystem.Enumerate), () =>
            {
                if (beginsDuringAnalysis)
                {
                    held ??= other.TryTake("Reinigung");
                }
            }),
        });
        void LetGo()
        {
            held?.Dispose();
            held = null;
        }

        // the schedule: no run, no word to the person – the profile stays due and waits for the next tick
        using var scheduler = new Scheduler(App.Instance, atLogin: false);
        await scheduler.RunDueAsync();
        Assert.NotNull(held);
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);
        Assert.True(scheduler.IsWaiting);
        Assert.True(files.FileExists(dump));

        // "--clean": the exit code "busy" – the other run seen before the analysis, and one that began during it
        var before = new StringWriter();
        Assert.Equal(CleanCommand.BusyExitCode, CleanCommand.Run([CleanCommand.CleanArgument, "Morgens"], before));
        Assert.Contains(RunBusyException.Text, before.ToString(), StringComparison.Ordinal);
        LetGo();
        var during = new StringWriter();
        Assert.Equal(CleanCommand.BusyExitCode, CleanCommand.Run([CleanCommand.CleanArgument, "Morgens"], during));
        Assert.NotNull(held);
        Assert.Contains(RunBusyException.Text, during.ToString(), StringComparison.Ordinal);
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);

        // the tray's "Jetzt reinigen": a note with the same words
        using (var tray = new Tray.TrayIcon(App.Instance))
        {
            tray.Confirm = _ => Task.FromResult(true);
            await tray.CleanNowAsync();
            Assert.Equal(("Nicht bereinigt", RunBusyException.Text), tray.LastNotification);
        }

        // the window: a note (no error), and the page stays on its analysis to try again
        LetGo();
        SettingsService.Update(settings => settings with { ConfirmBeforeCleaning = false });
        var window = Open();
        window.Show(Section.Clean);
        var page = window.CleanPage;
        page.Choose(["win.system.crashdumps"]);
        _ = page.AnalyseAsync();
        WaitUntil(window, () => page.Scan is not null);
        Assert.NotNull(held);
        await page.CleanAsync();
        Settle(window);
        Assert.Equal(RunBusyException.Text, page.Message.Text);
        Assert.Equal(InfoSeverity.Warning, page.Message.Severity);
        Assert.True(page.CleanButton.IsEnabled);
        Assert.Empty(HistoryService.Runs(new RunQuery()).Runs);
        window.Close();

        // the other process is done: the next tick runs the profile (a refusal by the lock is no failure that waits for the next due moment)
        beginsDuringAnalysis = false;
        LetGo();
        AppClock.Pin(Local(2, 9, 1));
        await scheduler.RunDueAsync();
        Assert.Equal("Morgens", Assert.Single(HistoryService.Runs(new RunQuery()).Runs).ProfileName);
        Assert.False(scheduler.IsWaiting);
        Assert.False(files.FileExists(dump));
        AppClock.Pin(null);
    }

    [AvaloniaFact]
    public void The_confirmation_names_a_full_drive_of_the_backup_and_offers_the_choices_of_the_limit()
    {
        using var data = new TestData();
        const long GB = 1L << 30;
        Machine.UseDemo(OsPlatform.Windows);
        // 1,2 GB free on C: – 1 GB stays free, so 200 MB may go into the backup; the recycle bin is bigger and does not come back by itself
        ((MemoryFileSystem)Machine.Files).AddDrive(new DriveSpace(@"C:\", "Windows", 476 * GB, GB + GB / 5));
        var window = Open();
        var host = window.CleanPage.Host;
        var recycleBin = new ScanRequest { Cleaners = [CleanerCatalog.ById("win.system.recyclebin")!] };
        var preview = CleanService.Preview(ScanService.Scan(recycleBin));
        Assert.True(preview.Plan.IsShortOfSpace);
        Assert.True(preview.Plan.NeedsDecision);
        Assert.Contains("auf „Windows (C:)“ sind nur noch 1,20 GB frei", Texts.DoesNotFit(preview.Plan), StringComparison.Ordinal);
        _ = CleanConfirmSheet.ShowAsync(host, () => preview);
        Settle(window);
        var sheet = CleanConfirmSheet.Current(host)!;
        var texts = sheet.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.Contains(texts, text => text.Contains("„Windows (C:)“", StringComparison.Ordinal) && text.EndsWith("Ohne Sicherung fortfahren oder die Auswahl verkleinern?", StringComparison.Ordinal));
        Assert.Equal("Ohne Sicherung fortfahren", ((IconLabel)sheet.ConfirmButton!.Content!).Text);
        Save(window, "clean-confirm-drive-full");
        sheet.Decide(CleanDecision.Cancel);

        // the tray asks the same
        Assert.Contains("„Windows (C:)“", Tray.TrayIcon.CleanNowQuestion("Standard", preview), StringComparison.Ordinal);

        // under RequireBackup there is no way without the backup – only "Abbrechen"
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        var strict = CleanService.Preview(ScanService.Scan(recycleBin));
        _ = CleanConfirmSheet.ShowAsync(host, () => strict);
        Settle(window);
        sheet = CleanConfirmSheet.Current(host)!;
        Assert.Null(sheet.ConfirmButton);
        sheet.Decide(CleanDecision.Cancel);
        window.Close();
    }

    private static void Click(CheckBox box) => box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static MainWindow Open()
    {
        SettingsService.Remember(settings => settings with { WindowWidth = 1360, WindowHeight = 860 });
        var window = new MainWindow { Width = 1360, Height = 860 };
        window.ShowFromTray();
        Settle(window);
        return window;
    }

    /// <summary>Runs the dispatcher until the condition holds (the analysis and the clean run in the background), at most 30 seconds.</summary>
    private static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }

        Settle(window);
        Assert.True(condition(), "The page did not get there in time.");
    }

    private static void Settle(Window window)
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

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is not null)
        {
            Directory.CreateDirectory(ShotFolder);
            frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
        }
    }
}
