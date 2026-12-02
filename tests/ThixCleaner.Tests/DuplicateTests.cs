using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;

namespace ThixCleaner.Tests;

/// <summary>
/// "Duplikate" (DuplicateService, DuplicatesPage): the content is hashed only after a size match (a file of a size of its own is never opened),
/// the criteria and their combinations, hidden / system files and links skipped, the checks of a search, the selection helpers, a whole group is
/// never chosen (also not by a tick), the removal in one run into the backup and back, a file whose other copies are gone stays, both demo
/// computers and the page.
/// </summary>
public sealed class DuplicateTests : IDisposable
{
    private const long KB = 1024;
    private const long MB = 1024 * KB;

    private readonly TestData _data = new();

    /// <summary>One moment for every file of a test (whole seconds: the criterion "Datum" compares seconds).</summary>
    private readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private readonly MemoryFileSystem _memory;
    private readonly CountingFileSystem _files;

    public DuplicateTests()
    {
        var machine = MachineContext.InMemory(OsPlatform.Windows);
        _memory = (MemoryFileSystem)machine.Files;
        _files = new CountingFileSystem(_memory);
        Machine.Use(machine with { Files = _files });
    }

    public void Dispose() => _data.Dispose();

    private static string Home => Machine.Paths[KnownFolder.UserProfile]!;

    private static string Pictures => Machine.Paths[KnownFolder.Pictures]!;

    private static string Documents => Machine.Paths[KnownFolder.Documents]!;

    private static string Downloads => Machine.Paths[KnownFolder.Downloads]!;

    private static DuplicateSearch Search(DuplicateCriteria criteria, params string[] folders) =>
        new() { Folders = folders.Length == 0 ? [Pictures, Documents, Downloads] : folders, Criteria = criteria, MinimumBytes = 0 };

    private void File(string path, long bytes, string seed, double ageDays = 10, FileAttributes attributes = FileAttributes.Normal) =>
        _memory.AddFile(path, bytes, _now.AddDays(-ageDays), contentSeed: seed, attributes: attributes);

    [Fact]
    public void The_content_is_hashed_only_after_a_size_match_and_only_the_same_content_makes_a_group()
    {
        File(MachinePath.Combine(Pictures, "a.jpg"), 2 * MB, "X");
        File(MachinePath.Combine(Documents, "copy of a.jpg"), 2 * MB, "X");
        File(MachinePath.Combine(Downloads, "other.jpg"), 2 * MB, "Y"); // the same size, another content
        File(MachinePath.Combine(Downloads, "alone.iso"), 5 * MB, "X"); // a size of its own: never opened
        File(MachinePath.Combine(Downloads, "small.txt"), 10, "S");
        File(MachinePath.Combine(Pictures, "small copy.txt"), 10, "S");

        var result = DuplicateService.Search(Search(DuplicateCriteria.Size | DuplicateCriteria.Content));

        Assert.Equal(2, result.Groups.Count);
        var photo = result.Groups[0];
        Assert.Equal(["a.jpg", "copy of a.jpg"], photo.Files.Select(file => file.Name).Order());
        Assert.Equal(64, photo.Hash!.Length);
        Assert.Equal(2 * MB, photo.WastedBytes);
        Assert.Equal(["small copy.txt", "small.txt"], result.Groups[1].Files.Select(file => file.Name).Order());
        Assert.DoesNotContain(_files.Opened, path => path.EndsWith("alone.iso", StringComparison.Ordinal));
        Assert.Contains(_files.Opened, path => path.EndsWith("other.jpg", StringComparison.Ordinal)); // compared, then left out
        Assert.Equal(6, result.ScannedFiles);
        Assert.Equal(2 * MB + 10, result.WastedBytes);
        Assert.Equal(4, result.DuplicateFiles);
    }

    [Fact]
    public void Every_criterion_and_their_combinations_find_what_they_promise()
    {
        File(MachinePath.Combine(Documents, "Lebenslauf.pdf"), 1300 * KB, "alt", 200);
        File(MachinePath.Combine(Downloads, "Lebenslauf.pdf"), 1450 * KB, "neu", 12);
        File(MachinePath.Combine(Pictures, @"Scans\Scan_001.png"), 6 * MB, "Scan-1", 80);
        File(MachinePath.Combine(Pictures, @"Scans\Scan_002.png"), 6 * MB, "Scan-2", 80);
        File(MachinePath.Combine(Documents, "Vertrag.pdf"), 2 * MB, "Vertrag", 300);
        File(MachinePath.Combine(Downloads, "Vertrag.pdf"), 2 * MB, "Vertrag", 300);
        File(MachinePath.Combine(Downloads, "Vertrag (1).pdf"), 2 * MB, "Vertrag", 30);

        static IReadOnlyList<string> Names(DuplicateResult result) =>
            [.. result.Groups.Select(group => string.Join("+", group.Files.Select(file => file.Name).Order(StringComparer.Ordinal)))];

        // the name alone: the two CVs (another size, another content) and the two contracts named alike
        Assert.Equal(["Lebenslauf.pdf+Lebenslauf.pdf", "Vertrag.pdf+Vertrag.pdf"], Names(DuplicateService.Search(Search(DuplicateCriteria.Name))).Order());
        // the size alone: the two scans (another content) and the three contracts
        Assert.Equal(["Scan_001.png+Scan_002.png", "Vertrag (1).pdf+Vertrag.pdf+Vertrag.pdf"], Names(DuplicateService.Search(Search(DuplicateCriteria.Size))).Order());
        // the size and the content: only the contracts
        Assert.Equal(["Vertrag (1).pdf+Vertrag.pdf+Vertrag.pdf"], Names(DuplicateService.Search(Search(DuplicateCriteria.Content))));
        // with the date: the copy of 30 days ago is another file
        Assert.Equal(["Vertrag.pdf+Vertrag.pdf"], Names(DuplicateService.Search(Search(DuplicateCriteria.Size | DuplicateCriteria.Content | DuplicateCriteria.Date))));
        // with the name: the same
        Assert.Equal(["Vertrag.pdf+Vertrag.pdf"], Names(DuplicateService.Search(Search(DuplicateCriteria.Name | DuplicateCriteria.Size | DuplicateCriteria.Content))));
        // name and size: the CVs differ in size
        Assert.Equal(["Vertrag.pdf+Vertrag.pdf"], Names(DuplicateService.Search(Search(DuplicateCriteria.Name | DuplicateCriteria.Size))));
        // the minimum size leaves the small ones out
        Assert.Equal(["Scan_001.png+Scan_002.png"], Names(DuplicateService.Search(Search(DuplicateCriteria.Size) with { MinimumBytes = 5 * MB })));
    }

    [Fact]
    public void Hidden_and_system_files_and_links_are_skipped_and_what_cannot_be_read_is_counted()
    {
        File(MachinePath.Combine(Pictures, "a.jpg"), MB, "A");
        File(MachinePath.Combine(Pictures, @".thumbs\a.jpg"), MB, "A");
        _memory.AddFolder(MachinePath.Combine(Pictures, ".thumbs"), attributes: FileAttributes.Hidden);
        File(MachinePath.Combine(Documents, "hidden copy.jpg"), MB, "A", attributes: FileAttributes.Hidden);
        File(MachinePath.Combine(Documents, "desktop.ini"), MB, "A", attributes: FileAttributes.Hidden | FileAttributes.System);
        File(MachinePath.Combine(Downloads, "sys.bin"), MB, "A", attributes: FileAttributes.System);
        _memory.AddLink(MachinePath.Combine(Pictures, "OneDrive"), @"C:\Users\Anna\OneDrive\Bilder");
        File(MachinePath.Combine(Downloads, @"Locked\a.jpg"), MB, "A");
        _memory.NeedsAdmin(MachinePath.Combine(Downloads, "Locked"));

        var skipped = DuplicateService.Search(Search(DuplicateCriteria.Content));
        Assert.Empty(skipped.Groups); // only one visible a.jpg
        Assert.Equal(1, skipped.LinkCount);
        Assert.Equal(1, skipped.UnreadableCount);

        var everything = DuplicateService.Search(Search(DuplicateCriteria.Content) with { SkipHidden = false, SkipSystem = false });
        Assert.Equal(5, Assert.Single(everything.Groups).Files.Count);
        var noSystem = DuplicateService.Search(Search(DuplicateCriteria.Content) with { SkipHidden = false });
        Assert.Equal(3, Assert.Single(noSystem.Groups).Files.Count); // desktop.ini and sys.bin are system files
    }

    [Fact]
    public void A_search_is_checked_by_the_business_layer()
    {
        _memory.AddFolder(Pictures);
        _memory.AddFolder(Documents);
        _memory.AddFile(@"C:\Windows\System32\kernel32.dll", MB);
        _memory.AddLink(MachinePath.Combine(Home, "Link"), @"D:\");

        string Field(DuplicateSearch search) => Assert.Throws<BusinessException>(() => DuplicateService.Validate(search)).Field!;
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = ["  "] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = ["Bilder"] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [@"C:\Nowhere"] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [@"C:\Windows\System32"] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [Machine.Paths.BackupFolder] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [MachinePath.Combine(Home, "Link")] }));
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [Home, Pictures] })); // one inside the other
        Assert.Equal("folders", Field(new DuplicateSearch { Folders = [Pictures, Pictures.ToUpperInvariant()] }));
        Assert.Equal("criteria", Field(new DuplicateSearch { Folders = [Pictures], Criteria = DuplicateCriteria.Date }));
        Assert.Equal("criteria", Field(new DuplicateSearch { Folders = [Pictures], Criteria = DuplicateCriteria.None }));
        Assert.Equal("minimumSize", Field(new DuplicateSearch { Folders = [Pictures], MinimumBytes = -1 }));
        Assert.Equal([Pictures, Documents], DuplicateService.Validate(new DuplicateSearch { Folders = [Pictures + @"\", Documents] }));
        Assert.Throws<OperationCanceledException>(() => DuplicateService.Search(new DuplicateSearch { Folders = [Pictures] }, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void The_selection_helpers_keep_one_file_and_a_whole_group_can_never_be_chosen()
    {
        File(MachinePath.Combine(Pictures, "a.jpg"), MB, "A", 100);
        File(MachinePath.Combine(Documents, "a.jpg"), MB, "A", 50);
        File(MachinePath.Combine(Downloads, "a.jpg"), MB, "A", 5);
        File(MachinePath.Combine(Documents, "b.pdf"), MB + 1, "B", 30);
        File(MachinePath.Combine(Downloads, "b.pdf"), MB + 1, "B", 3);
        var result = DuplicateService.Search(Search(DuplicateCriteria.Content));
        Assert.Equal(2, result.Groups.Count);

        var allButNewest = DuplicateService.SelectAllBut(result, DuplicateKeep.Newest);
        Assert.Equal([MachinePath.Combine(Documents, "a.jpg"), MachinePath.Combine(Documents, "b.pdf"), MachinePath.Combine(Pictures, "a.jpg")], allButNewest.Order());
        var allButOldest = DuplicateService.SelectAllBut(result, DuplicateKeep.Oldest);
        Assert.Equal([MachinePath.Combine(Documents, "a.jpg"), MachinePath.Combine(Downloads, "a.jpg"), MachinePath.Combine(Downloads, "b.pdf")], allButOldest.Order());
        // the first folder (Pictures) keeps its a.jpg; the group of b.pdf has no file there: nothing of it is chosen
        var allButFirst = DuplicateService.SelectAllBut(result, DuplicateKeep.FirstFolder);
        Assert.Equal([MachinePath.Combine(Documents, "a.jpg"), MachinePath.Combine(Downloads, "a.jpg")], allButFirst.Order());
        foreach (var selection in new[] { allButNewest, allButOldest, allButFirst })
        {
            DuplicateService.CheckSelection(result, [.. selection]);
        }

        // a tick that would take the last copy is refused; unticking works
        var two = DuplicateService.Toggle(result, new HashSet<string>(), MachinePath.Combine(Documents, "b.pdf"), true);
        var refused = Assert.Throws<BusinessException>(() => DuplicateService.Toggle(result, two, MachinePath.Combine(Downloads, "b.pdf"), true));
        Assert.Contains("mindestens eine bleibt", refused.Message, StringComparison.Ordinal);
        Assert.Empty(DuplicateService.Toggle(result, two, MachinePath.Combine(Documents, "b.pdf"), false));
        Assert.Throws<BusinessException>(() => DuplicateService.Toggle(result, two, @"C:\elsewhere.txt", true));
        Assert.Throws<BusinessException>(() => DuplicateService.CheckSelection(result, [MachinePath.Combine(Documents, "b.pdf"), MachinePath.Combine(Downloads, "b.pdf")]));

        // and the removal refuses it as well, whatever the UI did – nothing is touched
        Assert.Throws<BusinessException>(() => DuplicateService.Remove(new DuplicateRemovalRequest(result, [MachinePath.Combine(Documents, "b.pdf"), MachinePath.Combine(Downloads, "b.pdf")])));
        Assert.Throws<BusinessException>(() => DuplicateService.Remove(new DuplicateRemovalRequest(result, [])));
        Assert.True(_memory.FileExists(MachinePath.Combine(Documents, "b.pdf")));
        Assert.Empty(Core.Infrastructure.CleanerStore.Load<CleanRun>());
    }

    [Fact]
    public void A_removal_goes_into_the_backup_in_one_run_and_comes_back()
    {
        File(MachinePath.Combine(Pictures, "a.jpg"), 3 * MB, "A", 100);
        File(MachinePath.Combine(Documents, "a.jpg"), 3 * MB, "A", 50);
        File(MachinePath.Combine(Downloads, "a.jpg"), 3 * MB, "A", 5);
        File(MachinePath.Combine(Documents, "b.pdf"), 2 * MB, "B", 30);
        File(MachinePath.Combine(Downloads, "b.pdf"), 2 * MB, "B", 3);
        var result = DuplicateService.Search(Search(DuplicateCriteria.Content));
        var selection = DuplicateService.SelectAllBut(result, DuplicateKeep.Newest);
        Assert.Equal(8 * MB, DuplicateService.SelectedBytes(result, [.. selection]));

        var plan = DuplicateService.PlanRemoval(result, [.. selection]);
        Assert.Equal(8 * MB, plan.BackupBytes);
        var removal = DuplicateService.Remove(new DuplicateRemovalRequest(result, [.. selection]) { Plan = plan });

        Assert.Equal(RunKind.Duplicates, removal.Run.Kind);
        Assert.Equal(3, removal.Removed);
        Assert.All(removal.Items, item => Assert.True(item is { BackedUp: true, Revertible: true, CleanerId: "duplicates", Kind: RunItemKind.File }));
        Assert.Equal(BackupState.Backed, removal.Run.BackupState);
        Assert.True(_memory.FileExists(MachinePath.Combine(Downloads, "a.jpg")));
        Assert.True(_memory.FileExists(MachinePath.Combine(Downloads, "b.pdf")));
        Assert.False(_memory.FileExists(MachinePath.Combine(Pictures, "a.jpg")));
        Assert.Empty(DuplicateService.AfterRemoval(result, removal.Items).Groups);
        Assert.DoesNotContain("Anna", removal.Run.Summary, StringComparison.Ordinal);

        var revert = RevertService.RevertRun(removal.Run.Id);
        Assert.Equal(3, revert.Restored);
        Assert.Equal(BackupState.Restored, revert.Run.BackupState);
        Assert.True(_memory.FileExists(MachinePath.Combine(Pictures, "a.jpg")));
        Assert.Equal(_memory.ReadAllBytes(MachinePath.Combine(Downloads, "a.jpg")), _memory.ReadAllBytes(MachinePath.Combine(Pictures, "a.jpg")));
        Assert.Equal(2, DuplicateService.Refresh(result).Groups.Count);
    }

    [Fact]
    public void A_file_whose_other_copies_are_gone_or_that_changed_since_the_search_stays()
    {
        File(MachinePath.Combine(Pictures, "a.jpg"), MB, "A", 100);
        File(MachinePath.Combine(Documents, "a.jpg"), MB, "A", 5);
        File(MachinePath.Combine(Documents, "b.pdf"), 2 * MB, "B", 30);
        File(MachinePath.Combine(Downloads, "b.pdf"), 2 * MB, "B", 3);
        var result = DuplicateService.Search(Search(DuplicateCriteria.Content));
        var selection = DuplicateService.SelectAllBut(result, DuplicateKeep.Newest);

        // meanwhile the newest a.jpg went elsewhere, and the old b.pdf was changed
        _memory.DeleteFile(MachinePath.Combine(Documents, "a.jpg"));
        _memory.SetWritten(MachinePath.Combine(Documents, "b.pdf"), DateTimeOffset.UtcNow);
        var removal = DuplicateService.Remove(new DuplicateRemovalRequest(result, [.. selection]));

        Assert.Equal(0, removal.Removed);
        Assert.Contains(removal.Items, item => item.Message.Contains("Keine andere Kopie", StringComparison.Ordinal));
        Assert.Contains(removal.Items, item => item.Message.Contains("verändert", StringComparison.Ordinal));
        Assert.True(_memory.FileExists(MachinePath.Combine(Pictures, "a.jpg")));
        Assert.True(_memory.FileExists(MachinePath.Combine(Documents, "b.pdf")));
    }

    [Fact]
    public void The_demo_computers_of_both_systems_have_duplicates_by_content_and_the_hidden_copy_stays_out()
    {
        foreach (var platform in new[] { OsPlatform.Windows, OsPlatform.MacOS })
        {
            Machine.UseDemo(platform);
            var folders = DuplicateService.DefaultFolders();
            Assert.Equal(3, folders.Count);
            var result = DuplicateService.Search(new DuplicateSearch { Folders = folders });
            var extension = platform == OsPlatform.Windows ? "jpg" : "HEIC";
            var holiday = result.Groups.Single(group => group.Name == $"IMG_2007.{extension}");
            Assert.Equal(3, holiday.Files.Count); // Urlaub 2025, its copy, the download
            Assert.Equal(3, result.Groups.Single(group => group.Name.StartsWith("Mietvertrag", StringComparison.Ordinal)).Files.Count);
            Assert.DoesNotContain(result.Groups, group => group.Name.StartsWith("Scan_", StringComparison.Ordinal)); // the same size, another content
            Assert.DoesNotContain(result.Groups, group => group.Name == "Lebenslauf.pdf");
            Assert.DoesNotContain(result.Groups.SelectMany(group => group.Files), file => file.Path.Contains(".Vorschau", StringComparison.Ordinal));
            Assert.True(result.LinkCount >= 1);
            Assert.True(result.Groups.Count >= 10, $"{platform}: {result.Groups.Count} groups");

            var withHidden = DuplicateService.Search(new DuplicateSearch { Folders = folders, SkipHidden = false });
            Assert.Equal(3, withHidden.Groups.Single(group => group.Name == $"IMG_2001.{extension}").Files.Count);

            // the selection "alle außer der neuesten" removes on the demo and comes back
            var selection = DuplicateService.SelectAllBut(result, DuplicateKeep.Newest);
            var removal = DuplicateService.Remove(new DuplicateRemovalRequest(result, [.. selection]));
            Assert.Equal(selection.Count, removal.Removed);
            Assert.All(holiday.Files.Skip(1), file => Assert.False(Machine.Files.FileExists(file.Path)));
            Assert.Equal(selection.Count, RevertService.RevertRun(removal.Run.Id).Restored);
            Assert.All(holiday.Files, file => Assert.True(Machine.Files.FileExists(file.Path)));
        }
    }

    [AvaloniaFact]
    public void A_copy_that_needs_administrator_rights_comes_back_through_the_helper_after_the_question_of_Verlauf()
    {
        // a Mac in memory: two copies of Anna's film, one in a folder of root she may not write
        var (files, commands) = DiskTests.UseMacWithHelper();
        var projects = MachinePath.Combine(Machine.Paths[KnownFolder.UserProfile]!, "Projekte");
        var shared = MachinePath.Combine(projects, "Geteilt");
        var copy = MachinePath.Combine(shared, "film.mov");
        files.AddFile(MachinePath.Combine(projects, "Schnitt", "film.mov"), 5 * MB, _now.AddDays(-3), contentSeed: "film");
        files.AddFile(copy, 5 * MB, _now.AddDays(-1), contentSeed: "film");
        files.SetOwner(shared, new UnixOwner(UnixOwner.RootUserId, 0, Convert.ToInt32("755", 8)));
        var page = new DuplicatesPage();
        var questions = new List<Confirmation>();
        page.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        page.ShowResult(DuplicateService.Search(new DuplicateSearch { Folders = [projects] }));
        page.Toggle(copy, true);
        DiskTests.Run(page.RemoveAsync());
        Assert.False(files.FileExists(copy));

        // "Rückgängig machen": the question of Verlauf, then the helper puts the copy back
        DiskTests.Run(page.UndoAsync());
        Assert.Equal(Confirmation.AdminRevert(1), Assert.Single(questions));
        Assert.Contains(commands.Calls, call => call.Elevated);
        Assert.True(files.FileExists(copy));
        Assert.Equal("Wiederhergestellt: 1 Datei.", page.Message.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_page_searches_shows_groups_with_check_boxes_and_refuses_the_last_copy()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new DuplicatesPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(DuplicateService.DefaultFolders(), page.Folders.Values);
        var search = page.SearchOfForm();
        Assert.Equal(DuplicateCriteria.Size | DuplicateCriteria.Content, search.Criteria);
        Assert.Equal(MB, search.MinimumBytes);
        Assert.True(search.SkipHidden && search.SkipSystem);

        page.ShowResult(DuplicateService.Search(search));
        Dispatcher.UIThread.RunJobs();
        var result = page.Result!;
        Assert.Equal(result.Groups.Count, page.Table.Items.OfType<Controls.TableGroup>().Count());
        Assert.False(page.RemoveButton.IsEnabled);

        page.SelectAllBut(DuplicateKeep.Newest);
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.RemoveButton.IsEnabled);
        var group = result.Groups.First(candidate => candidate.Files.Count == 2);
        var kept = group.Files.Single(file => !page.Selection.Contains(file.Path));
        page.Toggle(kept.Path, true);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("mindestens eine bleibt", page.Message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(kept.Path, page.Selection);

        // filter by kind and search
        page.Toolbar.FilterIndex = (int)FileCategory.Documents + 1;
        Dispatcher.UIThread.RunJobs();
        Assert.All(page.Table.Items.OfType<DuplicateFile>(), file => Assert.Equal(FileCategory.Documents, DiskAnalyzerService.CategoryOf(file.Path)));
        page.Toolbar.FilterIndex = 0;
        page.Toolbar.Search.Text = "Mietvertrag";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, page.Table.Items.OfType<DuplicateFile>().Count());

        // remove and undo
        var chosen = page.Selection.ToList();
        DiskTests.Run(page.RemoveAsync());
        Assert.Contains($"{chosen.Count} Elemente entfernt", page.Message.Text, StringComparison.Ordinal);
        Assert.True(page.UndoButton.IsVisible);
        Assert.All(chosen, path => Assert.False(Machine.Files.FileExists(path)));
        DiskTests.Run(page.UndoAsync());
        Assert.Contains("Wiederhergestellt", page.Message.Text, StringComparison.Ordinal);
        Assert.All(chosen, path => Assert.True(Machine.Files.FileExists(path)));
        Assert.Equal(result.Groups.Count, page.Result!.Groups.Count);
        window.Close();
    }

    [Fact]
    public void A_package_of_macos_is_never_entered_and_nothing_is_taken_out_of_one()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        var memory = (MemoryFileSystem)Machine.Files;
        var pictures = Machine.Paths[KnownFolder.Pictures]!;
        memory.AddFile(MachinePath.Combine(pictures, "Urlaub/IMG_1.HEIC"), 3 * MB, _now.AddDays(-20), contentSeed: "foto");
        memory.AddFile(MachinePath.Combine(pictures, "Photos Library.photoslibrary/originals/A/4F2E.heic"), 3 * MB, _now.AddDays(-2), contentSeed: "foto");
        memory.AddFile(MachinePath.Combine(pictures, "Kopie/IMG_1.HEIC"), 3 * MB, _now.AddDays(-1), contentSeed: "foto");

        var result = DuplicateService.Search(new DuplicateSearch { Folders = [pictures], Criteria = DuplicateCriteria.Content, MinimumBytes = 0 });
        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.DoesNotContain(group.Files, file => file.Path.Contains(".photoslibrary", StringComparison.Ordinal));
        Assert.NotNull(MacPackages.RefusalOf(MachinePath.Combine(pictures, "Photos Library.photoslibrary/originals/A/4F2E.heic")));
        Assert.Null(MacPackages.RefusalOf(MachinePath.Combine(pictures, "Photos Library.photoslibrary")));
        Assert.Null(MacPackages.RefusalOf(@"C:\Users\Anna\Pictures\x.app\y.txt"));
    }

    [Fact]
    public void The_same_folder_under_two_names_is_one_folder_and_a_file_is_never_its_own_other_copy()
    {
        // "D:\Bilder" is another name of the pictures (a subst drive, a junction above it, "\\?\" …): the system leads both to the same files
        File(MachinePath.Combine(Pictures, "a.jpg"), MB, "A", 10);
        _files.Alias = (@"D:\Bilder", Pictures);
        Assert.Equal(MachinePath.Combine(Pictures, "a.jpg"), Machine.Files.FinalPath(@"D:\Bilder\a.jpg"));
        var refused = Assert.Throws<BusinessException>(() => DuplicateService.Validate(new DuplicateSearch { Folders = [Pictures, @"D:\Bilder"] }));
        Assert.Contains("zweimal", refused.Message, StringComparison.Ordinal);

        // a group of one file under two names (an older result, a race): the file is never removed as "a copy"
        var file = new DuplicateFile(MachinePath.Combine(Pictures, "a.jpg"), MB, _now.AddDays(-10), 0);
        var alias = new DuplicateFile(@"D:\Bilder\a.jpg", MB, _now.AddDays(-10), 1);
        var result = new DuplicateResult
        {
            Search = new DuplicateSearch { Folders = [Pictures, @"D:\Bilder"], Criteria = DuplicateCriteria.Content },
            Groups = [new DuplicateGroup("A", [file, alias])],
        };
        var removal = DuplicateService.Remove(new DuplicateRemovalRequest(result, [alias.Path]));
        Assert.Equal(0, removal.Removed);
        Assert.Contains(removal.Items, item => item.Message.Contains("Keine andere Kopie", StringComparison.Ordinal));
        Assert.True(_memory.FileExists(MachinePath.Combine(Pictures, "a.jpg")));
    }

    /// <summary>
    /// A file system that tells which files were opened for reading (everything else goes to the one in memory). <see cref="Alias"/> is another
    /// name of a folder (like a subst drive): every path below it leads to the folder.
    /// </summary>
    private sealed class CountingFileSystem(MemoryFileSystem inner) : IFileSystem
    {
        public List<string> Opened { get; } = [];

        public (string Name, string Folder)? Alias { get; set; }

        public FileEntry? Info(string path) => Back(inner.Info(To(path)), path);

        public bool FileExists(string path) => inner.FileExists(To(path));

        public bool FolderExists(string path) => inner.FolderExists(To(path));

        public string? FinalPath(string path) => inner.FinalPath(To(path));

        public IEnumerable<FileEntry> List(string folder) => inner.List(To(folder)).Select(entry => Back(entry, folder)!);

        public IEnumerable<FileEntry> Enumerate(string folder, bool recursive = true, Action<string, Exception>? onError = null, CancellationToken cancellationToken = default) =>
            inner.Enumerate(To(folder), recursive, onError, cancellationToken).Select(entry => Back(entry, folder)!);

        public long SizeOf(string path, CancellationToken cancellationToken = default) => inner.SizeOf(To(path), cancellationToken);

        public void CreateFolder(string path) => inner.CreateFolder(To(path));

        public void MoveFile(string source, string target) => inner.MoveFile(To(source), To(target));

        public void CopyFile(string source, string target, bool overwrite = false) => inner.CopyFile(To(source), To(target), overwrite);

        public void DeleteFile(string path) => inner.DeleteFile(To(path));

        public bool DeleteEmptyFolder(string path) => inner.DeleteEmptyFolder(To(path));

        public void DeleteFolder(string path) => inner.DeleteFolder(To(path));

        public Stream OpenRead(string path)
        {
            Opened.Add(path);
            return inner.OpenRead(To(path));
        }

        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(To(path));

        public string ReadAllText(string path) => inner.ReadAllText(To(path));

        public void WriteAllBytes(string path, byte[] bytes) => inner.WriteAllBytes(To(path), bytes);

        public void WriteAllText(string path, string text) => inner.WriteAllText(To(path), text);

        public void AppendAllText(string path, string text) => inner.AppendAllText(To(path), text);

        public IReadOnlyList<DriveSpace> Drives() => inner.Drives();

        private string To(string path) => Alias is { } alias && MachinePath.IsAtOrInside(path, alias.Name)
            ? MachinePath.Combine(alias.Folder, MachinePath.AreEqual(path, alias.Name) ? "" : MachinePath.Relative(path, alias.Name))
            : path;

        /// <summary>An entry found through the alias keeps the alias's spelling (the system lists it under the name that was asked).</summary>
        private FileEntry? Back(FileEntry? entry, string asked) =>
            entry is null || Alias is not { } alias || !MachinePath.IsAtOrInside(asked, alias.Name) || !MachinePath.IsAtOrInside(entry.Path, alias.Folder)
                ? entry
                : entry with { Path = MachinePath.Combine(alias.Name, MachinePath.AreEqual(entry.Path, alias.Folder) ? "" : MachinePath.Relative(entry.Path, alias.Folder)) };
    }
}
