using System.Text.Json;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tests;

/// <summary>
/// The owners of macOS through the backup and back (docs/DESIGN.md › Elevation, <see cref="MacOwnership"/>): what the elevated helper moves gets a
/// record of its owner, group and mode next to it in the backup; a revert of the user never moves an item of another user (it waits for the
/// helper), nor one whose folder the user may not write; the helper puts it back and gives exactly the folders it made again their owner and mode,
/// each opened without a link on the way (never recursive, never a file, never a set-id bit), whatever a record says; a declined prompt leaves
/// the item in the backup; a backup without a record judges by the owners its files kept; an owner that could not be read is never taken for the
/// top's; a record is read only as a regular file of root or of the backup's owner; Windows records nothing. On a Mac in memory (Anna, 501, an
/// administrator) with the helper run in-process; the lstat of this computer is read only in a sandbox (on the Mac of CI; its descriptors:
/// MachineTests).
/// </summary>
public sealed class OwnershipTests : IDisposable
{
    private const int Anna = 501;
    private const string Applications = "/Applications";
    private const string App = "/Applications/Tool.app";
    private const string Shared = "/Library/Application Support/Shared";

    private static readonly int Mode644 = Convert.ToInt32("644", 8);
    private static readonly int Mode755 = Convert.ToInt32("755", 8);
    private static readonly int Mode775 = Convert.ToInt32("775", 8);

    /// <summary>nobody: an id lstat gives as 4294967294, which no record can name.</summary>
    private static readonly UnixOwner Nobody = new(-2, -2, Convert.ToInt32("755", 8));

    private readonly TestData _data = new();

    public OwnershipTests()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.MacOS));
        Files.UserId = Anna;
        // the elevated helper runs in this process with the rights of root (the person said yes)
        Commands.Elevated = (_, arguments) =>
        {
            Files.IsElevated = true;
            try
            {
                return new ProcessResult(ElevationService.ExecuteJobFile(arguments[1], arguments[2]), "", "");
            }
            finally
            {
                Files.IsElevated = false;
            }
        };
    }

    public void Dispose() => _data.Dispose();

    private static MemoryFileSystem Files => (MemoryFileSystem)Machine.Files;

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    private static IReadOnlyList<OwnerChange> OwnerChanges => Files.OwnerChanges;

    [Fact]
    public async Task The_helper_records_owner_group_and_mode_of_an_app_and_what_differs_inside_next_to_it_in_the_backup()
    {
        var (run, item) = await UninstallToolAsync();

        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true, Revertible: true }, item.Message);
        Assert.False(Files.FolderExists(App));
        var folder = BackupService.FolderOf(run)!;
        var file = MacOwnership.FileOf(MachinePath.Combine(folder, item.BackupPath));
        Assert.True(Files.FileExists(file), file);
        Assert.EndsWith("Tool.app.owner.json", file, StringComparison.Ordinal);

        var record = MacOwnership.Load(folder, item)!;
        Assert.Equal(item.Id, record.ItemId);
        Assert.Equal(App, record.Location);
        Assert.Equal(new OwnedEntry { Path = "", Kind = FileEntryKind.Folder, UserId = 0, GroupId = 0, Mode = "0755" }, record.Top);
        // only what differs from the top: a folder of Anna in the group admin, a file of Anna – not the executable of root
        Assert.Equal(2, record.Inside.Count);
        Assert.Contains(new OwnedEntry { Path = "Contents/Helpers", Kind = FileEntryKind.Folder, UserId = Anna, GroupId = UnixOwner.AdminGroupId, Mode = "0775" }, record.Inside);
        Assert.Contains(record.Inside, entry => entry is { Path: "Contents/Resources/user.txt", Kind: FileEntryKind.File, UserId: Anna, GroupId: UnixOwner.StaffGroupId });
        Assert.False(record.Incomplete);
        Assert.DoesNotContain(record.Inside, entry => entry.OwnerUnknown);

        // the record stays in the backup: never in the item of the database (nor the summary the cloud gets)
        var stored = CleanerStore.LoadItems(run.Id).Single(candidate => candidate.Id == item.Id);
        Assert.DoesNotContain("UserId", stored.Data ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("0755", JsonSerializer.Serialize(run.ForCloud(), CleanerStore.Json), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_revert_leaves_an_app_of_root_in_the_backup_and_the_helper_puts_it_back_with_its_owner_and_mode()
    {
        var (run, item) = await UninstallToolAsync();
        var changesBefore = OwnerChanges.Count;

        // as the user: nothing of it moves (it would come back as Anna's), it waits for the rights
        var asUser = RevertService.RevertRun(run.Id);
        Assert.Equal([item.Id], asUser.NeedsAdmin);
        Assert.True(asUser.Items.Single() is { Outcome: RunItemOutcome.RestoreFailed, Revertible: true, Message: RevertService.AdminNeeded });
        Assert.False(Files.FolderExists(App));
        Assert.Equal(changesBefore, OwnerChanges.Count);

        // the helper puts it back and gives the folders it made their owner and mode – exactly those, one by one
        var elevated = await RevertService.RevertElevatedAsync(run.Id, asUser.NeedsAdmin);
        var restored = Assert.Single(elevated.Items);
        Assert.True(restored is { Outcome: RunItemOutcome.Restored }, restored.Message);
        Assert.Equal("Wiederhergestellt.", restored.Message);
        Assert.True(Files.FileExists(MachinePath.Combine(App, "Contents/MacOS/Tool")));
        Assert.Equal(BackupState.Restored, elevated.Run.BackupState);

        var changes = OwnerChanges.Skip(changesBefore).ToList();
        AssertChanged(changes, "0:0", "0755", [App, $"{App}/Contents", $"{App}/Contents/MacOS", $"{App}/Contents/Resources"]);
        AssertChanged(changes, $"{Anna}:{UnixOwner.AdminGroupId}", "0775", [$"{App}/Contents/Helpers"]);
        Assert.Equal(5, changes.Count); // one change per folder, nothing else
        Assert.All(changes, change => Assert.True(Files.FolderExists(change.Folder), change.Folder)); // never a file or a link
        AssertDeepestFirst(changes);
        Assert.Equal(new UnixOwner(UnixOwner.RootUserId, 0, Mode755), Files.OwnerOf(App));
        Assert.Equal(new UnixOwner(Anna, UnixOwner.AdminGroupId, Mode775), Files.OwnerOf($"{App}/Contents/Helpers"));

        // what was moved kept its owner by the move itself
        Assert.Equal(UnixOwner.RootUserId, Files.OwnerOf(MachinePath.Combine(App, "Contents/MacOS/Tool"))!.UserId);
        Assert.Equal(Anna, Files.OwnerOf(MachinePath.Combine(App, "Contents/Resources/user.txt"))!.UserId);
    }

    [Fact]
    public async Task The_helper_gives_a_record_no_set_id_bit_no_folder_it_did_not_make_and_ignores_a_record_of_another_item_or_a_link()
    {
        // a forged mode: set-user-id, set-group-id and write for everybody never reach a folder, the sticky bit may
        var (run, item) = await UninstallToolAsync();
        EditRecord(run, item, record => record with { Top = record.Top with { Mode = "7777" } });
        await RevertService.RevertElevatedAsync(run.Id, [item.Id]);
        var modes = OwnerChanges.Where(change => change.Folder == App).Select(change => change.ModeText).ToList();
        Assert.Equal(["1775"], modes);
        Assert.Equal(Convert.ToInt32("1775", 8), Files.OwnerOf(App)!.Mode);
        // the deepest folders first, the item itself last
        Assert.Equal(App, OwnerChanges[^1].Folder);

        // the place was taken meanwhile (installed again): the folders that were there keep their owner, the file goes next to it
        (run, item) = await UninstallToolAsync();
        Files.AddFile(MachinePath.Combine(App, "Contents/MacOS/Tool"), 10);
        var before = OwnerChanges.Count;
        var taken = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);
        Assert.Equal(RunItemOutcome.Restored, taken.Items.Single().Outcome);
        Assert.Contains("(wiederhergestellt)", taken.Items.Single().Message, StringComparison.Ordinal);
        Assert.True(Files.FileExists(MachinePath.Combine(App, "Contents/MacOS/Tool (wiederhergestellt)")));
        var paths = OwnerChanges.Skip(before).Select(change => change.Folder).ToList();
        Assert.DoesNotContain(App, paths);
        Assert.DoesNotContain($"{App}/Contents", paths);
        Assert.DoesNotContain($"{App}/Contents/MacOS", paths);
        Assert.Contains($"{App}/Contents/Resources", paths);

        // a record of another item, and a link where the record lies: not read – nothing is given an owner
        foreach (var forge in new Action<CleanRun, RunItem>[]
                 {
                     (forgedRun, forgedItem) => EditRecord(forgedRun, forgedItem, record => record with { ItemId = Guid.NewGuid() }),
                     (forgedRun, forgedItem) =>
                     {
                         var file = MacOwnership.FileOf(MachinePath.Combine(BackupService.FolderOf(forgedRun)!, forgedItem.BackupPath));
                         Files.DeleteFile(file);
                         Files.AddLink(file, "/private/etc/sudoers", toFolder: false);
                     },
                 })
        {
            Files.DeleteFolder(App);
            (run, item) = await UninstallToolAsync();
            forge(run, item);
            Assert.Null(MacOwnership.Load(BackupService.FolderOf(run)!, item));
            before = OwnerChanges.Count;

            // without a record the user's revert still waits for the helper: the files kept root as their owner (an app of a folder of root)
            var asUser = RevertService.RevertRun(run.Id);
            Assert.Equal([item.Id], asUser.NeedsAdmin);
            var elevated = await RevertService.RevertElevatedAsync(run.Id, asUser.NeedsAdmin);
            Assert.Equal(RunItemOutcome.Restored, elevated.Items.Single().Outcome);
            Assert.Equal(before, OwnerChanges.Count);
        }
    }

    [Fact]
    public async Task A_record_is_read_only_as_a_regular_file_of_root_or_of_the_backups_owner_and_never_bigger_than_a_record_is()
    {
        var (run, item) = await UninstallToolAsync();
        var folder = BackupService.FolderOf(run)!;
        var file = MacOwnership.FileOf(MachinePath.Combine(folder, item.BackupPath));
        Assert.Equal(UnixOwner.RootUserId, Files.OwnerOf(file)!.UserId); // the helper wrote it
        Assert.NotNull(MacOwnership.Load(folder, item));

        // a file of another account in its place: not read; one of Anna, whose backup it is, is
        Files.SetOwner(file, new UnixOwner(502, UnixOwner.StaffGroupId, Mode644));
        Assert.Null(MacOwnership.Load(folder, item));
        Files.SetOwner(file, new UnixOwner(Anna, UnixOwner.StaffGroupId, Mode644));
        Assert.NotNull(MacOwnership.Load(folder, item));

        // bigger than a record ever is: nothing of it is read
        Files.AppendAllText(file, new string(' ', 8 * 1024 * 1024));
        Assert.Null(MacOwnership.Load(folder, item));

        // a folder in its place: no record either
        Files.DeleteFile(file);
        Files.AddFolder(file);
        Assert.Null(MacOwnership.Load(folder, item));
    }

    [Fact]
    public async Task An_owner_that_could_not_be_read_is_recorded_as_unknown_never_as_the_tops_and_is_left_to_the_owner_of_the_restore()
    {
        // inside the app of root a folder and a file of nobody (-2): lstat cannot give their owner
        var (run, item) = await UninstallToolAsync(() =>
        {
            Files.AddFile(MachinePath.Combine(App, "Contents/Nobody/data.bin"), 10);
            Files.SetOwner(MachinePath.Combine(App, "Contents/Nobody"), Nobody, withContents: true);
        });
        var record = MacOwnership.Load(BackupService.FolderOf(run)!, item)!;
        var unknown = record.Inside.Where(entry => entry.OwnerUnknown).ToList();
        Assert.Equal(["Contents/Nobody", "Contents/Nobody/data.bin"], unknown.Select(entry => entry.Path).Order(StringComparer.Ordinal));
        Assert.All(unknown, entry => Assert.Null(entry.ToOwner()));

        // the helper never gives such a folder the top's owner: it stays as the helper made it, and the item says so; the file is not counted
        var before = OwnerChanges.Count;
        var elevated = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);
        var restored = elevated.Items.Single();
        Assert.Equal(RunItemOutcome.Restored, restored.Outcome);
        Assert.True(Files.FileExists(MachinePath.Combine(App, "Contents/Nobody/data.bin")));
        Assert.DoesNotContain($"{App}/Contents/Nobody", OwnerChanges.Skip(before).Select(change => change.Folder));
        Assert.Contains(App, OwnerChanges.Skip(before).Select(change => change.Folder));
        Assert.Contains("Besitzer und Rechte der Ordner ließen sich nicht ganz wiederherstellen.", restored.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("anderen Besitzer", restored.Message, StringComparison.Ordinal);
        Assert.Equal(UnixOwner.RootUserId, Files.OwnerOf(MachinePath.Combine(App, "Contents/Nobody"))!.UserId);

        // Anna's cache out of a folder of root with a folder of nobody inside: alone it never sends her revert to the helper – she puts it back,
        // and the folder is hers, as everything she puts back
        var cache = MachinePath.Combine(Shared, "Cache");
        Files.AddFile(MachinePath.Combine(cache, "Nobody/a.bin"), 1000);
        Files.SetOwner(Shared, new UnixOwner(UnixOwner.RootUserId, UnixOwner.AdminGroupId, Mode775));
        Files.SetOwner(MachinePath.Combine(cache, "Nobody"), Nobody);
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup));
        var cacheItem = session.RemoveFolder(cache, Shared, ItemOptions.For("disk"));
        var cacheRun = session.Complete();
        var cacheFolder = BackupService.FolderOf(cacheRun)!;
        Assert.Contains(MacOwnership.Load(cacheFolder, cacheItem)!.Inside, entry => entry is { Path: "Nobody", Kind: FileEntryKind.Folder, OwnerUnknown: true });
        Assert.False(MacOwnership.NeedsHelper(cacheItem, cacheFolder));

        var reverted = RevertService.RevertRun(cacheRun.Id);

        Assert.Empty(reverted.NeedsAdmin);
        Assert.True(Files.FileExists(MachinePath.Combine(cache, "Nobody/a.bin")));
        Assert.Equal(Anna, Files.OwnerOf(MachinePath.Combine(cache, "Nobody"))!.UserId);
    }

    [Fact]
    public async Task A_folder_swapped_for_a_link_while_the_helper_puts_it_back_is_never_given_an_owner()
    {
        var (run, item) = await UninstallToolAsync();
        Files.AddFolder("/Library/Elsewhere/Contents/Resources");
        var swapped = false;
        Files.BeforeMove = (_, _) =>
        {
            // a process of the user swaps the app folder for a link while the helper fills it
            if (swapped || !Files.FolderExists(App))
            {
                return;
            }

            swapped = true;
            Files.DeleteFolder(App);
            Files.AddLink(App, "/Library/Elsewhere");
        };
        var before = OwnerChanges.Count;

        var elevated = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);

        Assert.True(swapped);
        Assert.Equal(RunItemOutcome.RestoreFailed, elevated.Items.Single().Outcome);
        Assert.Equal(before, OwnerChanges.Count);
        Assert.Equal(Anna, Files.OwnerOf("/Library/Elsewhere/Contents/Resources")!.UserId);
    }

    [Fact]
    public async Task The_helper_changes_a_folder_only_after_every_folder_below_it_so_nothing_handed_over_lies_on_the_way_of_a_later_call()
    {
        // below Anna's folder Helpers lie folders of root: once Helpers is hers, she could move Plugins away and put a folder of her own in its
        // place – so everything below Helpers gets its owner and mode first (and every change opens its folder without following a link)
        Files.AddFile(MachinePath.Combine(App, "Contents/Helpers/Plugins/Deep/deep.bin"), 10);
        var (run, item) = await UninstallToolAsync();
        var before = OwnerChanges.Count;

        var elevated = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);

        Assert.Equal("Wiederhergestellt.", elevated.Items.Single().Message);
        var changes = OwnerChanges.Skip(before).ToList();
        AssertChanged(changes, $"{Anna}:{UnixOwner.AdminGroupId}", "0775", [$"{App}/Contents/Helpers"]);
        AssertChanged(changes, "0:0", "0755",
            [App, $"{App}/Contents", $"{App}/Contents/MacOS", $"{App}/Contents/Resources", $"{App}/Contents/Helpers/Plugins", $"{App}/Contents/Helpers/Plugins/Deep"]);
        AssertDeepestFirst(changes);
        var handedOver = changes.FindIndex(change => change.Folder == $"{App}/Contents/Helpers");
        Assert.DoesNotContain(changes.Skip(handedOver + 1), change => MachinePath.IsInside(change.Folder, $"{App}/Contents/Helpers"));
    }

    [Fact]
    public async Task An_incomplete_record_or_an_entry_it_cannot_give_leaves_those_folders_as_made_says_so_and_a_user_revert_waits_for_the_helper()
    {
        // more entries differed than a record keeps: Helpers (Anna's) is one it does not name – never given the top's owner, root
        var (run, item) = await UninstallToolAsync();
        EditRecord(run, item, record => record with { Incomplete = true, Inside = [.. record.Inside.Where(entry => entry.Kind != FileEntryKind.Folder)] });
        var before = OwnerChanges.Count;

        var elevated = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);

        var restored = elevated.Items.Single();
        Assert.Equal(RunItemOutcome.Restored, restored.Outcome);
        Assert.Contains("Besitzer und Rechte der Ordner ließen sich nicht ganz wiederherstellen.", restored.Message, StringComparison.Ordinal);
        Assert.Equal([App], OwnerChanges.Skip(before).Select(change => change.Folder));

        // an entry with a mode that is no octal number: that folder stays as the helper made it, and the item says so (never a silent skip)
        (run, item) = await UninstallToolAsync();
        EditRecord(run, item, record => record with
        {
            Inside = [.. record.Inside.Select(entry => entry.Kind == FileEntryKind.Folder ? entry with { Mode = "07x5" } : entry)],
        });
        before = OwnerChanges.Count;
        elevated = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);
        Assert.Contains("Besitzer und Rechte der Ordner ließen sich nicht ganz wiederherstellen.", elevated.Items.Single().Message, StringComparison.Ordinal);
        Assert.DoesNotContain($"{App}/Contents/Helpers", OwnerChanges.Skip(before).Select(change => change.Folder));

        // Anna's own folder out of a folder of root she may write: she puts it back herself – unless its record is incomplete
        var cache = MachinePath.Combine(Shared, "Cache");
        Files.AddFile(MachinePath.Combine(cache, "a.bin"), 1000);
        Files.SetOwner(Shared, new UnixOwner(UnixOwner.RootUserId, UnixOwner.AdminGroupId, Mode775));
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup));
        var cacheItem = session.RemoveFolder(cache, Shared, ItemOptions.For("disk"));
        var cacheRun = session.Complete();
        var folder = BackupService.FolderOf(cacheRun)!;
        Assert.Equal(Anna, MacOwnership.Load(folder, cacheItem)!.Top.UserId);
        Assert.False(MacOwnership.NeedsHelper(cacheItem, folder));
        EditRecord(cacheRun, cacheItem, record => record with { Incomplete = true });
        Assert.True(MacOwnership.NeedsHelper(cacheItem, folder));
        Assert.Equal([cacheItem.Id], RevertService.RevertRun(cacheRun.Id).NeedsAdmin);
    }

    [Fact]
    public async Task A_file_that_came_back_with_another_owner_and_a_failing_owner_change_are_said()
    {
        var (run, item) = await UninstallToolAsync();
        // copied across volumes into the backup: the copy belongs to root now
        var copy = MachinePath.Combine(BackupService.FolderOf(run)!, item.BackupPath, "Contents/Resources/user.txt");
        Files.SetOwner(copy, new UnixOwner(UnixOwner.RootUserId, 0, Mode644));
        Files.BeforeOwnerChange = _ => throw new UnauthorizedAccessException("Operation not permitted");

        var elevated = await RevertService.RevertElevatedAsync(run.Id, [item.Id]);

        var restored = elevated.Items.Single();
        Assert.Equal(RunItemOutcome.Restored, restored.Outcome);
        Assert.Contains("1 Datei hat jetzt einen anderen Besitzer als vorher.", restored.Message, StringComparison.Ordinal);
        Assert.Contains("Besitzer und Rechte der Ordner ließen sich nicht ganz wiederherstellen.", restored.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_the_user_may_not_write_sends_the_revert_to_the_helper_and_a_declined_prompt_leaves_it_in_the_backup()
    {
        // the user's process removed Anna's cache out of a folder of root (recorded: the top-level item of a folder of root)
        const string vendor = "/Library/Application Support/Vendor";
        var cache = MachinePath.Combine(vendor, "Cache");
        Files.AddFile(MachinePath.Combine(cache, "a.bin"), 1000);
        Files.SetOwner(vendor, new UnixOwner(UnixOwner.RootUserId, 0, Mode755));
        var session = BackupService.BeginRun(new RunStart(RunKind.DiskCleanup));
        var item = session.RemoveFolder(cache, vendor, ItemOptions.For("disk"));
        var run = session.Complete();
        Assert.True(item is { Outcome: RunItemOutcome.Removed, BackedUp: true }, item.Message);
        var record = MacOwnership.Load(BackupService.FolderOf(run)!, item)!;
        Assert.Equal(Anna, record.Top.UserId);

        // Anna's own folder – but /Library/Application Support/Vendor is root's and not open to the group: the helper must put it back
        var asUser = RevertService.RevertRun(run.Id);
        Assert.Equal([item.Id], asUser.NeedsAdmin);
        Assert.False(Files.FolderExists(cache));

        // the person declines: it stays in the backup, still revertible
        Commands.Elevated = null;
        var declined = await RevertService.RevertElevatedAsync(run.Id, asUser.NeedsAdmin);
        Assert.True(declined.Items.Single() is { Outcome: RunItemOutcome.RestoreFailed, Revertible: true, Message: "Administratorrechte abgelehnt." });
        Assert.False(Files.FolderExists(cache));
        Assert.True(Files.FolderExists(MachinePath.Combine(BackupService.FolderOf(run)!, item.BackupPath)));
        Assert.Empty(OwnerChanges);
    }

    [Fact]
    public void Anna_puts_back_her_own_things_herself_also_a_file_of_root_out_of_her_own_caches()
    {
        // her own caches (no record: not a folder of root), one file inside belonged to root (a "sudo" of long ago)
        var caches = Machine.Paths[KnownFolder.LibraryCaches]!;
        var folder = MachinePath.Combine(caches, "com.example.tool");
        Files.AddFile(MachinePath.Combine(folder, "a.cache"), 1000);
        Files.AddFile(MachinePath.Combine(folder, "root.cache"), 1000);
        Files.SetOwner(MachinePath.Combine(folder, "root.cache"), new UnixOwner(UnixOwner.RootUserId, 0, Mode644));
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var item = session.RemoveFolder(folder, caches, ItemOptions.For("mac.system.caches"));
        var run = session.Complete();
        Assert.Null(MacOwnership.Load(BackupService.FolderOf(run)!, item));

        var reverted = RevertService.RevertRun(run.Id);

        Assert.Empty(reverted.NeedsAdmin);
        Assert.Equal(1, reverted.Restored);
        Assert.Equal(UnixOwner.RootUserId, Files.OwnerOf(MachinePath.Combine(folder, "root.cache"))!.UserId);
        Assert.Empty(OwnerChanges);
        Assert.DoesNotContain(Commands.Calls, call => call.Elevated);
    }

    [Fact]
    public void Windows_records_no_owners_and_puts_back_as_before()
    {
        Machine.Use(MachineContext.InMemory(OsPlatform.Windows));
        Files.UserId = Anna; // even with owners played: Windows has none here
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        var folder = MachinePath.Combine(temp, "Setup");
        Files.AddFile(MachinePath.Combine(folder, "a.txt"), 1000);
        Files.SetOwner(temp, new UnixOwner(UnixOwner.RootUserId, 0, Mode755));
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean));
        var item = session.RemoveFolder(folder, temp, ItemOptions.For("win.system.temp"));
        var run = session.Complete();

        Assert.False(Files.FileExists(MacOwnership.FileOf(MachinePath.Combine(BackupService.FolderOf(run)!, item.BackupPath))));
        Assert.False(MacOwnership.NeedsHelper(item, BackupService.FolderOf(run)!));
        var reverted = RevertService.RevertRun(run.Id);
        Assert.Empty(reverted.NeedsAdmin);
        Assert.True(Files.FileExists(MachinePath.Combine(folder, "a.txt")));
        Assert.Empty(Commands.Calls);
        Assert.Empty(OwnerChanges);
    }

    [Fact]
    public void An_owner_is_given_only_to_a_real_folder_without_a_link_on_the_way_never_with_a_set_id_bit_and_only_with_the_rights()
    {
        // the file system in memory plays what the descriptors of the helper do on a Mac (MachineTests try them on real files)
        Files.AddFolder("/Library/Vendor/Real/Inner");
        Files.AddLink("/Library/Vendor/Link", "/Library/Vendor/Real");
        Files.AddFile("/Library/Vendor/file.txt", 10);
        Files.SetOwner("/Library/Vendor", new UnixOwner(UnixOwner.RootUserId, 0, Mode755), withContents: true);

        // as the user: not her folder
        Assert.Throws<UnauthorizedAccessException>(() => Files.ChangeFolderOwner("/Library/Vendor/Real", Anna));

        Files.IsElevated = true;
        Assert.Throws<UnauthorizedAccessException>(() => Files.ChangeFolderOwner("/Library/Vendor/Link", Anna));
        Assert.Throws<UnauthorizedAccessException>(() => Files.ChangeFolderOwner("/Library/Vendor/Link/Inner", Anna));
        Assert.Throws<UnauthorizedAccessException>(() => Files.ChangeFolderOwner("/Library/Vendor/file.txt", Anna));
        Assert.Empty(OwnerChanges);

        Files.ChangeFolderOwner("/Library/Vendor/Real", Anna, UnixOwner.StaffGroupId, Convert.ToInt32("6777", 8));
        Files.ChangeFolderOwner("/Library/Vendor/Real/Inner", Anna);
        Files.IsElevated = false;

        Assert.Equal(new UnixOwner(Anna, UnixOwner.StaffGroupId, Convert.ToInt32("777", 8)), Files.OwnerOf("/Library/Vendor/Real"));
        Assert.Equal(new UnixOwner(Anna, 0, Mode755), Files.OwnerOf("/Library/Vendor/Real/Inner")); // only the owner: group and mode stay
        Assert.Equal(["/Library/Vendor/Real", "/Library/Vendor/Real/Inner"], OwnerChanges.Select(change => change.Folder));
    }

    [Fact]
    public void The_owner_of_this_computer_is_read_with_lstat_only_on_a_Mac()
    {
        // read only, in the sandbox of the test
        var files = new PhysicalFileSystem();
        var file = Path.Combine(_data.Sandbox, "owned.txt");
        File.WriteAllText(file, "owned");
        var link = Path.Combine(_data.Sandbox, "link");
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Null(files.OwnerOf(file));
            Assert.True(files.CanWrite(_data.Sandbox));
            Assert.Throws<PlatformNotSupportedException>(() => files.ChangeFolderOwner(_data.Sandbox, 0));
            return;
        }

        // the layout of Darwin's struct stat: what lstat reads must be what the test set
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        File.CreateSymbolicLink(link, file);
        var owner = files.OwnerOf(file);
        Assert.NotNull(owner);
        Assert.Equal(ElevationCheck.CurrentUserId(), owner.UserId);
        Assert.Equal(Convert.ToInt32("640", 8), owner.Mode);
        var linked = files.OwnerOf(link); // the link is described itself, never its target
        Assert.NotNull(linked);
        Assert.NotEqual(owner.Mode, linked.Mode);
        Assert.Equal(ElevationCheck.CurrentUserId(), files.OwnerOf(_data.Sandbox)?.UserId);
        Assert.Null(files.OwnerOf(Path.Combine(_data.Sandbox, "missing")));
        Assert.True(files.CanWrite(_data.Sandbox));
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// /Applications (root, admin, 0775) with Tool.app of root (wheel, 0755) – a folder of Anna in the group admin (0775) and a file of Anna inside –
    /// removed into the backup by the elevated helper, as the uninstall of an app in /Applications does. <paramref name="arrange"/> changes the app
    /// before.
    /// </summary>
    private static async Task<(CleanRun Run, RunItem Item)> UninstallToolAsync(Action? arrange = null)
    {
        Files.AddFile(MachinePath.Combine(App, "Contents/MacOS/Tool"), 2000);
        Files.AddFile(MachinePath.Combine(App, "Contents/Resources/user.txt"), 10);
        Files.AddFile(MachinePath.Combine(App, "Contents/Helpers/helper"), 10);
        Files.SetOwner(Applications, new UnixOwner(UnixOwner.RootUserId, UnixOwner.AdminGroupId, Mode775));
        Files.SetOwner(App, new UnixOwner(UnixOwner.RootUserId, 0, Mode755), withContents: true);
        Files.SetOwner(MachinePath.Combine(App, "Contents/Helpers"), new UnixOwner(Anna, UnixOwner.AdminGroupId, Mode775));
        Files.SetOwner(MachinePath.Combine(App, "Contents/Resources/user.txt"), new UnixOwner(Anna, UnixOwner.StaffGroupId, Mode644));
        arrange?.Invoke();

        var session = BackupService.BeginRun(new RunStart(RunKind.Programs));
        var options = new ItemOptions { CleanerId = ProgramService.AppCleanerId, Kind = RunItemKind.Program, KeepWhole = true };
        await ElevationService.RunElevatedAsync(session, ElevationService.CreateJob(session, [JobOperation.RemoveFolder(App, Applications, options)]));
        var run = session.Complete();
        return (run, CleanerStore.LoadItems(run.Id).Single(item => item.Kind == RunItemKind.Program));
    }

    private static void EditRecord(CleanRun run, RunItem item, Func<OwnershipRecord, OwnershipRecord> change)
    {
        var file = MacOwnership.FileOf(MachinePath.Combine(BackupService.FolderOf(run)!, item.BackupPath));
        var record = JsonSerializer.Deserialize<OwnershipRecord>(Files.ReadAllText(file), CleanerStore.Json)!;
        Files.WriteAllText(file, JsonSerializer.Serialize(change(record), CleanerStore.ReadableJson));
    }

    /// <summary>Exactly these folders were given that owner and group and that mode.</summary>
    private static void AssertChanged(IReadOnlyList<OwnerChange> changes, string ids, string mode, string[] paths)
    {
        var changed = changes.Where(change => change.Ids == ids && change.ModeText == mode).Select(change => change.Folder);
        Assert.Equal(paths.Order(StringComparer.Ordinal), changed.Order(StringComparer.Ordinal));
    }

    /// <summary>No change reaches a folder below one an earlier change handed over (something of the user's could lie below it by then).</summary>
    private static void AssertDeepestFirst(IReadOnlyList<OwnerChange> changes)
    {
        for (var index = 1; index < changes.Count; index++)
        {
            var later = changes[index].Folder;
            Assert.DoesNotContain(changes.Take(index), earlier => MachinePath.IsInside(later, earlier.Folder));
        }
    }
}
