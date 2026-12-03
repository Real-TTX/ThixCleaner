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
        Assert.Equal("Eigener Wert", Word("win.privacy.tailored-experiences"));
        Assert.Equal("Verwaltet", Word("win.privacy.feedback-frequency"));
        Assert.Equal("Standard", Word("win.explorer.file-extensions"));

        // Geändert: applied, in part or with a value of its own
        page.Toolbar.FilterIndex = 1;
        Assert.Equal(["win.privacy.tailored-experiences", "win.privacy.settings-suggestions", "win.contextmenu.classic", "win.taskbar.task-view"],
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
        Assert.Contains("win.privacy.tailored-experiences", page.Chosen); // a value of its own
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
        Assert.Contains(sheet.Notes, note => note.Contains("„Explorer neu starten“", StringComparison.Ordinal));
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
        Assert.False(page.ApplyButton.IsVisible);
        Assert.DoesNotContain(Commands.Calls, call => call.Program.EndsWith("taskkill.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(page.Chosen);
        PageDriver.Save(window, "tweaks-done");

        // a click restarts the Explorer (never elevated), the button goes
        Click(page.RestartButton(TweakEffect.ExplorerRestart));
        WaitUntil(window, () => !page.RestartButton(TweakEffect.ExplorerRestart).IsVisible);
        Assert.Single(Commands.Calls, call => call.Program.EndsWith("taskkill.exe", StringComparison.OrdinalIgnoreCase) && !call.Elevated);
        Assert.StartsWith("Der Explorer wurde neu gestartet", page.Message.Text, StringComparison.Ordinal);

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
        Assert.Equal(0, TweakRuns());
        Assert.False(page.ApplyButton.IsVisible); // the page read again: it only shows now
        window.Close();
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

        page.ShowTweak("win.explorer.file-extensions");
        Assert.True(page.IsDetailShown);
        Assert.False(page.Detail.ApplyButton.IsVisible);
        Assert.False(page.Detail.ResetButton.IsVisible);
        Assert.Contains("DisableTweaks", page.Detail.Message.Text, StringComparison.Ordinal);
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
        detail.SelectTab(TweakDetailView.ChangesTab);
        Assert.Equal(1, detail.Tabs.SelectedIndex);
        PageDriver.Save(window, "tweak-changes");

        // managed: only shown, the organisation named
        page.ShowTweak("win.privacy.feedback-frequency");
        Assert.Equal("Verwaltet", detail.StateWord);
        Assert.False(detail.ApplyButton.IsVisible || detail.ResetButton.IsVisible);
        Assert.Contains("Organisation", detail.Message.Text, StringComparison.Ordinal);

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
        Assert.Equal("„ANNA-LAPTOP“ hat 2 Tweaks angewendet, die hier fehlen: „Dateiendungen anzeigen“, „Versteckte Dateien anzeigen“. Dazu kommt 1 " +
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
        Assert.Contains("Dateiendungen anzeigen", HistoryService.Items(applied.Run.Id).Select(item => Texts.NameOf(item).Name));

        // the question names what goes back – no size of nothing, no file that would lie beside its place, the rule of the values written since
        var question = RunDetailView.RevertQuestion(applied.Run);
        Assert.Contains("3 Elemente kommen aus der Sicherung an ihren Platz zurück.", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(0 B)", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Datei daneben", question.Message, StringComparison.Ordinal);
        Assert.Contains("nie überschrieben", question.Message, StringComparison.Ordinal);
        Assert.Contains("neu gestartet wird dabei nichts", question.Message, StringComparison.Ordinal);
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

    /// <summary>The page on the demo computer of <paramref name="platform"/>, read once.</summary>
    private static async Task<(TweaksPage Page, Window Window)> OpenAsync(OsPlatform platform)
    {
        Machine.UseDemo(platform);
        var page = new TweaksPage();
        var window = new Window { Content = page, Width = 1360, Height = 860 };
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
            Thread.Sleep(5);
        }

        Assert.True(condition(), "The page did not finish in time.");
        PageDriver.Settle(window);
    }

    /// <summary>Every text shown in the window.</summary>
    private static List<string> TextsOf(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "")];
}
