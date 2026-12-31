using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;
using static ThixCleaner.Tests.UiLoop;

namespace ThixCleaner.Tests;

/// <summary>
/// "Speicher" (DiskAnalyzerService, DiskPage): the categories by extension and the tree sizes of the biggest folders on a machine in memory and
/// on the demo computers of both systems, links never entered (real files in a sandbox), unreadable folders counted, other volumes left out,
/// the removal in one run into the backup and back, SafetyGuard on the chosen folders (a drive, the Windows folder, the system files), and the page.
/// </summary>
public sealed class DiskTests : IDisposable
{
    private const long KB = 1024;
    private const long MB = 1024 * KB;
    private const long GB = 1024 * MB;

    private readonly TestData _data = new();

    public DiskTests() => Machine.Use(MachineContext.InMemory(OsPlatform.Windows));

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    [Fact]
    public void A_file_gets_its_category_by_its_extension()
    {
        Assert.Equal(FileCategory.Pictures, DiskAnalyzerService.CategoryOf(@"C:\a\IMG_2041.JPG"));
        Assert.Equal(FileCategory.Pictures, DiskAnalyzerService.CategoryOf("/Users/anna/Pictures/IMG_2041.HEIC"));
        Assert.Equal(FileCategory.Music, DiskAnalyzerService.CategoryOf(@"C:\Music\Titel 1.m4a"));
        Assert.Equal(FileCategory.Videos, DiskAnalyzerService.CategoryOf(@"C:\Videos\Trauung.mp4"));
        Assert.Equal(FileCategory.Documents, DiskAnalyzerService.CategoryOf(@"C:\Docs\Steuererklärung 2025.pdf"));
        Assert.Equal(FileCategory.Archives, DiskAnalyzerService.CategoryOf(@"C:\Docs\Fotos-Export.zip"));
        Assert.Equal(FileCategory.Installers, DiskAnalyzerService.CategoryOf(@"C:\Downloads\Win11_24H2_German_x64.iso"));
        Assert.Equal(FileCategory.Installers, DiskAnalyzerService.CategoryOf("/Users/anna/Downloads/Docker.dmg"));
        Assert.Equal(FileCategory.Installers, DiskAnalyzerService.CategoryOf(@"C:\Downloads\VSCodeUserSetup-x64-1.95.3.exe"));
        Assert.Equal(FileCategory.Programs, DiskAnalyzerService.CategoryOf(@"C:\Tools\7z.exe"));
        Assert.Equal(FileCategory.Programs, DiskAnalyzerService.CategoryOf(@"C:\Tools\module.dll"));
        Assert.Equal(FileCategory.Other, DiskAnalyzerService.CategoryOf(@"C:\pagefile.sys"));
        Assert.Equal(FileCategory.Other, DiskAnalyzerService.CategoryOf("/Users/anna/.bashrc"));
        Assert.Equal(FileCategory.Other, DiskAnalyzerService.CategoryOf(@"C:\a\README"));
    }

    [Fact]
    public void A_scan_counts_categories_and_the_tree_size_of_every_folder_on_a_machine_in_memory()
    {
        var home = Machine.Paths[KnownFolder.UserProfile]!;
        var now = DateTimeOffset.UtcNow;
        Files.AddFile(MachinePath.Combine(home, @"Videos\Urlaub\a.mp4"), 300 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Videos\Urlaub\b.mkv"), 200 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Videos\c.mov"), 100 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Pictures\x.jpg"), 4 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Pictures\y.png"), 2 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Documents\z.pdf"), 1 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Downloads\setup.exe"), 50 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Downloads\tool.exe"), 5 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Downloads\photos.zip"), 70 * MB, now);
        Files.AddFile(MachinePath.Combine(home, @"Downloads\data.bin"), 7 * MB, now);
        Files.AddFolder(MachinePath.Combine(home, "Empty"));
        var reports = new List<DiskScanProgress>();

        var scan = DiskAnalyzerService.Scan(home, new SyncProgress<DiskScanProgress>(reports.Add));

        Assert.Equal(739 * MB, scan.TotalBytes);
        Assert.Equal(10, scan.FileCount);
        Assert.Equal(6, scan.FolderCount);
        Assert.False(scan.IsDrive);
        Assert.Equal("Anna", scan.Label);
        Assert.Equal(new CategoryUsage(FileCategory.Videos, 600 * MB, 3), scan.Of(FileCategory.Videos));
        Assert.Equal(new CategoryUsage(FileCategory.Pictures, 6 * MB, 2), scan.Of(FileCategory.Pictures));
        Assert.Equal(new CategoryUsage(FileCategory.Documents, 1 * MB, 1), scan.Of(FileCategory.Documents));
        Assert.Equal(new CategoryUsage(FileCategory.Installers, 50 * MB, 1), scan.Of(FileCategory.Installers));
        Assert.Equal(new CategoryUsage(FileCategory.Programs, 5 * MB, 1), scan.Of(FileCategory.Programs));
        Assert.Equal(new CategoryUsage(FileCategory.Archives, 70 * MB, 1), scan.Of(FileCategory.Archives));
        Assert.Equal(new CategoryUsage(FileCategory.Other, 7 * MB, 1), scan.Of(FileCategory.Other));
        Assert.Equal(0, scan.Of(FileCategory.Music).Files);
        Assert.Equal(Enum.GetValues<FileCategory>().Length, scan.Categories.Count);

        // the biggest folders: the tree size (everything below), biggest first; the root itself is not listed
        Assert.Equal(["Videos", "Urlaub", "Downloads", "Pictures", "Documents", "Empty"], scan.Folders.Select(folder => folder.Name));
        var videos = scan.Folders[0];
        Assert.Equal((600 * MB, 3), (videos.Bytes, videos.Files));
        Assert.Equal(600 * MB, videos.CategoryBytes[(int)FileCategory.Videos]);
        Assert.Equal(home, videos.Folder);
        Assert.Equal(500 * MB, scan.Folders.Single(folder => folder.Name == "Urlaub").Bytes);
        Assert.DoesNotContain(scan.Folders, folder => MachinePath.AreEqual(folder.Path, home));

        // the biggest files, biggest first, with their category and folder; every file may be removed here, the known folders never
        Assert.Equal(["a.mp4", "b.mkv", "c.mov", "photos.zip", "setup.exe"], scan.Files.Take(5).Select(file => file.Name));
        Assert.Equal(FileCategory.Archives, scan.Files[3].Category);
        Assert.Equal(MachinePath.Combine(home, "Downloads"), scan.Files[3].Folder);
        Assert.All(scan.Files, file => Assert.Null(file.Protection));
        Assert.All(scan.Folders.Where(folder => folder.Name is "Urlaub" or "Empty"), folder => Assert.Null(folder.Protection));
        Assert.All(scan.Folders.Where(folder => folder.Name is "Videos" or "Downloads" or "Pictures" or "Documents"),
            folder => Assert.Contains("Ordner des Systems", folder.Protection, StringComparison.Ordinal));
        Assert.Equal(739 * MB, reports[^1].Bytes);
        Assert.Equal(10, reports[^1].Files);
    }

    [Fact]
    public void The_drives_come_with_the_system_drive_first_and_their_names()
    {
        Files.AddDrive(new DriveSpace(@"D:\", "Daten", 931 * GB, 412 * GB));
        Files.AddDrive(new DriveSpace(@"C:\", "Windows", 476 * GB, 61 * GB));
        Files.AddDrive(new DriveSpace(@"E:\", "", 64 * GB, 10 * GB, IsRemovable: true));
        var drives = DiskAnalyzerService.Drives();
        Assert.Equal([@"C:\", @"D:\", @"E:\"], drives.Select(drive => drive.Root));
        Assert.Equal("Windows (C:)", DiskAnalyzerService.LabelOf(drives[0]));
        Assert.Equal("E:", DiskAnalyzerService.LabelOf(drives[2]));
        Assert.Equal(415 * GB, drives[0].UsedBytes);
    }

    [Fact]
    public void A_scan_of_the_Windows_demo_counts_what_it_cannot_read_never_enters_a_link_and_protects_the_system()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var scan = DiskAnalyzerService.Scan(@"C:\");

        Assert.True(scan.IsDrive);
        Assert.Equal("Windows (C:)", scan.Label);
        Assert.True(scan.UnreadableCount >= 3, $"{scan.UnreadableCount} unreadable"); // Windows\Temp, SoftwareDistribution, System Volume Information …
        Assert.Contains(scan.UnreadableFolders, folder => folder.EndsWith("System Volume Information", StringComparison.Ordinal));
        Assert.True(scan.LinkCount >= 1);
        Assert.Contains(scan.Files, file => file.Name == "docker_data.vhdx" && file.Protection is null);
        Assert.True(scan.Of(FileCategory.Videos).Bytes > 20 * GB);
        Assert.True(scan.Of(FileCategory.Music).Files >= 600);

        // the page file and the hibernation file are system files; Program Files and the Windows folder are protected; Downloads are not
        Assert.Contains("System", scan.Files.Single(file => file.Name == "pagefile.sys").Protection, StringComparison.Ordinal);
        Assert.Contains("Programmordner", scan.Folders.Single(folder => folder.Name == "Cyberpunk 2077").Protection, StringComparison.Ordinal);
        Assert.NotNull(scan.Folders.Single(folder => MachinePath.AreEqual(folder.Path, @"C:\Windows")).Protection);
        Assert.Null(scan.Files.Single(file => file.Name == "Win11_24H2_German_x64.iso").Protection);
        Assert.Contains("Ordner des Systems", scan.Folders.Single(folder => MachinePath.AreEqual(folder.Path, @"C:\Users\Anna\Downloads")).Protection, StringComparison.Ordinal);

        // the junction to D:\Filme is listed, never entered: no film of D: is counted on C:
        Assert.DoesNotContain(scan.Files, file => file.Name.StartsWith("Film ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_scan_of_the_Mac_demo_leaves_other_volumes_out_and_follows_no_link()
    {
        Machine.UseDemo(OsPlatform.MacOS);
        var drives = DiskAnalyzerService.Drives();
        Assert.Equal(["/", "/Volumes/Backup"], drives.Select(drive => drive.Root));
        Assert.Equal("Macintosh HD", DiskAnalyzerService.LabelOf(drives[0]));

        var scan = DiskAnalyzerService.Scan("/");
        Assert.True(scan.IsDrive);
        Assert.Contains("/Volumes/Backup", scan.OtherVolumes);
        Assert.DoesNotContain(scan.Files, file => file.Path.StartsWith("/Volumes/", StringComparison.Ordinal));
        Assert.True(scan.TotalBytes < 300 * GB, $"{scan.TotalBytes} counted"); // the 600 GB of the backup volume are not in it
        Assert.Equal("Docker.raw", scan.Files[0].Name);
        Assert.Null(scan.Files[0].Protection);
        Assert.True(scan.LinkCount >= 1); // ~/Projekte → /Volumes/Backup/Projekte
        Assert.True(scan.UnreadableCount >= 1); // /private/var/vm needs administrator rights
        Assert.Contains(scan.Files, file => file.Name.EndsWith(".HEIC", StringComparison.Ordinal) && file.Category == FileCategory.Pictures);
        Assert.Contains(scan.Files, file => file.Name == "Install Adobe Premiere Pro.dmg" && file.Category == FileCategory.Installers);
        Assert.Contains("macOS", scan.Folders.Single(folder => folder.Path == "/System").Protection, StringComparison.Ordinal);

        // a folder of the Mac: the home folder may be chosen, its Library is a folder of the system
        var home = DiskAnalyzerService.Scan("/Users/anna");
        Assert.False(home.IsDrive);
        Assert.Contains("Ordner des Systems", home.Folders.Single(folder => folder.Path == "/Users/anna/Library").Protection, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_in_a_sandbox_of_real_files_is_counted_but_never_entered()
    {
        var home = UseSandbox();
        var outside = Path.Combine(_data.Sandbox, "Outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "big.bin"), new byte[64 * 1024]);
        var videos = Path.Combine(home, "Videos");
        Directory.CreateDirectory(videos);
        File.WriteAllBytes(Path.Combine(videos, "clip.mp4"), new byte[3000]);
        Links.CreateFolderLink(Path.Combine(videos, "Elsewhere"), outside);

        var scan = DiskAnalyzerService.Scan(home);

        Assert.Equal(1, scan.LinkCount);
        Assert.Equal(1, scan.FileCount);
        Assert.Equal(3000, scan.TotalBytes);
        Assert.DoesNotContain(scan.Files, file => file.Name == "big.bin");
        Assert.Contains("Verknüpfung", DiskAnalyzerService.CheckFolder(Path.Combine(videos, "Elsewhere")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outside, "big.bin")));
    }

    [Fact]
    public void A_scan_can_be_cancelled_and_an_unfit_folder_is_refused()
    {
        var home = Machine.Paths[KnownFolder.UserProfile]!;
        Files.AddFile(MachinePath.Combine(home, @"Videos\a.mp4"), MB);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => DiskAnalyzerService.Scan(home, cancellationToken: cancel.Token));

        Assert.Equal("folder", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Scan(@"Videos")).Field);
        Assert.Contains("vollständigen", DiskAnalyzerService.CheckFolder("Videos"), StringComparison.Ordinal);
        Assert.Contains("„..“", DiskAnalyzerService.CheckFolder(home + @"\..\Bob"), StringComparison.Ordinal);
        Assert.Contains("gibt es nicht", DiskAnalyzerService.CheckFolder(@"C:\Nowhere"), StringComparison.Ordinal);
        Assert.Contains("Datei", DiskAnalyzerService.CheckFolder(MachinePath.Combine(home, @"Videos\a.mp4")), StringComparison.Ordinal);
        Assert.Contains("ThixCleaner", DiskAnalyzerService.CheckFolder(Machine.Paths.BackupFolder), StringComparison.Ordinal);
        Files.AddFile(@"C:\Windows\System32\kernel32.dll", MB);
        Files.AddFile(@"C:\Program Files\App\app.exe", MB);
        Assert.Contains("Systemordner", DiskAnalyzerService.CheckFolder(@"C:\Windows\System32"), StringComparison.Ordinal);
        Assert.Contains("Programmordner", DiskAnalyzerService.CheckFolder(@"C:\Program Files\App"), StringComparison.Ordinal);
        Assert.Null(DiskAnalyzerService.CheckFolder(@"C:\")); // a drive may be analyzed
        Assert.Null(DiskAnalyzerService.CheckFolder(@"C:\Windows")); // the Windows folder too – nothing of the system in it is ever removed
    }

    [Fact]
    public void A_removal_goes_into_the_backup_in_one_run_counts_the_scan_down_and_comes_back()
    {
        var home = Machine.Paths[KnownFolder.UserProfile]!;
        var iso = MachinePath.Combine(home, @"Downloads\Win11.iso");
        var clips = MachinePath.Combine(home, @"Videos\Clips");
        Files.AddFile(iso, 500 * MB);
        Files.AddFile(MachinePath.Combine(clips, "a.mp4"), 200 * MB);
        Files.AddFile(MachinePath.Combine(clips, @"Old\b.mp4"), 100 * MB);
        Files.AddFile(MachinePath.Combine(home, @"Videos\keep.mp4"), 50 * MB);
        var scan = DiskAnalyzerService.Scan(home);
        var paths = new[] { iso, clips, MachinePath.Combine(clips, "a.mp4") }; // a file inside a chosen folder goes with the folder

        var plan = DiskAnalyzerService.PlanRemoval(scan, paths);
        Assert.Equal(800 * MB, plan.BackupBytes);
        Assert.False(plan.IsFinal);
        var result = DiskAnalyzerService.Remove(new DiskRemovalRequest(scan, paths) { Plan = plan });

        Assert.Equal(RunKind.DiskCleanup, result.Run.Kind);
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, item => Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true, CleanerId: "disk" }));
        Assert.Equal(800 * MB, result.RemovedBytes);
        Assert.Equal(BackupState.Backed, result.Run.BackupState);
        Assert.False(Files.FileExists(iso));
        Assert.False(Files.FolderExists(clips));
        Assert.True(Files.FileExists(MachinePath.Combine(home, @"Videos\keep.mp4")));
        Assert.DoesNotContain("Anna", result.Run.Summary, StringComparison.Ordinal); // the summary goes to the cloud: never a path

        // the scan is counted down without a new scan
        var after = DiskAnalyzerService.AfterRemoval(scan, result.Items);
        Assert.Equal(50 * MB, after.TotalBytes);
        Assert.Equal(1, after.FileCount);
        Assert.Equal(50 * MB, after.Of(FileCategory.Videos).Bytes);
        Assert.Equal(0, after.Of(FileCategory.Installers).Bytes);
        Assert.Equal(50 * MB, after.Folders.Single(folder => folder.Name == "Videos").Bytes);
        Assert.DoesNotContain(after.Folders, folder => folder.Name is "Clips" or "Old");
        Assert.DoesNotContain(after.Files, file => file.Name is "Win11.iso" or "a.mp4" or "b.mp4");

        // and back
        var revert = RevertService.RevertRun(result.Run.Id);
        Assert.Equal(2, revert.Restored);
        Assert.True(Files.FileExists(iso));
        Assert.True(Files.FileExists(MachinePath.Combine(clips, @"Old\b.mp4")));
        var again = DiskAnalyzerService.AfterRevert(scan, revert);
        Assert.Equal(scan.TotalBytes, again.TotalBytes);
        Assert.Equal(scan.Files.Count, again.Files.Count);
    }

    [Fact]
    public void A_drive_or_the_Windows_folder_as_the_chosen_folder_never_lets_the_system_go()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var drive = DiskAnalyzerService.Scan(@"C:\");
        var iso = drive.Files.Single(file => file.Name == "Win11_24H2_German_x64.iso");

        // the drive itself, the known folders, the program folders, the system and its files: refused before a run starts
        Assert.Contains("Laufwerk", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [@"C:\"]))).Message, StringComparison.Ordinal);
        Assert.Contains("Ordner des Systems", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [@"C:\Windows"]))).Message, StringComparison.Ordinal);
        Assert.Contains("Ordner des Systems", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [@"C:\Users\Anna\Downloads"]))).Message, StringComparison.Ordinal);
        Assert.Contains("System", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [@"C:\pagefile.sys"]))).Message, StringComparison.Ordinal);
        var steam = drive.Folders.Single(folder => folder.Name == "Cyberpunk 2077").Path;
        Assert.Contains("Programmordner", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [steam]))).Message, StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [])));
        Assert.Contains("gehört nicht", Assert.Throws<BusinessException>(() => DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [@"C:\Nowhere\x.txt"]))).Message, StringComparison.Ordinal);

        // a mix: what may go goes, the rest is a skipped item with the reason
        var result = DiskAnalyzerService.Remove(new DiskRemovalRequest(drive, [iso.Path, @"C:\pagefile.sys", @"C:\Windows"]));
        Assert.Equal(1, result.Removed);
        Assert.Equal(2, result.Skipped);
        Assert.Contains(result.Items, item => item.Outcome == RunItemOutcome.Skipped && item.Message.Contains("System", StringComparison.Ordinal));
        Assert.True(Machine.Files.FileExists(@"C:\pagefile.sys"));
        Assert.True(Machine.Files.FileExists(@"C:\Windows\System32\kernel32.dll"));
        Assert.False(Machine.Files.FileExists(iso.Path));

        // the Windows folder as the chosen folder: its system stays, its temporary places need administrator rights and are skipped, not failed
        var windows = DiskAnalyzerService.Scan(@"C:\Windows");
        Assert.All(windows.Folders.Where(folder => folder.Name is "System32" or "WinSxS" or "Prefetch"), folder => Assert.Contains("Systemordner", folder.Protection, StringComparison.Ordinal));
        Assert.Contains("Systemordner", Assert.Throws<BusinessException>(() =>
            DiskAnalyzerService.Remove(new DiskRemovalRequest(windows, [windows.Folders.Single(folder => folder.Name == "System32").Path]))).Message, StringComparison.Ordinal);
        var memoryDump = windows.Files.Single(file => file.Name == "MEMORY.DMP");
        Assert.Null(memoryDump.Protection);
        var dump = DiskAnalyzerService.Remove(new DiskRemovalRequest(windows, [memoryDump.Path]));
        Assert.Equal(RunItemOutcome.Skipped, Assert.Single(dump.Items).Outcome);
        Assert.Contains("Administratorrechte", dump.Items[0].Message, StringComparison.Ordinal);
        Assert.True(Machine.Files.FileExists(memoryDump.Path));
    }

    [Fact]
    public void An_exclusion_and_the_mode_None_are_honoured_by_a_removal()
    {
        var home = Machine.Paths[KnownFolder.UserProfile]!;
        Files.AddFile(MachinePath.Combine(home, @"Documents\Passwörter.kdbx"), 2 * MB);
        Files.AddFile(MachinePath.Combine(home, @"Documents\alt.zip"), 3 * MB);
        ExclusionService.Create(new ExclusionInput("*.kdbx", ExclusionKind.Pattern));
        var scan = DiskAnalyzerService.Scan(home);
        Assert.Contains("Ausgenommen", scan.Files.Single(file => file.Name == "Passwörter.kdbx").Protection, StringComparison.Ordinal);

        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        var zip = scan.Files.Single(file => file.Name == "alt.zip").Path;
        var plan = DiskAnalyzerService.PlanRemoval(scan, [zip]);
        Assert.True(plan.IsFinal);
        var result = DiskAnalyzerService.Remove(new DiskRemovalRequest(scan, [zip]) { Plan = plan });
        Assert.True(result.Items[0] is { Outcome: RunItemOutcome.Removed, BackedUp: false, Revertible: false });
        Assert.Equal(BackupState.None, result.Run.BackupState);
        Assert.True(Files.FileExists(MachinePath.Combine(home, @"Documents\Passwörter.kdbx")));
    }

    [AvaloniaFact]
    public void The_page_shows_the_drives_the_categories_and_the_lists_and_hides_what_does_not_apply()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var page = new DiskPage();
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(page.Scan);
        Assert.False(page.RemoveButton.IsEffectivelyVisible);

        page.ShowResult(DiskAnalyzerService.Scan(@"C:\"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Enum.GetValues<FileCategory>().Length, page.Categories.Bars.Count);
        Assert.Equal(FileCategory.Other, page.Categories.Bars[^1].Category); // "Sonstige" always last
        Assert.False(page.RemoveButton.IsVisible); // the categories are no list
        Assert.Contains("nicht lesbar", page.Message.Text, StringComparison.Ordinal);

        // a category opens its biggest files
        page.ShowCategory(FileCategory.Installers);
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.RemoveButton.IsVisible);
        Assert.All(page.FileTable.Items.OfType<DiskEntry>(), entry => Assert.Equal(FileCategory.Installers, entry.Category));
        Assert.Contains(page.FileTable.Items.OfType<DiskEntry>(), entry => entry.Name == "Win11_24H2_German_x64.iso");

        // a protected entry cannot be removed, a free one can; the search narrows the list
        page.FileToolbar.FilterIndex = 0;
        page.FileToolbar.Search.Text = "pagefile";
        Dispatcher.UIThread.RunJobs();
        var pagefile = Assert.Single(page.FileTable.Items.OfType<DiskEntry>());
        page.FileTable.Select([pagefile]);
        Assert.False(page.RemoveButton.IsEnabled);
        Assert.True(page.RevealButton.IsEnabled);
        page.FileToolbar.Search.Text = "Win11";
        Dispatcher.UIThread.RunJobs();
        page.FileTable.Select([page.FileTable.Items.OfType<DiskEntry>().First()]);
        Assert.True(page.RemoveButton.IsEnabled);

        // the removal: the line of the result and "Rückgängig machen"
        var iso = (DiskEntry)page.FileTable.SelectedItem!;
        Run(page.RemoveAsync([iso.Path]));
        Assert.Contains("1 Element entfernt", page.Message.Text, StringComparison.Ordinal);
        Assert.Contains("in der Sicherung bis", page.Message.Text, StringComparison.Ordinal);
        Assert.True(page.UndoButton.IsVisible);
        Assert.DoesNotContain(page.Scan!.Files, file => file.Path == iso.Path);
        Run(page.UndoAsync());
        Assert.Contains("Wiederhergestellt", page.Message.Text, StringComparison.Ordinal);
        Assert.False(page.UndoButton.IsVisible);
        Assert.Contains(page.Scan!.Files, file => file.Path == iso.Path);
        Assert.True(Machine.Files.FileExists(iso.Path));
        window.Close();
    }

    [AvaloniaFact]
    public void An_item_that_needs_administrator_rights_comes_back_through_the_helper_after_the_question_of_Verlauf()
    {
        // a Mac in memory: Anna's film in a folder of root she may not write – removed as Anna, it can only go back with the rights of root
        var (files, commands) = UseMacWithHelper();
        var projects = MachinePath.Combine(Machine.Paths[KnownFolder.UserProfile]!, "Projekte");
        var shared = MachinePath.Combine(projects, "Geteilt");
        var film = MachinePath.Combine(shared, "film.mov");
        files.AddFile(film, 50 * MB);
        files.SetOwner(shared, new UnixOwner(UnixOwner.RootUserId, 0, Convert.ToInt32("755", 8)));
        var page = new DiskPage();
        var questions = new List<Confirmation>();
        page.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        var window = new Avalonia.Controls.Window { Content = page, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        page.ShowResult(DiskAnalyzerService.Scan(projects));
        Run(page.RemoveAsync([film]));
        Assert.False(files.FileExists(film));

        // "Rückgängig machen": the question of Verlauf, then the helper puts it back (not "nicht – siehe Verlauf" any more)
        Run(page.UndoAsync());
        Assert.Equal(Confirmation.AdminRevert(1), Assert.Single(questions));
        Assert.Contains(commands.Calls, call => call.Elevated);
        Assert.True(files.FileExists(film));
        Assert.Equal("Wiederhergestellt: 1 Element.", page.Message.Text);
        Assert.Contains(page.Scan!.Files, file => file.Path == film);

        // declined: it stays in the backup, and Verlauf can still bring it back
        Run(page.RemoveAsync([film]));
        page.Confirm = _ => Task.FromResult(false);
        var elevatedStarts = commands.Calls.Count(call => call.Elevated);
        Run(page.UndoAsync());
        Assert.Equal(elevatedStarts, commands.Calls.Count(call => call.Elevated));
        Assert.False(files.FileExists(film));
        Assert.Contains("nicht – siehe Verlauf", page.Message.Text, StringComparison.Ordinal);
        var run = HistoryService.LastRun(RunKind.DiskCleanup)!;
        Assert.True(HistoryService.Items(run.Id).Single() is { Revertible: true, Message: RevertService.AdminNeeded });
        window.Close();
    }

    /// <summary>
    /// A Mac in memory with Anna (501) as its user whose elevated helper runs in this process with the rights of root (the person said yes to the
    /// system's prompt).
    /// </summary>
    internal static (MemoryFileSystem Files, ScriptedCommandRunner Commands) UseMacWithHelper()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        var files = (MemoryFileSystem)Machine.Files;
        var commands = (ScriptedCommandRunner)Machine.Commands;
        files.UserId = 501;
        commands.Install("chown", "/usr/sbin/chown");
        commands.Install("chmod", "/bin/chmod");
        commands.Elevated = (_, arguments) =>
        {
            files.IsElevated = true;
            try
            {
                return new ProcessResult(ElevationService.ExecuteJobFile(arguments[1], arguments[2]), "", "");
            }
            finally
            {
                files.IsElevated = false;
            }
        };
        return (files, commands);
    }

    /// <summary>Waits for a task of the page, letting the dispatcher run (the page continues on the UI thread).</summary>
    internal static void Run(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            RunFor(TimeSpan.FromMilliseconds(5));
        }

        Dispatcher.UIThread.RunJobs();
        task.GetAwaiter().GetResult();
    }

    /// <summary>Real files: the machine is this system's with its folders below the sandbox (never this computer's own folders).</summary>
    private string UseSandbox()
    {
        var platform = OperatingSystem.IsMacOS() ? OsPlatform.MacOS : OsPlatform.Windows;
        var paths = KnownPaths.ForSandbox(_data.Sandbox, platform);
        Machine.Use(new MachineContext
        {
            Platform = platform,
            Files = new PhysicalFileSystem(),
            Registry = new MemoryRegistry(),
            Processes = new MemoryProcessList(),
            Commands = new ScriptedCommandRunner(),
            Paths = paths,
        });
        var home = paths[KnownFolder.UserProfile]!;
        Directory.CreateDirectory(home);
        return home;
    }
}

/// <summary>A progress that reports at once on the calling thread (Progress&lt;T&gt; would post to the synchronization context).</summary>
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
