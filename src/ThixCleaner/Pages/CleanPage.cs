using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// "Reinigung" (docs/DESIGN.md › UI 2): the cleaner tree at the left (category › group › cleaner, check boxes, risk and revert badges) with the
/// profile it starts from, "Analysieren" → the result table at the right (toolbar above: search, filter by category, sort by size or name; grouped
/// by cleaner; pagination below) → "Reinigen" with the confirmation over the page (sizes, the backup until when, "Endgültig", what is skipped),
/// the progress, and the result with "Rückgängig machen" and "Im Verlauf ansehen". Every step goes through the business layer (ScanService,
/// CleanService, RevertService); the page only shows.
/// </summary>
public sealed class CleanPage : UserControl, IPage
{
    public static string Heading => T("Reinigung", "Cleaning");

    public static string Intro => T("Temporäre Dateien, Caches und Browser-Spuren auswählen, analysieren und bereinigen – was davon zuerst in die Sicherung kommt, " +
                                    "legt „Reinigung & Sicherung“ in den Einstellungen fest.",
                                    "Select, analyze and clean temporary files, caches and browser traces – what of it goes into the backup first " +
                                    "is set by “Cleaning & backup” in the settings.");

    public static string EmptyText => T("Links auswählen, was bereinigt werden soll, dann „Analysieren“ – dabei wird noch nichts verändert.",
        "Select on the left what to clean, then “Analyze” – nothing is changed yet.");

    private static string[] Sorts => [T("Größte zuerst", "Largest first"), T("Nach Name", "By name"), T("Wie in der Liste", "As in the list")];

    private readonly Panel _root = new();
    private readonly ComboBox _profiles = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CleanerTree _tree;
    private readonly ListToolbar _toolbar;
    private readonly IReadOnlyList<Category> _categories;
    private readonly TextBlock _count = new();
    private readonly InfoBar _message = new();
    private readonly DataTable _table;
    private readonly ContentControl _content = new();
    private readonly Control _empty = PageLayout.EmptyState("broom", EmptyText);
    private readonly CleanProgressView _progress = new();
    private readonly Button _analyse = PageLayout.Primary("search", T("Analysieren", "Analyze"));
    private readonly Button _clean = PageLayout.Primary("broom", T("Reinigen", "Clean"));
    private readonly Button _reanalyse = PageLayout.Button("refresh", T("Erneut analysieren", "Analyze again"));
    private readonly Button _again = PageLayout.Primary("search", T("Neue Analyse", "New analysis"));
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _cancel = PageLayout.Button("x", T("Abbrechen", "Cancel"));
    private List<CleanProfile> _profileList = [];
    private CleanProfile? _profile;
    private ScanResult? _scan;
    private CleanRun? _done;
    private CancellationTokenSource? _work;
    private Mode _mode = Mode.Idle;
    private bool _loading;

    public CleanPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _tree = new CleanerTree(Machine.Platform);
        _tree.SelectionChanged += (_, _) => OnSelectionChanged();
        _categories = [.. CleanerCatalog.Tree(Machine.Platform).Select(category => category.Category)];
        _toolbar = new ListToolbar(T("Ergebnisse durchsuchen", "Search results"), [T("Alle Bereiche", "All areas"), .. _categories.Select(Texts.Of)], Sorts);
        _toolbar.Changed += (_, _) => Fill();
        _table = new DataTable(
        [
            new TableColumn(T("Ort", "Location"), GridLength.Star, row => Place((ResultRow)row)),
            new TableColumn(T("Dateien", "Files"), new GridLength(110), row => DataTable.Text(Texts.FilesOf(((ResultRow)row).Finding, ((ResultRow)row).Location), muted: true),
                HorizontalAlignment.Right),
            new TableColumn(T("Größe", "Size"), new GridLength(96), row => DataTable.Text(Texts.Amount(((ResultRow)row).Finding, ((ResultRow)row).Location), strong: true),
                HorizontalAlignment.Right),
            new TableColumn("Status", new GridLength(170), row => new StatePill().Show(Texts.StateOf(((ResultRow)row).Finding), Texts.ColorOf(((ResultRow)row).Finding))),
        ], T("Ergebnis der Analyse", "Analysis result"))
        {
            EmptyText = T("Nichts gefunden, was zu dieser Suche passt.", "Nothing found that matches this search."),
            KeyOf = row => row is ResultRow result ? $"{result.Finding.Cleaner.Id}|{result.Location.Path}" : row,
        };
        _table.List.SelectionMode = SelectionMode.Single;

        _profiles.SelectionChanged += (_, _) => OnProfileChosen();
        AutomationProperties.SetName(_profiles, T("Profil", "Profile"));
        ToolTip.SetTip(_profiles, T("Das Profil gibt die Auswahl, die eigenen Ordner und die Ausnahmen vor.", "The profile sets the selection, the custom folders and the exclusions."));
        var profileRow = new DockPanel { Margin = new Thickness(0, 0, 14, 14) };
        var profileLabel = new TextBlock { Text = T("Profil", "Profile"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }.Themed("MatText.Muted");
        DockPanel.SetDock(profileLabel, Dock.Left);
        profileRow.Children.Add(profileLabel);
        profileRow.Children.Add(_profiles);
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        left.Children.Add(profileRow);
        Grid.SetRow(_tree, 1);
        left.Children.Add(_tree);

        // the toolbar above the results, the sum of what was found under it (the column is narrower than a list page)
        _toolbar.Search.Width = 210;
        _count.Themed("MatText.Muted");
        _count.Margin = new Thickness(2, -4, 0, 10);
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        right.Children.Add(_toolbar);
        Grid.SetRow(_count, 1);
        right.Children.Add(_count);
        Grid.SetRow(_content, 2);
        right.Children.Add(_content);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("410,28,*") };
        body.Children.Add(left);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        _analyse.Click += async (_, _) => await AnalyseAsync();
        _reanalyse.Click += async (_, _) => await AnalyseAsync();
        _again.Click += async (_, _) => await AnalyseAsync();
        _clean.Click += async (_, _) => await CleanAsync();
        _cancel.Click += (_, _) => _work?.Cancel();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _done);
        _undo.Click += async (_, _) => await UndoAsync();
        var actions = new ActionBar { Children = { _analyse, _clean, _again, _reanalyse, _history, _undo, _cancel } };
        _root.Children.Add(PageLayout.List(Heading, Intro, toolbar: null, _message, body, actions));
        Content = _root;
        LoadProfiles();
        SetMode(Mode.Idle);
    }

    private enum Mode
    {
        Idle,
        Scanning,
        Scanned,
        Cleaning,
        Done,
    }

    /// <summary>
    /// The pictures: the tree with the result of an analysis, the confirmation – also when the drive of the backups is nearly full (for that picture
    /// only) –, the result of a clean (the demo's clean of this morning).
    /// </summary>
    public static IEnumerable<SnapshotScene> Scenes()
    {
        // the drive of the backups nearly full for one picture only
        IDisposable? fullDrive = null;
        return
        [
            new("main-clean", window =>
            {
                window.Show(Section.Clean);
                var page = window.CleanPage;
                page.Choose([.. page._tree.SelectedIds, .. SceneExtras]);
                page.ShowScan(ScanService.Scan(page.Request()));
            }),
            new("main-clean-confirm", window => _ = window.CleanPage.CleanAsync())
            {
                Leave = window => window.CleanPage.CloseConfirmation(),
            },
            // the confirmation when the drive of the backups has no room: "Laufwerk der Sicherung voll", the drive named, "Ohne Sicherung fortfahren"
            new("main-clean-confirm-drive-full", window =>
            {
                fullDrive = DemoMachine.NearlyFullBackupDrive();
                _ = window.CleanPage.CleanAsync();
            })
            {
                Leave = window =>
                {
                    window.CleanPage.CloseConfirmation();
                    fullDrive?.Dispose();
                },
            },
            new("main-clean-done", window =>
            {
                if (HistoryService.LastRun(RunKind.Clean) is { } run)
                {
                    window.CleanPage.ShowDone(run);
                }
            })
            {
                Leave = window => window.CleanPage.Reset(),
            },
        ];
    }

    /// <summary>What the pictures choose besides the profile: cookies and history (a running browser shows), the DNS cache.</summary>
    private static readonly string[] SceneExtras =
        ["browser.edge.cookies", "browser.chrome.cookies", "browser.chrome.history", "win.system.dns", "browser.safari.history", "browser.firefox.cookies", "mac.system.dns"];

    public CleanerTree Tree => _tree;

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public InfoBar Message => _message;

    /// <summary>The analysis shown (null before one).</summary>
    public ScanResult? Scan => _scan;

    /// <summary>The result view after a clean (null otherwise).</summary>
    public CleanResultView? Result => _content.Content as CleanResultView;

    public CleanProgressView Progress => _progress;

    public Button AnalyseButton => _analyse;

    public Button CleanButton => _clean;

    public Button UndoButton => _undo;

    public Button HistoryButton => _history;

    /// <summary>The panel the confirmation lies on.</summary>
    public Panel Host => _root;

    public void Refresh()
    {
        LoadProfiles();
        if (_mode == Mode.Scanned && _scan is not null)
        {
            Fill();
        }
    }

    public void Leave()
    {
        // an analysis stops when the page is left (a clean goes on: it is one run)
        if (_mode == Mode.Scanning)
        {
            _work?.Cancel();
        }
    }

    /// <summary>The cleaners of the tree (tests, the overview's links).</summary>
    public void Choose(IReadOnlyCollection<string> cleanerIds)
    {
        _tree.SelectedIds = cleanerIds;
        OnSelectionChanged();
    }

    /// <summary>What "Analysieren" looks at: the tree's choice with the own folders and patterns of the profile.</summary>
    public ScanRequest Request()
    {
        var profile = _profile ?? ProfileService.ForThisDevice();
        return ScanService.RequestFor(profile, _tree.SelectedIds);
    }

    /// <summary>Starts the analysis of the tree's choice.</summary>
    public async Task AnalyseAsync()
    {
        if (_tree.SelectedIds.Count == 0)
        {
            _message.Show(T("Bitte links mindestens einen Bereich auswählen.", "Please select at least one area on the left."), InfoSeverity.Info);
            return;
        }

        _message.Hide();
        _work = new CancellationTokenSource();
        _progress.Start(T("Analysiere …", "Analyzing …"));
        SetMode(Mode.Scanning);
        var progress = new Progress<ScanProgress>(_progress.Show);
        try
        {
            var scan = await ScanService.ScanAsync(Request(), progress, _work.Token);
            ShowScan(scan);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
            SetMode(_scan is null ? Mode.Idle : Mode.Scanned);
        }
    }

    /// <summary>Shows an analysis (also another page's: the overview's links).</summary>
    public void ShowScan(ScanResult scan)
    {
        _scan = scan;
        _done = null;
        _tree.SelectedIds = [.. _tree.SelectedIds.Union(scan.Findings.Select(finding => finding.Cleaner.Id))];
        _tree.ShowFindings(scan);
        SetMode(Mode.Scanned);
        Fill();
        if (scan.Cancelled)
        {
            _message.Show(T("Die Analyse wurde abgebrochen – das Ergebnis ist unvollständig.", "The analysis was cancelled – the result is incomplete."), InfoSeverity.Warning);
        }
    }

    /// <summary>"Reinigen": the confirmation (when the setting asks for it), then the clean of the chosen findings through one run.</summary>
    public async Task CleanAsync()
    {
        if (_scan is null || _mode != Mode.Scanned)
        {
            return;
        }

        var decision = CleanDecision.Clean;
        if (SettingsService.Get().ConfirmBeforeCleaning)
        {
            decision = await CleanConfirmSheet.ShowAsync(_root, () =>
            {
                // "Erneut prüfen": the browsers that had to be closed are looked at again
                _scan = ScanService.Refresh(_scan);
                Fill();
                return CleanService.Preview(Chosen());
            });
        }

        if (decision == CleanDecision.Cancel || _scan is null)
        {
            return;
        }

        var chosen = Chosen();
        var preview = CleanService.Preview(chosen);
        _work = new CancellationTokenSource();
        _progress.Start(T("Reinige …", "Cleaning …"));
        SetMode(Mode.Cleaning);
        try
        {
            var result = await CleanService.CleanAsync(chosen, new CleanOptions
            {
                Plan = preview.Plan,
                AllowWithoutBackup = decision == CleanDecision.CleanWithoutBackup,
                Progress = new Progress<RunProgress>(_progress.Show),
            }, _work.Token);
            ShowDone(result.Run, result.Items);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
            SetMode(Mode.Scanned);
        }
    }

    /// <summary>Closes the confirmation as "Abbrechen" (the pictures).</summary>
    public void CloseConfirmation() => CleanConfirmSheet.Current(_root)?.Decide(CleanDecision.Cancel);

    /// <summary>Shows what a clean did (also a scheduled run's).</summary>
    public void ShowDone(CleanRun run, IReadOnlyList<RunItem>? items = null)
    {
        _done = run;
        _content.Content = new CleanResultView(run, items ?? HistoryService.Items(run.Id));
        _tree.ShowFindings(null);
        SetMode(Mode.Done);
        _count.Text = "";
    }

    /// <summary>Back to the start (no analysis shown).</summary>
    public void Reset()
    {
        _scan = null;
        _done = null;
        _tree.ShowFindings(null);
        _message.Hide();
        SetMode(Mode.Idle);
    }

    private async Task UndoAsync()
    {
        if (_done is null)
        {
            return;
        }

        try
        {
            // as the user, what needs administrator rights through the helper (the system asks) – the result counts both
            var result = await RunRevert.AllAsync(_done.Id);
            _message.Show(result.Failed == 0
                ? F("Wiederhergestellt: {0}.", "Restored: {0}.", Texts.Count(result.Restored, T("Element", "item"), T("Elemente", "items")))
                : F("{0} wiederhergestellt, {1} nicht – Einzelheiten im Verlauf.", "{0} restored, {1} not – details in History.",
                    Texts.Count(result.Restored, T("Element", "item"), T("Elemente", "items")), Texts.Count(result.Failed, T("Element", "item"), T("Elemente", "items"))),
                result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
            ShowDone(HistoryService.Get(_done.Id) ?? result.Run);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
    }

    /// <summary>The findings of the analysis the tree still chooses (and the own folders of the profile).</summary>
    private ScanResult Chosen() => _scan!.Only([.. _tree.SelectedIds, ScanService.OwnFoldersId]);

    private void LoadProfiles()
    {
        _loading = true;
        try
        {
            _profileList = [.. ProfileService.List()];
            _profile = _profile is null ? ProfileService.ForThisDevice() : _profileList.FirstOrDefault(profile => profile.Id == _profile.Id) ?? ProfileService.ForThisDevice();
            _profiles.ItemsSource = _profileList.Select(profile => profile.Name).ToList();
            _profiles.SelectedIndex = Math.Max(0, _profileList.FindIndex(profile => profile.Id == _profile.Id));
        }
        finally
        {
            _loading = false;
        }

        if (_tree.SelectedIds.Count == 0)
        {
            _tree.SelectedIds = [.. ProfileService.CleanersOf(_profile).Select(cleaner => cleaner.Id)];
        }
    }

    private void OnProfileChosen()
    {
        if (_loading || _profiles.SelectedIndex < 0 || _profiles.SelectedIndex >= _profileList.Count)
        {
            return;
        }

        _profile = _profileList[_profiles.SelectedIndex];
        Choose([.. ProfileService.CleanersOf(_profile).Select(cleaner => cleaner.Id)]);
    }

    private void OnSelectionChanged()
    {
        if (_mode != Mode.Scanned || _scan is null)
        {
            return;
        }

        Fill();
        var missing = _tree.SelectedIds.Count(id => _scan.Find(id) is null);
        if (missing > 0)
        {
            _message.Show(F("{0} noch nicht analysiert – „Erneut analysieren“.", "{0} not analyzed yet – “Analyze again”.",
                Texts.Count(missing, T("neu gewählter Bereich ist", "newly chosen area is"), T("neu gewählte Bereiche sind", "newly chosen areas are"))), InfoSeverity.Info);
        }
        else
        {
            _message.Hide();
        }
    }

    /// <summary>The table: the chosen findings with something in them, grouped by cleaner, filtered, searched and sorted.</summary>
    private void Fill()
    {
        if (_scan is null)
        {
            return;
        }

        var chosen = Chosen();
        var category = _toolbar.FilterIndex == 0 ? (Category?)null : _categories[_toolbar.FilterIndex - 1];
        var findings = chosen.Findings
            .Where(finding => finding.State != FindingState.Empty || !finding.IsEmpty)
            .Where(finding => category is null || finding.Cleaner.Category == category)
            .Select((finding, index) => (Finding: finding, Index: index, Rows: RowsOf(finding).Where(row => _toolbar.Matches(
                row.Finding.Cleaner.Group, row.Finding.Cleaner.Name, row.Location.Path, Texts.PlaceOf(row.Finding, row.Location).Name)).ToList()))
            .Where(item => item.Rows.Count > 0)
            .ToList();
        var ordered = _toolbar.SortIndex switch
        {
            0 => findings.OrderByDescending(item => item.Finding.Bytes).ThenByDescending(item => item.Finding.Entries).ThenBy(item => item.Index),
            1 => findings.OrderBy(item => Texts.Title(item.Finding.Cleaner), StringComparer.CurrentCultureIgnoreCase),
            _ => findings.OrderBy(item => item.Index),
        };
        var rows = new List<object>();
        foreach (var (finding, _, list) in ordered)
        {
            var note = Texts.NoteOf(finding);
            var amount = Texts.Amount(finding);
            rows.Add(new TableGroup(finding.Cleaner.Id, Texts.Title(finding.Cleaner),
                string.Join(" · ", new[] { amount, note }.Where(part => part.Length > 0)), IconOf(finding.Cleaner.Category)));
            rows.AddRange(_toolbar.SortIndex == 0 ? list.OrderByDescending(row => row.Location.Bytes).ThenByDescending(row => row.Location.Entries) : list);
        }

        _table.Items = rows;
        var cleanable = chosen.Findings.Where(finding => finding.CanClean).ToList();
        var (cookies, entries) = Texts.RowsOf(cleanable);
        var what = Texts.WhatOf(cleanable.Sum(finding => finding.Files), cookies, entries);
        var empty = chosen.Findings.Count(finding => finding.State == FindingState.Empty);
        _count.Text = string.Join(" · ", new[]
        {
            Ui.FormatSize(cleanable.Sum(finding => finding.Bytes)),
            what,
            empty > 0 ? F("{0} leer", "{0} empty", Texts.Count(empty, T("Bereich", "area"), T("Bereiche", "areas"))) : "",
        }.Where(part => part.Length > 0));
        _clean.IsEnabled = cleanable.Count > 0;
    }

    /// <summary>The rows of a finding: its places with something in them (or that could not be read); a finding without one gets one row.</summary>
    private static IEnumerable<ResultRow> RowsOf(ScanFinding finding)
    {
        var places = finding.Locations
            .Where(location => location.Kind == ScanLocationKind.Command || location.Files > 0 || location.Bytes > 0 || location.Entries > 0 || location.Unreadable)
            .ToList();
        if (places.Count == 0 && finding.Locations.Count > 0 && finding.State != FindingState.Empty)
        {
            places.Add(finding.Locations[0]);
        }

        return places.Select(location => new ResultRow(finding, location));
    }

    private static StackPanel Place(ResultRow row)
    {
        var (name, detail) = Texts.PlaceOf(row.Finding, row.Location);
        var cell = DataTable.TwoLines(name, detail);
        foreach (var line in cell.Children.OfType<TextBlock>())
        {
            // a path stays on one line (shortened at its end), the row keeps its height
            line.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        }

        if (cell.Children.Count > 1 && cell.Children[^1] is TextBlock path)
        {
            path.TextTrimming = Avalonia.Media.TextTrimming.LeadingCharacterEllipsis;
        }

        ToolTip.SetTip(cell, row.Location.Path.Length > 0 ? row.Location.Path : row.Finding.Cleaner.Description);
        return cell;
    }

    private static string IconOf(Category category) => category switch
    {
        Category.System => "monitor",
        Category.Browser => "globe",
        Category.Application => "apps",
        Category.Developer => "code",
        Category.Privacy => "eye-off",
        _ => "sparkles",
    };

    private void SetMode(Mode mode)
    {
        _mode = mode;
        var busy = mode is Mode.Scanning or Mode.Cleaning;
        _analyse.IsVisible = mode == Mode.Idle;
        _clean.IsVisible = mode == Mode.Scanned;
        _reanalyse.IsVisible = mode == Mode.Scanned;
        _again.IsVisible = mode == Mode.Done;
        _history.IsVisible = mode == Mode.Done;
        _undo.IsVisible = mode == Mode.Done;
        _undo.IsEnabled = _done is not null && RevertService.CanRevert(HistoryService.Get(_done.Id) ?? _done);
        _cancel.IsVisible = busy;
        _tree.IsEnabled = !busy;
        _profiles.IsEnabled = !busy;
        _toolbar.IsVisible = mode == Mode.Scanned;
        _count.IsVisible = mode == Mode.Scanned;
        _content.Content = mode switch
        {
            Mode.Idle => _empty,
            Mode.Scanning or Mode.Cleaning => _progress,
            Mode.Scanned => _table,
            _ => _content.Content is CleanResultView view ? view : _empty,
        };
    }

    /// <summary>A row of the table: a place of a finding.</summary>
    private sealed record ResultRow(ScanFinding Finding, ScanLocation Location);
}
