using Avalonia.Controls;
using Avalonia.Headless;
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
/// "Verlauf" on the demo computers, driven like a person would (headless): the filters Art / Gerät / Sicherung, the search, the order and the
/// pages; the detail of a run with its actions only where they make sense; a whole run and chosen items put back with the outcome of every item
/// (also next to a place that is taken now); a run of another device that only shows its summary; deleting a backup; the protocol with its
/// errors and its export; "Alle Sicherungen löschen"; the history of the Mac demo. Nothing touches this computer: the demo lives in memory.
/// </summary>
public sealed class HistoryTests
{
    /// <summary>"Now" of the demo history (the snapshots' moment).</summary>
    internal static readonly DateTimeOffset Moment = new(2026, 11, 30, 13, 32, 0, TimeSpan.Zero);

    [AvaloniaFact]
    public void The_history_lists_the_runs_of_every_device_with_search_filters_order_and_totals()
    {
        using var data = Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        window.Show(Section.History);
        PageDriver.Settle(window);
        var page = window.HistoryPage;
        var all = HistoryService.Runs(new RunQuery()).Total;
        Assert.True(all >= 7, $"{all} runs");
        Assert.Equal(all, page.Runs.Count);
        Assert.Equal(page.Runs.OrderByDescending(run => run.StartedAt).Select(run => run.Id), page.Runs.Select(run => run.Id));
        Assert.Equal($"{all} Läufe", page.CountText.Text);
        Assert.Equal("6", page.RunsTile.Value); // the run of the other device is not one of this device
        Assert.Equal(Ui.FormatSize(BackupService.TotalBytes()), page.BackupTile.Value);
        Assert.DoesNotContain(RunKind.Leftovers, page.Kinds); // the kind of the other system
        PageDriver.Save(window, "history-list");

        // Gerät: every device, this one, the other one from the cloud
        Assert.Equal(["Alle Geräte", "Dieses Gerät (ANNA-PC)", DemoMachine.MacComputerName], page.Devices);
        page.DeviceFilter.SelectedIndex = 2;
        var remote = Assert.Single(page.Runs);
        Assert.True(remote.IsRemote);
        Assert.Equal($"1 von {all} Läufen", page.CountText.Text);
        page.DeviceFilter.SelectedIndex = 1;
        Assert.Equal(all - 1, page.Runs.Count);
        Assert.DoesNotContain(page.Runs, run => run.IsRemote);
        page.DeviceFilter.SelectedIndex = 0;

        // Art, Sicherung, search, order
        page.Toolbar.FilterIndex = page.Kinds.ToList().IndexOf(RunKind.Registry) + 1;
        Assert.Equal(RunKind.Registry, Assert.Single(page.Runs).Kind);
        page.Toolbar.FilterIndex = 0;
        page.BackupFilter.SelectedIndex = HistoryPage.BackupFilterStates.ToList().IndexOf(BackupState.Expired) + 1;
        Assert.Equal(RunTrigger.Tray, Assert.Single(page.Runs).Trigger);
        page.BackupFilter.SelectedIndex = HistoryPage.BackupFilterStates.ToList().IndexOf(BackupState.PartlyRestored) + 1;
        Assert.Equal(RunKind.Duplicates, Assert.Single(page.Runs).Kind);
        page.BackupFilter.SelectedIndex = 0;
        page.Toolbar.Search.Text = "nur browser";
        PageDriver.Settle(window);
        Assert.Equal(SampleData.BrowserProfile, Assert.Single(page.Runs).ProfileName);
        page.Toolbar.Search.Text = "";
        page.SortBox.SelectedIndex = HistoryPage.Sorts.ToList().IndexOf(RunSort.Largest);
        Assert.Equal(page.Runs.OrderByDescending(run => run.RemovedBytes).Select(run => run.RemovedBytes), page.Runs.Select(run => run.RemovedBytes));
        page.SortBox.SelectedIndex = HistoryPage.Sorts.ToList().IndexOf(RunSort.Oldest);
        Assert.Equal(page.Runs.OrderBy(run => run.StartedAt).Select(run => run.Id), page.Runs.Select(run => run.Id));

        // nothing found: the table says so
        page.Toolbar.Search.Text = "gibt es nicht";
        PageDriver.Settle(window);
        Assert.Empty(page.Runs);
        Assert.Equal(HistoryPage.NothingFoundText, page.Table.EmptyText);

        // the actions below the table: open, revert only for a run that can be reverted
        page.Toolbar.Search.Text = "";
        PageDriver.Settle(window);
        Assert.False(page.OpenButton.IsEnabled);
        page.Table.SelectedItem = page.Runs.Single(run => run.IsRemote);
        Assert.True(page.OpenButton.IsEnabled);
        Assert.False(page.RevertButton.IsEnabled);
        page.Table.SelectedItem = page.Runs.First(RevertService.CanRevert);
        Assert.True(page.RevertButton.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void The_history_pages_long_lists_below_the_table()
    {
        using var data = Demo(OsPlatform.Windows);
        var before = HistoryService.Runs(new RunQuery()).Total;
        for (var index = 0; index < 55; index++)
        {
            var started = Moment.AddDays(-20).AddHours(index);
            CleanerStore.Save(new CleanRun
            {
                Kind = RunKind.Clean,
                DeviceName = "BÜRO-PC",
                StartedAt = started,
                FinishedAt = started.AddMinutes(1),
                RemovedBytes = index * 1000,
                Outcome = RunOutcome.Completed,
                BackupState = BackupState.Expired,
                Summary = "Aus der Cloud",
                IsRemote = true,
                CreateDate = started,
                UpdateDate = started,
            }, SyncState.Synced);
        }

        var window = PageDriver.Open();
        window.Show(Section.History);
        PageDriver.Settle(window);
        var page = window.HistoryPage;
        var total = before + 55;
        Assert.Equal(total, page.Runs.Count);
        Assert.True(page.Table.Pager.IsVisible);
        Assert.Equal($"1–50 von {total}", page.Table.Pager.Text);
        Assert.Equal(50, page.Table.PageItems.Count);
        page.Table.Pager.Page = 1;
        Assert.Equal(total - 50, page.Table.PageItems.Count);
        Assert.Equal(["Alle Geräte", "Dieses Gerät (ANNA-PC)", DemoMachine.MacComputerName, "BÜRO-PC"], page.Devices);

        // the same pages in the business layer
        var second = HistoryService.Runs(new RunQuery { PageSize = 50, Page = 1 });
        Assert.Equal((total - 50, 2, total), (second.Runs.Count, second.PageCount, second.Total));
        var filtered = HistoryService.Runs(new RunQuery { Device = "BÜRO-PC", PageSize = 20, Page = 9, Sort = RunSort.Largest });
        Assert.Equal((2, 15, 55), (filtered.Page, filtered.Runs.Count, filtered.Total)); // a page beyond the end is the last one
        Assert.Equal(14_000, filtered.Runs[0].RemovedBytes);
        window.Close();
    }

    [AvaloniaFact]
    public void A_whole_run_is_reverted_from_its_detail_after_a_question_and_every_item_shows_its_outcome()
    {
        using var data = Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        var morning = HistoryService.LastRun(RunKind.Clean)!;
        window.Show(Section.History);
        window.HistoryPage.ShowRun(morning.Id);
        PageDriver.Settle(window);
        var detail = window.HistoryPage.Detail;
        Assert.Same(detail, window.HistoryPage.Content);
        Assert.Equal("Abgeschlossen", detail.OutcomePill.Word);
        Assert.Equal("ANNA-PC (dieses Gerät)", detail.Facts.ValueOf("Gerät"));
        // "Bereinigt" counts what went (the summary's 5), not the 2 skipped items of the run's 7
        Assert.Equal("5 Elemente", detail.RemovedTile.Detail);
        Assert.Equal(7, morning.ItemCount);
        // one way to write a backup's deadline on the page: "bis 7.12."
        Assert.DoesNotContain(".2026", detail.Facts.ValueOf("Sicherung") ?? "", StringComparison.Ordinal);
        Assert.Contains("Rückgängig machen", detail.Explanation.Text, StringComparison.Ordinal);
        Assert.True(detail.RevertButton.IsVisible);
        Assert.True(detail.ExportButton.IsVisible);
        Assert.True(detail.OpenBackupButton.IsVisible);
        Assert.True(detail.DeleteBackupButton.IsVisible);
        Assert.True(Controls.ActionBar.GetSeparated(detail.DeleteBackupButton));
        Assert.False(detail.RestoreButton.IsVisible);
        PageDriver.Save(window, "history-run");

        // "Nein": nothing happens
        var questions = new List<Confirmation>();
        detail.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(false);
        };
        PageDriver.Complete(detail.RevertRunAsync());
        Assert.Equal(BackupState.Backed, HistoryService.Get(morning.Id)!.BackupState);

        detail.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        PageDriver.Complete(detail.RevertRunAsync());
        PageDriver.Settle(window);
        Assert.Equal("Lauf rückgängig machen?", questions[0].Title);
        Assert.StartsWith($"„{Texts.TitleOf(morning)}“: 4 Elemente (", questions[0].Message, StringComparison.Ordinal); // the $I file goes with its entry
        Assert.Contains("(wiederhergestellt)", questions[0].Message, StringComparison.Ordinal);
        Assert.Contains("Papierkorbs kommt nur ganz zurück", questions[0].Message, StringComparison.Ordinal);
        Assert.False(questions[0].IsDestructive);

        var run = HistoryService.Get(morning.Id)!;
        Assert.Equal(BackupState.Restored, run.BackupState);
        Assert.Equal(0, run.BackedUpBytes);
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(Machine.Paths[KnownFolder.UserTemp]!, "{6F2A9C1B-3D4E-4F50-8A61-B72C83D94E05}", "~DF1.TMP")));
        Assert.Equal("4 Elemente wiederhergestellt.", detail.Message.Text);
        Assert.Same(detail.ItemsTabItem, detail.Tabs.SelectedItem);
        Assert.Equal(5, detail.ShownItems.Count(item => item.Outcome == RunItemOutcome.Restored));
        Assert.Equal(2, detail.ShownItems.Count(item => item.Outcome == RunItemOutcome.Skipped));
        Assert.Equal(5, detail.Items.SelectedItems.Count); // the items that went back are marked
        Assert.Contains("Wiederhergestellt", HistoryService.Protocol(morning.Id), StringComparison.Ordinal);
        PageDriver.Save(window, "history-run-reverted");

        // nothing is left to revert: the actions say so by being gone
        detail.SelectTab(RunDetailView.OverviewTab);
        PageDriver.Settle(window);
        Assert.False(detail.RevertButton.IsVisible);
        Assert.False(detail.DeleteBackupButton.IsVisible);
        Assert.True(detail.ExportButton.IsVisible);
        Assert.Equal("Wiederhergestellt", detail.Facts.ValueOf("Sicherung"));

        // back to the list: the run shows its new state
        detail.BackButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        PageDriver.Settle(window);
        Assert.Equal(BackupState.Restored, window.HistoryPage.Runs.Single(item => item.Id == morning.Id).BackupState);
        window.Close();
    }

    [AvaloniaFact]
    public void Chosen_items_go_back_from_the_items_tab_and_a_taken_place_gets_a_file_next_to_it()
    {
        using var data = Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        var morning = HistoryService.LastRun(RunKind.Clean)!;
        window.Show(Section.History);
        window.HistoryPage.ShowRun(morning.Id, RunDetailView.ItemsTab);
        PageDriver.Settle(window);
        var detail = window.HistoryPage.Detail;
        Assert.Same(detail.ItemsTabItem, detail.Tabs.SelectedItem);
        Assert.Equal("7 Elemente", detail.ItemCount.Text);
        Assert.True(detail.RestoreButton.IsVisible);
        Assert.False(detail.RestoreButton.IsEnabled);
        Assert.False(detail.RevertButton.IsVisible);

        // the filters of the items: Ergebnis (and "Wiederherstellbar"), Art, search, order
        detail.ItemToolbar.FilterIndex = 1;
        Assert.Equal(5, detail.ShownItems.Count);
        Assert.All(detail.ShownItems, item => Assert.True(item.Revertible));
        Assert.Equal("5 von 7 Elementen", detail.ItemCount.Text);
        detail.ItemToolbar.FilterIndex = RunDetailView.OutcomeFilters.ToList().IndexOf(RunItemOutcome.Skipped) + 2;
        Assert.Equal(2, detail.ShownItems.Count);
        detail.ItemToolbar.FilterIndex = 0;
        detail.KindFilter.SelectedIndex = ((IEnumerable<string>)detail.KindFilter.ItemsSource!).ToList().IndexOf("Ordner");
        Assert.Equal(3, detail.ShownItems.Count);
        Assert.All(detail.ShownItems, item => Assert.Equal(RunItemKind.Folder, item.Kind));
        detail.KindFilter.SelectedIndex = 0;
        detail.ItemSort.SelectedIndex = 1;
        Assert.Equal(detail.ShownItems.OrderByDescending(item => item.Bytes).Select(item => item.Id), detail.ShownItems.Select(item => item.Id));
        detail.ItemToolbar.Search.Text = "RZ81KQ4";
        PageDriver.Settle(window);
        var video = Assert.Single(detail.ShownItems);
        detail.ItemToolbar.Search.Text = "";
        detail.ItemSort.SelectedIndex = 0;
        PageDriver.Settle(window);

        // the place of the video is taken now: it comes back next to it
        ((MemoryFileSystem)Machine.Files).AddFile(video.Location, 1234);
        var setup = detail.ShownItems.Single(item => item.Location.EndsWith("vs_setup_bootstrapper_202610201133", StringComparison.Ordinal));
        detail.SetChecked(video.Id, true);
        detail.SetChecked(setup.Id, true);
        detail.SetChecked(detail.ShownItems.First(item => item.Outcome == RunItemOutcome.Skipped).Id, true); // cannot go back: not checked
        Assert.Equal(2, detail.CheckedItems.Count);
        Assert.True(detail.RestoreButton.IsEnabled);
        Assert.Equal("2 Elemente wiederherstellen", ((Controls.IconLabel)detail.RestoreButton.Content!).Text);
        PageDriver.Save(window, "history-items");

        var questions = new List<Confirmation>();
        detail.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        PageDriver.Complete(detail.RestoreCheckedAsync());
        PageDriver.Settle(window);
        Assert.Equal("Ausgewählte wiederherstellen?", Assert.Single(questions).Title);
        Assert.StartsWith("2 Elemente", questions[0].Message, StringComparison.Ordinal);
        var items = HistoryService.Items(morning.Id).ToDictionary(item => item.Id);
        Assert.Equal(RunItemOutcome.Restored, items[video.Id].Outcome);
        Assert.Contains("(wiederhergestellt).mp4", items[video.Id].Message, StringComparison.Ordinal);
        Assert.True(Machine.Files.FileExists(video.Location.Replace("$RZ81KQ4.mp4", "$RZ81KQ4 (wiederhergestellt).mp4", StringComparison.Ordinal)));
        Assert.Equal(1234, Machine.Files.Info(video.Location)!.Length); // what is there now stays
        Assert.Equal(RunItemOutcome.Restored, items[setup.Id].Outcome);
        Assert.Equal(2, items.Values.Count(item => item.Outcome == RunItemOutcome.Removed)); // the video came back with its $I file
        Assert.Equal(BackupState.PartlyRestored, HistoryService.Get(morning.Id)!.BackupState);
        Assert.Equal("2 Elemente wiederhergestellt.", detail.Message.Text);
        Assert.Empty(detail.CheckedItems);
        var info = items.Values.Single(HistoryService.IsCompanion);
        Assert.Equal(new[] { setup.Id, video.Id, info.Id }.Order(), detail.Items.SelectedItems.OfType<RunItem>().Select(item => item.Id).Order());

        // "Alle auswählen" takes what can still go back; a second click lets go
        detail.CheckAllButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2, detail.CheckedItems.Count);
        Assert.Equal("Auswahl aufheben", ((Controls.IconLabel)detail.CheckAllButton.Content!).Text);
        detail.CheckAllButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(detail.CheckedItems);
        window.Close();
    }

    [AvaloniaFact]
    public void A_recycle_bin_entry_is_named_as_it_was_and_goes_back_only_with_its_info_file()
    {
        using var data = Demo(OsPlatform.Windows);
        var morning = HistoryService.LastRun(RunKind.Clean)!;
        var items = HistoryService.Items(morning.Id);
        var video = items.Single(item => item.Location.EndsWith("$RZ81KQ4.mp4", StringComparison.Ordinal));
        var info = items.Single(item => item.Location.EndsWith("$IZ81KQ4.mp4", StringComparison.Ordinal));

        // the name the person knows and where the file was, not "$RZ81KQ4.mp4" in "C:\$Recycle.Bin\S-1-5-21-…"
        var original = HistoryService.OriginalPathOf(video)!;
        Assert.EndsWith(@"\Videos\Bildschirmaufnahme 2026-11-12.mp4", original, StringComparison.Ordinal);
        Assert.Equal(("Bildschirmaufnahme 2026-11-12.mp4", $"Papierkorb · {MachinePath.GetParent(original)}"), Texts.NameOf(video));
        Assert.True(HistoryService.IsCompanion(info));
        Assert.False(HistoryService.IsCompanion(video));
        Assert.Equal(("Angaben zu „Bildschirmaufnahme 2026-11-12.mp4“", "Papierkorb · kommt mit der Datei zurück"), Texts.NameOf(info));
        Assert.Contains(HistoryService.Items(morning.Id, new ItemQuery { Search = "Bildschirmaufnahme" }).Items, item => item.Id == video.Id);

        // the page offers no check box for the $I file; alone it is never put back (an entry without content would be left in the recycle bin)
        var window = PageDriver.Open();
        window.Show(Section.History);
        window.HistoryPage.ShowRun(morning.Id, RunDetailView.ItemsTab);
        PageDriver.Settle(window);
        var detail = window.HistoryPage.Detail;
        detail.SetChecked(info.Id, true);
        Assert.Empty(detail.CheckedItems);
        Assert.Throws<BusinessException>(() => RevertService.RevertItems(morning.Id, [info.Id]));
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(BackupService.FolderOf(morning)!, info.BackupPath)));

        // the entry chosen: both files are back in the recycle bin
        var result = RevertService.RevertItems(morning.Id, [video.Id]);
        Assert.Equal(2, result.Restored);
        Assert.True(Machine.Files.FileExists(video.Location));
        Assert.True(Machine.Files.FileExists(info.Location));
        Assert.Equal("1 Element wiederhergestellt.", Texts.RevertOutcome(result));
        window.Close();
    }

    [AvaloniaFact]
    public void An_item_whose_backup_is_missing_reports_it_and_the_protocol_marks_the_line()
    {
        using var data = Demo(OsPlatform.Windows);
        var morning = HistoryService.LastRun(RunKind.Clean)!;
        var setup = HistoryService.Items(morning.Id).Single(item => item.Location.EndsWith("vs_setup_bootstrapper_202610201133", StringComparison.Ordinal));
        Machine.Files.DeleteFolder(MachinePath.Combine(HistoryService.BackupFolderOf(morning.Id)!, setup.BackupPath));

        var window = PageDriver.Open();
        window.Show(Section.History);
        window.HistoryPage.ShowRun(morning.Id);
        var detail = window.HistoryPage.Detail;
        detail.Confirm = _ => Task.FromResult(true);
        PageDriver.Complete(detail.RevertRunAsync());
        PageDriver.Settle(window);
        Assert.StartsWith("3 wiederhergestellt, 1 nicht", detail.Message.Text, StringComparison.Ordinal); // the $I file counts with its entry
        Assert.Contains("Die Sicherung dieses Elements fehlt.", detail.Message.Text, StringComparison.Ordinal);
        var failed = detail.ShownItems.Single(item => item.Id == setup.Id);
        Assert.Equal(RunItemOutcome.RestoreFailed, failed.Outcome);
        Assert.Equal(BackupState.PartlyRestored, HistoryService.Get(morning.Id)!.BackupState);

        var lines = HistoryActions.ProtocolLines(morning.Id);
        Assert.Contains(lines, line => line.IsError && line.Text.Contains("Nicht wiederhergestellt:", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.IsError && line.Text.Contains("Ende:", StringComparison.Ordinal));
        detail.SelectTab(RunDetailView.ProtocolTab);
        PageDriver.Settle(window);
        Assert.Contains("Nicht wiederhergestellt:", detail.Log.Text, StringComparison.Ordinal);
        var errorLine = detail.Log.Text.Split('\n').ToList().FindIndex(line => line.Contains("Nicht wiederhergestellt:", StringComparison.Ordinal)) + 1;
        Assert.True(detail.Log.IsErrorLine(errorLine));
        Assert.True(detail.ExportButton.IsVisible);
        Assert.False(detail.RevertButton.IsVisible); // only on the overview
        window.Close();
    }

    [AvaloniaFact]
    public void A_run_of_another_device_shows_only_its_summary_and_cannot_be_reverted_here()
    {
        using var data = Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        window.Show(Section.History);
        window.HistoryPage.ShowRun(DemoMachine.RemoteRunId, RunDetailView.ItemsTab);
        PageDriver.Settle(window);
        var detail = window.HistoryPage.Detail;
        Assert.False(detail.ItemsTabItem.IsVisible);
        Assert.False(detail.ProtocolTabItem.IsVisible);
        Assert.Equal(0, detail.Tabs.SelectedIndex); // "Übersicht": the others are hidden
        Assert.Equal($"{DemoMachine.MacComputerName} (über die Cloud)", detail.Facts.ValueOf("Gerät"));
        Assert.Null(detail.Facts.ValueOf("Sicherungsordner"));
        foreach (var button in new[] { detail.RevertButton, detail.ExportButton, detail.OpenBackupButton, detail.DeleteBackupButton, detail.RestoreButton })
        {
            Assert.False(button.IsVisible);
        }

        Assert.True(detail.BackButton.IsVisible);
        PageDriver.Save(window, "history-remote");

        // the business layer refuses whatever a page would do
        Assert.Throws<BusinessException>(() => RevertService.RevertRun(DemoMachine.RemoteRunId));
        Assert.Throws<BusinessException>(() => BackupService.DeleteBackup(DemoMachine.RemoteRunId));
        Assert.Throws<BusinessException>(() => HistoryActions.ExportText(DemoMachine.RemoteRunId));
        Assert.False(HistoryActions.HasProtocol(DemoMachine.RemoteRunId));
        Assert.Null(HistoryService.BackupFolderOf(DemoMachine.RemoteRunId));
        window.Close();
    }

    [AvaloniaFact]
    public void Deleting_a_backup_frees_the_space_after_a_question_and_the_run_can_no_longer_be_reverted()
    {
        using var data = Demo(OsPlatform.Windows);
        var morning = HistoryService.LastRun(RunKind.Clean)!;
        var window = PageDriver.Open();
        window.Show(Section.History);
        window.HistoryPage.ShowRun(morning.Id);
        var detail = window.HistoryPage.Detail;
        var questions = new List<Confirmation>();
        detail.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        PageDriver.Complete(detail.DeleteBackupAsync());
        PageDriver.Settle(window);
        var question = Assert.Single(questions);
        Assert.True(question.IsDestructive);
        Assert.Contains("nicht mehr rückgängig", question.Message, StringComparison.Ordinal);
        Assert.Contains(Ui.FormatSize(morning.BackedUpBytes), question.Message, StringComparison.Ordinal);

        var run = HistoryService.Get(morning.Id)!;
        Assert.Equal((BackupState.Deleted, 0L), (run.BackupState, run.BackedUpBytes));
        Assert.False(RevertService.CanRevert(run));
        Assert.False(Machine.Files.FolderExists(MachinePath.Combine(HistoryService.BackupFolderOf(morning.Id)!, "items")));
        Assert.StartsWith("Die Sicherung ist gelöscht", detail.Message.Text, StringComparison.Ordinal);
        Assert.False(detail.RevertButton.IsVisible);
        Assert.False(detail.DeleteBackupButton.IsVisible);
        Assert.False(detail.OpenBackupButton.IsVisible);
        Assert.True(detail.ExportButton.IsVisible); // the protocol stays
        Assert.Contains("gelöscht", detail.Explanation.Text, StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => RevertService.RevertRun(morning.Id));
        window.Close();
    }

    [AvaloniaFact]
    public void An_expired_backup_offers_no_revert_and_the_protocol_is_exported_where_the_person_chose()
    {
        using var data = Demo(OsPlatform.Windows);
        var expired = HistoryService.Runs(new RunQuery { Backup = BackupState.Expired }).Runs.Single();
        var window = PageDriver.Open();
        window.Show(Section.History);
        window.HistoryPage.ShowRun(expired.Id);
        PageDriver.Settle(window);
        var detail = window.HistoryPage.Detail;
        Assert.False(detail.RevertButton.IsVisible);
        Assert.False(detail.DeleteBackupButton.IsVisible);
        Assert.False(detail.OpenBackupButton.IsVisible);
        Assert.True(detail.ExportButton.IsVisible);
        Assert.Contains("abgelaufen", detail.Explanation.Text, StringComparison.Ordinal);

        var target = MachinePath.Combine(Machine.Paths[KnownFolder.Documents]!, "Protokoll.txt");
        string? suggested = null;
        detail.ChooseExportPath = name =>
        {
            suggested = name;
            return Task.FromResult<string?>(target);
        };
        PageDriver.Complete(detail.ExportProtocolAsync());
        Assert.Equal($"ThixCleaner-Protokoll-{expired.StartedAt.ToLocalTime():yyyyMMdd-HHmm}.txt", suggested);
        var text = Machine.Files.ReadAllText(target);
        Assert.StartsWith("ThixCleaner – Protokoll: Reinigung vom", text, StringComparison.Ordinal);
        Assert.Contains("Sicherung:       abgelaufen", text, StringComparison.Ordinal);
        Assert.Contains("Ende:", text, StringComparison.Ordinal);
        Assert.Contains(target, detail.Message.Text, StringComparison.Ordinal);

        // never into a protected place; a cancelled dialog does nothing
        detail.ChooseExportPath = _ => Task.FromResult<string?>(@"C:\Windows\System32\Protokoll.txt");
        PageDriver.Complete(detail.ExportProtocolAsync());
        Assert.StartsWith("Dorthin wird nichts geschrieben", detail.Message.Text, StringComparison.Ordinal);
        Assert.False(Machine.Files.FileExists(@"C:\Windows\System32\Protokoll.txt"));
        detail.ChooseExportPath = _ => Task.FromResult<string?>(null);
        PageDriver.Complete(detail.ExportProtocolAsync());
        Assert.StartsWith("Dorthin", detail.Message.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Opening_a_backup_shows_its_folder_and_the_demo_says_where_it_lives()
    {
        using var data = new TestData();
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        var temp = Machine.Paths[KnownFolder.UserTemp]!;
        ((MemoryFileSystem)Machine.Files).AddFile(MachinePath.Combine(temp, "a.tmp"), 1000);
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean) { ProfileName = "Standard" });
        session.RemoveFile(MachinePath.Combine(temp, "a.tmp"), temp, ItemOptions.For("win.system.temp", recreatable: true));
        var run = session.Complete();

        var window = PageDriver.Open();
        window.Show(Section.History);
        window.HistoryPage.ShowRun(run.Id);
        var detail = window.HistoryPage.Detail;
        detail.OpenBackupButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([HistoryService.BackupFolderOf(run.Id)!], opened);
        window.Close();
    }

    [Fact]
    public void All_backups_go_at_once_and_runs_of_other_devices_stay_as_they_are()
    {
        using var data = Demo(OsPlatform.Windows);
        var before = HistoryService.Totals();
        Assert.True(before.RevertibleRuns >= 4);
        var (runs, bytes) = HistoryActions.DeleteAllBackups();
        Assert.Equal((before.RevertibleRuns, before.BackupBytes), (runs, bytes));
        var after = HistoryService.Totals();
        Assert.Equal((0, 0L), (after.RevertibleRuns, after.BackupBytes));
        Assert.Equal(BackupState.Backed, HistoryService.Get(DemoMachine.RemoteRunId)!.BackupState);
        Assert.Null(HistoryService.LastRevertibleRun());
        Assert.Equal((0, 0L), HistoryActions.DeleteAllBackups());
    }

    [AvaloniaFact]
    public void The_history_of_the_mac_demo_has_app_leftovers_and_puts_them_back()
    {
        using var data = Demo(OsPlatform.MacOS);
        var window = PageDriver.Open();
        window.Show(Section.History);
        PageDriver.Settle(window);
        var page = window.HistoryPage;
        Assert.Contains(RunKind.Leftovers, page.Kinds);
        Assert.DoesNotContain(RunKind.Registry, page.Kinds);
        Assert.Equal(["Alle Geräte", $"Dieses Gerät ({DemoMachine.MacComputerName})", DemoMachine.WindowsComputerName], page.Devices);
        var leftovers = page.Runs.Single(run => run.Kind == RunKind.Leftovers);
        page.ShowRun(leftovers.Id);
        var detail = page.Detail;
        Assert.Equal($"{DemoMachine.MacComputerName} (dieses Gerät)", detail.Facts.ValueOf("Gerät"));
        detail.Confirm = _ => Task.FromResult(true);
        PageDriver.Complete(detail.RevertRunAsync());
        PageDriver.Settle(window);
        Assert.Equal("2 Elemente wiederhergestellt.", detail.Message.Text);
        Assert.True(Machine.Files.FolderExists(MachinePath.Combine(Machine.Paths[KnownFolder.ApplicationSupport]!, "com.oldgame.Game")));
        Assert.True(Machine.Files.FileExists(MachinePath.Combine(Machine.Paths[KnownFolder.Preferences]!, "com.oldgame.Game.plist")));
        Assert.Equal(BackupState.Restored, HistoryService.Get(leftovers.Id)!.BackupState);
        PageDriver.Save(window, "history-mac");
        window.Close();
    }

    [AvaloniaFact]
    public void The_explanation_and_the_question_of_a_revert_name_the_rules_that_apply_to_its_items()
    {
        using var data = Demo(OsPlatform.Windows);
        var runs = HistoryService.Runs(new RunQuery()).Runs.Where(run => !run.IsRemote).ToList();
        var morning = HistoryService.LastRun(RunKind.Clean)!;
        var browser = runs.Single(run => run.ProfileName == "Nur Browser");
        var registry = runs.Single(run => run.Kind == RunKind.Registry);

        // until when it goes, and that nothing comes back after the backup expired; only the rules of its own items: a recycle bin entry comes back whole
        var explanation = Texts.RevertExplanation(morning);
        Assert.Contains($"bis {Texts.Until(morning.BackupExpiresAt!.Value)}, dann läuft die Sicherung ab", explanation, StringComparison.Ordinal);
        Assert.Contains("kommt nicht mehr zurück", explanation, StringComparison.Ordinal);
        Assert.Contains("Papierkorbs kommt nur ganz zurück", explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("Registry", explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("Datenbank", explanation, StringComparison.Ordinal);

        // a browser database gets the removed rows back into the database as it is now; what went without a backup does not come back
        Assert.Contains("Datenbank, wie sie jetzt ist", Texts.RevertExplanation(browser), StringComparison.Ordinal);
        var question = RunDetailView.RevertQuestion(browser);
        Assert.Contains("(Lesezeichen, neuerer Verlauf), bleibt", question.Message, StringComparison.Ordinal);
        Assert.Contains("Nicht zurück kommt, was ohne Sicherung entfernt wurde: 3 Elemente.", question.Message, StringComparison.Ordinal);

        // a registry value or key written again since is never overwritten
        Assert.Contains("nie überschrieben", Texts.RevertExplanation(registry), StringComparison.Ordinal);
        Assert.Contains("nie überschrieben", RunDetailView.RevertQuestion(registry).Message, StringComparison.Ordinal);

        // the verb follows the number: one element "kommt … an seinen Platz", several "kommen … an ihren Platz"; the notification after it the same
        var back = HistoryService.Items(morning.Id).Where(Texts.IsChoosable).ToList();
        Assert.Contains("Elemente (", RunDetailView.RevertQuestion(morning).Message, StringComparison.Ordinal);
        Assert.Contains("kommen aus der Sicherung an ihren Platz zurück.", RunDetailView.RevertQuestion(morning).Message, StringComparison.Ordinal);
        Assert.Matches(@"^1 Element \(.+\) kommt aus der Sicherung an seinen Platz zurück\.$", Texts.ComesBack(back.Take(1).ToList()));
        Assert.Equal($"1 Element von „{Texts.TitleOf(morning)}“ ist wieder da.", Texts.AreBack(1, morning));
        Assert.Equal($"3 Elemente von „{Texts.TitleOf(morning)}“ sind wieder da.", Texts.AreBack(3, morning));
    }

    [AvaloniaFact]
    public async Task The_tray_reverts_the_last_run_only_after_the_question_of_Verlauf()
    {
        using var data = Demo(OsPlatform.Windows);
        var last = HistoryService.LastRevertibleRun()!;
        using var tray = new Tray.TrayIcon(App.Instance);
        var questions = new List<Confirmation>();
        tray.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(false);
        };

        // "Abbrechen": nothing goes back; the question is the one of "Rückgängig machen" in Verlauf – which run, what comes back, what cannot
        await tray.RevertLastAsync();
        var asked = Assert.Single(questions);
        Assert.Equal(RunDetailView.RevertQuestion(last), asked);
        Assert.Equal("Lauf rückgängig machen?", asked.Title);
        Assert.Contains($"„{Texts.TitleOf(last)}“", asked.Message, StringComparison.Ordinal);
        Assert.Contains("(wiederhergestellt)", asked.Message, StringComparison.Ordinal);
        Assert.Equal(last.BackupState, HistoryService.Get(last.Id)!.BackupState);

        // "Rückgängig machen": the run goes back
        tray.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        await tray.RevertLastAsync();
        Assert.Equal(2, questions.Count);
        Assert.Contains(HistoryService.Get(last.Id)!.BackupState, new[] { BackupState.Restored, BackupState.PartlyRestored });
    }

    [AvaloniaFact]
    public void The_next_expiry_of_the_backups_is_written_one_way_on_every_page()
    {
        using var data = Demo(OsPlatform.Windows);
        var totals = HistoryService.Totals();
        var expected = $"die nächste Sicherung läuft am {Texts.Until(totals.NextExpiry!.Value)} ab";
        Assert.Equal($" · {expected}", Texts.NextExpiry(totals));
        Assert.Equal("", Texts.NextExpiry(totals with { NextExpiry = null }));

        var window = PageDriver.Open();
        foreach (var show in new Action[] { window.ShowOverview, () => window.Show(Section.History), () => window.ShowSettings(SettingsPage.BackupTab) })
        {
            show();
            PageDriver.Settle(window);
            var texts = PageWindow.Texts(window);
            Assert.Contains(texts, text => text.Contains(expected, StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("die erste", StringComparison.Ordinal));
        }

        window.Close();
    }

    /// <summary>A test on a demo computer with the samples and their history, at the snapshots' moment.</summary>
    internal static TestData Demo(OsPlatform platform)
    {
        var data = new TestData();
        AppClock.Pin(Moment);
        Machine.UseDemo(platform);
        SampleData.Create();
        return data;
    }
}

/// <summary>Opens the main window headless and lets it settle (the tests of "Verlauf", "Profile" and the settings of the cleaning).</summary>
internal static class PageDriver
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXCLEANER_SCREENSHOTS");

    public static MainWindow Open(double width = 1360, double height = 860)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    public static void Settle(Window window)
    {
        for (var round = 0; round < 6; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            RunFor(TimeSpan.FromMilliseconds(10));
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>Runs the dispatcher until the task of a page is done (its question answered by the test), at most ten seconds.</summary>
    public static void Complete(Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            RunFor(TimeSpan.FromMilliseconds(5));
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>A screenshot (kept in THIXCLEANER_SCREENSHOTS when set); a frame must render.</summary>
    public static void Save(Window window, string name)
    {
        Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
