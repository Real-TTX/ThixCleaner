using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// "Verlauf" (docs/DESIGN.md › UI 9): the runs of this device and – from the cloud – of the others. Above the table the toolbar (search, the filters
/// Art / Gerät / Sicherung, the order), above that the totals of this device; below it the pagination and the actions (Öffnen, Rückgängig machen).
/// A run opens in its detail (<see cref="RunDetailView"/>: Übersicht | Elemente | Protokoll). Everything is read and done through the business
/// layer (HistoryService, RevertService, BackupService, HistoryActions).
/// </summary>
public sealed class HistoryPage : UserControl, IPage
{
    public static string Heading => T("Verlauf", "History");

    public static string Intro => T("Jeder Lauf – jede Reinigung und jede Änderung – mit seinen Elementen und seinem Protokoll; was in der Sicherung liegt, holst du hier zurück.",
        "Every run – every cleaning and every change – with its items and its log; whatever is in the backup, you get back here.");

    public static string EmptyText => T("Noch kein Lauf. Sobald ThixCleaner etwas entfernt oder ändert, steht es hier – mit allem, was du zurückholen kannst.",
        "No run yet. As soon as ThixCleaner removes or changes something, it shows up here – with everything you can get back.");

    public static string NothingFoundText => T("Kein Lauf passt zur Suche oder zu den Filtern.", "No run matches the search or the filters.");

    /// <summary>The states of the filter "Sicherung" after "Jede Sicherung", in this order.</summary>
    public static readonly IReadOnlyList<BackupState> BackupFilterStates =
        [BackupState.Backed, BackupState.Partial, BackupState.PartlyRestored, BackupState.Restored, BackupState.Expired, BackupState.Deleted, BackupState.None];

    /// <summary>The orders of the toolbar, in the order of <see cref="RunSort"/>.</summary>
    public static readonly IReadOnlyList<RunSort> Sorts = [RunSort.Newest, RunSort.Oldest, RunSort.Largest, RunSort.Kind];

    private readonly IReadOnlyList<RunKind> _kinds;
    private readonly ListToolbar _toolbar;
    private readonly ComboBox _deviceFilter = new() { MinWidth = 160 };
    private readonly ComboBox _backupFilter = new() { MinWidth = 160 };
    private readonly ComboBox _sort = new() { MinWidth = 160 };
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly StatTile _runsTile = new("restore", T("Läufe auf diesem Gerät", "Runs on this device"), compact: true);
    private readonly StatTile _removedTile = new("broom", T("Bereinigt", "Cleaned"), compact: true);
    private readonly StatTile _backupTile = new("archive", T("In der Sicherung", "In the backup"), compact: true);
    private readonly Button _openButton = PageLayout.Button("eye", T("Öffnen", "Open"));
    private readonly Button _revertButton = PageLayout.Button("restore", T("Rückgängig machen", "Undo"));
    private readonly Control _listView;
    private readonly RunDetailView _detail = new();
    private IReadOnlyList<string> _devices = [];
    private bool _loading;

    public HistoryPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _kinds = [.. Enum.GetValues<RunKind>().Where(kind => kind != (Machine.IsMacOS ? RunKind.Registry : RunKind.Leftovers))];
        _toolbar = new ListToolbar(T("Verlauf durchsuchen", "Search history"), [T("Alle Arten", "All kinds"), .. _kinds.Select(Texts.Of)]);
        _toolbar.Search.Width = 220; // the four choices and the count fit in one line next to it
        AutomationProperties.SetName(_toolbar.Filter!, T("Art", "Kind"));
        ToolTip.SetTip(_toolbar.Filter!, T("Art", "Kind"));
        AddFilter(_deviceFilter, T("Gerät", "Device"));
        _backupFilter.ItemsSource = new[] { T("Jede Sicherung", "Any backup") }.Concat(BackupFilterStates.Select(Texts.Of)).ToList();
        _backupFilter.SelectedIndex = 0;
        AddFilter(_backupFilter, T("Sicherung", "Backup"));
        _sort.ItemsSource = Sorts.Select(Texts.Of).ToList();
        _sort.SelectedIndex = 0;
        AddFilter(_sort, T("Sortierung", "Sort order"));
        _toolbar.Changed += (_, _) => Show();

        _table = new DataTable(
        [
            new TableColumn(T("Datum", "Date"), new GridLength(1.3, GridUnitType.Star), row => TableCells.Text(Ui.FormatDateTime(Run(row).StartedAt))),
            new TableColumn(T("Art", "Kind"), new GridLength(1.2, GridUnitType.Star), row => TableCells.TwoLines(Texts.Of(Run(row).Kind), "", Texts.IconOf(Run(row).Kind))),
            new TableColumn(T("Profil / Auslöser", "Profile / trigger"), new GridLength(1.5, GridUnitType.Star), row => TableCells.Pair(
                Run(row).ProfileName.Length > 0 ? Run(row).ProfileName : "–", Texts.Of(Run(row).Trigger))),
            new TableColumn(T("Elemente", "Items"), new GridLength(0.8, GridUnitType.Star), row => TableCells.Text(Ui.FormatCount(Run(row).ItemCount)), HorizontalAlignment.Right),
            new TableColumn(T("Bereinigt", "Cleaned"), new GridLength(0.9, GridUnitType.Star), row => TableCells.Text(Texts.RemovedOf(Run(row))), HorizontalAlignment.Right),
            new TableColumn(T("Sicherung", "Backup"), new GridLength(1.7, GridUnitType.Star), row => BackupCell(Run(row))),
            new TableColumn(T("Gerät", "Device"), new GridLength(1.4, GridUnitType.Star), row => DeviceCell(Run(row))),
        ], T("Läufe", "Runs"))
        {
            KeyOf = row => Run(row).Id,
            EmptyText = EmptyText,
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowRun(Run(row).Id);

        _openButton.Click += (_, _) =>
        {
            if (Selected() is { } run)
            {
                ShowRun(run.Id);
            }
        };
        _revertButton.Click += async (_, _) => await RevertSelectedAsync();
        _detail.Closed += (_, done) =>
        {
            ShowList();
            if (done is not null)
            {
                _message.Show(done, InfoSeverity.Success);
            }
        };

        var tiles = new TilePanel { MinTileWidth = 220, Children = { _runsTile, _removedTile, _backupTile } };
        _listView = PageLayout.List(Heading, Intro, _toolbar, _message, _table, new ActionBar { Children = { _openButton, _revertButton } }, _count, tiles);
        Content = _listView;

        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Run)
            {
                Ui.Post(OnRunsChanged);
            }
        };
        Load();
    }

    public ListToolbar Toolbar => _toolbar;

    public ComboBox DeviceFilter => _deviceFilter;

    public ComboBox BackupFilter => _backupFilter;

    public ComboBox SortBox => _sort;

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public TextBlock CountText => _count;

    public Button OpenButton => _openButton;

    public Button RevertButton => _revertButton;

    public RunDetailView Detail => _detail;

    /// <summary>The kinds of the filter "Art" after "Alle Arten" (the kind of the other system is left out).</summary>
    public IReadOnlyList<RunKind> Kinds => _kinds;

    /// <summary>The entries of the filter "Gerät": "Alle Geräte", "Dieses Gerät (…)", then the other devices of the history.</summary>
    public IReadOnlyList<string> Devices => _devices;

    /// <summary>The runs shown (every page of the table).</summary>
    public IReadOnlyList<CleanRun> Runs => [.. _table.Items.OfType<CleanRun>()];

    /// <summary>The totals of this device (tests).</summary>
    public StatTile RunsTile => _runsTile;

    public StatTile BackupTile => _backupTile;

    /// <summary>
    /// The pictures of "Verlauf": the list, the detail of this morning's clean on each of its tabs (the run with a backup and a skipped item).
    /// </summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-history", window => window.Show(Section.History)),
        new("main-run", window => ShowMorning(window, RunDetailView.OverviewTab)) { Leave = window => window.HistoryPage.ShowList() },
        new("main-run-items", window => ShowMorning(window, RunDetailView.ItemsTab)) { Leave = window => window.HistoryPage.ShowList() },
        new("main-run-protocol", window => ShowMorning(window, RunDetailView.ProtocolTab)) { Leave = window => window.HistoryPage.ShowList() },
        // the question before a run goes back – "Rückgängig machen" here and the tray's "Letzten Lauf rückgängig machen" ask it alike (the dialog alone)
        new("dialog-revert-question", ShowRevertQuestion)
        {
            Capture = window => window.OwnedWindows.OfType<Dialogs.ConfirmDialog>().LastOrDefault(),
            Leave = window =>
            {
                foreach (var dialog in window.OwnedWindows.OfType<Dialogs.ConfirmDialog>().ToList())
                {
                    dialog.Close();
                }
            },
        },
    ];

    /// <summary>The question of the tray's "Letzten Lauf rückgängig machen" for the newest run that can go back (the demo's clean of this morning).</summary>
    private static void ShowRevertQuestion(MainWindow window)
    {
        if (HistoryService.LastRevertibleRun() is not { } run)
        {
            return;
        }

        var question = RunDetailView.RevertQuestion(run);
        _ = Dialogs.ConfirmDialog.AskAsync(window, question.Title, question.Message, question.ConfirmText, question.IsDestructive);
    }

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
            return;
        }

        _detail.Reload();
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    /// <summary>Opens a run in its detail (on a tab: <see cref="RunDetailView.OverviewTab"/> …).</summary>
    public void ShowRun(Guid runId, string? tab = null)
    {
        if (HistoryService.Get(runId) is not { } run)
        {
            _message.Show(T("Diesen Lauf gibt es nicht mehr.", "This run no longer exists."), InfoSeverity.Warning);
            Load();
            return;
        }

        _message.Hide();
        _detail.Load(run, tab);
        Content = _detail;
    }

    /// <summary>Reads the runs again (the filter "Gerät" with the devices of the history) and shows them.</summary>
    public void Load()
    {
        _loading = true;
        try
        {
            var chosen = _deviceFilter.SelectedIndex >= 2 && _deviceFilter.SelectedIndex < _devices.Count ? _devices[_deviceFilter.SelectedIndex] : null;
            var keep = Math.Max(0, Math.Min(_deviceFilter.SelectedIndex, 1));
            var others = HistoryService.Devices().Where(device => !string.Equals(device, Machine.ComputerName, StringComparison.OrdinalIgnoreCase));
            _devices = [T("Alle Geräte", "All devices"), F("Dieses Gerät ({0})", "This device ({0})", Machine.ComputerName), .. others];
            _deviceFilter.ItemsSource = _devices;
            var index = chosen is null ? -1 : _devices.ToList().FindIndex(device => string.Equals(device, chosen, StringComparison.OrdinalIgnoreCase));
            _deviceFilter.SelectedIndex = index >= 2 ? index : keep;
            ShowTotals();
        }
        finally
        {
            _loading = false;
        }

        Show();
    }

    /// <summary>The query of the toolbar (every run of the filters: the table pages them).</summary>
    public RunQuery Query()
    {
        var device = Math.Max(0, _deviceFilter.SelectedIndex);
        var backup = Math.Max(0, _backupFilter.SelectedIndex);
        return new RunQuery
        {
            Search = _toolbar.SearchText,
            Kind = _toolbar.FilterIndex == 0 ? null : _kinds[_toolbar.FilterIndex - 1],
            Local = device == 1 ? true : null,
            Device = device >= 2 && device < _devices.Count ? _devices[device] : null,
            Backup = backup == 0 ? null : BackupFilterStates[backup - 1],
            Sort = Sorts[Math.Clamp(_sort.SelectedIndex, 0, Sorts.Count - 1)],
            PageSize = int.MaxValue,
        };
    }

    private static CleanRun Run(object row) => (CleanRun)row;

    private static void ShowMorning(MainWindow window, string tab)
    {
        window.Show(Section.History);
        if (HistoryService.LastRun(RunKind.Clean) is { } morning)
        {
            window.HistoryPage.ShowRun(morning.Id, tab);
        }
    }

    private void AddFilter(ComboBox box, string name)
    {
        AutomationProperties.SetName(box, name);
        ToolTip.SetTip(box, name);
        box.SelectionChanged += (_, _) =>
        {
            if (!_loading)
            {
                _toolbar.RaiseChanged();
            }
        };
        _toolbar.AddExtra(box);
    }

    private void OnRunsChanged()
    {
        if (Content == _listView)
        {
            Load();
            return;
        }

        _detail.Reload();
    }

    private void Show()
    {
        if (_loading)
        {
            return;
        }

        var page = HistoryService.Runs(Query());
        var total = HistoryService.Runs(new RunQuery { PageSize = 1 }).Total;
        _table.EmptyText = total == 0 ? EmptyText : NothingFoundText;
        _table.Items = [.. page.Runs];
        _count.Text = page.Total == total
            ? Texts.Count(total, T("Lauf", "run"), T("Läufe", "runs"))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(page.Total), Texts.Count(total, T("Lauf", "run"), T("Läufen", "runs")));
        UpdateActions();
    }

    private void ShowTotals()
    {
        var totals = HistoryService.Totals();
        _runsTile.Value = Ui.FormatCount(totals.RunCount);
        _runsTile.Detail = totals.LastRun is { } last ? F("Zuletzt: {0}", "Last: {0}", Ui.FormatDateTime(last)) : T("Noch kein Lauf", "No run yet");
        _removedTile.Value = Ui.FormatSize(totals.RemovedBytes);
        _removedTile.Detail = T("von allen Läufen zusammen", "by all runs together");
        _backupTile.Value = Ui.FormatSize(totals.BackupBytes);
        _backupTile.Detail = totals.RevertibleRuns == 0
            ? T("Nichts zum Zurückholen", "Nothing to get back")
            : Texts.Count(totals.RevertibleRuns, T("Sicherung", "backup"), T("Sicherungen", "backups")) + Texts.NextExpiry(totals);
    }

    private CleanRun? Selected() => _table.SelectedItem as CleanRun;

    private void UpdateActions()
    {
        var run = Selected();
        _openButton.IsEnabled = run is not null;
        _revertButton.IsEnabled = run is not null && RevertService.CanRevert(run);
    }

    private async Task RevertSelectedAsync()
    {
        if (Selected() is not { } run)
        {
            return;
        }

        ShowRun(run.Id);
        if (Content == _detail)
        {
            await _detail.RevertRunAsync();
        }
    }

    private static StackPanel BackupCell(CleanRun run)
    {
        var (word, color) = run.IsRemote ? (T("Auf dem anderen Gerät", "On the other device"), "Mat.TextFaint") : (Texts.Of(run.BackupState), Texts.ColorOf(run.BackupState));
        return TableCells.Pair(new StatePill().Show(word, color), Texts.BackupDetailOf(run), indent: 17);
    }

    private static Control DeviceCell(CleanRun run)
    {
        if (!run.IsRemote)
        {
            return TableCells.Text(run.DeviceName, muted: true);
        }

        return new IconLabel { Icon = "cloud", Text = run.DeviceName, IconSize = 14 };
    }
}
