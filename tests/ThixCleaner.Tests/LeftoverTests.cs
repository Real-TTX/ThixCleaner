using Avalonia.Headless.XUnit;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// The leftovers of removed macOS apps (docs/DESIGN.md › App leftovers): found on the macOS demo computer grouped by app with their areas and
/// sizes – never Apple's, never ThixCleaner's, never an installed app's (Applications folders, a helper of one, the same vendor, Spotlight), and
/// nothing when Spotlight cannot answer; removed in one run into the backup and put back by the revert; every item handed in is checked again;
/// the leftovers of one app for its uninstall. Everything on a machine in memory.
/// </summary>
public sealed class LeftoverTests : IDisposable
{
    private const long MB = 1024 * 1024;

    private readonly TestData _data = new();

    public LeftoverTests() => Machine.UseDemo(OsPlatform.MacOS);

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    private static string Library => Machine.Paths[KnownFolder.Library]!;

    [Fact]
    public async Task The_mac_demo_has_leftovers_of_removed_apps_and_none_of_Apple_ThixCleaner_or_an_installed_app()
    {
        var groups = await LeftoverService.ScanAsync();

        // Zoom, Docker and the browsers of the Chromium family are installed on the demo: their data is no leftover
        Assert.Equal(["com.example.Notes2", "com.oldvendor.PhotoTool", "com.skype.skype", "net.whatsapp.WhatsApp"], groups.Select(group => group.BundleId).Order());
        Assert.Equal(groups.OrderByDescending(group => group.Bytes).Select(group => group.BundleId), groups.Select(group => group.BundleId));
        var photoTool = groups.Single(group => group.BundleId == "com.oldvendor.PhotoTool");
        Assert.Equal("PhotoTool", photoTool.Name);
        Assert.Equal(LeftoverService.Areas, photoTool.Areas); // every area, the LaunchAgent of its helper included
        Assert.Contains(photoTool.Items, item => item.Path.EndsWith("com.oldvendor.PhotoTool.helper.plist", StringComparison.Ordinal));
        Assert.InRange(photoTool.Bytes, 520 * MB, 600 * MB);
        Assert.All(photoTool.Items, item => Assert.Equal(LeftoverService.FolderOf(item.Area), item.Root));
        Assert.Equal("Zoom", LeftoverService.NameOf("us.zoom.xos"));
        Assert.DoesNotContain(groups, group => group.BundleId is "us.zoom.xos" or "com.docker.docker" or "com.operasoftware.Opera" or "com.operasoftware.OperaGX");
        Assert.Equal("WhatsApp", groups[0].Name);
        Assert.Equal([LeftoverArea.Preferences, LeftoverArea.Containers, LeftoverArea.SavedApplicationState], groups[0].Areas);

        // the scan asked Spotlight for each one not found in the Applications folders
        Assert.Contains(Commands.Calls, call => call.Program == "mdfind" && call.Arguments[0] == "kMDItemCFBundleIdentifier == 'com.readdle.PDFExpert-Mac'c");
        Assert.DoesNotContain(Commands.Calls, call => call.Program == "mdfind" && call.Arguments[0].Contains("com.apple", StringComparison.Ordinal)
                                                      && !call.Arguments[0].Contains(LeftoverService.SpotlightControlId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Removing_is_one_run_into_the_backup_and_the_revert_puts_every_folder_and_file_back()
    {
        var groups = await LeftoverService.ScanAsync();
        var chosen = groups.Where(group => group.BundleId is "com.oldvendor.PhotoTool" or "com.skype.skype").ToList();
        var paths = chosen.SelectMany(group => group.Items).Select(item => item.Path).ToList();
        var plan = LeftoverService.Plan(chosen);
        Assert.Equal(chosen.Sum(group => group.Bytes), plan.TotalBytes);
        Assert.False(plan.NeedsDecision);

        var run = LeftoverService.Remove(chosen, plan);

        Assert.Equal((RunKind.Leftovers, RunOutcome.Completed, BackupState.Backed), (run.Kind, run.Outcome, run.BackupState));
        Assert.Equal(paths.Count, run.ItemCount);
        Assert.Equal(chosen.Sum(group => group.Bytes), run.RemovedBytes);
        Assert.All(HistoryService.Items(run.Id), item => Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, CleanerId: LeftoverService.CleanerId }, item.Message));
        Assert.All(paths, path => Assert.Null(Files.Info(path)));
        Assert.Equal(["com.example.Notes2", "net.whatsapp.WhatsApp"], (await LeftoverService.ScanAsync()).Select(group => group.BundleId).Order());

        var reverted = RevertService.RevertRun(run.Id);

        Assert.Equal(paths.Count, reverted.Restored);
        Assert.Equal(BackupState.Restored, reverted.Run.BackupState);
        Assert.All(paths, path => Assert.NotNull(Files.Info(path)));
        Assert.Equal(groups.Select(group => (group.BundleId, group.Bytes)), (await LeftoverService.ScanAsync()).Select(group => (group.BundleId, group.Bytes)));
    }

    [Fact]
    public async Task Every_item_handed_in_is_checked_again_and_Apple_an_installed_app_or_another_place_stay()
    {
        var caches = Machine.Paths[KnownFolder.LibraryCaches]!;
        var documents = Machine.Paths[KnownFolder.Documents]!;
        Files.AddFile(MachinePath.Combine(documents, "com.example.Notes2"), 1000);
        Group Of(string bundleId, string path, LeftoverArea area, string root) =>
            new(new LeftoverGroup { BundleId = bundleId, Name = bundleId, Items = [new LeftoverItem { Path = path, Root = root, Area = area, IsFolder = true }] });

        var forged = new[]
        {
            Of("com.apple.Safari", MachinePath.Combine(caches, "com.apple.Safari"), LeftoverArea.Caches, caches),
            Of("com.spotify.client", MachinePath.Combine(caches, "com.spotify.client"), LeftoverArea.Caches, caches),
            Of("com.example.Notes2", MachinePath.Combine(documents, "com.example.Notes2"), LeftoverArea.Caches, documents),
            Of("com.example.Notes2", MachinePath.Combine(caches, "com.oldvendor.PhotoTool"), LeftoverArea.Caches, caches),
            Of("Notes", MachinePath.Combine(caches, "com.example.Notes2"), LeftoverArea.Caches, caches),
        };

        var run = LeftoverService.Remove([.. forged.Select(group => group.Value)]);

        Assert.Equal((5, 5), (run.ItemCount, run.SkippedCount));
        Assert.All(forged, group => Assert.NotNull(Files.Info(group.Value.Items[0].Path)));
        var messages = HistoryService.Items(run.Id).Select(item => item.Message).ToList();
        Assert.Contains("Daten von Apple und von ThixCleaner werden nie entfernt.", messages);
        Assert.Contains(messages, message => message.Contains("ist installiert", StringComparison.Ordinal));
        Assert.Contains("Liegt nicht in einem Ordner der App-Reste und wird nicht entfernt.", messages);
        Assert.Contains(messages, message => message.StartsWith("Gehört nicht zu", StringComparison.Ordinal));

        // an app installed after the scan: its group is skipped
        var groups = await LeftoverService.ScanAsync();
        var notes = groups.Single(group => group.BundleId == "com.example.Notes2");
        Files.AddText(MachinePath.Combine(Machine.Paths[KnownFolder.Applications]!, "Notes2.app/Contents/Info.plist"),
            DemoMachine.InfoPlist("com.example.Notes2", "Notes2", "2.0", "Notes2"));
        var later = LeftoverService.Remove([notes]);
        Assert.Equal(notes.Items.Count, later.SkippedCount);
        Assert.DoesNotContain(await LeftoverService.ScanAsync(), group => group.BundleId == "com.example.Notes2");

        // nothing chosen, or Windows
        Assert.Throws<BusinessException>(() => LeftoverService.Remove([]));
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
        await Assert.ThrowsAsync<BusinessException>(() => LeftoverService.ScanAsync());
        Assert.Throws<BusinessException>(() => LeftoverService.Remove([notes]));
    }

    [Fact]
    public async Task Spotlight_decides_for_apps_outside_the_Applications_folders_and_without_an_answer_nothing_is_a_leftover()
    {
        // a Mac with the leftovers of "com.vendor.Tool" and Spotlight answering as given (null: no Spotlight at all)
        static void Mac(ProcessResult? spotlight, bool indexed = true)
        {
            Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
            var support = Machine.Paths[KnownFolder.ApplicationSupport]!;
            Files.AddFile(MachinePath.Combine(support, "com.vendor.Tool/data.db"), 5 * MB);
            Files.AddFile(MachinePath.Combine(support, "com.vendor.Tool.plist"), 1000); // a plist beside it belongs to it too
            Files.AddFile(MachinePath.Combine(support, "Tool Data/data.db"), 5 * MB);  // not named after a bundle id
            if (spotlight is not null)
            {
                Commands.Answer("mdfind", CommandLine.Join([LeftoverService.SpotlightQuery("com.vendor.Tool")]), spotlight);
                Commands.Answer("mdfind", CommandLine.Join([LeftoverService.SpotlightQuery(LeftoverService.SpotlightControlId)]),
                    indexed ? new ProcessResult(0, "/System/Library/CoreServices/Finder.app\n", "") : new ProcessResult(0, "", ""));
            }
        }

        Mac(spotlight: null);
        Assert.Empty(await LeftoverService.ScanAsync());
        Mac(new ProcessResult(1, "", "Spotlight ist ausgeschaltet."));
        Assert.Empty(await LeftoverService.ScanAsync());
        // indexing switched off (mdutil -i off) or still running: mdfind "succeeds" with nothing – it finds not even the Finder, nothing is reported
        Mac(new ProcessResult(0, "", ""), indexed: false);
        Assert.Empty(await LeftoverService.ScanAsync());
        Mac(new ProcessResult(0, "/Volumes/Apps/Tool.app\n", ""));
        Assert.Empty(await LeftoverService.ScanAsync());

        // Spotlight knows no such app: a leftover
        Mac(new ProcessResult(0, "", ""));
        var group = Assert.Single(await LeftoverService.ScanAsync());
        Assert.Equal(("com.vendor.Tool", "Tool", 2), (group.BundleId, group.Name, group.Items.Count));

        // an app of the same vendor, or one carrying its name, is installed: not a leftover
        Files.AddText(MachinePath.Combine(Machine.Paths[KnownFolder.UserApplications]!, "Vendor Studio.app/Contents/Info.plist"),
            DemoMachine.InfoPlist("com.vendor.Studio", "Vendor Studio", "1.0", "Studio"));
        Assert.Empty(await LeftoverService.ScanAsync());
        Files.DeleteFolder(MachinePath.Combine(Machine.Paths[KnownFolder.UserApplications]!, "Vendor Studio.app"));
        Files.AddFolder(MachinePath.Combine(Machine.Paths[KnownFolder.Applications]!, "Utilities/Tool.app/Contents"));
        Assert.Empty(await LeftoverService.ScanAsync());
    }

    [Fact]
    public void The_leftovers_of_one_app_for_its_uninstall_whether_it_is_installed_or_not()
    {
        var spotify = LeftoverService.ForBundle("com.spotify.client");
        Assert.Equal("Spotify", spotify.Name);
        // Spotify is installed: everything it keeps in ~/Library (for its uninstall)
        Assert.Equal([LeftoverArea.ApplicationSupport, LeftoverArea.Caches, LeftoverArea.Preferences, LeftoverArea.SavedApplicationState, LeftoverArea.HttpStorages],
            spotify.Areas);
        Assert.True(spotify.Bytes > 800 * MB);

        var photoTool = LeftoverService.ForBundle("com.oldvendor.PhotoTool");
        Assert.Equal(LeftoverService.Areas.Count, photoTool.Areas.Count);
        Assert.Contains(photoTool.Items, item => item.Path == MachinePath.Combine(Library, "LaunchAgents", "com.oldvendor.PhotoTool.helper.plist"));

        Assert.Empty(LeftoverService.ForBundle("com.apple.Safari").Items);
        Assert.Empty(LeftoverService.ForBundle(LeftoverService.OwnBundleId).Items);
        Assert.Empty(LeftoverService.ForBundle("not a bundle id").Items);
        Assert.True(LeftoverService.IsBundleId("us.zoom.xos"));
        Assert.False(LeftoverService.IsBundleId("Homebrew"));
        Assert.False(LeftoverService.IsBundleId("com.apple"));
    }

    [Fact]
    public void The_uninstall_of_an_app_never_takes_the_data_of_another_installed_edition_or_copy()
    {
        var applications = Machine.Paths[KnownFolder.Applications]!;
        var chrome = Assert.Single(Files.List(applications), entry => entry.Name == "Google Chrome.app").Path;
        var canary = MachinePath.Combine(applications, "Google Chrome Canary.app");
        Files.AddText(MachinePath.Combine(canary, "Contents/Info.plist"), DemoMachine.InfoPlist("com.google.Chrome.canary", "Google Chrome Canary", "133.0", "Google Chrome Canary"));
        var preferences = MachinePath.Combine(Library, "Preferences");
        Files.AddText(MachinePath.Combine(preferences, "com.google.Chrome.plist"), "<plist/>");
        Files.AddText(MachinePath.Combine(preferences, "com.google.Chrome.canary.plist"), "<plist/>");
        Files.AddFile(MachinePath.Combine(Library, "Caches/com.google.Chrome.canary/cache.db"), MB);

        // Chrome goes, Canary stays installed: Canary's preferences and caches stay
        var leftovers = LeftoverService.ForUninstall("com.google.Chrome", chrome);
        Assert.Contains(leftovers.Items, item => item.Path.EndsWith("com.google.Chrome.plist", StringComparison.Ordinal));
        Assert.DoesNotContain(leftovers.Items, item => item.Path.Contains("com.google.Chrome.canary", StringComparison.Ordinal));
        Assert.Contains(LeftoverService.ForBundle("com.google.Chrome").Items, item => item.Path.Contains("com.google.Chrome.canary", StringComparison.Ordinal));

        // a second copy of the same app is installed: its data is shared, nothing goes with this one
        var copy = MachinePath.Combine(Machine.Paths[KnownFolder.UserApplications]!, "Google Chrome.app");
        Files.AddText(MachinePath.Combine(copy, "Contents/Info.plist"), DemoMachine.InfoPlist("com.google.Chrome", "Google Chrome", "133.0", "Google Chrome"));
        Assert.Empty(LeftoverService.ForUninstall("com.google.Chrome", chrome).Items);
    }

    [AvaloniaFact]
    public void The_page_finds_confirms_removes_and_puts_back_on_the_mac_demo()
    {
        var window = PageWindow.Open();
        Assert.Contains(window.NavItems, item => item.Label == LeftoversPage.Heading);
        window.Show(Section.Leftovers);
        PageWindow.Settle(window);
        var page = window.LeftoversPage;
        Assert.Contains(LeftoversPage.EmptyText, PageWindow.Texts(window));

        // the search: one group per app with its places, every place chosen
        PageWindow.Click(page.ScanButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        Assert.Equal(4, page.Groups.Count);
        Assert.Equal(page.Groups.Select(group => group.Name), page.Table.Items.OfType<TableGroup>().Select(group => group.Title));
        var places = page.Groups.Sum(group => group.Items.Count);
        Assert.Equal(places, page.Table.Items.Count(item => item is not TableGroup));
        Assert.Equal(places, page.Chosen.Count);

        // only PhotoTool: "Keine auswählen", then its places
        PageWindow.Click(page.SelectNoneButton);
        Assert.Empty(page.Chosen);
        Assert.False(page.RemoveButton.IsEffectivelyEnabled);
        var photoTool = page.Groups.Single(group => group.Name == "PhotoTool");
        foreach (var item in photoTool.Items)
        {
            page.Choose(item.Path);
        }

        PageWindow.Click(page.RemoveButton);
        PageWindow.Settle(window);
        var texts = PageWindow.Texts(window);
        Assert.Contains("App-Reste von 1 App entfernen", texts);
        Assert.Contains(texts, text => text.StartsWith("Sicherung", StringComparison.Ordinal));

        PageWindow.Click(page.ConfirmButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        var run = Assert.IsType<CleanRun>(page.LastRun);
        Assert.Equal((RunKind.Leftovers, photoTool.Items.Count, photoTool.Bytes), (run.Kind, run.ItemCount, run.RemovedBytes));
        Assert.All(photoTool.Items, item => Assert.Null(Files.Info(item.Path)));
        Assert.Contains(PageWindow.Texts(window), text => text.EndsWith("App-Reste entfernt", StringComparison.Ordinal));
        PageWindow.Save(window, "leftovers-done");

        PageWindow.Click(page.UndoButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        Assert.Equal($"{photoTool.Items.Count} Orte wiederhergestellt.", page.Message.Text);
        Assert.All(photoTool.Items, item => Assert.NotNull(Files.Info(item.Path)));
        Assert.Equal(4, page.Groups.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Over_the_backup_limit_under_RequireBackup_the_confirmation_asks_to_choose_less_and_offers_no_way_without()
    {
        // PhotoTool's leftovers are bigger than the backup may be, and an administrator requires the backup
        var photoTool = (await LeftoverService.ScanAsync()).Single(group => group.Name == "PhotoTool");
        var folder = photoTool.Items.First(item => Files.Info(item.Path) is { IsFolder: true }).Path;
        Files.AddFile(MachinePath.Combine(folder, "library.bin"), 400 * MB);
        SettingsService.Update(settings => settings with { BackupMaxBytes = SettingsService.MinBackupBytes });
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");

        var window = PageWindow.Open();
        window.Show(Section.Leftovers);
        PageWindow.Settle(window);
        var page = window.LeftoversPage;
        PageWindow.Click(page.ScanButton);
        PageWindow.WaitUntil(window, () => !page.IsBusy);
        PageWindow.Click(page.SelectNoneButton);
        foreach (var item in page.Groups.Single(group => group.Name == "PhotoTool").Items)
        {
            page.Choose(item.Path);
        }

        PageWindow.Click(page.RemoveButton);
        PageWindow.Settle(window);
        var texts = PageWindow.Texts(window);
        Assert.Contains(texts, text => text.Contains("Ein Administrator hat die Sicherung vorgeschrieben – bitte die Auswahl verkleinern.", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, text => text.Contains("Ohne Sicherung fortfahren oder", StringComparison.Ordinal));
        Assert.False(page.WithoutBackupButton.IsVisible);

        // without the policy the same note offers the choice, and the button is there
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        var plan = new BackupPlan { Mode = BackupMode.All, LimitBytes = SettingsService.MinBackupBytes, OverLimitBytes = 10 * MB };
        Assert.EndsWith("Ohne Sicherung fortfahren oder die Auswahl verkleinern?", ReviewSteps.OverLimitNote(plan), StringComparison.Ordinal);
        window.Close();
    }

    /// <summary>A group handed in from outside (as the page would).</summary>
    private sealed record Group(LeftoverGroup Value);
}
