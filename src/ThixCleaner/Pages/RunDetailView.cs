using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// One run of "Verlauf" with the tabs Übersicht (the numbers and facts, what a revert does or why it is not possible), Elemente (every item with
/// the toolbar – search, Ergebnis, Art, only revertible ones, order – check boxes and pages) and Protokoll (the log). The buttons in one line below,
/// each only where it makes sense: "Rückgängig machen", "Protokoll exportieren…", "Sicherung öffnen", "Zurück", gap, "Sicherung löschen" on the
/// overview; "Ausgewählte wiederherstellen" and "Alle auswählen" on the items. A run of another device shows only its summary. Every question says
/// what will happen; a revert shows the outcome of every item.
/// </summary>
public sealed class RunDetailView : UserControl
{
    public const string OverviewTab = "overview";
    public const string ItemsTab = "items";
    public const string ProtocolTab = "protocol";

    /// <summary>The width of the overview's column (tiles, facts and the explanation share their edges).</summary>
    private const double OverviewWidth = 920;

    /// <summary>The outcomes of the filter "Ergebnis" after "Alle Ergebnisse" and "Wiederherstellbar".</summary>
    public static readonly IReadOnlyList<RunItemOutcome> OutcomeFilters =
        [RunItemOutcome.Removed, RunItemOutcome.Skipped, RunItemOutcome.Failed, RunItemOutcome.Restored, RunItemOutcome.RestoreFailed];

    /// <summary>The orders of the items.</summary>
    public static string[] ItemSorts => [T("In der Reihenfolge", "In order"), T("Größte zuerst", "Largest first"), T("Nach Ort", "By location")];

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly StatePill _outcome = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _overviewTab;
    private readonly TabItem _itemsTab;
    private readonly TabItem _protocolTab;

    private readonly StatTile _removedTile = new("broom", T("Bereinigt", "Cleaned"), compact: true);
    private readonly StatTile _backupTile = new("archive", T("In der Sicherung", "In the backup"), compact: true);
    private readonly StatTile _problemsTile = new("alert", T("Übersprungen", "Skipped"), compact: true);
    private readonly MatFacts _facts = new() { LabelWidth = 150 };
    private readonly InfoBar _remoteNote = new();
    private readonly TextBlock _explanation = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = OverviewWidth, HorizontalAlignment = HorizontalAlignment.Left };

    private readonly ListToolbar _itemToolbar = new(T("Elemente durchsuchen", "Search items"), [T("Alle Ergebnisse", "All results"), T("Wiederherstellbar", "Restorable"), .. OutcomeFilters.Select(Texts.Of)]);
    private readonly ComboBox _kindFilter = new() { MinWidth = 160 };
    private readonly ComboBox _itemSort = new() { MinWidth = 160 };
    private readonly TextBlock _itemCount = new();
    private readonly DataTable _items;
    private readonly HashSet<Guid> _checked = [];

    private readonly LogView _log = new(T("Protokoll", "Log")) { Follow = false };
    private readonly Control _noProtocol = PageLayout.EmptyState("file-text", T("Von diesem Lauf gibt es auf diesem Gerät kein Protokoll.", "There is no log of this run on this device."));

    private readonly Button _revertButton = PageLayout.Primary("restore", T("Rückgängig machen", "Undo"));
    private readonly Button _restoreButton = PageLayout.Primary("restore", T("Ausgewählte wiederherstellen", "Restore selected"));
    private readonly Button _checkAllButton = PageLayout.Button("check-square", T("Alle auswählen", "Select all"));
    private readonly Button _exportButton = PageLayout.Button("download", T("Protokoll exportieren…", "Export log…"));
    private readonly Button _openBackupButton = PageLayout.Button("folder-open", T("Sicherung öffnen", "Open backup"));
    private readonly Button _backButton = PageLayout.Back();
    private readonly Button _deleteBackupButton = PageLayout.Delete(T("Sicherung löschen", "Delete backup"));

    private IReadOnlyList<RunItemKind> _itemKinds = [];
    private CleanRun? _run;
    private bool _busy;
    private bool _filling;

    public RunDetailView()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = Confirmation.DialogFor(this);
        ChooseExportPath = ChooseFileAsync;

        _items = new DataTable(
        [
            new TableColumn("", new GridLength(34), row => CheckCell(Item(row))),
            new TableColumn(T("Element", "Item"), new GridLength(3, GridUnitType.Star), row => NameCell(Item(row))),
            new TableColumn(T("Art", "Kind"), new GridLength(1.1, GridUnitType.Star), row => TableCells.Text(Texts.Of(Item(row).Kind), muted: true)),
            new TableColumn(T("Größe", "Size"), new GridLength(1.1, GridUnitType.Star), row => SizeCell(Item(row)), HorizontalAlignment.Right),
            new TableColumn(T("Ergebnis", "Result"), new GridLength(1.6, GridUnitType.Star), row => OutcomeCell(Item(row))),
            new TableColumn(T("Meldung", "Message"), new GridLength(2.4, GridUnitType.Star), row => TableCells.Text(Item(row).Message, muted: true)),
        ], T("Elemente", "Items"))
        {
            KeyOf = row => Item(row).Id,
            EmptyText = T("Kein Element passt zur Suche oder zu den Filtern.", "No item matches the search or the filters."),
        };

        _overviewTab = PageLayout.Tab(T("Übersicht", "Overview"), BuildOverview());
        _itemsTab = PageLayout.Tab(T("Elemente", "Items"), BuildItems(), scroll: false);
        _protocolTab = PageLayout.Tab(T("Protokoll", "Log"), new Panel { Margin = new Thickness(0, 12, 0, 0), Children = { _log, _noProtocol } }, scroll: false);
        _tabs.Items.Add(_overviewTab);
        _tabs.Items.Add(_itemsTab);
        _tabs.Items.Add(_protocolTab);
        _tabs.SelectionChanged += (_, _) => UpdateActions();

        _revertButton.Click += async (_, _) => await RevertRunAsync();
        _restoreButton.Click += async (_, _) => await RestoreCheckedAsync();
        _checkAllButton.Click += (_, _) => ToggleAll();
        _exportButton.Click += async (_, _) => await ExportProtocolAsync();
        _openBackupButton.Click += (_, _) => OpenBackup();
        _backButton.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteBackupButton.Click += async (_, _) => await DeleteBackupAsync();
        var actions = new ActionBar
        {
            Children = { _revertButton, _restoreButton, _checkAllButton, _exportButton, _openBackupButton, _backButton, _deleteBackupButton },
        };

        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle, _outcome), _message, _tabs, actions);
    }

    /// <summary>The detail was left ("Zurück"; with what to say on the list, or null).</summary>
    public event EventHandler<string?>? Closed;

    /// <summary>Asks before a revert or a deletion (the dialog; tests answer themselves).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    /// <summary>Where "Protokoll exportieren…" writes: the save dialog with the suggested name (null: cancelled; tests answer themselves).</summary>
    public Func<string, Task<string?>> ChooseExportPath { get; set; }

    public CleanRun? Run => _run;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public MatFacts Facts => _facts;

    /// <summary>The tile "Bereinigt" (tests: its count is what was removed, not every item).</summary>
    public StatTile RemovedTile => _removedTile;

    public TextBlock Explanation => _explanation;

    public StatePill OutcomePill => _outcome;

    public ListToolbar ItemToolbar => _itemToolbar;

    public ComboBox KindFilter => _kindFilter;

    public ComboBox ItemSort => _itemSort;

    public DataTable Items => _items;

    public TextBlock ItemCount => _itemCount;

    public LogView Log => _log;

    public Button RevertButton => _revertButton;

    public Button RestoreButton => _restoreButton;

    public Button CheckAllButton => _checkAllButton;

    public Button ExportButton => _exportButton;

    public Button OpenBackupButton => _openBackupButton;

    public Button BackButton => _backButton;

    public Button DeleteBackupButton => _deleteBackupButton;

    public TabItem ItemsTabItem => _itemsTab;

    public TabItem ProtocolTabItem => _protocolTab;

    /// <summary>The items shown on the tab "Elemente" (every page).</summary>
    public IReadOnlyList<RunItem> ShownItems => [.. _items.Items.OfType<RunItem>()];

    /// <summary>The items checked for "Ausgewählte wiederherstellen".</summary>
    public IReadOnlyCollection<Guid> CheckedItems => _checked;

    /// <summary>Shows a run (on a tab: <see cref="OverviewTab"/>, <see cref="ItemsTab"/>, <see cref="ProtocolTab"/>).</summary>
    public void Load(CleanRun run, string? tab = null)
    {
        _run = run;
        _checked.Clear();
        _message.Hide();
        _filling = true;
        try
        {
            _itemToolbar.Search.Text = "";
            // a run of tweaks changed settings: its filter says "Geändert" where a clean says "Entfernt"
            _itemToolbar.Filter!.ItemsSource = (string[])[T("Alle Ergebnisse", "All results"), T("Wiederherstellbar", "Restorable"),
                .. OutcomeFilters.Select(outcome => outcome == RunItemOutcome.Removed && run.Kind == RunKind.Tweak ? Texts.Changed : Texts.Of(outcome))];
            _itemToolbar.FilterIndex = 0;
            _itemSort.SelectedIndex = 0;
            _itemKinds = [.. HistoryService.Items(run.Id).Select(item => item.Kind).Distinct().Order()];
            _kindFilter.ItemsSource = new[] { T("Alle Arten", "All kinds") }.Concat(_itemKinds.Select(Texts.Of)).ToList();
            _kindFilter.SelectedIndex = 0;
        }
        finally
        {
            _filling = false;
        }

        ShowRun();
        SelectTab(tab);
    }

    /// <summary>Reads the run again (after a change here, by the business layer or from the cloud); the tab, the filters and the checks stay.</summary>
    public void Reload()
    {
        if (_run is null)
        {
            return;
        }

        if (HistoryService.Get(_run.Id) is not { } run)
        {
            Closed?.Invoke(this, T("Der Lauf ist nicht mehr da.", "The run is no longer there."));
            return;
        }

        _run = run;
        ShowRun();
    }

    public void SelectTab(string? tab) => _tabs.SelectedItem = tab switch
    {
        ItemsTab when _itemsTab.IsVisible => _itemsTab,
        ProtocolTab when _protocolTab.IsVisible => _protocolTab,
        _ => _overviewTab,
    };

    /// <summary>Checks or unchecks an item for "Ausgewählte wiederherstellen" (only items that can go back).</summary>
    public void SetChecked(Guid itemId, bool isChecked)
    {
        if (isChecked && ShownItems.FirstOrDefault(item => item.Id == itemId) is { } shown && IsRevertible(shown))
        {
            _checked.Add(itemId);
        }
        else
        {
            _checked.Remove(itemId);
        }

        ShowItems();
    }

    /// <summary>"Rückgängig machen": everything of the run that lies in the backup goes back (after the question); the items show the outcome.</summary>
    public async Task RevertRunAsync()
    {
        if (_run is not { } run || _busy)
        {
            return;
        }

        await RevertAsync(RevertQuestion(run), () => RevertService.RevertRun(run.Id));
    }

    /// <summary>
    /// The question before a whole run goes back (<see cref="Texts.RevertQuestion"/>): what comes back, what cannot. The tray's "Letzten Lauf rückgängig
    /// machen" asks the same.
    /// </summary>
    public static Confirmation RevertQuestion(CleanRun run) => new(T("Lauf rückgängig machen?", "Undo run?"), Texts.RevertQuestion(run), T("Rückgängig machen", "Undo"));

    /// <summary>"Ausgewählte wiederherstellen": the checked items go back (after the question); each shows its outcome.</summary>
    public async Task RestoreCheckedAsync()
    {
        if (_run is not { } run || _busy || _checked.Count == 0)
        {
            return;
        }

        var chosen = HistoryService.Items(run.Id).Where(item => _checked.Contains(item.Id)).ToList();
        var question = new Confirmation(T("Ausgewählte wiederherstellen?", "Restore selected?"),
            F("{0} Ist ein Platz inzwischen belegt, wird die Datei daneben als „… (wiederhergestellt)“ abgelegt.",
                "{0} If a place has been taken in the meantime, the file is put next to it as “… (wiederhergestellt)”.", Texts.ComesBack(chosen)) + Texts.RevertRules(chosen),
            T("Wiederherstellen", "Restore"));
        var ids = _checked.ToList();
        await RevertAsync(question, () => RevertService.RevertItems(run.Id, ids));
    }

    /// <summary>"Sicherung löschen" (after the question): the space is free at once, the run can no longer be reverted.</summary>
    public async Task DeleteBackupAsync()
    {
        if (_run is not { } run || _busy)
        {
            return;
        }

        var question = new Confirmation(T("Sicherung löschen?", "Delete backup?"),
            F("Die Sicherung dieses Laufs ({0}) wird gelöscht – der Platz ist sofort frei. Danach lässt sich der Lauf nicht mehr rückgängig machen. Das Protokoll bleibt.",
                "The backup of this run ({0}) will be deleted – the space is free at once. After that, the run can no longer be undone. The log stays.",
                Ui.FormatSize(run.BackedUpBytes)) + Texts.DisabledStartupLoss(run.Kind == RunKind.Startup ? StartupService.DisabledInBackupCount(run.Id) : 0),
            T("Sicherung löschen", "Delete backup"), IsDestructive: true);
        if (!await Confirm(question))
        {
            return;
        }

        try
        {
            var deleted = BackupService.DeleteBackup(run.Id);
            _run = deleted;
            _checked.Clear();
            ShowRun();
            _message.Show(F("Die Sicherung ist gelöscht – {0} sind wieder frei.", "The backup is deleted – {0} is free again.", Ui.FormatSize(run.BackedUpBytes)), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
    }

    /// <summary>"Protokoll exportieren…": the facts and the protocol into a text file the person chooses.</summary>
    public async Task ExportProtocolAsync()
    {
        if (_run is not { } run)
        {
            return;
        }

        var path = await ChooseExportPath(HistoryActions.ExportFileName(run));
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var written = HistoryActions.ExportProtocol(run.Id, path);
            _message.Show(Machine.IsDemo
                ? F("Das Protokoll ist gespeichert – auf dem Demo-Computer nur im Arbeitsspeicher ({0}).", "The log is saved – on the demo computer only in memory ({0}).", written)
                : F("Das Protokoll ist gespeichert: {0}", "The log is saved: {0}", written), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
    }

    /// <summary>"Sicherung öffnen": the backup folder of the run in Explorer / Finder.</summary>
    public void OpenBackup()
    {
        if (_run is not { } run || HistoryService.BackupFolderOf(run.Id) is not { } folder)
        {
            _message.Show(T("Die Sicherung dieses Laufs ist nicht mehr da.", "The backup of this run is no longer there."), InfoSeverity.Warning);
            return;
        }

        if (Machine.IsDemo)
        {
            _message.Show(F("Auf dem Demo-Computer liegt die Sicherung nur im Arbeitsspeicher: {0}", "On the demo computer, the backup is only in memory: {0}", folder), InfoSeverity.Info);
            return;
        }

        Ui.OpenExternal(folder);
    }

    private static RunItem Item(object row) => (RunItem)row;

    /// <summary>An item the person can choose to put back – never the $I file of a recycle bin entry: it goes back with its entry.</summary>
    private static bool IsRevertible(RunItem item) => Texts.IsChoosable(item);

    private bool CanRevert => _run is { } run && RevertService.CanRevert(run) && !_busy;

    private async Task RevertAsync(Confirmation question, Func<RevertResult> revert)
    {
        if (_run is not { } run || !await Confirm(question))
        {
            return;
        }

        _busy = true;
        UpdateActions();
        try
        {
            // as the user, then – after its own question – what needs administrator rights (the way back of Speicher and Duplikate too)
            var result = await RunRevert.RestOfAsync(revert(), Confirmation.ApproveAdminRevert(Confirm));
            var changed = result.Items.ToList();
            _run = HistoryService.Get(run.Id) ?? result.Run;
            _checked.Clear();
            ResetItemFilters();
            ShowRun();
            _tabs.SelectedItem = _itemsTab;
            _items.Select([.. ShownItems.Where(item => changed.Any(other => other.Id == item.Id))]);
            _message.Show(Texts.RevertOutcome(result), result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
        finally
        {
            _busy = false;
            UpdateActions();
        }
    }

    private void ResetItemFilters()
    {
        _filling = true;
        try
        {
            _itemToolbar.Search.Text = "";
            _itemToolbar.FilterIndex = 0;
            _kindFilter.SelectedIndex = 0;
        }
        finally
        {
            _filling = false;
        }
    }

    private void ShowRun()
    {
        if (_run is not { } run)
        {
            return;
        }

        _title.Text = Texts.TitleOf(run);
        _subtitle.Text = Texts.BackupLine(run);
        _outcome.Show(Texts.Of(run.Outcome), Texts.ColorOf(run.Outcome));
        ShowOverview(run);

        _itemsTab.IsVisible = !run.IsRemote;
        _protocolTab.IsVisible = !run.IsRemote;
        if (run.IsRemote && _tabs.SelectedItem != _overviewTab)
        {
            _tabs.SelectedItem = _overviewTab;
        }

        _checked.IntersectWith(HistoryService.Items(run.Id).Where(IsRevertible).Select(item => item.Id));
        ShowItems();
        var lines = HistoryActions.ProtocolLines(run.Id);
        _log.Clear();
        _log.Append(lines);
        _log.Editor.ScrollToHome();
        _log.IsVisible = lines.Count > 0;
        _noProtocol.IsVisible = lines.Count == 0;
        UpdateActions();
    }

    private void ShowOverview(CleanRun run)
    {
        // a run of values (tweaks, startup entries) has no sizes: what it changed, and what of it is in the backup, counted
        var noSizes = Texts.HasNoSizes(run);
        _removedTile.Label = noSizes ? Texts.Changed : T("Bereinigt", "Cleaned");
        _removedTile.Icon = noSizes ? Texts.IconOf(run.Kind) : "broom"; // a run of tweaks "sliders", of the startup "power"
        _removedTile.Value = noSizes ? Texts.ChangedOf(run, Texts.RemovedCountOf(run)) : Ui.FormatSize(run.RemovedBytes);
        _removedTile.Detail = noSizes ? Texts.Of(run.Kind) : Texts.Count(Texts.RemovedCountOf(run), T("Element", "item"), T("Elemente", "items"));
        _backupTile.Value = run.IsRemote ? "–"
            : noSizes ? Texts.ChangedOf(run, HistoryService.Items(run.Id).Count(item => item.BackedUp && Texts.IsChoosable(item)))
            : Ui.FormatSize(run.BackedUpBytes);
        _backupTile.Detail = run.IsRemote
            ? T("auf dem anderen Gerät", "on the other device")
            : run.HasBackup && run.BackupExpiresAt is { } until ? F("{0} · bis {1}", "{0} · until {1}", Texts.Of(run.BackupState), Texts.Until(until)) : Texts.Of(run.BackupState);
        _problemsTile.Value = Ui.FormatCount(run.SkippedCount);
        _problemsTile.Detail = run.FailedCount == 0 ? T("nichts fehlgeschlagen", "nothing failed") : F("{0} fehlgeschlagen", "{0} failed", Ui.FormatCount(run.FailedCount));

        var facts = new List<MatFact> { new(T("Art", "Kind"), Texts.Of(run.Kind)) };
        if (run.ProfileName.Length > 0)
        {
            facts.Add(new MatFact(T("Profil", "Profile"), run.ProfileName));
        }

        facts.Add(new MatFact(T("Ausgelöst", "Triggered"), Texts.Of(run.Trigger)));
        facts.Add(new MatFact(T("Gestartet", "Started"), Ui.FormatDateTime(run.StartedAt)));
        facts.Add(new MatFact(T("Dauer", "Duration"), run.FinishedAt is { } finished ? Ui.FormatDuration(finished - run.StartedAt) : Texts.Of(run.Outcome)));
        facts.Add(new MatFact(T("Gerät", "Device"), run.IsRemote ? F("{0} (über die Cloud)", "{0} (via the cloud)", run.DeviceName) : F("{0} (dieses Gerät)", "{0} (this device)", run.DeviceName)));
        facts.Add(new MatFact(T("Ergebnis", "Result"), run.Summary.Length > 0 ? $"{Texts.Of(run.Outcome)} – {run.Summary}" : Texts.Of(run.Outcome)));
        facts.Add(new MatFact(T("Sicherung", "Backup"), run.IsRemote ? T("Liegt auf dem anderen Gerät", "On the other device") : Texts.Of(run.BackupState) +
            (run.HasBackup && run.BackupExpiresAt is { } expiry
                ? run.BackedUpBytes > 0 ? F(" – {0} bis {1}", " – {0} until {1}", Ui.FormatSize(run.BackedUpBytes), Texts.Until(expiry)) : F(" bis {0}", " until {0}", Texts.Until(expiry))
                : "")));
        if (!run.IsRemote && run.BackupFolder.Length > 0)
        {
            facts.Add(new MatFact(T("Sicherungsordner", "Backup folder"), run.BackupFolder, IsMono: true));
        }

        _facts.Facts = facts;
        if (run.IsRemote)
        {
            _remoteNote.Show(Texts.RevertExplanation(run), InfoSeverity.Info);
            _explanation.IsVisible = false;
        }
        else
        {
            _remoteNote.Hide();
            _explanation.Text = Texts.RevertExplanation(run);
            _explanation.IsVisible = true;
        }
    }

    private void ShowItems()
    {
        if (_run is not { } run || _filling)
        {
            return;
        }

        // the filter "Ergebnis": 0 every item, 1 the ones that can go back, then the outcomes
        var filter = _itemToolbar.FilterIndex;
        var page = HistoryService.Items(run.Id, new ItemQuery
        {
            Search = _itemToolbar.SearchText,
            Outcome = filter >= 2 ? OutcomeFilters[filter - 2] : null,
            Kind = _kindFilter.SelectedIndex <= 0 || _kindFilter.SelectedIndex > _itemKinds.Count ? null : _itemKinds[_kindFilter.SelectedIndex - 1],
            OnlyRevertible = filter == 1,
            PageSize = int.MaxValue,
        });
        IEnumerable<RunItem> shown = page.Items;
        shown = _itemSort.SelectedIndex switch
        {
            1 => shown.OrderByDescending(item => item.Bytes),
            2 => shown.OrderBy(item => item.Location, StringComparer.CurrentCultureIgnoreCase),
            _ => shown,
        };
        _items.Items = [.. shown];
        var all = HistoryService.Items(run.Id).Count;
        _itemCount.Text = page.Total == all
            ? Texts.Count(all, T("Element", "item"), T("Elemente", "items"))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(page.Total), Texts.Count(all, T("Element", "item"), T("Elementen", "items")));
        UpdateActions();
    }

    private void ToggleAll()
    {
        var revertible = ShownItems.Where(IsRevertible).Select(item => item.Id).ToList();
        if (revertible.Count > 0 && revertible.All(_checked.Contains))
        {
            _checked.ExceptWith(revertible);
        }
        else
        {
            _checked.UnionWith(revertible);
        }

        ShowItems();
    }

    private void UpdateActions()
    {
        var run = _run;
        var tab = _tabs.SelectedItem;
        var local = run is { IsRemote: false };
        var canRevert = CanRevert;
        var hasProtocol = local && run is not null && HistoryActions.HasProtocol(run.Id);
        _revertButton.IsVisible = tab == _overviewTab && canRevert;
        _openBackupButton.IsVisible = tab == _overviewTab && local && run is not null && run.HasBackup;
        _deleteBackupButton.IsVisible = tab == _overviewTab && canRevert;
        _exportButton.IsVisible = tab != _itemsTab && hasProtocol;
        _restoreButton.IsVisible = tab == _itemsTab && canRevert;
        _restoreButton.IsEnabled = _checked.Count > 0 && !_busy;
        _restoreButton.Content = new IconLabel
        {
            Icon = "restore",
            Text = _checked.Count == 0
                ? T("Ausgewählte wiederherstellen", "Restore selected")
                : F("{0} wiederherstellen", "Restore {0}", Texts.Count(_checked.Count, T("Element", "item"), T("Elemente", "items"))),
        };
        var revertible = ShownItems.Where(IsRevertible).Select(item => item.Id).ToList();
        _checkAllButton.IsVisible = tab == _itemsTab && canRevert;
        _checkAllButton.IsEnabled = revertible.Count > 0 && !_busy;
        ((IconLabel)_checkAllButton.Content!).Text = revertible.Count > 0 && revertible.All(_checked.Contains) ? T("Auswahl aufheben", "Clear selection") : T("Alle auswählen", "Select all");
        _revertButton.IsEnabled = _deleteBackupButton.IsEnabled = !_busy;
    }

    private Control BuildOverview()
    {
        var tiles = new TilePanel { MinTileWidth = 200, Children = { _removedTile, _backupTile, _problemsTile } };
        var facts = new Border { Child = _facts }.Themed("MatCard");
        _explanation.Themed("MatText.Muted");
        _remoteNote.Margin = new Thickness(0);
        return new StackPanel
        {
            Spacing = 18,
            Margin = new Thickness(0, 14, 0, 8),
            MaxWidth = OverviewWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { tiles, _remoteNote, facts, _explanation },
        };
    }

    private Control BuildItems()
    {
        AutomationProperties.SetName(_kindFilter, T("Art", "Kind"));
        ToolTip.SetTip(_kindFilter, T("Art", "Kind"));
        AutomationProperties.SetName(_itemToolbar.Filter!, T("Ergebnis", "Result"));
        ToolTip.SetTip(_itemToolbar.Filter!, T("Ergebnis", "Result"));
        _itemSort.ItemsSource = ItemSorts;
        _itemSort.SelectedIndex = 0;
        AutomationProperties.SetName(_itemSort, T("Sortierung", "Sort order"));
        ToolTip.SetTip(_itemSort, T("Sortierung", "Sort order"));
        _kindFilter.SelectionChanged += (_, _) => ShowItems();
        _itemSort.SelectionChanged += (_, _) => ShowItems();
        _itemToolbar.AddExtra(_kindFilter);
        _itemToolbar.AddExtra(_itemSort);
        _itemToolbar.Changed += (_, _) => ShowItems();
        _itemToolbar.Margin = new Thickness(0, 14, 0, 12);

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(_itemToolbar);
        _itemCount.Themed("MatText.Muted");
        _itemCount.VerticalAlignment = VerticalAlignment.Top;
        _itemCount.Margin = new Thickness(12, 23, 0, 0);
        Grid.SetColumn(_itemCount, 1);
        head.Children.Add(_itemCount);

        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        panel.Children.Add(head);
        Grid.SetRow(_items, 1);
        panel.Children.Add(_items);
        return panel;
    }

    /// <summary>A check box only where the item can go back (a skipped item or one already restored has none).</summary>
    private Control CheckCell(RunItem item)
    {
        if (!IsRevertible(item) || !CanRevert)
        {
            return new Panel();
        }

        var box = new CheckBox
        {
            IsChecked = _checked.Contains(item.Id),
            MinWidth = 0,
            Padding = new Thickness(0),
        };
        AutomationProperties.SetName(box, F("Auswählen: {0}", "Select: {0}", Texts.NameOf(item).Name));
        box.IsCheckedChanged += (_, _) =>
        {
            if (box.IsChecked == true)
            {
                _checked.Add(item.Id);
            }
            else
            {
                _checked.Remove(item.Id);
            }

            UpdateActions();
        };
        return box;
    }

    private static Control NameCell(RunItem item)
    {
        var (name, where) = Texts.NameOf(item);
        var cell = TableCells.TwoLines(name, where, Texts.IconOf(item.Kind));
        ToolTip.SetTip(cell, item.Location);
        return cell;
    }

    /// <summary>The size, and the number of files under it when there are several.</summary>
    private static StackPanel SizeCell(RunItem item) =>
        TableCells.Pair(item.Bytes > 0 || item.FileCount > 1 ? Ui.FormatSize(item.Bytes) : "–",
            item.FileCount > 1 ? Texts.Count(item.FileCount, T("Datei", "file"), T("Dateien", "files")) : "", HorizontalAlignment.Right);

    /// <summary>The outcome as a word with its dot; the message column says the rest (an item that did not go back is still in the backup).</summary>
    private static StackPanel OutcomeCell(RunItem item) =>
        TableCells.Pair(new StatePill().Show(Texts.OutcomeOf(item), Texts.ColorOf(item.Outcome)),
            item.Outcome == RunItemOutcome.RestoreFailed ? T("noch in der Sicherung", "still in the backup") : "", indent: 17);

    private async Task<string?> ChooseFileAsync(string suggestedName)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Protokoll exportieren", "Export log"),
            SuggestedFileName = suggestedName,
            DefaultExtension = "txt",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(T("Textdatei", "Text file")) { Patterns = ["*.txt"] }],
        });
        return file?.TryGetLocalPath();
    }
}
