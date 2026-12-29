using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Core.Platform.Mac;

namespace ThixCleaner.Tests;

/// <summary>
/// The machine abstraction (docs/DESIGN.md): paths of both systems, the file system in memory (separators, case, sizes, content, times,
/// attributes, links, rights, files in use, lazy and cancellable enumeration), the real file system in a sandbox (into the backup and back,
/// folders, a junction / symbolic link that is never entered, the name of a restored file whose place is taken), the registry in memory with
/// its snapshot and .reg file, programs and processes, and the demo computers of both systems.
/// </summary>
public sealed class MachineTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Paths_of_both_systems_are_spelled_compared_and_combined_alike_on_every_system()
    {
        Assert.Equal(@"C:\Users\Anna\AppData", MachinePath.Combine(@"C:\Users\Anna\", "AppData"));
        Assert.Equal(@"C:\Users\Anna\Google\Chrome\User Data", MachinePath.Combine(@"c:/Users/Anna", "Google/Chrome/User Data"));
        Assert.Equal("/Users/anna/Library/Caches", MachinePath.Combine("/Users/anna/", "Library", "Caches/"));
        Assert.Equal(@"C:\", MachinePath.GetParent(@"C:\Temp"));
        Assert.Equal("/", MachinePath.GetParent("/Users"));
        Assert.Null(MachinePath.GetParent(@"C:\"));
        Assert.True(MachinePath.IsRoot(@"D:\") && MachinePath.IsRoot("/") && MachinePath.IsRoot(@"\\nas\share"));
        Assert.True(MachinePath.IsInside(@"C:\USERS\anna\x.txt", @"c:\Users\Anna"));
        Assert.False(MachinePath.IsInside(@"C:\Users\Annabel\x.txt", @"C:\Users\Anna"));
        Assert.False(MachinePath.IsInside(@"C:\Users\Anna", @"C:\Users\Anna"));
        Assert.Equal(@"B\c.txt", MachinePath.Relative(@"C:\A\B\c.txt", @"C:\A"));
        Assert.True(MachinePath.HasRelativeSegments(@"C:\Temp\..\Windows"));
        Assert.Equal(".tmp", MachinePath.GetExtension("~DF12.TMP".ToLowerInvariant()));
        Assert.True(Wildcard.Matches("*.dmg;*.pkg", "InstallAssistant.PKG"));
        Assert.True(Wildcard.Matches("thumbcache_*.db", "thumbcache_256.db"));
        Assert.False(Wildcard.Matches("thumbcache_*.db", "iconcache_32.db"));
        Assert.True(Wildcard.Matches("f_?????", "f_00012"));
    }

    [Fact]
    public void The_file_system_in_memory_is_separator_agnostic_case_insensitive_and_keeps_sizes_content_times_and_attributes()
    {
        var files = new MemoryFileSystem();
        var written = DateTimeOffset.UtcNow.AddDays(-3);
        files.AddFile(@"C:\Users\Anna\AppData\Local\Temp\a.tmp", 1000, written, attributes: FileAttributes.Hidden);
        files.AddText("C:/users/anna/appdata/local/temp/notes.txt", "Hallo Welt");
        files.AddFile("/Users/anna/Library/Caches/x.cache", 5 * 1024);

        var entry = files.Info(@"c:\users\ANNA\AppData\Local\Temp\A.TMP")!;
        Assert.Equal(@"C:\Users\Anna\AppData\Local\Temp\a.tmp", entry.Path);
        Assert.Equal(1000, entry.Length);
        Assert.Equal(written, entry.LastWriteTime);
        Assert.True(entry.IsHidden && entry.IsFile);
        Assert.Equal("Hallo Welt", files.ReadAllText(@"C:\Users\Anna\AppData\Local\Temp\notes.txt"));
        Assert.Equal(1000, files.ReadAllBytes(@"C:\Users\Anna\AppData\Local\Temp\a.tmp").Length);
        Assert.Equal("/Users/anna/Library/Caches/x.cache", files.Info(@"\Users\anna\Library\Caches\x.cache")!.Path);
        Assert.Equal(1010, files.SizeOf(@"C:\Users"));
        Assert.True(files.FolderExists(@"C:\Users\Anna\AppData"));

        // the same seed gives the same bytes (duplicates), another path other bytes
        files.AddFile(@"C:\a\one.jpg", 4096, contentSeed: "IMG");
        files.AddFile(@"C:\b\two.jpg", 4096, contentSeed: "IMG");
        files.AddFile(@"C:\b\three.jpg", 4096);
        Assert.Equal(files.ReadAllBytes(@"C:\a\one.jpg"), files.ReadAllBytes(@"C:\b\two.jpg"));
        Assert.NotEqual(files.ReadAllBytes(@"C:\a\one.jpg"), files.ReadAllBytes(@"C:\b\three.jpg"));

        files.MoveFile(@"C:\a\one.jpg", @"C:\b\moved.jpg");
        Assert.Null(files.Info(@"C:\a\one.jpg"));
        Assert.Equal(4096, files.Info(@"C:\b\moved.jpg")!.Length);
        Assert.Throws<IOException>(() => files.MoveFile(@"C:\b\moved.jpg", @"C:\b\two.jpg"));
        Assert.True(files.DeleteEmptyFolder(@"C:\a"));
        Assert.False(files.DeleteEmptyFolder(@"C:\b"));
        files.AppendAllText(@"C:\log.txt", "eins\n");
        files.AppendAllText(@"C:\log.txt", "zwei\n");
        Assert.Equal("eins\nzwei\n", files.ReadAllText(@"C:\log.txt"));
    }

    [Fact]
    public void Enumeration_in_memory_is_lazy_cancellable_never_enters_a_link_and_reports_folders_it_may_not_read()
    {
        var files = new MemoryFileSystem();
        files.AddFile(@"C:\Root\a.txt", 1);
        files.AddFile(@"C:\Root\Sub\b.txt", 2);
        files.AddFile(@"C:\Outside\secret.txt", 3);
        files.AddLink(@"C:\Root\ToOutside", @"C:\Outside");
        files.AddFile(@"C:\Root\Admin\c.txt", 4);
        files.NeedsAdmin(@"C:\Root\Admin");

        var denied = new List<string>();
        var entries = files.Enumerate(@"C:\Root", onError: (path, _) => denied.Add(path)).ToList();
        Assert.Contains(entries, entry => entry is { Name: "ToOutside", Kind: FileEntryKind.Link, IsFolderLink: true } && entry.LinkTarget == @"C:\Outside");
        Assert.DoesNotContain(entries, entry => entry.Name == "secret.txt");
        Assert.DoesNotContain(entries, entry => entry.Name == "c.txt");
        Assert.Equal([@"C:\Root\Admin"], denied);
        Assert.Contains(entries, entry => entry.Path == @"C:\Root\Sub\b.txt");
        Assert.Empty(files.Enumerate(@"C:\Root\ToOutside"));
        Assert.Throws<UnauthorizedAccessException>(() => files.List(@"C:\Root\Admin").ToList());

        // with administrator rights the folder can be read
        files.IsElevated = true;
        Assert.Contains(files.Enumerate(@"C:\Root"), entry => entry.Name == "c.txt");
        files.IsElevated = false;

        // lazy: the first entry comes before the rest is read; a cancelled token ends it
        using var cancellation = new CancellationTokenSource();
        var lazy = files.Enumerate(@"C:\Root", cancellationToken: cancellation.Token).GetEnumerator();
        Assert.True(lazy.MoveNext());
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
        {
            while (lazy.MoveNext())
            {
            }
        });

        // a link is removed as a link: what it points to stays
        files.DeleteFile(@"C:\Root\ToOutside");
        Assert.True(files.FileExists(@"C:\Outside\secret.txt"));

        // a file in use cannot be moved or deleted
        files.SetInUse(@"C:\Root\a.txt");
        Assert.Throws<IOException>(() => files.DeleteFile(@"C:\Root\a.txt"));
        Assert.Throws<IOException>(() => files.MoveFile(@"C:\Root\a.txt", @"C:\Root\Sub\a.txt"));
    }

    [Fact]
    public void A_clean_on_real_files_goes_into_the_backup_and_comes_back_with_its_folders_and_a_taken_place_gets_a_new_name()
    {
        var temp = UseSandbox();
        var old = DateTime.UtcNow.AddDays(-3);
        Write(Path.Combine(temp, "a.tmp"), "A", old);
        Write(Path.Combine(temp, "b.log"), "BB", old);
        Write(Path.Combine(temp, "fresh.tmp"), "neu", DateTime.UtcNow);
        Write(Path.Combine(temp, "Setup", "Deep", "c.dat"), "CCC", old);
        Directory.CreateDirectory(Path.Combine(temp, "Setup", "Empty"));

        var cleaner = CleanerCatalog.ById("win.system.temp", Machine.Platform) ?? CleanerCatalog.ById("mac.system.caches")!;
        var rule = FileRule.Below(KnownFolder.UserTemp, minAge: TimeSpan.FromDays(1), removeEmptyFolders: true);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { ProfileName = "Standard" });
        var folderItem = session.RemoveFolder(Path.Combine(temp, "Setup"), temp, ItemOptions.For(cleaner.Id));
        var item = Assert.Single(session.RemoveRule(cleaner, rule));
        var run = session.Complete();

        Assert.Equal(RunItemOutcome.Removed, item.Outcome);
        Assert.Equal(2, item.FileCount);
        Assert.Equal(3, item.Bytes);
        Assert.True(item is { BackedUp: true, Revertible: true, Kind: RunItemKind.Files });
        Assert.False(File.Exists(Path.Combine(temp, "a.tmp")));
        Assert.True(File.Exists(Path.Combine(temp, "fresh.tmp")));
        Assert.False(Directory.Exists(Path.Combine(temp, "Setup")));
        Assert.Equal(RunItemOutcome.Removed, folderItem.Outcome);
        var backup = BackupService.FolderOf(run)!;
        Assert.True(File.Exists(Path.Combine(backup, "journal.json")));
        Assert.True(File.Exists(Path.Combine(backup, "log.txt")));
        Assert.True(File.Exists(Path.Combine(backup, item.BackupPath.Replace('/', Path.DirectorySeparatorChar), "a.tmp")));
        Assert.Equal(BackupState.Backed, run.BackupState);
        Assert.Equal(6, run.RemovedBytes);

        // the place of a.tmp is taken again: the old one comes back next to it
        Write(Path.Combine(temp, "a.tmp"), "new A", DateTime.UtcNow);
        var result = RevertService.RevertRun(run.Id);
        Assert.Equal(2, result.Restored);
        Assert.Equal(BackupState.Restored, result.Run.BackupState);
        Assert.Equal("new A", File.ReadAllText(Path.Combine(temp, "a.tmp")));
        Assert.Equal("A", File.ReadAllText(Path.Combine(temp, "a (wiederhergestellt).tmp")));
        Assert.Equal("BB", File.ReadAllText(Path.Combine(temp, "b.log")));
        Assert.Equal("CCC", File.ReadAllText(Path.Combine(temp, "Setup", "Deep", "c.dat")));
        Assert.True(Directory.Exists(Path.Combine(temp, "Setup", "Empty")));
        Assert.Contains("wiederhergestellt", result.Items.First(restored => restored.Id == item.Id).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_junction_or_symbolic_link_is_removed_as_a_link_and_never_entered()
    {
        var temp = UseSandbox();
        var outside = Path.Combine(_data.Sandbox, "Outside");
        Write(Path.Combine(outside, "keep.txt"), "bleibt", DateTime.UtcNow.AddDays(-30));
        var holder = Path.Combine(temp, "Holder");
        Write(Path.Combine(holder, "own.tmp"), "weg", DateTime.UtcNow.AddDays(-30));
        var link = Path.Combine(holder, "ToOutside");
        Links.CreateFolderLink(link, outside);

        var entries = Machine.Files.Enumerate(temp).ToList();
        Assert.Contains(entries, entry => entry.Path == link && entry.Kind == FileEntryKind.Link);
        Assert.DoesNotContain(entries, entry => entry.Name == "keep.txt");
        Assert.NotNull(SafetyGuard.Check(Path.Combine(link, "keep.txt"), temp));

        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var behind = session.RemoveFile(Path.Combine(link, "keep.txt"), temp);
        var item = session.RemoveFolder(holder, temp);
        var run = session.Complete();
        Assert.Equal(RunItemOutcome.Skipped, behind.Outcome);
        Assert.Contains("Verknüpfung", behind.Message, StringComparison.Ordinal);
        Assert.Equal(RunItemOutcome.Removed, item.Outcome);
        Assert.False(Directory.Exists(holder));
        Assert.Equal("bleibt", File.ReadAllText(Path.Combine(outside, "keep.txt")));

        RevertService.RevertRun(run.Id);
        Assert.Equal(FileEntryKind.Link, Machine.Files.Info(link)!.Kind);
        Assert.Equal("bleibt", File.ReadAllText(Path.Combine(link, "keep.txt")));
        Assert.Equal("weg", File.ReadAllText(Path.Combine(holder, "own.tmp")));
    }

    [FactNotOnLinux("the elevated helper with its checked calls exists on Windows and macOS only")]
    public void The_helper_moves_and_deletes_through_checked_handles_or_descriptors_and_a_folder_swapped_for_a_link_leads_nowhere()
    {
        var temp = UseSandbox();
        var outside = Path.Combine(_data.Sandbox, "Geschützt");
        Write(Path.Combine(outside, "secret.dll"), "geheim", DateTime.UtcNow.AddDays(-30));
        var work = Path.Combine(temp, "Work");
        Write(Path.Combine(work, "a.tmp"), "A", DateTime.UtcNow.AddDays(-30));
        Write(Path.Combine(work, "b.tmp"), "B", DateTime.UtcNow.AddDays(-30));
        Write(Path.Combine(temp, "c.tmp"), "C", DateTime.UtcNow.AddDays(-30));
        Directory.CreateDirectory(Path.Combine(temp, "Empty"));
        var backup = Path.Combine(_data.Sandbox, "backup-items");
        Directory.CreateDirectory(backup);
        // macOS: the temp folder lies below /var/folders, which the system's own link leads to /private/var/folders
        var realWork = OperatingSystem.IsWindows() ? Path.GetFullPath(work) : VerifiedPaths.ThroughSystemLinks(Path.GetFullPath(work));
        Assert.Equal(realWork, Machine.Files.FinalPath(work));

        PhysicalFileSystem.VerifyEveryPath = true;
        try
        {
            // through the handles (Windows) or the descriptors of checked folders (macOS): moved, deleted, an empty folder removed
            Machine.Files.MoveFile(Path.Combine(work, "a.tmp"), Path.Combine(backup, "a.tmp"));
            Assert.Equal("A", File.ReadAllText(Path.Combine(backup, "a.tmp")));
            Assert.False(File.Exists(Path.Combine(work, "a.tmp")));
            Machine.Files.DeleteFile(Path.Combine(temp, "c.tmp"));
            Assert.False(File.Exists(Path.Combine(temp, "c.tmp")));
            Assert.True(Machine.Files.DeleteEmptyFolder(Path.Combine(temp, "Empty")));
            Assert.False(Machine.Files.DeleteEmptyFolder(work));

            // after the check, another program swaps the folder for a link to a protected place: nothing goes through it
            Directory.Move(work, work + "-alt");
            Links.CreateFolderLink(work, outside);
            Assert.NotEqual(realWork, Machine.Files.FinalPath(work));
            Assert.ThrowsAny<Exception>(() => Machine.Files.MoveFile(Path.Combine(work, "secret.dll"), Path.Combine(backup, "secret.dll")));
            Assert.ThrowsAny<Exception>(() => Machine.Files.DeleteFile(Path.Combine(work, "secret.dll")));
            Assert.True(File.Exists(Path.Combine(outside, "secret.dll")));
            Assert.False(File.Exists(Path.Combine(backup, "secret.dll")));

            // the target folder swapped for a link: nothing is written through it either
            var target = Path.Combine(_data.Sandbox, "target");
            Links.CreateFolderLink(target, outside);
            Assert.ThrowsAny<Exception>(() => Machine.Files.MoveFile(Path.Combine(work + "-alt", "b.tmp"), Path.Combine(target, "b.tmp")));
            Assert.False(File.Exists(Path.Combine(outside, "b.tmp")));
            Assert.True(File.Exists(Path.Combine(work + "-alt", "b.tmp")));
        }
        finally
        {
            PhysicalFileSystem.VerifyEveryPath = false;
        }
    }

    [Fact]
    public void On_macOS_the_helper_makes_writes_and_gives_owners_through_descriptors_and_never_through_a_link_swapped_in_after_the_check()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return; // the descriptors of Darwin (openat, F_GETPATH, fchown …): the macOS job of CI tries them; Windows has its handles above
        }

        var temp = UseSandbox();
        var files = Machine.Files;
        var outside = Path.Combine(_data.Sandbox, "Geschützt");
        Write(Path.Combine(outside, "keep.txt"), "bleibt", DateTime.UtcNow);
        Directory.CreateDirectory(Path.Combine(outside, "Inner"));
        var work = Path.Combine(temp, "Work");
        Directory.CreateDirectory(Path.Combine(work, "Inner"));
        var backup = Path.Combine(_data.Sandbox, "backups", "run");
        var me = ElevationCheck.CurrentUserId()!.Value;

        PhysicalFileSystem.VerifyEveryPath = true;
        try
        {
            // folders made level by level, a file written (a new file renamed over the name, nothing left behind), appended to
            var item = Path.Combine(backup, "items", "1");
            files.CreateFolder(Path.Combine(item, "Tool.app", "Contents"));
            Assert.True(Directory.Exists(Path.Combine(item, "Tool.app", "Contents")));
            var record = Path.Combine(item, "Tool.app.owner.json");
            files.WriteAllText(record, "{}");
            files.WriteAllText(record, "{\"Format\":1}");
            Assert.Equal("{\"Format\":1}", File.ReadAllText(record));
            files.AppendAllText(Path.Combine(backup, "log.txt"), "eins\n");
            files.AppendAllText(Path.Combine(backup, "log.txt"), "zwei\n");
            Assert.Equal("eins\nzwei\n", File.ReadAllText(Path.Combine(backup, "log.txt")));
            Assert.Empty(Directory.GetFiles(item, ".thixcleaner-*"));

            // owner and mode of a folder through its own descriptor (the user may give her folder her own ids): never a set-id bit
            var group = files.OwnerOf(Path.Combine(work, "Inner"))!.GroupId;
            files.ChangeFolderOwner(Path.Combine(work, "Inner"), me, group, Convert.ToInt32("6750", 8));
            Assert.Equal(new UnixOwner(me, group, Convert.ToInt32("750", 8)), files.OwnerOf(Path.Combine(work, "Inner")));
            files.ChangeFolderOwner(Path.Combine(work, "Inner"), me, mode: Convert.ToInt32("755", 8));
            Assert.Throws<UnauthorizedAccessException>(() => files.ChangeFolderOwner(record, me)); // a file is no folder

            // a file with another name elsewhere (a hard link) or a symbolic link in the place of a file: a write replaces the name, an append
            // is refused – the other file never changes
            Links.CreateHardLink(Path.Combine(outside, "keep.txt"), Path.Combine(backup, "journal.json"));
            files.WriteAllText(Path.Combine(backup, "journal.json"), "neu");
            Links.CreateHardLink(Path.Combine(outside, "keep.txt"), Path.Combine(backup, "hard.log"));
            Assert.Throws<UnauthorizedAccessException>(() => files.AppendAllText(Path.Combine(backup, "hard.log"), "angehängt"));
            File.CreateSymbolicLink(Path.Combine(backup, "linked.json"), Path.Combine(outside, "keep.txt"));
            files.WriteAllText(Path.Combine(backup, "linked.json"), "neu");
            File.CreateSymbolicLink(Path.Combine(backup, "linked.log"), Path.Combine(outside, "keep.txt"));
            Assert.Throws<UnauthorizedAccessException>(() => files.AppendAllText(Path.Combine(backup, "linked.log"), "angehängt"));
            Assert.Equal("bleibt", File.ReadAllText(Path.Combine(outside, "keep.txt")));
            Assert.Equal("neu", File.ReadAllText(Path.Combine(backup, "journal.json")));
            Assert.Null(new FileInfo(Path.Combine(backup, "linked.json")).LinkTarget);

            // between the check and the call another program swaps the folder for a link to a protected place: nothing goes through it
            var protectedMode = File.GetUnixFileMode(Path.Combine(outside, "Inner"));
            Directory.Move(work, work + "-alt");
            Links.CreateFolderLink(work, outside);
            Assert.True(Directory.Exists(Path.Combine(work, "Inner"))); // the path still leads somewhere – through the link
            Assert.Throws<UnauthorizedAccessException>(() => files.ChangeFolderOwner(Path.Combine(work, "Inner"), me, mode: Convert.ToInt32("777", 8)));
            Assert.Throws<UnauthorizedAccessException>(() => files.CreateFolder(Path.Combine(work, "New")));
            Assert.Throws<UnauthorizedAccessException>(() => files.WriteAllText(Path.Combine(work, "record.json"), "{}"));
            Assert.Throws<UnauthorizedAccessException>(() => files.AppendAllText(Path.Combine(work, "keep.txt"), "angehängt"));
            Assert.False(files.DeleteEmptyFolder(Path.Combine(work, "Inner")));
            Assert.Equal(protectedMode, File.GetUnixFileMode(Path.Combine(outside, "Inner")));
            Assert.True(Directory.Exists(Path.Combine(outside, "Inner")));
            Assert.False(Directory.Exists(Path.Combine(outside, "New")));
            Assert.False(File.Exists(Path.Combine(outside, "record.json")));
            Assert.Equal("bleibt", File.ReadAllText(Path.Combine(outside, "keep.txt")));

            // a link above the backup's folder too (the data folder of the user): nothing is made or written through it
            var linkedBackup = Path.Combine(_data.Sandbox, "linked-backups");
            Links.CreateFolderLink(linkedBackup, outside);
            Assert.Throws<UnauthorizedAccessException>(() => files.WriteAllText(Path.Combine(linkedBackup, "items", "2", "x.owner.json"), "{}"));
            Assert.False(Directory.Exists(Path.Combine(outside, "items")));
        }
        finally
        {
            PhysicalFileSystem.VerifyEveryPath = false;
        }
    }

    [Fact]
    public async Task On_macOS_a_small_file_is_read_as_data_only_when_it_is_a_regular_file_of_its_writer_never_a_link_or_a_FIFO()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return; // open with O_NOFOLLOW | O_NONBLOCK and fstat: the macOS job of CI tries them
        }

        var files = new PhysicalFileSystem();
        var me = ElevationCheck.CurrentUserId()!.Value;
        var plain = Path.Combine(_data.Sandbox, "plain.owner.json");
        File.WriteAllText(plain, "{}");

        Assert.Equal("{}"u8.ToArray(), files.ReadPlainFile(plain, 100, [me]));
        Assert.Equal("{}"u8.ToArray(), files.ReadPlainFile(plain, 100));
        Assert.Null(files.ReadPlainFile(plain, 1, [me])); // bigger than a record is
        Assert.Null(files.ReadPlainFile(plain, 100, [me + 1000])); // written by somebody else
        Assert.Null(files.ReadPlainFile(Path.Combine(_data.Sandbox, "missing.json"), 100));

        // a link in its place is not followed, a FIFO is not waited for (it would block the helper), a folder is no file
        var link = Path.Combine(_data.Sandbox, "link.owner.json");
        File.CreateSymbolicLink(link, plain);
        Assert.Null(files.ReadPlainFile(link, 100));
        var fifo = Path.Combine(_data.Sandbox, "fifo.owner.json");
        Links.CreateFifo(fifo);
        var read = Task.Run(() => files.ReadPlainFile(fifo, 100));
        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(10)))); // a FIFO never blocks the reader
        Assert.Null(await read);
        Assert.Null(files.ReadPlainFile(_data.Sandbox, 100));
    }

    [Fact]
    public void On_macOS_the_helpers_move_across_volumes_keeps_bytes_times_and_extended_attributes_never_a_set_id_bit_and_never_overwrites()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return; // the copy through descriptors (fcopyfile, futimens …): the macOS job of CI tries it on one volume, where a rename would do
        }

        const string tag = "info.schmoldt.thixcleaner.test";
        var temp = UseSandbox();
        var work = Path.Combine(temp, "Work");
        var backup = Path.Combine(_data.Sandbox, "backup-items");
        Directory.CreateDirectory(backup);
        var written = new DateTime(2026, 10, 1, 12, 30, 15, DateTimeKind.Utc);
        var tool = Path.Combine(work, "tool");
        Write(tool, "Werkzeug", written);
        File.SetUnixFileMode(tool, (UnixFileMode)Convert.ToInt32("4750", 8));
        Links.SetExtendedAttribute(tool, tag, "Etikett"u8.ToArray());
        var link = Path.Combine(work, "tool-link");
        File.CreateSymbolicLink(link, "tool");
        var me = ElevationCheck.CurrentUserId()!.Value;

        // a symbolic link: made again, pointing where it pointed (never what it points to copied); the original is gone
        MacVerifiedPaths.MoveByCopyForTests(link, Path.Combine(backup, "tool-link"), Machine.Files.Info(link)!);
        Assert.Equal("tool", new FileInfo(Path.Combine(backup, "tool-link")).LinkTarget);
        Assert.Null(Machine.Files.Info(link));

        // a file: its bytes, its write time and extended attributes, its owner and mode – without the set-user-id bit; the original is gone
        var copy = Path.Combine(backup, "tool");
        MacVerifiedPaths.MoveByCopyForTests(tool, copy, Machine.Files.Info(tool)!);
        Assert.Null(Machine.Files.Info(tool));
        Assert.Equal("Werkzeug", File.ReadAllText(copy));
        Assert.Equal(written, File.GetLastWriteTimeUtc(copy));
        Assert.Equal("Etikett"u8.ToArray(), Links.GetExtendedAttribute(copy, tag));
        Assert.Equal((UnixFileMode)Convert.ToInt32("750", 8), File.GetUnixFileMode(copy));
        Assert.Equal(me, Machine.Files.OwnerOf(copy)!.UserId);

        // never over an entry that is there: the copy and the original both stay as they are
        Write(tool, "neu", DateTime.UtcNow);
        IOException? refused = null;
        try
        {
            MacVerifiedPaths.MoveByCopyForTests(tool, copy, Machine.Files.Info(tool)!); // not in a lambda: the platform check sees the guard above
        }
        catch (IOException exception)
        {
            refused = exception;
        }

        Assert.NotNull(refused);
        Assert.Equal("neu", File.ReadAllText(tool));
        Assert.Equal("Werkzeug", File.ReadAllText(copy));
    }

    [Theory]
    [InlineData("/var/folders/20/xy/T/Work", "/private/var/folders/20/xy/T/Work")]
    [InlineData("/tmp", "/private/tmp")]
    [InlineData("/etc/hosts", "/private/etc/hosts")]
    [InlineData("/variable/x", "/variable/x")]
    [InlineData("/Users/anna/Library/Caches", "/Users/anna/Library/Caches")]
    [InlineData("/private/var/log", "/private/var/log")]
    public void The_helper_on_macOS_spells_a_path_through_the_systems_own_links_like_realpath(string path, string expected) =>
        Assert.Equal(expected, VerifiedPaths.ThroughSystemLinks(path));

    [Fact]
    public void The_registry_in_memory_takes_a_snapshot_writes_it_back_and_writes_a_reg_file()
    {
        var registry = new MemoryRegistry();
        const string key = @"HKCU\Software\OldVendor\PhotoTool";
        registry.Seed(key, RegistryValue.String("InstallPath", @"C:\Program Files\OldVendor\PhotoTool"));
        registry.Seed(key, RegistryValue.DWord("Runs", 12));
        registry.Seed(key + @"\Recent", RegistryValue.MultiString("Files", @"C:\a.jpg", @"C:\b.jpg"));
        registry.Seed(key + @"\Recent", RegistryValue.Binary("Window", 1, 2, 255));
        registry.Seed(key, RegistryValue.ExpandString("", "%USERPROFILE%\\Bilder"));

        var snapshot = RegistrySnapshots.Take(registry, "HKEY_CURRENT_USER/Software/oldvendor/phototool")!;
        Assert.Equal(5, snapshot.ValueCount);
        Assert.True(registry.DeleteKey(key));
        Assert.False(registry.KeyExists(key));
        Assert.Empty(registry.Values(key));
        RegistrySnapshots.Restore(registry, snapshot);
        Assert.Equal(12, registry.GetValue(key, "runs")!.Number);
        Assert.Equal([@"C:\a.jpg", @"C:\b.jpg"], registry.GetValue(key + @"\Recent", "Files")!.Lines!);

        var reg = RegistrySnapshots.ToRegFile([snapshot], [(@"HKLM\SOFTWARE\Test", RegistryValue.QWord("Big", 1))]);
        Assert.StartsWith("Windows Registry Editor Version 5.00", reg, StringComparison.Ordinal);
        Assert.Contains(@"[HKEY_CURRENT_USER\Software\OldVendor\PhotoTool]", reg, StringComparison.Ordinal);
        Assert.Contains("\"InstallPath\"=\"C:\\\\Program Files\\\\OldVendor\\\\PhotoTool\"", reg, StringComparison.Ordinal);
        Assert.Contains("\"Runs\"=dword:0000000c", reg, StringComparison.Ordinal);
        Assert.Contains("\"Window\"=hex:01,02,ff", reg, StringComparison.Ordinal);
        Assert.Contains("@=hex(2):", reg, StringComparison.Ordinal);
        Assert.Contains("\"Big\"=hex(b):01,00,00,00,00,00,00,00", reg, StringComparison.Ordinal);

        // HKLM needs administrator rights
        Assert.Throws<UnauthorizedAccessException>(() => registry.SetValue(@"HKLM\SOFTWARE\Test", RegistryValue.DWord("x", 1)));
        registry.IsElevated = true;
        registry.SetValue(@"HKLM\SOFTWARE\Test", RegistryValue.DWord("x", 1));
        Assert.Equal(1, registry.GetValue(@"HKLM\SOFTWARE\Test", "x")!.Number);
    }

    [Fact]
    public async Task Programs_answer_from_their_table_record_every_call_and_processes_are_named_without_exe()
    {
        var commands = new ScriptedCommandRunner();
        commands.Answer("winget", "upgrade", "Name   Id   Version\nFirefox Mozilla.Firefox 133.0\n");
        commands.Answer("winget", "upgrade --id Mozilla.Firefox", "Erfolgreich installiert", 0);
        var lines = new List<string>();
        var list = await commands.RunAsync(@"C:\Users\Anna\AppData\Local\Microsoft\WindowsApps\winget.exe", ["upgrade"], lines.Add);
        Assert.Equal(2, lines.Count);
        Assert.Equal("Erfolgreich installiert", (await commands.RunAsync("winget", ["upgrade", "--id", "Mozilla.Firefox"])).Output);
        Assert.Equal(-1, (await commands.RunAsync("brew", ["outdated"])).ExitCode);
        Assert.Null(commands.Find("brew"));
        Assert.Equal(3, commands.Calls.Count);
        Assert.True(list.Succeeded);
        Assert.Equal(ICommandRunner.DeclinedExitCode, (await commands.RunElevatedAsync("ThixCleaner", ["--elevated-job"])).ExitCode);

        var processes = new MemoryProcessList();
        processes.Start("msedge.exe", "Safari");
        Assert.True(processes.IsRunning("MSEDGE") && processes.IsRunning("msedge.exe") && processes.IsRunning("safari"));
        processes.Stop("msedge");
        Assert.Equal(["Safari"], processes.RunningNames());
    }

    [Theory]
    [InlineData(OsPlatform.Windows)]
    [InlineData(OsPlatform.MacOS)]
    public void The_demo_computer_is_believable_and_the_starter_catalog_finds_its_folders(OsPlatform platform)
    {
        Machine.UseDemo(platform);
        Assert.True(Machine.IsDemo);
        Assert.Equal(platform, Machine.Platform);
        Assert.Equal(platform == OsPlatform.Windows ? "ANNA-PC" : "Annas MacBook Pro", Machine.ComputerName);
        Assert.False(Machine.IsElevated);
        Assert.NotEmpty(Machine.Files.Drives());
        var home = Machine.Paths[KnownFolder.UserProfile]!;
        Assert.Equal(platform == OsPlatform.Windows ? @"C:\Users\Anna" : "/Users/anna", home);
        Assert.True(Machine.Files.SizeOf(home) > 10L * 1024 * 1024 * 1024);

        foreach (var cleaner in CleanerCatalog.For(platform).Where(cleaner => cleaner.Rules.Count > 0))
        {
            var roots = cleaner.Rules.SelectMany(FileRules.Roots).ToList();
            Assert.True(roots.Count > 0, $"{cleaner.Id} finds no folder on the demo");
            var unreadable = 0; // Safari's data without "Festplattenvollzugriff"
            var bytes = cleaner.Rules.SelectMany(rule => FileRules.Roots(rule).SelectMany(root => FileRules.Matches(rule, root, (_, _) => unreadable++))).Sum(entry => entry.Length);
            Assert.True(bytes > 0 || unreadable > 0, $"{cleaner.Id} finds nothing on the demo");
        }

        // the browsers' databases are real SQLite files
        var cookies = platform == OsPlatform.Windows
            ? Machine.Paths.Resolve(KnownFolder.LocalAppData, @"Microsoft\Edge\User Data\Default\Network\Cookies")!
            : Machine.Paths.Resolve(KnownFolder.ApplicationSupport, "Google/Chrome/Default/Cookies")!;
        Assert.Equal("SQLite format 3", Encoding.ASCII.GetString(Machine.Files.ReadAllBytes(cookies), 0, 15));
        Assert.Equal("SQLite format 3", Encoding.ASCII.GetString(Machine.Files.ReadAllBytes(
            Machine.Files.Enumerate(home).First(entry => entry.Name == "places.sqlite").Path), 0, 15));

        if (platform == OsPlatform.Windows)
        {
            Assert.Contains("Spotify", Machine.Registry.Values(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run").Select(value => value.Name));
            Assert.Equal(3, Machine.Registry.GetValue(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "Spotify")!.Bytes![0]);
            Assert.Contains("Mozilla Firefox 133.0 (x64 de)", Machine.Registry.SubKeyNames(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"));
            Assert.True(Machine.Processes.IsRunning("msedge"));
            // the Windows temp needs administrator rights: the scan cannot read it
            var denied = new List<string>();
            _ = Machine.Files.Enumerate(Machine.Paths[KnownFolder.WindowsTemp]!, onError: (path, _) => denied.Add(path)).ToList();
            Assert.Single(denied);
        }
        else
        {
            Assert.Contains(Machine.Files.List(Machine.Paths[KnownFolder.Applications]!), entry => entry.Name == "Google Chrome.app");
            Assert.Contains("com.google.Chrome", Machine.Files.ReadAllText(Machine.Paths.Resolve(KnownFolder.Applications, "Google Chrome.app/Contents/Info.plist")!),
                StringComparison.Ordinal);
            Assert.True(Machine.Files.FolderExists(Machine.Paths.Resolve(KnownFolder.ApplicationSupport, "com.oldvendor.PhotoTool")!));
        }
    }

    [Fact]
    public void The_real_file_system_tells_the_drive_and_free_space_of_a_backup_folder_that_does_not_exist_yet()
    {
        // only read: the volume of the sandbox and its free space (GetVolumePathName + GetDiskFreeSpaceEx, elsewhere statvfs)
        var files = new PhysicalFileSystem();
        var drive = files.DriveOf(Path.Combine(_data.Sandbox, "ThixCleaner", "backups"));
        Assert.NotNull(drive);
        Assert.True(MachinePath.IsAtOrInside(_data.Sandbox, drive.Root), drive.Root);
        Assert.InRange(drive.FreeBytes, 1, drive.TotalBytes);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Path.GetPathRoot(_data.Sandbox), drive.Root, ignoreCase: true);
            Assert.Contains(files.Drives(), candidate => MachinePath.AreEqual(candidate.Root, drive.Root));
        }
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
        var temp = paths[KnownFolder.UserTemp]!;
        Directory.CreateDirectory(temp);
        return temp;
    }

    private static void Write(string path, string text, DateTime writtenUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, writtenUtc);
        File.SetCreationTimeUtc(path, writtenUtc);
    }
}

/// <summary>Links for the sandbox tests: a symbolic link where the system allows it, else (Windows without the right) a junction.</summary>
internal static class Links
{
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint MountPointTag = 0xA0000003;

    public static void CreateFolderLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException)
        {
            // no right to make symbolic links: a junction needs none
        }

        CreateJunction(link, target);
    }

    /// <summary>macOS: a second name of a file (link(2)) – .NET has no call for it.</summary>
    public static void CreateHardLink(string existing, string link)
    {
        if (HardLink(existing, link) != 0)
        {
            throw new IOException($"{link} could not be made ({Marshal.GetLastPInvokeError()}).");
        }
    }

    /// <summary>macOS: a FIFO (mkfifo(2)) – a reader that opens it waits for a writer unless it asks not to.</summary>
    public static void CreateFifo(string path)
    {
        if (MakeFifo(path, 0x1A4) != 0)
        {
            throw new IOException($"{path} could not be made ({Marshal.GetLastPInvokeError()}).");
        }
    }

    /// <summary>macOS: an extended attribute of the entry (setxattr(2)) – .NET has no call for it.</summary>
    public static void SetExtendedAttribute(string path, string name, byte[] value)
    {
        if (SetXattr(path, name, value, (nuint)value.Length, 0, 0) != 0)
        {
            throw new IOException($"{name} could not be set on {path} ({Marshal.GetLastPInvokeError()}).");
        }
    }

    /// <summary>macOS: an extended attribute of the entry (getxattr(2)); null when it has none.</summary>
    public static byte[]? GetExtendedAttribute(string path, string name)
    {
        var buffer = new byte[4096];
        var length = GetXattr(path, name, buffer, (nuint)buffer.Length, 0, 0);
        return length < 0 ? null : buffer[..(int)length];
    }

    private static void CreateJunction(string link, string target)
    {
        Directory.CreateDirectory(link);
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + Path.GetFullPath(target));
        var print = Encoding.Unicode.GetBytes(Path.GetFullPath(target));
        var dataLength = 8 + substitute.Length + 2 + print.Length + 2;
        var buffer = new byte[8 + dataLength];
        using (var writer = new BinaryWriter(new MemoryStream(buffer)))
        {
            writer.Write(MountPointTag);
            writer.Write((ushort)dataLength);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)substitute.Length);
            writer.Write((ushort)(substitute.Length + 2));
            writer.Write((ushort)print.Length);
            writer.Write(substitute);
            writer.Write((ushort)0);
            writer.Write(print);
            writer.Write((ushort)0);
        }

        using var handle = CreateFile(link, GenericWrite, 0, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (!DeviceIoControl(handle, SetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

#pragma warning disable SYSLIB1054 // a test helper: the classic marshaller is fine
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int HardLink([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ushort mode);

    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    private static extern int SetXattr([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[] value,
        nuint size, uint position, int options);

    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint GetXattr([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] value,
        nuint size, uint position, int options);
#pragma warning restore SYSLIB1054
}
