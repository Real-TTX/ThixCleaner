using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// The cleaner catalog of docs/DESIGN.md: unique ids, the cleaners and paths of each system (every browser of the Chromium family with every profile
/// folder, Firefox, Safari, the applications, the developer caches, the Thix apps), every root inside the area it belongs to and never in a
/// protected tree, and nothing a cleaner may never take (passwords, autofill, bookmarks). On the demo computers of both systems.
/// </summary>
public sealed class CatalogTests : IDisposable
{
    /// <summary>Files no cleaner of files ever takes: passwords, autofill, payment data, bookmarks, the history database of Firefox.</summary>
    private static readonly string[] Untouchable =
    [
        "Login Data", "Web Data", "Bookmarks", "logins.json", "key4.db", "formhistory.sqlite", "places.sqlite", "cookies.sqlite", "Cookies", "History",
        "History.db", "Bookmarks.plist", "dock.db", "flash.db", "scribe.db", "settings.json",
    ];

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Every_id_is_unique_described_and_the_same_on_both_systems_when_the_cleaner_exists_on_both()
    {
        var all = CleanerCatalog.All;
        Assert.Equal(all.Count, all.Select(cleaner => cleaner.Id).Distinct().Count());
        Assert.All(all, cleaner =>
        {
            Assert.Matches("^[a-z0-9]+(\\.[a-z0-9]+)+$", cleaner.Id);
            Assert.False(string.IsNullOrWhiteSpace(cleaner.Description), cleaner.Id);
            Assert.False(string.IsNullOrWhiteSpace(cleaner.Name), cleaner.Id);
            Assert.True(cleaner.Rules.Count > 0 || cleaner.Action is CleanerAction.FlushDns or CleanerAction.ClearClipboard, $"{cleaner.Id} has no rule");
            if (cleaner.Platform is null)
            {
                Assert.NotEmpty(cleaner.For(OsPlatform.Windows).Rules);
                Assert.NotEmpty(cleaner.For(OsPlatform.MacOS).Rules);
            }
        });

        // the browsers of the Chromium family, Firefox and Safari: cache, cookies, history, session
        foreach (var browser in new[] { "edge", "chrome", "brave", "vivaldi", "opera", "operagx", "firefox" })
        {
            foreach (var kind in new[] { "cache", "cookies", "history", "session" })
            {
                var cleaner = CleanerCatalog.Find($"browser.{browser}.{kind}");
                Assert.NotNull(cleaner);
                Assert.Null(cleaner.Platform);
                Assert.Equal(kind is "cache" ? Risk.Safe : Risk.Caution, cleaner.Risk);
                Assert.Equal(kind is "cache", cleaner.Recreatable);
                Assert.Equal(kind is not "cache", cleaner.BlockingProcesses.Count > 0);
            }
        }

        Assert.Equal(OsPlatform.MacOS, CleanerCatalog.Find("browser.safari.history")!.Platform);
        Assert.Equal(CleanerAction.BrowserCookies, CleanerCatalog.Find("browser.firefox.cookies")!.Action);
        Assert.Equal(CleanerAction.BrowserHistory, CleanerCatalog.Find("browser.firefox.history")!.Action);

        // developer caches are never selected by default; the admin cleaners neither (a quiet run would skip them)
        Assert.All(all.Where(cleaner => cleaner.Category == Category.Developer), cleaner => Assert.False(cleaner.SelectedByDefault, cleaner.Id));
        Assert.All(all.Where(cleaner => cleaner.RequiresAdmin), cleaner => Assert.False(cleaner.SelectedByDefault, cleaner.Id));
        Assert.All(all.Where(cleaner => cleaner.Risk == Risk.Caution), cleaner => Assert.False(cleaner.SelectedByDefault, cleaner.Id));
        Assert.All(all.Where(cleaner => cleaner.Action is CleanerAction.FlushDns or CleanerAction.ClearClipboard),
            cleaner => Assert.Equal(Revertibility.None, cleaner.Revertibility));
        Assert.True(CleanerCatalog.Find("mac.system.dns")!.RequiresAdmin);
        Assert.False(CleanerCatalog.Find("win.system.dns")!.RequiresAdmin);
        foreach (var id in new[] { "win.system.windowstemp", "win.system.updatecache", "win.system.deliveryoptimization", "win.system.wer", "win.system.memorydumps" })
        {
            Assert.True(CleanerCatalog.Find(id)!.RequiresAdmin, id);
        }

        // the tree: the categories in their order, every cleaner once
        var tree = CleanerCatalog.Tree(OsPlatform.Windows);
        Assert.Equal([Category.System, Category.Browser, Category.Application, Category.Developer, Category.Privacy, Category.ThixApps],
            tree.Select(category => category.Category));
        Assert.Equal(["Microsoft Edge", "Google Chrome", "Brave", "Vivaldi", "Opera", "Opera GX", "Mozilla Firefox"], tree[1].Groups.Select(group => group.Name));
        Assert.Contains("Safari", CleanerCatalog.Tree(OsPlatform.MacOS)[1].Groups.Select(group => group.Name));
        Assert.DoesNotContain("Xcode", tree.SelectMany(category => category.Groups).Select(group => group.Name));
    }

    [Theory]
    [InlineData(OsPlatform.Windows)]
    [InlineData(OsPlatform.MacOS)]
    public void Every_root_lies_in_its_area_and_never_in_a_protected_tree_and_nothing_untouchable_is_taken(OsPlatform platform)
    {
        Machine.UseDemo(platform);
        var paths = Machine.Paths;
        var user = paths[KnownFolder.UserProfile]!;
        var temp = paths[KnownFolder.UserTemp]!;
        foreach (var cleaner in CleanerCatalog.For(platform))
        {
            foreach (var rule in cleaner.Rules)
            {
                Assert.Null(rule.Platform is { } only && only != platform ? "wrong system" : null);
                var known = paths[rule.Root];
                Assert.NotNull(known);
                foreach (var root in FileRules.Roots(rule))
                {
                    Assert.True(MachinePath.IsAtOrInside(root, known), $"{cleaner.Id}: {root} is not in {rule.Root}");
                    Assert.Null(SafetyGuard.CheckChosenFolder(root));
                    if (cleaner.RequiresAdmin)
                    {
                        Assert.True(MachinePath.IsAtOrInside(root, paths[KnownFolder.Windows]!) || MachinePath.IsInside(root, paths[KnownFolder.ProgramData]!),
                            $"{cleaner.Id}: {root}");
                    }
                    else if (cleaner.Action != CleanerAction.RecycleBin)
                    {
                        // a cleaner of the user stays in the user's own folders
                        Assert.True(MachinePath.IsInside(root, user) || MachinePath.IsAtOrInside(root, temp), $"{cleaner.Id}: {root}");
                    }

                    if (cleaner.Action is CleanerAction.Files)
                    {
                        var taken = FileRules.Matches(rule, root).Select(entry => entry.Name).Where(name => Untouchable.Contains(name, StringComparer.OrdinalIgnoreCase));
                        Assert.Empty(taken);
                    }
                }
            }
        }

        // every profile folder of a Chromium browser: Edge has "Default" and "Profile 1" on the Windows demo
        if (platform == OsPlatform.Windows)
        {
            var edge = CleanerCatalog.ById("browser.edge.cache")!.Rules.SelectMany(FileRules.Roots).ToList();
            Assert.Contains(edge, root => root.Contains(@"\Default\", StringComparison.Ordinal));
            Assert.Contains(edge, root => root.Contains(@"\Profile 1\", StringComparison.Ordinal));
            Assert.DoesNotContain(edge, root => root.Contains("System Profile", StringComparison.Ordinal));
            var opera = CleanerCatalog.ById("browser.opera.cookies")!.Rules.SelectMany(FileRules.Roots).ToList();
            Assert.Contains(@"C:\Users\Anna\AppData\Roaming\Opera Software\Opera Stable\Network", opera);
            Assert.Single(ScanService.Scan(new ScanRequest { Cleaners = [CleanerCatalog.ById("browser.opera.cookies")!] }).Find("browser.opera.cookies")!.Locations);
        }
        else
        {
            Assert.Equal(["/Users/anna/Library/Safari"], CleanerCatalog.ById("browser.safari.history")!.Rules.SelectMany(FileRules.Roots));
            Assert.Equal(["/Users/anna/Library/Application Support/Firefox/Profiles/x9k2abcd.default-release"],
                CleanerCatalog.ById("browser.firefox.history")!.Rules.SelectMany(FileRules.Roots));
        }
    }

    [Fact]
    public void The_recent_lists_never_take_explorers_quick_access_nor_the_finders_sidebar()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var files = (MemoryFileSystem)Machine.Files;
        var automatic = Machine.Paths.Resolve(KnownFolder.Recent, "AutomaticDestinations")!;
        files.AddFile(MachinePath.Combine(automatic, CleanerCatalog.QuickAccessList), 512 * 1024, DateTimeOffset.UtcNow.AddDays(-3));
        files.AddFile(MachinePath.Combine(automatic, "5f7b5f1e01b83767.automaticDestinations-ms"), 20 * 1024, DateTimeOffset.UtcNow.AddDays(-3));
        var taken = Matches("win.privacy.recent");
        Assert.Contains("5f7b5f1e01b83767.automaticDestinations-ms", taken);
        Assert.DoesNotContain(CleanerCatalog.QuickAccessList, taken);

        Machine.UseDemo(OsPlatform.MacOS);
        files = (MemoryFileSystem)Machine.Files;
        var lists = Machine.Paths.Resolve(KnownFolder.ApplicationSupport, "com.apple.sharedfilelist")!;
        foreach (var name in new[] { "FavoriteItems", "FavoriteVolumes", "FavoriteServers", "ProjectsItems", "iCloudItems", "RecentDocuments" })
        {
            files.AddFile(MachinePath.Combine(lists, $"com.apple.LSSharedFileList.{name}.sfl3"), 4 * 1024);
        }

        taken = Matches("mac.privacy.recent");
        Assert.Contains("com.apple.LSSharedFileList.RecentDocuments.sfl3", taken);
        Assert.DoesNotContain(taken, name => name.Contains("Favorite", StringComparison.Ordinal) || name.Contains("ProjectsItems", StringComparison.Ordinal)
                                             || name.Contains("iCloudItems", StringComparison.Ordinal));

        static List<string> Matches(string id)
        {
            var cleaner = CleanerCatalog.ById(id)!;
            return [.. cleaner.Rules.SelectMany(rule => FileRules.Roots(rule).SelectMany(root => FileRules.Matches(rule, root))).Select(entry => entry.Name)];
        }
    }

    [Theory]
    [InlineData(OsPlatform.Windows)]
    [InlineData(OsPlatform.MacOS)]
    public async Task The_thix_apps_lose_only_their_old_logs_and_update_leftovers_and_thixcleaner_never_its_own(OsPlatform platform)
    {
        Machine.UseDemo(platform);
        var logs = CleanerCatalog.ById("thix.logs")!;
        var roots = logs.Rules.SelectMany(FileRules.Roots).ToList();
        Assert.Contains(roots, root => root.Contains("ThixDock", StringComparison.Ordinal));
        Assert.All(roots, root => Assert.Equal("logs", MachinePath.GetFileName(root)));
        var data = Machine.Paths.DataFolder;
        Machine.Files.WriteAllText(MachinePath.Combine(data, "logs", "thixcleaner-20260101.log"), "own");
        ((MemoryFileSystem)Machine.Files).SetWritten(MachinePath.Combine(data, "logs", "thixcleaner-20260101.log"), DateTimeOffset.UtcNow.AddDays(-90));
        var scan = ScanService.Scan(new ScanRequest { Cleaners = [logs, CleanerCatalog.ById("thix.updates")!] });
        var finding = scan.Find("thix.logs")!;
        Assert.True(finding.Files > 0);
        Assert.DoesNotContain(finding.Locations, location => MachinePath.IsAtOrInside(location.Path, data));
        Assert.True(scan.Find("thix.updates")!.Bytes > 0);

        var result = await CleanService.CleanAsync(scan);
        Assert.Equal(RunOutcome.Completed, result.Run.Outcome);
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(data, "logs", "thixcleaner-20260101.log")));
        var dock = Machine.Paths.Resolve(platform == OsPlatform.Windows ? KnownFolder.LocalAppData : KnownFolder.ApplicationSupport, "ThixDock")!;
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(dock, "dock.db")));
        // logs younger than 14 days stay
        Assert.All(Machine.Files.Enumerate(MachinePath.Combine(dock, "logs")).Where(entry => entry.IsFile),
            entry => Assert.True(entry.LastWriteTime > DateTimeOffset.UtcNow.AddDays(-14.1), entry.Path));
        Assert.DoesNotContain(Machine.Files.Enumerate(MachinePath.Combine(dock, "updates")), entry => entry.IsFile);
    }
}
