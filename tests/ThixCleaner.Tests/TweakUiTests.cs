using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Dialogs;
using ThixCleaner.Pages;
using static ThixCleaner.Tests.UiLoop;

namespace ThixCleaner.Tests;

/// <summary>
/// The page "Tweaks" (docs/DESIGN.md › Tweaks › The page), driven headless on the demo computers: the menu entry after "Autostart", the toolbar
/// (search, filter, area, order) above the table grouped by area, the states and hints, the choice (never a managed tweak), the confirmation with
/// the exact values, the run with its result, a restart only on a click and the way back, the detail with its tabs and buttons, the policy
/// DisableTweaks and an error of the business layer, the offer of another device, and a run of tweaks in Verlauf. Nothing touches this computer.
/// </summary>
public sealed class TweakUiTests : IDisposable
{
    private const string Advanced = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    private readonly TestData _data = new();

    public TweakUiTests() => TweakService.ExplorerRestartWait = TimeSpan.Zero;

    public void Dispose()
    {
        TweakCatalog.UseForTests(null);
        TweakService.ExplorerRestartWait = TimeSpan.FromSeconds(5);
        _data.Dispose();
    }

    private static ScriptedCommandRunner Commands => (ScriptedCommandRunner)Machine.Commands;

    [AvaloniaFact]
    public void Tweaks_follow_Autostart_in_the_menu_of_both_systems()
    {
        foreach (var platform in new[] { OsPlatform.Windows, OsPlatform.MacOS })
        {
            Machine.UseDemo(platform);
            var menu = MainWindow.MenuSections.ToList();
            Assert.Equal(menu.IndexOf(Section.Startup) + 1, menu.IndexOf(Section.Tweaks));
        }

        var window = PageDriver.Open();
        Assert.Equal("Tweaks", window.NavItems[4].Label);
        window.Show(Section.Tweaks);
        PageDriver.Settle(window);
        Assert.IsType<TweaksPage>(window.CurrentPage);
        Assert.Equal(Section.Tweaks, window.CurrentSection);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_page_lists_the_tweaks_of_the_system_grouped_by_area_with_the_toolbar_above()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);

        // only what this Windows has: every area a heading in its order, the tweak it does not have counted on the tile
        var list = page.List!;
        Assert.Equal(29, list.Available.Count);
        Assert.Equal(1, list.NotAvailable);
        Assert.All(Entries(page), entry => Assert.Equal(OsPlatform.Windows, entry.Tweak.Platform));
        Assert.DoesNotContain(Entries(page), entry => entry.Id == "win.explorer.hide-home");
        var groups = page.Table.Items.OfType<TableGroup>().Select(group => group.Title).ToList();
        Assert.Equal(["Datenschutz", "Startmenü", "Tipps & Werbung", "Explorer", "Kontextmenü", "Taskleiste", "Leistung", "Eingabe"], groups);
        Assert.IsType<TableGroup>(page.Table.Items[0]);
        Assert.Equal("Windows 11 24H2", page.SystemTile.Value);
        Assert.Equal("Build 26100.4349 · 1 nicht verfügbar", page.SystemTile.Detail);
        Assert.Equal("29 Tweaks · 4 geändert", page.CountText.Text);
        Assert.False(page.Table.Pager.IsVisible); // one page

        // the toolbar above the table: search, filter, area, order
        var toolbar = page.Toolbar.Children.Where(child => child.IsVisible).ToList();
        Assert.Equal([page.Toolbar.Search, page.Toolbar.Filter!, page.AreaFilter, page.Toolbar.Sort!], toolbar);
        Assert.Equal(["Alle", "Geändert", "Standard", "Empfohlen"], page.Toolbar.Filter!.Items.Cast<string>());
        Assert.Equal(["Nach Bereich", "Nach Name", "Nach Status"], page.Toolbar.Sort!.Items.Cast<string>());
        Assert.Equal(["Alle Bereiche", .. groups], page.AreaFilter.Items.Cast<string>());

        // the states as words
        string Word(string id) => Texts.StateOf(list.Available.Single(entry => entry.Id == id)).Word;
        Assert.Equal("Geändert", Word("win.contextmenu.classic"));
        Assert.Equal("Teilweise", Word("win.privacy.settings-suggestions"));
        Assert.Equal("Eigener Wert", Word("win.performance.menu-show-delay"));
        Assert.Equal("Standard", Word("win.privacy.tailored-experiences")); // Windows' own 2
        Assert.Equal("Verwaltet", Word("win.privacy.feedback-frequency"));
        Assert.Equal("Standard", Word("win.explorer.file-extensions"));

        // Geändert: applied, in part or with a value of its own
        page.Toolbar.FilterIndex = 1;
        Assert.Equal(["win.privacy.settings-suggestions", "win.contextmenu.classic", "win.taskbar.task-view", "win.performance.menu-show-delay"],
            Entries(page).Select(entry => entry.Id));
        Assert.Equal("4 von 29 Tweaks", page.CountText.Text);
        page.Toolbar.FilterIndex = 2;
        Assert.All(Entries(page), entry => Assert.Equal(TweakState.Default, entry.State));
        page.Toolbar.FilterIndex = 3;
        Assert.Contains(Entries(page), entry => entry.Id == "win.explorer.file-extensions");
        Assert.DoesNotContain(Entries(page), entry => entry.Id is "win.contextmenu.classic" or "win.privacy.feedback-frequency" or "win.privacy.app-launch-tracking");
        page.Toolbar.FilterIndex = 0;

        // the search, the area, the order by name without headings
        page.Toolbar.Search.Text = "endungen";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["win.explorer.file-extensions"], Entries(page).Select(entry => entry.Id));
        Assert.Equal(["Explorer"], page.Table.Items.OfType<TableGroup>().Select(group => group.Title));
        page.Toolbar.Search.Text = "Nichts davon";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(page.Table.Items);
        Assert.Equal(TweaksPage.FilteredOutText, page.Table.EmptyText);
        page.Toolbar.Search.Text = "";
        Dispatcher.UIThread.RunJobs();
        page.AreaFilter.SelectedItem = "Taskleiste";
        Assert.Equal(["win.taskbar.align-left", "win.taskbar.end-task", "win.taskbar.task-view"], Entries(page).Select(entry => entry.Id).Order());
        page.AreaFilter.SelectedIndex = 0;
        page.Toolbar.SortIndex = 1;
        Assert.Empty(page.Table.Items.OfType<TableGroup>());
        var names = Entries(page).Select(entry => entry.Tweak.Name).ToList();
        Assert.Equal(names.Order(StringComparer.Create(new System.Globalization.CultureInfo("de-DE"), true)), names);
        page.Toolbar.SortIndex = 0;
        PageDriver.Settle(window);

        // the hints: when it shows, and no administrator hint where none is needed
        var texts = TextsOf(window);
        Assert.Contains("nach Explorer-Neustart", texts);
        Assert.Contains("nach dem Abmelden", texts);
        Assert.DoesNotContain("Admin", texts);
        PageDriver.Save(window, "tweaks-page");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_tweak_of_HKLM_shows_that_Windows_asks_for_administrator_rights()
    {
        TweakCatalog.UseForTests([.. TweakCatalog.All, MachineTweak]);
        var (page, window) = await OpenAsync(OsPlatform.Windows);
        PageDriver.Settle(window);

        Assert.Contains("Admin", TextsOf(window));
        page.Choose([MachineTweak.Id]);
        var asked = new List<TweakPlan>();
        page.Confirm = plan =>
        {
            asked.Add(plan);
            return Task.FromResult(TweakDecision.Cancel);
        };
        await page.ApplyChosenAsync();
        Assert.True(Assert.Single(asked).NeedsAdmin);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Choosing_never_takes_a_managed_tweak_and_the_buttons_follow_the_choice()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);

        // nothing chosen: Anwenden and "Auf Standard zurücksetzen" wait for a choice, "Auswahl aufheben" is not there
        Assert.True(page.ApplyButton.IsVisible && !page.ApplyButton.IsEnabled);
        Assert.True(page.ResetChosenButton.IsVisible && !page.ResetChosenButton.IsEnabled);
        Assert.False(page.ClearChoiceButton.IsVisible);
        Assert.True(ActionBar.GetSeparated(page.ResetChosenButton)); // the negative one after the gap

        page.Choose(["win.privacy.feedback-frequency"]);
        Assert.Empty(page.Chosen);

        // "Empfohlene auswählen": the recommended ones not applied yet – never an applied or a managed one
        page.ChooseRecommended();
        Assert.Contains("win.explorer.file-extensions", page.Chosen);
        Assert.Contains("win.privacy.tailored-experiences", page.Chosen); // Windows' own 2: standard, still to apply
        Assert.DoesNotContain("win.privacy.feedback-frequency", page.Chosen);
        Assert.DoesNotContain("win.contextmenu.classic", page.Chosen);
        Assert.All(page.Chosen, id => Assert.True(TweakCatalog.ById(id)!.Recommended));
        Assert.EndsWith($"{page.Chosen.Count} ausgewählt", page.CountText.Text);
        Assert.True(page.ApplyButton.IsEnabled);
        Assert.False(page.ChooseRecommendedButton.IsEnabled);
        Assert.True(page.ClearChoiceButton.IsVisible);

        // an applied tweak can only be set back
        page.Choose(["win.contextmenu.classic"]);
        Assert.False(page.ApplyButton.IsEnabled);
        Assert.True(page.ResetChosenButton.IsEnabled);
        page.Choose([]);
        Assert.False(page.ClearChoiceButton.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_confirmation_lists_the_exact_values_and_the_run_shows_its_result_restarts_only_on_a_click_and_goes_back()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);
        page.Choose(["win.explorer.file-extensions", "win.privacy.advertising-id"]);

        // the sheet over the page: every value with "vorher → nachher", the backup, when it shows – "Abbrechen" changes nothing
        var task = page.ApplyChosenAsync();
        PageDriver.Settle(window);
        var sheet = TweakConfirmSheet.Current(page.Host)!;
        Assert.Equal("2 Tweaks anwenden?", Texts.QuestionOf(sheet.Plan));
        Assert.Equal(
        [
            @"HKCU\…\CurrentVersion\AdvertisingInfo › Enabled: 1 → 0",
            @"HKCU\…\Store\AdvertisingInfo › Value: 1 → 0",
            @"HKCU\…\Explorer\Advanced › HideFileExt: 1 → 0",
        ], sheet.Lines);
        Assert.Contains(sheet.Notes, note => note.StartsWith("Jeder Wert davor kommt als Schnappschuss und in registry.reg in die Sicherung", StringComparison.Ordinal));
        // the restart names the tweak that needs it – not the advertising ID, which shows at once
        var restartNote = Assert.Single(sheet.Notes, note => note.Contains("„Explorer neu starten“", StringComparison.Ordinal));
        Assert.StartsWith("„Dateiendungen anzeigen“ zeigt sich nach einem Neustart des Explorers", restartNote, StringComparison.Ordinal);
        Assert.Contains("Kopiervorgänge", restartNote, StringComparison.Ordinal);
        Assert.DoesNotContain(sheet.Notes, note => note.Contains("Administratorrechte", StringComparison.Ordinal));
        Assert.Equal("Anwenden", ((IconLabel)sheet.ConfirmButton!.Content!).Text);
        PageDriver.Save(window, "tweaks-confirm");
        Click(sheet.CancelButton);
        PageDriver.Complete(task);
        Assert.Null(TweakConfirmSheet.Current(page.Host));
        Assert.Equal(1, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(0, TweakRuns());

        // "Anwenden": one run, the result with its restart, "Im Verlauf ansehen" and "Rückgängig machen" – the Explorer is not restarted by itself
        task = page.ApplyChosenAsync();
        PageDriver.Settle(window);
        Click(TweakConfirmSheet.Current(page.Host)!.ConfirmButton!);
        PageDriver.Complete(task);
        var result = page.Result!;
        Assert.Equal(RunKind.Tweak, result.Run.Kind);
        Assert.Equal("2 Tweaks angewendet", result.Run.Summary);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(0, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.NotNull(page.ResultCard);
        Assert.True(page.RestartButton(TweakEffect.ExplorerRestart).IsVisible);
        Assert.False(page.RestartButton(TweakEffect.FinderRestart).IsVisible);
        Assert.True(page.HistoryButton.IsVisible && page.UndoButton.IsVisible && page.BackToListButton.IsVisible);
        // the restart stands at its note in the card; the row below keeps Zur Liste, Im Verlauf ansehen, Rückgängig machen with their words
        Assert.Contains(page.RestartButton(TweakEffect.ExplorerRestart), page.ResultCard!.GetVisualDescendants());
        Assert.DoesNotContain(page.RestartButton(TweakEffect.ExplorerRestart), ((ActionBar)page.UndoButton.Parent!).Children);
        Assert.Contains(NamesIn(page.ResultCard), name => name.StartsWith("Explorer „Dateiendungen anzeigen“ zeigt sich", StringComparison.Ordinal));
        Assert.False(page.ApplyButton.IsVisible);
        Assert.DoesNotContain(Commands.Calls, call => call.Program.EndsWith("taskkill.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(page.Chosen);
        PageDriver.Save(window, "tweaks-done");

        // a click restarts the Explorer (never elevated), the button goes
        Click(page.RestartButton(TweakEffect.ExplorerRestart));
        WaitUntil(window, () => !page.RestartButton(TweakEffect.ExplorerRestart).IsVisible);
        Assert.Single(Commands.Calls, call => call.Program.EndsWith("taskkill.exe", StringComparison.OrdinalIgnoreCase) && !call.Elevated);
        Assert.StartsWith("Der Explorer wurde neu gestartet", page.Message.Text, StringComparison.Ordinal);
        // the card no longer asks for the click it got
        Assert.Contains(NamesIn(page.ResultCard!), name => name == $"Explorer {Texts.RestartDone}");
        Assert.DoesNotContain(NamesIn(page.ResultCard!), name => name.Contains("„Explorer neu starten“ erledigt das", StringComparison.Ordinal));

        // "Rückgängig machen": every value as before, the list again
        await page.UndoAsync();
        Assert.Equal(1, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal("3 Elemente wiederhergestellt.", page.Message.Text);
        Assert.Null(page.Result);
        Assert.True(page.ApplyButton.IsVisible);
        Assert.Equal(BackupState.Restored, HistoryService.Get(result.Run.Id)!.BackupState);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_confirmation_shows_every_value_name_whole_and_stays_usable_in_a_small_window()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);
        page.Choose(["win.privacy.settings-suggestions", "win.tips.windows-tips"]);
        var task = page.ApplyChosenAsync();
        PageDriver.Settle(window);
        var sheet = TweakConfirmSheet.Current(page.Host)!;

        // each key once per tweak, its values under it – their names whole: they are what tells the values of one key apart
        var texts = sheet.GetVisualDescendants().OfType<TextBlock>().ToList();
        Assert.Equal(2, texts.Count(text => text.Text == @"HKCU\…\CurrentVersion\ContentDeliveryManager"));
        var names = texts.Where(text => text.Text?.StartsWith("SubscribedContent-", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(sheet.Plan.Steps.Count, names.Count);
        Assert.All(names, name => Assert.True(name.TextTrimming == Avalonia.Media.TextTrimming.None && name.TextWrapping == Avalonia.Media.TextWrapping.Wrap));
        Click(sheet.CancelButton);
        PageDriver.Complete(task);
        window.Close();

        // the Mac demo at the page's width of the smallest window, every tweak that can be applied: the card never wider than the page, the exact
        // values keep their room and the many notes scroll under them
        var (mac, small) = await OpenAsync(OsPlatform.MacOS, 652, 600);
        mac.Choose([.. mac.List!.Available.Where(entry => entry.CanApply).Select(entry => entry.Id)]);
        task = mac.ApplyChosenAsync();
        PageDriver.Settle(small);
        var big = TweakConfirmSheet.Current(mac.Host)!;
        var card = (Border)big.Children[0];
        var well = big.GetVisualDescendants().OfType<Border>().First(border => Avalonia.Automation.AutomationProperties.GetName(border) == "Änderungen");
        Assert.True(big.Notes.Count >= 5);
        Assert.True(well.Bounds.Height >= 150, $"the list of the exact values is {well.Bounds.Height} px high");
        Assert.True(card.Bounds.Width <= mac.Host.Bounds.Width - 48 + 0.5, $"the card is {card.Bounds.Width} px wide on {mac.Host.Bounds.Width} px");
        Assert.True(card.Bounds.Height <= mac.Host.Bounds.Height - 48 + 0.5);
        PageDriver.Save(small, "tweaks-confirm-small");
        Click(big.CancelButton);
        PageDriver.Complete(task);
        small.Close();
    }

    [AvaloniaFact]
    public async Task At_the_width_of_the_smallest_window_every_tweak_keeps_its_name_and_every_badge_its_word()
    {
        static double Natural(TextBlock text)
        {
            var copy = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontWeight = text.FontWeight, FontFamily = text.FontFamily };
            copy.Measure(Avalonia.Size.Infinity);
            return copy.DesiredSize.Width;
        }

        foreach (var (platform, search) in new[] { (OsPlatform.MacOS, "Fenstertitel"), (OsPlatform.MacOS, ""), (OsPlatform.Windows, "") })
        {
            // the page at the width of the smallest window (900 px less the menu), tall enough for many rows
            var (page, window) = await OpenAsync(platform, 652, 1600);
            page.Toolbar.Search.Text = search;
            PageDriver.Settle(window);
            Assert.True(page.Table.IsColumnHidden(2)); // "Hinweise": its marks stand under the name

            var cells = page.Table.GetVisualDescendants().OfType<WrapPanel>().Where(panel => panel.Children.FirstOrDefault() is TextBlock).ToList();
            Assert.NotEmpty(cells);
            foreach (var cell in cells)
            {
                // the name keeps the line: never cut to a few letters (a long one ends in "…" at the column's width)
                var name = (TextBlock)cell.Children[0];
                Assert.True(name.Bounds.Width >= Math.Min(Natural(name), 100) - 0.5, $"„{name.Text}“ is {name.Bounds.Width} px wide");
                foreach (var text in cell.Children.Skip(1).SelectMany(badge => badge.GetVisualDescendants().OfType<TextBlock>()))
                {
                    // a badge keeps its whole word and stays in the cell (under the name when the line is full)
                    Assert.True(text.Bounds.Width >= Natural(text) - 0.5,
                        $"the badge „{text.Text}“ of „{name.Text}“ is {text.Bounds.Width} px wide, its word {Natural(text)} px, the cell {cell.Bounds.Width} px");
                    var right = Avalonia.VisualExtensions.TranslatePoint(text, new Avalonia.Point(text.Bounds.Width, 0), cell)!.Value.X;
                    Assert.True(right <= cell.Bounds.Width + 0.5, $"the badge „{text.Text}“ of „{name.Text}“ ends at {right} px of {cell.Bounds.Width}");
                }
            }

            if (search.Length > 0)
            {
                PageDriver.Save(window, "tweaks-smallest-badges");
            }

            window.Close();
        }

        // a window of normal size has the column again
        var (wide, wideWindow) = await OpenAsync(OsPlatform.MacOS);
        Assert.False(wide.Table.IsColumnHidden(2));
        wideWindow.Close();
    }

    [AvaloniaFact]
    public async Task In_a_short_window_the_table_keeps_its_height_and_the_page_scrolls()
    {
        // the page at the width and below the height of the smallest window: the table never shrinks to a slit
        var (page, window) = await OpenAsync(OsPlatform.Windows, 652, 480);
        var shortScroll = window.GetVisualDescendants().OfType<FitOrScroll>().Single();
        Assert.True(page.Table.Bounds.Height >= TweaksPage.MinTableHeight - 1, $"the table is {page.Table.Bounds.Height} px high");
        Assert.True(shortScroll.Extent.Height > shortScroll.Viewport.Height); // the page scrolls instead
        PageDriver.Save(window, "tweaks-short");
        window.Close();

        // in a window of normal size nothing scrolls: the table takes the rest
        (page, window) = await OpenAsync(OsPlatform.Windows);
        var scroll = window.GetVisualDescendants().OfType<FitOrScroll>().Single();
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.5, $"extent {scroll.Extent.Height} in a viewport of {scroll.Viewport.Height}");
        Assert.True(page.Table.Bounds.Height > TweaksPage.MinTableHeight);
        window.Close();

        // the intro promises no backup that "Nichts sichern" would not keep, and the window is never so short that the menu runs into its foot
        Assert.Contains("wie unter „Reinigung & Sicherung“ eingestellt", TweaksPage.Intro, StringComparison.Ordinal);
        var main = PageDriver.Open();
        Assert.True(main.MinHeight >= 620);
        main.Close();
    }

    [AvaloniaFact]
    public async Task A_tweak_applied_only_in_part_is_marked_so_in_the_result()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);
        // Windows protects the advertising ID's mirror: one of its two values stays
        ((MemoryRegistry)Machine.Registry).DenyWrites(@"HKCU\Software\Microsoft\Windows\CurrentVersion\CPSS\Store\AdvertisingInfo");
        page.Choose(["win.privacy.advertising-id"]);
        page.Confirm = _ => Task.FromResult(TweakDecision.Confirm);

        await page.ApplyChosenAsync();

        var name = TweakCatalog.ById("win.privacy.advertising-id")!.Name;
        Assert.Equal($"„{name}“ teilweise angewendet · 1 Wert übersprungen", page.Result!.Run.Summary);
        var notes = NamesIn(page.ResultCard!);
        Assert.Contains($"{name} Nur teilweise geändert – was nicht ging, steht darunter.", notes);
        Assert.Contains(notes, note => note.StartsWith($"{name} {TweakService.ProtectedByWindows}", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_error_of_the_business_layer_is_shown_and_leaves_no_run()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);
        page.Choose(["win.explorer.file-extensions"]);

        // BeginRun refuses (the policy RequireBackup against "Ohne Sicherung fortfahren"): the reason on the page, nothing changed
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        page.Confirm = _ => Task.FromResult(TweakDecision.ConfirmWithoutBackup);
        await page.ApplyChosenAsync();
        Assert.Contains("RequireBackup", page.Message.Text, StringComparison.Ordinal);
        Assert.Null(page.Result);
        Assert.Equal(0, TweakRuns());
        Assert.Equal(1, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);

        // the policy DisableTweaks set while the question was open
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        page.Confirm = _ =>
        {
            AccessPolicy.UsePolicyReaderForTests(name => name == "DisableTweaks");
            return Task.FromResult(TweakDecision.Confirm);
        };
        await page.ApplyChosenAsync();
        Assert.Contains("DisableTweaks", page.Message.Text, StringComparison.Ordinal);
        Assert.Equal(InfoSeverity.Error, page.Message.Severity);
        Assert.Equal(0, TweakRuns());
        Assert.False(page.ApplyButton.IsVisible); // the page read again: it only shows now

        // another ThixCleaner process holds the lock of runs and reverts ("--clean" of a task): a note, not an error – nothing changed, the choice
        // stays to try again
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        await page.LoadAsync();
        page.Choose(["win.explorer.file-extensions"]);
        page.Confirm = _ => Task.FromResult(TweakDecision.Confirm);
        var other = new WorkLock(AppPaths.DataDirectory);
        using (other.TryTake("Reinigung") ?? throw new InvalidOperationException("The lock of the test's own folder is taken."))
        {
            await page.ApplyChosenAsync();
        }

        Assert.Equal((RunBusyException.Text, InfoSeverity.Warning), (page.Message.Text, page.Message.Severity));
        Assert.Equal(0, TweakRuns());
        Assert.Null(page.Result);
        Assert.Equal(["win.explorer.file-extensions"], page.Chosen);
        Assert.True(page.ApplyButton.IsVisible && page.ApplyButton.IsEnabled);

        // the result card's "Rückgängig machen" waits the same way: the note, the result stays, the value too – and goes back once the lock is free
        await page.ApplyChosenAsync();
        var result = page.Result!;
        Assert.Equal(0, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        using (other.TryTake("Reinigung") ?? throw new InvalidOperationException("The lock of the test's own folder is taken."))
        {
            await page.UndoAsync();
        }

        Assert.Equal((RunBusyException.Text, InfoSeverity.Warning), (page.Message.Text, page.Message.Severity));
        Assert.Same(result, page.Result);
        Assert.True(page.UndoButton.IsVisible && page.UndoButton.IsEnabled);
        Assert.Equal(0, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        await page.UndoAsync();
        Assert.Equal(1, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(InfoSeverity.Success, page.Message.Severity);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_trays_revert_of_a_run_of_tweaks_asks_the_question_of_Verlauf_and_writes_the_tweak_set_again()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var applied = await TweakService.ApplyAsync(["win.explorer.file-extensions"]);
        Assert.Equal(applied.Run.Id, HistoryService.LastRevertibleRun()!.Id);
        Assert.Contains("win.explorer.file-extensions", CleanerStore.Find<TweakSet>(TweakService.ThisDeviceSetId)!.Applied);
        var expected = RunDetailView.RevertQuestion(HistoryService.Get(applied.Run.Id)!);
        using var tray = new Tray.TrayIcon(App.Instance);
        var questions = new List<Confirmation>();
        tray.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };

        // "Letzten Lauf rückgängig machen": the question of Verlauf, then the way back of every page (as the user – no HKLM in this run)
        await tray.RevertLastAsync();

        Assert.Equal(expected, Assert.Single(questions));
        Assert.Equal(1, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(BackupState.Restored, HistoryService.Get(applied.Run.Id)!.BackupState);
        // this device's tweak set (the sync) follows the way back at once – as after Verlauf and the page – and the tray is ready again
        Assert.DoesNotContain("win.explorer.file-extensions", CleanerStore.Find<TweakSet>(TweakService.ThisDeviceSetId)!.Applied);
        Assert.False(BackupService.IsAnyRunActive());
        Assert.False(WorkLock.Current.IsHeld);
    }

    [AvaloniaFact]
    public async Task Under_DisableTweaks_the_page_only_shows()
    {
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableTweaks");
        PutOffer("ANNA-LAPTOP", "win.explorer.file-extensions");
        var (page, window) = await OpenAsync(OsPlatform.Windows);

        Assert.Equal(TweaksPage.DisabledText, page.Notice.Text);
        Assert.False(page.ApplyButton.IsVisible);
        Assert.False(page.ChooseRecommendedButton.IsVisible);
        Assert.False(page.ResetChosenButton.IsVisible);
        Assert.False(page.OfferCard.IsVisible);
        Assert.True(page.DetailsButton.IsVisible);
        page.ChooseRecommended();
        Assert.Empty(page.Chosen); // no check box
        PageDriver.Settle(window);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);
        Assert.True(page.Table.IsColumnHidden(0)); // and its column takes no room

        page.ShowTweak("win.explorer.file-extensions");
        Assert.True(page.IsDetailShown);
        Assert.False(page.Detail.ApplyButton.IsVisible);
        Assert.False(page.Detail.ResetButton.IsVisible);
        Assert.Contains("DisableTweaks", page.Detail.Message.Text, StringComparison.Ordinal);
        Assert.Equal(page.Notice.Severity, page.Detail.Message.Severity); // the same fact in the same colour
        Assert.Null(page.Detail.Facts.ValueOf("Rückgängig")); // nothing to set back here

        // the policy gone: the check boxes and their column are back
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        page.ShowList();
        await page.LoadAsync();
        Assert.False(page.Table.IsColumnHidden(0));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_detail_has_the_tabs_Uebersicht_Aenderungen_Verlauf_and_its_buttons_in_one_line()
    {
        var (page, window) = await OpenAsync(OsPlatform.Windows);
        var detail = page.Detail;

        // in part: both ways, every value with now, applied and standard
        page.ShowTweak("win.privacy.settings-suggestions");
        Assert.True(page.IsDetailShown);
        Assert.Equal(["Übersicht", "Änderungen (3)", "Verlauf"], detail.Tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));
        Assert.Equal(0, detail.Tabs.SelectedIndex);
        Assert.Equal("Teilweise", detail.StateWord);
        Assert.Equal(["Empfohlen"], detail.Badges);
        Assert.Equal("Teilweise – 1 von 3 Änderungen angewendet.", detail.Facts.ValueOf("Zustand"));
        Assert.Equal("Sofort", detail.Facts.ValueOf("Wirkt"));
        Assert.Null(detail.Facts.ValueOf("Rechte")); // only where it applies
        var changes = detail.Changes.Items.Cast<TweakChangeState>().ToList();
        Assert.Equal(["0", "1", "nicht gesetzt"], changes.Select(change => change.Now));
        Assert.Equal(["Angewendet", "Standard", "Standard"], changes.Select(change => Texts.StateOf(change.Side).Word));
        Assert.Equal("nicht gesetzt oder 1", Texts.StandardOf(changes[1]));
        Assert.True(detail.ApplyButton.IsVisible && detail.ResetButton.IsVisible);
        var bar = (ActionBar)detail.ApplyButton.Parent!;
        Assert.Equal([detail.ApplyButton, detail.BackButton, detail.ResetButton], bar.Children.OfType<Button>().Where(button => button.IsVisible));
        Assert.True(ActionBar.GetSeparated(detail.ResetButton));
        Assert.NotNull(detail.Facts.ValueOf("Rückgängig"));
        detail.SelectTab(TweakDetailView.ChangesTab);
        Assert.Equal(1, detail.Tabs.SelectedIndex);
        PageDriver.Settle(window);
        // a value cut in a narrow column is whole in its tool tip
        var standard = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "nicht gesetzt oder 1");
        Assert.Equal("nicht gesetzt oder 1", ToolTip.GetTip(standard));
        PageDriver.Save(window, "tweak-changes");

        // managed: only shown, the organisation named – the state said once, nothing about a way back
        page.ShowTweak("win.privacy.feedback-frequency");
        Assert.Equal("Verwaltet", detail.StateWord);
        Assert.False(detail.ApplyButton.IsVisible || detail.ResetButton.IsVisible);
        Assert.Contains("Organisation", detail.Message.Text, StringComparison.Ordinal);
        Assert.StartsWith("Von der Organisation verwaltet – die Richtlinie", detail.Facts.ValueOf("Zustand"), StringComparison.Ordinal);
        Assert.Null(detail.Facts.ValueOf("Rückgängig"));

        // a value of its own: the reason says the state
        page.ShowTweak("win.performance.menu-show-delay");
        Assert.StartsWith("Eigener Wert bei „MenuShowDelay“", detail.Facts.ValueOf("Zustand"), StringComparison.Ordinal);

        // applied and careful: only "Auf Standard zurücksetzen", the badge and the note "Vorsicht"
        page.ShowTweak("win.contextmenu.classic");
        Assert.Contains("Vorsicht", detail.Badges);
        Assert.False(detail.ApplyButton.IsVisible);
        Assert.True(detail.ResetButton.IsVisible);
        Assert.Equal("Nach einem Neustart des Explorers", detail.Facts.ValueOf("Wirkt"));

        // "Anwenden" of the detail goes through the confirmation; the run shows on the tab Verlauf
        page.Confirm = _ => Task.FromResult(TweakDecision.Confirm);
        page.ShowTweak("win.explorer.file-extensions");
        Assert.Empty(detail.History.Items);
        Click(detail.ApplyButton);
        WaitUntil(window, () => page.Result is not null && !page.IsBusy);
        Assert.False(page.IsDetailShown); // the result stands on the page
        page.ShowTweak("win.explorer.file-extensions", TweakDetailView.HistoryTab);
        Assert.Equal("Verlauf (1)", ((TabItem)detail.Tabs.SelectedItem!).Header);
        var entry = Assert.Single(detail.History.Items.Cast<TweakHistoryEntry>());
        Assert.Equal(("Angewendet", TweakSide.Applied), (entry.Message, entry.Side));
        Assert.Equal("Geändert", detail.StateWord);
        Click(detail.BackButton);
        Assert.False(page.IsDetailShown);
        window.Close();
    }

    [AvaloniaFact]
    public async Task On_the_Mac_demo_the_page_shows_only_the_Mac_tweaks_and_restarts_Finder_and_Dock_on_a_click()
    {
        var (page, window) = await OpenAsync(OsPlatform.MacOS);

        Assert.All(Entries(page), entry => Assert.StartsWith("mac.", entry.Id, StringComparison.Ordinal));
        Assert.Equal(["Alle Bereiche", "Datenschutz", "Finder", "Dock", "Bildschirmfotos", "System"], page.AreaFilter.Items.Cast<string>());
        Assert.Equal("macOS 15 Sequoia", page.SystemTile.Value);
        Assert.StartsWith("Version 15.5", page.SystemTile.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(Entries(page), entry => entry.Id == "mac.privacy.save-local-not-icloud");

        page.Choose(["mac.finder.search-current-folder", "mac.dock.autohide-fast"]);
        var asked = new List<TweakPlan>();
        page.Confirm = plan =>
        {
            asked.Add(plan);
            return Task.FromResult(TweakDecision.Confirm);
        };
        await page.ApplyChosenAsync();
        Assert.Equal(["\"SCev\" → \"SCcf\"", "nicht gesetzt → 0.25"], Assert.Single(asked).Steps.Select(step => $"{step.Before} → {step.After}"));
        var result = page.Result!;
        Assert.True(result.Succeeded);
        Assert.Equal([TweakEffect.FinderRestart, TweakEffect.DockRestart], result.PendingEffects.Order());
        Assert.True(page.RestartButton(TweakEffect.FinderRestart).IsVisible && page.RestartButton(TweakEffect.DockRestart).IsVisible);
        Assert.False(page.RestartButton(TweakEffect.ExplorerRestart).IsVisible || page.RestartButton(TweakEffect.MenuBarRestart).IsVisible);
        Assert.DoesNotContain(Commands.Calls, call => call.Program.EndsWith("killall", StringComparison.Ordinal));
        PageDriver.Save(window, "tweaks-done-mac");

        Click(page.RestartButton(TweakEffect.DockRestart));
        WaitUntil(window, () => !page.RestartButton(TweakEffect.DockRestart).IsVisible);
        var killed = Assert.Single(Commands.Calls, call => call.Program.EndsWith("killall", StringComparison.Ordinal));
        Assert.Equal(["Dock"], killed.Arguments);
        Assert.False(killed.Elevated);
        Assert.True(page.RestartButton(TweakEffect.FinderRestart).IsVisible);

        // the items of a macOS setting are named by their tweak in Verlauf
        var item = HistoryService.Items(result.Run.Id).First(candidate => candidate.CleanerId == "tweak.mac.finder.search-current-folder");
        Assert.Equal(("Im aktuellen Ordner suchen", "com.apple.finder › FXDefaultSearchScope"), Texts.NameOf(item));

        await page.UndoAsync();
        Assert.Equal("2 Elemente wiederhergestellt.", page.Message.Text);
        Assert.Equal(TweakState.Default, page.List!.Available.Single(entry => entry.Id == "mac.finder.search-current-folder").State);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Another_devices_offer_goes_through_the_confirmation_and_can_be_hidden()
    {
        var offerId = PutOffer("ANNA-LAPTOP", "win.explorer.file-extensions", "win.explorer.hidden-files", "win.contextmenu.classic", "win.future.tweak");
        var (page, window) = await OpenAsync(OsPlatform.Windows);

        // what is missing here (not what is applied here already), what this version does not know counted
        Assert.True(page.OfferCard.IsVisible);
        Assert.Equal("„ANNA-LAPTOP“ hat 2 Tweaks angewendet, die hier fehlen: „Dateiendungen anzeigen“ und „Versteckte Dateien anzeigen“. Dazu kommt 1 " +
                     "Tweak, den diese Version von ThixCleaner noch nicht kennt.", page.OfferText);

        // "Übernehmen …": the plan of this machine's own catalog, then the normal confirmation – "Abbrechen" changes nothing
        var asked = new List<TweakPlan>();
        page.Confirm = plan =>
        {
            asked.Add(plan);
            return Task.FromResult(TweakDecision.Cancel);
        };
        Click(page.TakeOverButton);
        WaitUntil(window, () => asked.Count == 1 && !page.IsBusy);
        Assert.Equal(["win.explorer.file-extensions", "win.explorer.hidden-files"], asked[0].TweakIds);
        Assert.Equal(0, TweakRuns());

        // "Ausblenden": hidden until that device changes its set
        Click(page.HideOfferButton);
        Assert.False(page.OfferCard.IsVisible);
        Assert.True(SettingsService.Get().HiddenTweakOffers.ContainsKey(offerId));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_run_of_tweaks_shows_in_Verlauf_with_its_kind_and_goes_back_there()
    {
        Machine.UseDemo(OsPlatform.Windows);
        var applied = await TweakService.ApplyAsync(["win.explorer.file-extensions", "win.privacy.advertising-id"]);
        var window = PageDriver.Open();
        Assert.Contains(RunKind.Tweak, window.HistoryPage.Kinds);
        Assert.Equal("Tweaks", Texts.Of(RunKind.Tweak));

        window.ShowRun(applied.Run.Id);
        PageDriver.Settle(window);
        var detail = window.HistoryPage.Detail;
        Assert.Equal("Tweaks", detail.Facts.ValueOf("Art"));
        Assert.Equal("Abgeschlossen – 2 Tweaks angewendet", detail.Facts.ValueOf("Ergebnis"));
        var items = HistoryService.Items(applied.Run.Id);
        Assert.Contains("Dateiendungen anzeigen", items.Select(item => Texts.NameOf(item).Name));

        // every value written is "Geändert", never "Entfernt" – in the items, their filter and the protocol
        Assert.All(items, item => Assert.Equal("Geändert", Texts.OutcomeOf(item)));
        Assert.Contains("Geändert", detail.ItemToolbar.Filter!.Items.Cast<string>());
        Assert.DoesNotContain("Entfernt", detail.ItemToolbar.Filter!.Items.Cast<string>());
        var protocol = HistoryActions.ProtocolLines(applied.Run.Id).Select(line => line.Text).ToList();
        Assert.Contains(protocol, line => line.Contains("Gesichert und geändert: ", StringComparison.Ordinal));
        Assert.DoesNotContain(protocol, line => line.Contains("Gesichert und entfernt", StringComparison.Ordinal));

        // the two values of the advertising ID tell apart by their names
        var advertising = items.Where(item => item.CleanerId == "tweak.win.privacy.advertising-id").Select(item => Texts.NameOf(item).Where).ToList();
        Assert.Equal([@"HKCU\…\CurrentVersion\AdvertisingInfo › Enabled", @"HKCU\…\Store\AdvertisingInfo › Value"], advertising.Order());

        // a run of values has no sizes: what it changed, counted, and no "0 B" anywhere
        Assert.Equal(("Geändert", "3 Werte", "sliders"), (detail.RemovedTile.Label, detail.RemovedTile.Value, detail.RemovedTile.Icon)); // no broom
        Assert.DoesNotContain("0 B", Texts.BackupLine(applied.Run), StringComparison.Ordinal);
        Assert.DoesNotContain("0 B", detail.Facts.ValueOf("Sicherung"), StringComparison.Ordinal);
        Assert.Equal("–", Texts.RemovedOf(applied.Run));

        // the question names what goes back – no size of nothing, no file that would lie beside its place, the rule of the values written since,
        // and when exactly this run's tweaks show their old values (only the Explorer of Windows – no Finder, no Dock)
        var question = RunDetailView.RevertQuestion(applied.Run);
        Assert.Contains("3 Elemente kommen aus der Sicherung an ihren Platz zurück.", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(0 B)", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Datei daneben", question.Message, StringComparison.Ordinal);
        Assert.Contains("nie überschrieben", question.Message, StringComparison.Ordinal);
        Assert.Contains("Seinen alten Wert zeigt „Dateiendungen anzeigen“ erst nach einem Neustart des Explorers – neu gestartet wird dabei nichts.",
            question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Finder", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Dock", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Datei daneben", Texts.RevertExplanation(applied.Run), StringComparison.Ordinal);

        Assert.Contains("win.explorer.file-extensions", CleanerStore.Find<TweakSet>(TweakService.ThisDeviceSetId)!.Applied);
        detail.Confirm = _ => Task.FromResult(true);
        PageDriver.Complete(detail.RevertRunAsync());
        Assert.Equal(1, Machine.Registry.GetValue(Advanced, "HideFileExt")!.Number);
        Assert.Equal(BackupState.Restored, HistoryService.Get(applied.Run.Id)!.BackupState);

        // this device's tweak set (the sync) follows the way back at once
        Assert.DoesNotContain("win.explorer.file-extensions", CleanerStore.Find<TweakSet>(TweakService.ThisDeviceSetId)!.Applied);
        PageDriver.Save(window, "tweaks-history");
        window.Close();
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------

    /// <summary>A tweak of HKLM (the vetted catalog has none): the administrator hint and the prompt of the plan.</summary>
    private static readonly TweakDefinition MachineTweak = new()
    {
        Id = "win.test.machine-value",
        Category = TweakCategory.Privacy,
        Name = "Ein Wert für alle Benutzer",
        Description = "Nur für die Tests des Hinweises auf Administratorrechte.",
        Platform = OsPlatform.Windows,
        Changes = [new RegistryChange { Place = @"HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting", Name = "Disabled", Applied = RegistryValue.DWord("Disabled", 1) }],
    };

    /// <summary>The page on the demo computer of <paramref name="platform"/>, read once (in a window of that size).</summary>
    private static async Task<(TweaksPage Page, Window Window)> OpenAsync(OsPlatform platform, double width = 1360, double height = 860)
    {
        Machine.UseDemo(platform);
        var page = new TweaksPage();
        var window = new Window { Content = page, Width = width, Height = height };
        window.Show();
        await page.LoadAsync();
        PageDriver.Settle(window);
        return (page, window);
    }

    /// <summary>The rows of the table that are tweaks (not the headings of the areas).</summary>
    private static List<TweakEntry> Entries(TweaksPage page) => [.. page.Table.Items.OfType<TweakEntry>()];

    private static int TweakRuns() => HistoryService.Runs(new RunQuery { Kind = RunKind.Tweak, PageSize = 1000 }).Total;

    /// <summary>Another device of the same system applied these tweaks (its row of the collection "tweaks").</summary>
    private static Guid PutOffer(string device, params string[] applied)
    {
        var id = TweakService.DeviceSetId(OsPlatform.Windows, device);
        var now = DateTimeOffset.UtcNow;
        CleanerStore.Save(new TweakSet { Id = id, DeviceName = device, Platform = OsPlatform.Windows, Applied = [.. applied], CreateDate = now, UpdateDate = now }, SyncState.Synced);
        return id;
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsVisible && button.IsEffectivelyEnabled, $"{(button.Content as IconLabel)?.Text} cannot be clicked");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Runs the dispatcher until the condition holds, at most ten seconds.</summary>
    private static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            RunFor(TimeSpan.FromMilliseconds(5));
        }

        Assert.True(condition(), "The page did not finish in time.");
        PageDriver.Settle(window);
    }

    /// <summary>Every text shown in the window.</summary>
    private static List<string> TextsOf(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "")];

    /// <summary>The names of the parts of a control (a note of a card is named "title text").</summary>
    private static List<string> NamesIn(Control root) =>
        [.. root.GetVisualDescendants().OfType<Control>().Select(Avalonia.Automation.AutomationProperties.GetName).OfType<string>().Where(name => name.Length > 0)];
}
