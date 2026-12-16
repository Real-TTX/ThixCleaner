using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// "Tweaks" (docs/DESIGN.md › Tweaks): the vetted settings of the machine's system with their state – the toolbar above (search, Alle | Geändert |
/// Standard | Empfohlen, the area, the order), the table grouped by area (name and what it does, the badges, when it shows, the state, a check box
/// where it can be changed), tiles for the system and the numbers, an offer of another device; below, left-aligned: Anwenden, Empfohlene
/// auswählen, Auswahl aufheben, Details, Neu einlesen, &lt;gap&gt; Auf Standard zurücksetzen. A change asks first (<see cref="TweakConfirmSheet"/>:
/// the exact values), goes as one run through <see cref="TweakService"/> and ends in a result with the restarts it needs (only on a click),
/// "Im Verlauf ansehen" and "Rückgängig machen". The detail of a tweak is <see cref="TweakDetailView"/>. What the machine's system does not have is
/// hidden; under the policy DisableTweaks the page only shows.
/// </summary>
public sealed class TweaksPage : UserControl, IPage
{
    public const string Heading = "Tweaks";

    public static string Intro => T("Versteckte Einstellungen des Systems – geprüft, einzeln erklärt und umkehrbar: „Auf Standard zurücksetzen“ stellt die " +
                                    "Einstellung des Systems wieder her, und der Wert davor kommt – wie unter „Reinigung & Sicherung“ eingestellt – in die Sicherung.",
                                    "Hidden settings of the system – vetted, explained one by one and reversible: “Reset to default” restores the system’s " +
                                    "setting, and the value before goes into the backup – as set under “Cleaning & backup”.");

    /// <summary>The least height of the table: in a shorter window the page scrolls, the table never shrinks to a slit.</summary>
    public const double MinTableHeight = 220;

    /// <summary>Below this width of the table the column "Hinweise" is left out and its marks go under the name (the smallest window: about 650 px).</summary>
    public const double CompactWidth = 820;

    public static string FilteredOutText => T("Kein Tweak passt zur Suche oder zum Filter.", "No tweak matches the search or the filter.");

    /// <summary>The words of the policy DisableTweaks on the page.</summary>
    public static string DisabledText => T("Ein Administrator hat Tweaks abgeschaltet (Richtlinie DisableTweaks) – die Seite zeigt nur, was eingestellt ist. " +
                                           "Was ThixCleaner schon geändert hat, lässt sich im Verlauf weiterhin rückgängig machen.",
                                           "An administrator has turned tweaks off (policy DisableTweaks) – the page only shows what is set. " +
                                           "What ThixCleaner has already changed can still be undone in History.");

    // compared by index (TweakFilter, TweakSort), never by text
    private static string[] Filters => [T("Alle", "All"), T("Geändert", "Changed"), T("Standard", "Default"), T("Empfohlen", "Recommended")];

    private static string[] Sorts => [T("Nach Bereich", "By area"), T("Nach Name", "By name"), T("Nach Status", "By state")];

    /// <summary>What the pictures of the confirmation and the result choose (an Explorer restart, two values of one tweak; on the Mac three restarts).</summary>
    private static readonly string[] SceneChoice = ["win.privacy.advertising-id", "win.tips.windows-tips", "win.explorer.file-extensions"];

    private static readonly string[] MacSceneChoice = ["mac.finder.search-current-folder", "mac.dock.autohide-fast", "mac.screenshot.location-pictures"];

    private readonly Panel _root = new();
    private readonly ContentControl _view = new();
    private readonly Grid _listView;
    private readonly FitOrScroll _listPage;
    private readonly StackPanel _effects = new() { Spacing = 12 };
    private readonly StackPanel _top = new() { Spacing = 12 };
    private readonly ListToolbar _toolbar = new(T("Tweaks durchsuchen", "Search tweaks"), Filters, Sorts);
    private readonly ComboBox _area = new() { MinWidth = 170 };
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly InfoBar _notice = new();
    private readonly TextBlock _count = new();
    private readonly StatTile _systemTile = new("monitor", "System", compact: true);
    private readonly StatTile _changedTile = new("sliders", T("Geändert", "Changed"), compact: true);
    private readonly StatTile _recommendedTile = new("star", T("Empfohlen offen", "Open recommendations"), compact: true);
    private readonly StatTile _managedTile = new("lock", T("Verwaltet", "Managed"), compact: true);
    private readonly Border _offerCard;
    private readonly TextBlock _offerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _takeOver = PageLayout.Button("download", T("Übernehmen …", "Adopt …"));
    private readonly Button _hideOffer = PageLayout.Button("eye-off", T("Ausblenden", "Hide"));
    private readonly ProgressPanel _progress = new();
    private readonly ScrollViewer _resultHost = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly Button _apply = PageLayout.Primary("check", T("Anwenden", "Apply"));
    private readonly Button _chooseRecommended = PageLayout.Button("star", T("Empfohlene auswählen", "Select recommended"));
    private readonly Button _clearChoice = PageLayout.Button("minus", T("Auswahl aufheben", "Clear selection"));
    private readonly Button _details = PageLayout.Button("eye", "Details");
    private readonly Button _reload = PageLayout.Button("refresh", T("Neu einlesen", "Reload"));
    private readonly Button _reset = ResetButton();
    private readonly Dictionary<TweakEffect, Button> _restarts = [];
    private readonly Button _toList = PageLayout.Button("back", T("Zur Liste", "Back to list"));
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly TweakDetailView _detail = new();
    private readonly HashSet<string> _chosen = new(StringComparer.Ordinal);
    private readonly HashSet<TweakEffect> _restarted = [];
    private readonly List<Action<TweaksPage>> _whenLoaded = [];
    private readonly List<TweakCategory> _areas = [];
    private TweakList? _list;
    private IReadOnlyList<TweakOffer> _offers = [];
    private TweakResult? _result;
    private Step _step = Step.List;
    private CancellationTokenSource? _loading;
    private OsPlatform? _platform;
    private (string Id, string? Tab)? _wanted;
    private int _shown;
    private bool _busy;
    private bool _compact;

    public TweaksPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = plan => TweakConfirmSheet.ShowAsync(_root, plan);

        // the toolbar: search, filter, area, order
        AutomationProperties.SetName(_area, T("Bereich", "Area"));
        ToolTip.SetTip(_area, T("Bereich", "Area"));
        _toolbar.AddExtra(_area);
        _toolbar.Children.Remove(_area);
        _toolbar.Children.Insert(_toolbar.Children.IndexOf(_toolbar.Filter!) + 1, _area);
        _area.SelectionChanged += (_, _) => _toolbar.RaiseChanged();
        _toolbar.Changed += (_, _) => Fill();

        _table = new DataTable(
        [
            new TableColumn("", new GridLength(34), row => CheckOf((TweakEntry)row)),
            new TableColumn("Tweak", new GridLength(1, GridUnitType.Star), row => NameCell((TweakEntry)row, withHints: _compact)),
            new TableColumn(T("Hinweise", "Notes"), new GridLength(210), row => HintsCell((TweakEntry)row)),
            new TableColumn("Status", new GridLength(140), row => StateCell((TweakEntry)row)),
        ], "Tweaks")
        {
            KeyOf = row => row switch
            {
                TweakEntry entry => entry.Id,
                TableGroup group => "area:" + group.Key,
                _ => row,
            },
            EmptyText = FilteredOutText,
        };
        _table.List.SelectionMode = SelectionMode.Single;
        // a narrow table (the smallest window) leaves the column "Hinweise" out: its marks go under the name with the badges
        _table.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 0 && (e.NewSize.Width < CompactWidth) != _compact)
            {
                Dispatcher.UIThread.Post(() => UseCompact(_table.Bounds.Width < CompactWidth));
            }
        };
        _table.SelectionChanged += (_, _) => UpdateButtons();
        _table.RowActivated += (_, row) =>
        {
            if (row is TweakEntry entry)
            {
                ShowDetail(entry);
            }
        };

        // the tiles, an offer of another device, the policy and the backup mode – above the toolbar (the four tiles in one row from about 1000 px on)
        var tiles = new TilePanel { MinTileWidth = 160, Children = { _systemTile, _changedTile, _recommendedTile, _managedTile } };
        _offerCard = BuildOfferCard();
        _notice.Margin = new Thickness(0);
        _top.Children.Add(_notice);
        _top.Children.Add(tiles);
        _top.Children.Add(_offerCard);

        // the restarts stand in the result card, each next to the note of its effect
        foreach (var effect in new[] { TweakEffect.ExplorerRestart, TweakEffect.FinderRestart, TweakEffect.DockRestart, TweakEffect.MenuBarRestart })
        {
            var button = PageLayout.Button("refresh", Texts.RestartOf(effect));
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(30, 8, 0, 0);
            button.Click += async (_, _) => await RestartAsync(effect);
            _restarts[effect] = button;
        }

        _apply.Click += async (_, _) => await ApplyChosenAsync();
        _reset.Click += async (_, _) => await ResetChosenAsync();
        _chooseRecommended.Click += (_, _) => ChooseRecommended();
        _clearChoice.Click += (_, _) => Choose([]);
        _details.Click += (_, _) =>
        {
            if (Selected is { } entry)
            {
                ShowDetail(entry);
            }
        };
        _reload.Click += async (_, _) => await LoadAsync();
        _toList.Click += (_, _) => BackToList();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _result?.Run);
        _undo.Click += async (_, _) => await UndoAsync();
        _takeOver.Click += async (_, _) => await TakeOverAsync();
        _hideOffer.Click += (_, _) => HideOffer();

        _detail.ApplyRequested += async (_, _) => await ChangeAsync(TweakSide.Applied, _detail.Entry is { } entry ? [entry.Id] : []);
        _detail.ResetRequested += async (_, _) => await ChangeAsync(TweakSide.Default, _detail.Entry is { } entry ? [entry.Id] : []);
        _detail.BackRequested += (_, _) => ShowList();
        _detail.RunRequested += (_, runId) => (Ui.WindowOf(this) as MainWindow)?.ShowRun(runId);

        // the list: positive to negative, "Auf Standard zurücksetzen" after the gap; a result: Zur Liste, Im Verlauf ansehen, Rückgängig machen
        var actions = new ActionBar();
        actions.Children.AddRange([_apply, _chooseRecommended, _clearChoice, _details, _reload, _toList, _history, _undo, _reset]);
        var body = new Grid { Children = { _table, _progress, _resultHost } };
        _listView = PageLayout.List(Heading, Intro, _toolbar, _message, body, actions, _count, _top);
        _listPage = new FitOrScroll(_listView, body, MinTableHeight);
        _view.Content = _listPage;
        _root.Children.Add(_view);
        Content = _root;
        Show(Step.List);
    }

    private enum Step
    {
        List,
        Working,
        Done,
    }

    /// <summary>
    /// The pictures: the list of the Windows demo with the recommended tweaks chosen, the detail of a tweak changed in part (Übersicht, Änderungen),
    /// the confirmation of three tweaks and the result they would show (drawn from their plan, nothing is changed) – and the list, a detail and the
    /// confirmation on the Mac demo. On either host each picture is drawn on the demo computer of its system.
    /// </summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-tweaks", window => Open(window, page => page.ChooseRecommended()), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-tweak", window => Open(window, page => page.ShowTweak("win.privacy.settings-suggestions")), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-tweak-changes",
            window => Open(window, page => page.ShowTweak("win.privacy.settings-suggestions", TweakDetailView.ChangesTab)), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-tweaks-confirm", window => Open(window, page => page.ConfirmScene(SceneChoice)), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.Windows, "main-tweaks-done", window => Open(window, page => _ = page.ShowSceneResultAsync(SceneChoice)), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.MacOS, "main-tweaks-mac", window => Open(window, page => page.ChooseRecommended()), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.MacOS, "main-tweak-mac",
            window => Open(window, page => page.ShowTweak("mac.dock.autohide-fast", TweakDetailView.ChangesTab)), SceneLeave),
        ReviewSteps.OnDemoOf(OsPlatform.MacOS, "main-tweaks-confirm-mac", window => Open(window, page => page.ConfirmScene(MacSceneChoice)), SceneLeave),
    ];

    /// <summary>The tweaks of the last reading (null before one; tests).</summary>
    public TweakList? List => _list;

    /// <summary>The ids of the chosen tweaks (tests).</summary>
    public IReadOnlyCollection<string> Chosen => _chosen;

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    /// <summary>The filter "Bereich" of the toolbar (tests).</summary>
    public ComboBox AreaFilter => _area;

    public InfoBar Message => _message;

    /// <summary>The policy, the backup mode and the notes of the reading above the tiles (tests).</summary>
    public InfoBar Notice => _notice;

    public TextBlock CountText => _count;

    public TweakDetailView Detail => _detail;

    /// <summary>The panel the confirmation lies on.</summary>
    public Panel Host => _root;

    public StatTile SystemTile => _systemTile;

    public Border OfferCard => _offerCard;

    /// <summary>The words of the offer of another device (tests).</summary>
    public string OfferText => _offerText.Text ?? "";

    public Button TakeOverButton => _takeOver;

    public Button HideOfferButton => _hideOffer;

    public Button ApplyButton => _apply;

    public Button ChooseRecommendedButton => _chooseRecommended;

    public Button ClearChoiceButton => _clearChoice;

    public Button ResetChosenButton => _reset;

    public Button DetailsButton => _details;

    public Button HistoryButton => _history;

    public Button UndoButton => _undo;

    public Button BackToListButton => _toList;

    /// <summary>The button of a restart after a run ("Explorer neu starten", …).</summary>
    public Button RestartButton(TweakEffect effect) => _restarts[effect];

    /// <summary>The result of the last run (null while the list is shown; tests).</summary>
    public TweakResult? Result => _result;

    /// <summary>The result card after a run (tests).</summary>
    public Control? ResultCard => _step == Step.Done ? _resultHost.Content as Control : null;

    /// <summary>How the page asks before a change (the sheet over the page; a test answers itself).</summary>
    public Func<TweakPlan, Task<TweakDecision>> Confirm { get; set; }

    /// <summary>Whether the detail of a tweak is shown.</summary>
    public bool IsDetailShown => _view.Content == _detail;

    /// <summary>Whether the page reads or changes something (tests wait for it).</summary>
    public bool IsBusy => _busy || _loading is not null;

    private TweakEntry? Selected => _table.SelectedItem as TweakEntry;

    private InfoBar CurrentMessage => IsDetailShown ? _detail.Message : _message;

    /// <summary>The "Auf Standard zurücksetzen" of the list and of the detail: the negative action, after the gap.</summary>
    internal static Button ResetButton()
    {
        var button = PageLayout.Button("toggle", T("Auf Standard zurücksetzen", "Reset to default"));
        ActionBar.SetSeparated(button, true);
        return button;
    }

    /// <summary>The badges of a tweak – always with their words: "Empfohlen", "Vorsicht", "Wirkung nicht garantiert", "Nicht geprüft".</summary>
    internal static IReadOnlyList<Control> BadgesOf(TweakEntry entry)
    {
        var badges = new List<Control>();
        void Add(string word, string tint, string text, string tip)
        {
            var chip = Chips.Word(word, tint, text);
            ToolTip.SetTip(chip, tip);
            badges.Add(chip);
        }

        if (entry.IsRecommended)
        {
            Add(T("Empfohlen", "Recommended"), "Mat.SuccessBg", "Mat.SuccessText",
                T("Für die meisten sinnvoll – ohne Nachteil für die Sicherheit.", "Sensible for most people – with no downside for security."));
        }

        if (entry.Tweak.Risk == Risk.Caution)
        {
            Add(T("Vorsicht", "Caution"), "Mat.WarningBg", "Mat.WarningText",
                entry.Tweak.Note.Length > 0 ? entry.Tweak.Note : T("Vor dem Anwenden den Hinweis lesen.", "Read the note before applying."));
        }

        if (entry.Tweak.EffectUncertain)
        {
            Add(T("Wirkung nicht garantiert", "Effect not guaranteed"), "Mat.InfoBg", "Mat.InfoText",
                T("Der Wert wird gespeichert, ob das System ihn in jeder Version beachtet, ist nicht belegt.",
                    "The value is saved; whether the system honors it in every version is not documented."));
        }

        if (entry.Untested)
        {
            Add(T("Nicht geprüft", "Not checked"), "Mat.InfoBg", "Mat.InfoText",
                T("Für diese Version des Systems noch nicht geprüft – deshalb nicht empfohlen.", "Not checked for this version of the system yet – so not recommended."));
        }

        return badges;
    }

    public void Refresh() => _ = LoadAsync();

    public void Leave() => _loading?.Cancel();

    /// <summary>Runs <paramref name="action"/> once the tweaks are read (at once when they are; the pictures and tests).</summary>
    public void WhenLoaded(Action<TweaksPage> action)
    {
        if (_list is not null && _loading is null)
        {
            action(this);
            return;
        }

        _whenLoaded.Add(action);
    }

    /// <summary>Reads every tweak of the machine again (the detail shows the fresh state of its tweak).</summary>
    public async Task LoadAsync()
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        UpdateAreas();
        TweakList list;
        try
        {
            list = await TweakService.ListAsync(loading.Token);
        }
        catch (OperationCanceledException)
        {
            // left (or a newer reading runs): the next Refresh reads again
            if (ReferenceEquals(_loading, loading))
            {
                _loading = null;
            }

            return;
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(_loading, loading))
            {
                _loading = null;
            }

            _message.Show(F("Die Tweaks ließen sich nicht lesen: {0}", "The tweaks could not be read: {0}", exception.Message), InfoSeverity.Error);
            return;
        }

        if (!ReferenceEquals(_loading, loading))
        {
            return; // a newer reading runs
        }

        _loading = null;
        if (loading.IsCancellationRequested)
        {
            return;
        }

        _list = list;
        _offers = TweakService.Offers(list);
        _chosen.IntersectWith(list.Available.Where(IsChoosable).Select(entry => entry.Id));
        ShowNotice(list);
        ShowTiles(list);
        ShowOffer();
        Fill();
        if (_wanted is { } wanted)
        {
            _wanted = null;
            ShowTweak(wanted.Id, wanted.Tab);
        }
        else if (IsDetailShown && _detail.Entry is { } shown)
        {
            if (list.Available.FirstOrDefault(entry => entry.Id == shown.Id) is { } fresh)
            {
                _detail.Show(fresh, _busy);
            }
            else
            {
                ShowList();
            }
        }

        var waiting = _whenLoaded.ToList();
        _whenLoaded.Clear();
        foreach (var action in waiting)
        {
            action(this);
        }
    }

    /// <summary>Shows the detail of a tweak (once the list is read), on a tab when given ("Änderungen").</summary>
    public void ShowTweak(string id, string? tab = null)
    {
        if (_list is null || _loading is not null)
        {
            _wanted = (id, tab);
            return;
        }

        if (_list.Available.FirstOrDefault(entry => entry.Id == id) is not { } entry)
        {
            return;
        }

        ShowDetail(entry);
        if (tab is not null)
        {
            _detail.SelectTab(tab);
        }
    }

    /// <summary>The list again (from the detail; a result stays until "Zur Liste").</summary>
    public void ShowList()
    {
        _view.Content = _listPage;
        UpdateButtons();
    }

    /// <summary>Chooses exactly these tweaks (those that can be changed; tests and pictures).</summary>
    public void Choose(IReadOnlyCollection<string> ids)
    {
        _chosen.Clear();
        _chosen.UnionWith(_list?.Available.Where(entry => ids.Contains(entry.Id) && IsChoosable(entry)).Select(entry => entry.Id) ?? []);
        Fill();
    }

    /// <summary>"Empfohlene auswählen": adds every recommended tweak that is not applied yet to the choice.</summary>
    public void ChooseRecommended()
    {
        _chosen.UnionWith(RecommendedOpen().Where(IsChoosable).Select(entry => entry.Id));
        Fill();
    }

    /// <summary>"Anwenden" of the chosen tweaks: the plan of those not applied yet, the confirmation, the run.</summary>
    public Task ApplyChosenAsync() => ChangeAsync(TweakSide.Applied, [.. ChosenEntries().Where(entry => entry.CanApply).Select(entry => entry.Id)]);

    /// <summary>"Auf Standard zurücksetzen" of the chosen tweaks.</summary>
    public Task ResetChosenAsync() => ChangeAsync(TweakSide.Default, [.. ChosenEntries().Where(entry => entry.CanReset).Select(entry => entry.Id)]);

    /// <summary>Closes the confirmation as "Abbrechen" (the pictures).</summary>
    public void CloseConfirmation() => TweakConfirmSheet.Current(_root)?.Decide(TweakDecision.Cancel);

    /// <summary>"Rückgängig machen" of the last run: its values go back through Verlauf's way (a value changed since stays), the list is read again.</summary>
    public async Task UndoAsync()
    {
        if (_result is not { } result || _busy)
        {
            return;
        }

        _busy = true;
        _progress.Show("restore", T("Stelle wieder her …", "Restoring …"), T("Jeder Wert kommt zurück, wie er vor dem Lauf war.", "Every value comes back as it was before the run."));
        Show(Step.Working);
        try
        {
            var revert = await TweakService.RevertAsync(result.Run.Id);
            _result = null;
            Show(Step.List);
            _message.Show(Texts.RevertOutcome(revert), revert.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (Exception exception)
        {
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.Done);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
            await LoadAsync();
        }
    }

    /// <summary>
    /// Applies the tweaks or sets them back: the plan (only what is not there yet), the confirmation with the exact values, then one run. An error of
    /// the business layer (another run in progress, a policy) is shown and leaves nothing changed.
    /// </summary>
    internal async Task ChangeAsync(TweakSide side, IReadOnlyList<string> ids)
    {
        if (_busy)
        {
            return;
        }

        if (ids.Count == 0)
        {
            CurrentMessage.Show(side == TweakSide.Applied
                ? T("Bitte zuerst die Tweaks auswählen, die angewendet werden sollen.", "First select the tweaks to apply.")
                : T("Bitte zuerst die Tweaks auswählen, die auf Standard zurückgesetzt werden sollen.", "First select the tweaks to reset to default."), InfoSeverity.Info);
            return;
        }

        TweakPlan plan;
        _busy = true;
        UpdateButtons();
        try
        {
            plan = await TweakService.PlanAsync(ids, side);
        }
        catch (Exception exception)
        {
            CurrentMessage.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            return;
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }

        await RunPlanAsync(plan);
    }

    private async Task RunPlanAsync(TweakPlan plan)
    {
        if (plan.Steps.Count == 0)
        {
            CurrentMessage.Show(Texts.NothingToDo(plan), InfoSeverity.Info);
            return;
        }

        var decision = await Confirm(plan);
        if (decision == TweakDecision.Cancel || _busy)
        {
            return;
        }

        _busy = true;
        var count = Texts.Tweaks(plan.Tweaks.Count);
        _progress.Show("sliders", plan.Side == TweakSide.Applied ? F("Wende {0} an …", "Applying {0} …", count) : F("Setze {0} auf Standard zurück …", "Resetting {0} to default …", count),
            plan.IsFinal ? T("Endgültig – ohne Sicherung.", "Permanent – without backup.") : T("Erst kommt jeder Wert in die Sicherung, dann wird er geändert.", "Every value goes into the backup first, then it is changed."));
        _message.Hide();
        _view.Content = _listPage;
        Show(Step.Working);
        try
        {
            var result = await TweakService.ApplyAsync(plan, decision == TweakDecision.ConfirmWithoutBackup);
            _chosen.ExceptWith(plan.TweakIds);
            ShowDone(result);
        }
        catch (Exception exception)
        {
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            Show(Step.List);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
            await LoadAsync();
        }
    }

    /// <summary>
    /// What a run did, as a card: the summary, where the values before are (the backup until when, or "ohne Sicherung"), the tweaks that changed with
    /// when they show (one changed only in part with its mark), what was left out and why, and what still has to happen – each restart with its
    /// button right at its note (a click each, never automatic), signing out.
    /// </summary>
    internal void ShowDone(TweakResult result)
    {
        _result = result;
        _restarted.Clear();
        var run = result.Run;
        var changed = result.Items.Where(item => item.Outcome == RunItemOutcome.Removed)
            .Select(item => TweakCatalog.FromCleanerId(item.CleanerId)).OfType<TweakDefinition>().DistinctBy(tweak => tweak.Id).ToList();
        var problems = result.Items.Where(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed).ToList();
        var subtitle = run.BackupState == BackupState.Backed && run.BackupExpiresAt is { } expiry
            ? F("Jeder Wert davor liegt bis {0} in der Sicherung – „Rückgängig machen“ stellt ihn wieder her.",
                "Every value before is in the backup until {0} – “Undo” restores it.", Texts.Until(expiry))
            : run.HasBackup ? Texts.BackupSentence(run)
            : changed.Count > 0 ? F("Ohne Sicherung – das lässt sich nicht im Verlauf rückgängig machen; {0} bleibt möglich.",
                "No backup – this cannot be undone in History; {0} remains possible.", TweakService.OtherWayOf(result.Side))
            : T("Es wurde nichts geändert.", "Nothing was changed.");
        var content = new List<Control>();
        if (changed.Count > 0)
        {
            // a tweak of which only some values changed is not a success: its mark and its words say "teilweise"
            var lines = new StackPanel { Spacing = 10 };
            lines.Children.AddRange(changed.Take(6).Select(tweak => TweakService.DoneOf(tweak, result.Items) == true
                ? ReviewSteps.Note("check", "Mat.SuccessText", tweak.Name, Texts.Of(tweak.Effect))
                : ReviewSteps.Note("alert", "Mat.WarningText", tweak.Name, T("Nur teilweise geändert – was nicht ging, steht darunter.", "Only partly changed – what failed is listed below."))));
            if (changed.Count > 6)
            {
                lines.Children.Add(new TextBlock { Text = F("… und {0} weitere (im Verlauf).", "… and {0} more (in History).", changed.Count - 6) }.Themed("MatText.Muted"));
            }

            content.Add(lines);
        }

        if (problems.Count > 0)
        {
            var lines = problems.Take(5)
                .Select(item => ReviewSteps.Note(item.Outcome == RunItemOutcome.Failed ? "alert" : "info", item.Outcome == RunItemOutcome.Failed ? "Mat.WarningText" : "Mat.TextMuted",
                    TweakCatalog.FromCleanerId(item.CleanerId)?.Name ?? Texts.NameOf(item).Name, item.Message))
                .ToList();
            if (problems.Count > 5)
            {
                lines.Add(new TextBlock { Text = F("… und {0} weitere (im Verlauf).", "… and {0} more (in History).", problems.Count - 5) }.Themed("MatText.Muted"));
            }

            content.Add(ReviewSteps.Notes([.. lines]));
        }

        FillEffects();
        if (_effects.Children.Count > 0)
        {
            content.Add(ReviewSteps.Notes(_effects.Parent is Panel old ? Detached(old) : _effects));
        }

        var succeeded = changed.Count > 0 && problems.Count == 0;
        var title = run.Summary.Length > 0 ? run.Summary : T("Nichts geändert", "Nothing changed");
        _resultHost.Content = ReviewSteps.Card(succeeded ? "check-circle" : changed.Count > 0 ? "alert" : "info",
            succeeded ? "Mat.SuccessText" : changed.Count > 0 ? "Mat.WarningText" : "Mat.TextMuted", title, subtitle, [.. content]);
        _view.Content = _listPage;
        Show(Step.Done);
    }

    /// <summary>
    /// The notes of what still has to happen, each with its tweaks and – for a restart ThixCleaner can do – its button under it; a restart done
    /// since is a check: "Neu gestartet – die Änderungen sind jetzt zu sehen."
    /// </summary>
    private void FillEffects()
    {
        foreach (var button in _restarts.Values)
        {
            (button.Parent as Panel)?.Children.Remove(button);
        }

        _effects.Children.Clear();
        if (_result is not { } result)
        {
            return;
        }

        foreach (var effect in result.PendingEffects.Order())
        {
            if (_restarted.Contains(effect))
            {
                _effects.Children.Add(ReviewSteps.Note("check", "Mat.SuccessText", Texts.WhatOf(effect), Texts.RestartDone));
                continue;
            }

            var tweaks = result.Items.Where(item => item.Outcome == RunItemOutcome.Removed)
                .Select(item => TweakCatalog.FromCleanerId(item.CleanerId)).OfType<TweakDefinition>()
                .Where(tweak => tweak.Effect == effect).DistinctBy(tweak => tweak.Id).ToList();
            var note = new StackPanel { Children = { ReviewSteps.Note(Texts.IconOf(effect), "Mat.InfoText", Texts.WhatOf(effect), Texts.EffectNote(effect, tweaks)) } };
            if (_restarts.TryGetValue(effect, out var restart))
            {
                note.Children.Add(restart);
            }

            _effects.Children.Add(note);
        }
    }

    /// <summary>The panel of the effects out of the card it was in (a new result builds a new card).</summary>
    private StackPanel Detached(Panel old)
    {
        old.Children.Remove(_effects);
        return _effects;
    }

    /// <summary>
    /// The picture of a result (<see cref="Scenes"/>): what applying these tweaks shows, drawn from their plan – nothing is changed and no run is
    /// recorded (a run in the pictures would show in every later picture of Verlauf and the overview).
    /// </summary>
    internal async Task ShowSceneResultAsync(IReadOnlyList<string> ids)
    {
        var plan = await TweakService.PlanAsync(ids, TweakSide.Applied);
        var now = AppClock.Now;
        var tweaks = plan.Tweaks;
        var run = new CleanRun
        {
            Id = Guid.NewGuid(),
            Kind = RunKind.Tweak,
            Trigger = RunTrigger.Manual,
            StartedAt = now,
            FinishedAt = now,
            DeviceName = Machine.ComputerName,
            ItemCount = plan.Steps.Count,
            BackupFolder = "Vorführung",
            BackupState = BackupState.Backed,
            BackupExpiresAt = now.AddDays(SettingsService.Get().BackupRetentionDays),
            Outcome = RunOutcome.Completed,
            Summary = tweaks.Count == 1
                ? F("{0} angewendet", "{0} applied", GermanText.Quoted(tweaks[0].Name))
                : F("{0} angewendet", "{0} applied", Texts.Tweaks(tweaks.Count)),
        };
        var items = plan.Steps.Select(step => new RunItem
        {
            RunId = run.Id,
            Kind = step.Change is PreferenceChange ? RunItemKind.Preference : RunItemKind.RegistryValue,
            CleanerId = step.Tweak.CleanerId,
            Location = Texts.PlaceOf(step, shorten: false),
            Outcome = RunItemOutcome.Removed,
            Revertible = true,
            BackedUp = true,
        }).ToList();
        ShowDone(new TweakResult(run, items, [.. plan.Effects.Order()], plan.Side));
    }

    // ---- The list -------------------------------------------------------------------------------------------------------

    /// <summary>The areas of the machine's system in the toolbar (the demo may show the other one); a new system starts with an empty choice.</summary>
    private void UpdateAreas()
    {
        if (_platform == Machine.Platform)
        {
            return;
        }

        _platform = Machine.Platform;
        _areas.Clear();
        _areas.AddRange(TweakCatalog.ForThisMachine().Select(tweak => tweak.Category).Distinct().Order());
        _area.ItemsSource = new[] { T("Alle Bereiche", "All areas") }.Concat(_areas.Select(TweakCatalog.CategoryName)).ToList();
        _area.SelectedIndex = 0;
        _chosen.Clear();
        _list = null;
        _result = null;
        _view.Content = _listPage;
        Show(Step.List);
    }

    /// <summary>The table again: the tweaks the toolbar lets through, grouped by area when ordered by area (each group with its numbers).</summary>
    private void Fill()
    {
        // under DisableTweaks no row has a check box: its column takes no room
        _table.SetColumnHidden(0, !AccessGuard.CanApplyTweaks);
        if (_list is null)
        {
            _table.Items = [];
            UpdateCount();
            UpdateButtons();
            return;
        }

        var query = new TweakQuery
        {
            Search = _toolbar.SearchText,
            Filter = (TweakFilter)Math.Clamp(_toolbar.FilterIndex, 0, Filters.Length - 1),
            Category = _area.SelectedIndex > 0 && _area.SelectedIndex <= _areas.Count ? _areas[_area.SelectedIndex - 1] : null,
            Sort = (TweakSort)Math.Clamp(_toolbar.SortIndex, 0, Sorts.Length - 1),
        };
        var entries = TweakService.Query(_list, query);
        var rows = new List<object>();
        if (query.Sort == TweakSort.Category)
        {
            foreach (var group in entries.GroupBy(entry => entry.Tweak.Category))
            {
                var changed = group.Count(entry => entry.IsChanged);
                var detail = changed > 0 ? F("{0} · {1} geändert", "{0} · {1} changed", Texts.Tweaks(group.Count()), Ui.FormatCount(changed)) : Texts.Tweaks(group.Count());
                rows.Add(new TableGroup(group.Key.ToString(), TweakCatalog.CategoryName(group.Key), detail, Texts.IconOf(group.Key)));
                rows.AddRange(group);
            }
        }
        else
        {
            rows.AddRange(entries);
        }

        _shown = entries.Count;
        _table.Items = rows;
        UpdateCount();
        UpdateButtons();
    }

    private void UpdateCount()
    {
        if (_list is null)
        {
            _count.Text = "";
            return;
        }

        var available = _list.Available.Count;
        var head = _shown == available
            ? F("{0} · {1} geändert", "{0} · {1} changed", Texts.Tweaks(available), Ui.FormatCount(_list.Available.Count(entry => entry.IsChanged)))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(_shown), Texts.Tweaks(available));
        _count.Text = _chosen.Count > 0 ? F("{0} · {1} ausgewählt", "{0} · {1} selected", head, Ui.FormatCount(_chosen.Count)) : head;
    }

    private void ShowTiles(TweakList list)
    {
        var platform = Machine.Platform;
        var detail = list.SystemVersion is { } version ? Texts.BuildOf(version, platform) : T("die Version ließ sich nicht lesen", "the version could not be read");
        _systemTile.Value = list.SystemVersion is { } known ? Texts.SystemOf(known, platform) : T("Unbekannt", "Unknown");
        if (list.NotAvailable > 0)
        {
            detail += F(" · {0} nicht verfügbar", " · {0} not available", Ui.FormatCount(list.NotAvailable));
        }

        _systemTile.SetDetail(detail);
        var missing = list.Entries.Where(entry => entry.State == TweakState.NotAvailable).Select(entry => $"{entry.Tweak.Name}: {entry.Reason}").ToList();
        ToolTip.SetTip(_systemTile, missing.Count > 0 ? T("Nicht verfügbar:\n", "Not available:\n") + string.Join("\n", missing) : null);

        var available = list.Available;
        var applied = available.Count(entry => entry.State == TweakState.Applied);
        var partial = available.Count(entry => entry.State == TweakState.Partial);
        var own = available.Count(entry => entry.State == TweakState.Unknown);
        _changedTile.Value = Ui.FormatCount(applied + partial + own);
        var parts = new[] { (applied, T("ganz", "fully")), (partial, T("teilweise", "partly")), (own, own == 1 ? T("eigener Wert", "custom value") : T("eigene Werte", "custom values")) }
            .Where(part => part.Item1 > 0).Select(part => $"{Ui.FormatCount(part.Item1)} {part.Item2}").ToList();
        _changedTile.SetDetail(parts.Count > 0 ? string.Join(", ", parts) : T("alles steht auf dem Standard des Systems", "everything is at the system’s default"));

        var open = RecommendedOpen().Count();
        _recommendedTile.Value = Ui.FormatCount(open);
        _recommendedTile.SetDetail(open == 0 ? T("alle Empfehlungen sind angewendet", "all recommendations are applied") : T("empfohlen und noch nicht angewendet", "recommended and not applied yet"),
            open == 0 ? "check-circle" : null, open == 0 ? "Mat.SuccessText" : null);

        var managed = available.Count(entry => entry.State == TweakState.Managed);
        _managedTile.IsVisible = managed > 0;
        _managedTile.Value = Ui.FormatCount(managed);
        _managedTile.SetDetail(T("legt deine Organisation fest", "set by your organization"));
    }

    /// <summary>The policy DisableTweaks, the backup mode "Nichts sichern" and the notes of the reading (a version that cannot be read).</summary>
    private void ShowNotice(TweakList list)
    {
        var lines = new List<string>();
        var severity = InfoSeverity.Info;
        if (!AccessGuard.CanApplyTweaks)
        {
            lines.Add(DisabledText);
            severity = InfoSeverity.Warning;
        }
        else if (AccessGuard.EffectiveBackupMode == BackupMode.None)
        {
            lines.Add(T("„Nichts sichern“ ist eingestellt: angewendete Tweaks lassen sich nicht im Verlauf rückgängig machen – „Auf Standard zurücksetzen“ " +
                        "bleibt möglich.",
                        "“Back up nothing” is set: applied tweaks cannot be undone in History – “Reset to default” remains possible."));
            severity = InfoSeverity.Warning;
        }

        lines.AddRange(list.Notes);
        if (lines.Count == 0)
        {
            _notice.Hide();
            return;
        }

        _notice.Show(string.Join(Environment.NewLine, lines), severity);
    }

    private Border BuildOfferCard()
    {
        var icon = new MatIcon { Icon = "cloud", Size = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) }
            .Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(_takeOver);
        buttons.Children.Add(_hideOffer);
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        var card = new Border { Child = new DockPanel { Children = { icon, buttons, _offerText } }, IsVisible = false }.Themed("MatCard");
        card.Padding = new Thickness(16, 12);
        AutomationProperties.SetName(card, T("Tweaks eines anderen Geräts", "Tweaks of another device"));
        return card;
    }

    /// <summary>The first offer of another device (what it applied that is missing here) – never under DisableTweaks.</summary>
    private void ShowOffer()
    {
        var offer = AccessGuard.CanApplyTweaks ? _offers.FirstOrDefault() : null;
        _offerCard.IsVisible = offer is not null;
        if (offer is null || _list is null)
        {
            return;
        }

        var tweaks = offer.TweakIds.Select(id => _list.Entries.FirstOrDefault(entry => entry.Id == id)?.Tweak).OfType<TweakDefinition>().ToList();
        var shown = TweakService.NamesOf(tweaks);
        var unknown = offer.UnknownHere switch
        {
            0 => "",
            1 => T(" Dazu kommt 1 Tweak, den diese Version von ThixCleaner noch nicht kennt.", " Plus 1 tweak this version of ThixCleaner does not know yet."),
            _ => F(" Dazu kommen {0} Tweaks, die diese Version von ThixCleaner noch nicht kennt.",
                " Plus {0} tweaks this version of ThixCleaner does not know yet.", Ui.FormatCount(offer.UnknownHere)),
        };
        _offerText.Text = F("„{0}“ hat {1} angewendet, die hier fehlen: {2}.{3}", "“{0}” applied {1} that are missing here: {2}.{3}",
            offer.DeviceName, Texts.Tweaks(offer.TweakIds.Count), shown, unknown);
    }

    private async Task TakeOverAsync()
    {
        if (_offers.FirstOrDefault() is not { } offer || _busy)
        {
            return;
        }

        TweakPlan plan;
        try
        {
            plan = await TweakService.PlanOfferAsync(offer);
        }
        catch (Exception exception)
        {
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
            return;
        }

        await RunPlanAsync(plan);
    }

    private void HideOffer()
    {
        if (_offers.FirstOrDefault() is not { } offer || _list is null)
        {
            return;
        }

        TweakService.HideOffer(offer.SetId);
        _offers = TweakService.Offers(_list);
        ShowOffer();
    }

    // ---- Steps and buttons ------------------------------------------------------------------------------------------

    private void ShowDetail(TweakEntry entry)
    {
        _detail.Show(entry, _busy);
        _view.Content = _detail;
    }

    private void BackToList()
    {
        _result = null;
        _message.Hide();
        Show(Step.List);
    }

    private void Show(Step step)
    {
        _step = step;
        var list = step == Step.List;
        _top.IsVisible = _toolbar.IsVisible = _count.IsVisible = _table.IsVisible = list;
        _progress.IsVisible = step == Step.Working;
        _resultHost.IsVisible = step == Step.Done;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var list = _step == Step.List;
        var allowed = AccessGuard.CanApplyTweaks;
        var chosen = ChosenEntries();
        _apply.IsVisible = _chooseRecommended.IsVisible = _reset.IsVisible = list && allowed;
        _clearChoice.IsVisible = list && allowed && _chosen.Count > 0;
        _details.IsVisible = _reload.IsVisible = list;
        _apply.IsEnabled = !_busy && chosen.Any(entry => entry.CanApply);
        _reset.IsEnabled = !_busy && chosen.Any(entry => entry.CanReset);
        _chooseRecommended.IsEnabled = !_busy && RecommendedOpen().Any(entry => !_chosen.Contains(entry.Id));
        _clearChoice.IsEnabled = !_busy;
        _details.IsEnabled = Selected is not null;
        _reload.IsEnabled = !_busy;

        var done = _step == Step.Done && _result is not null;
        foreach (var (effect, button) in _restarts)
        {
            button.IsVisible = done && _result!.PendingEffects.Contains(effect) && !_restarted.Contains(effect);
            button.IsEnabled = !_busy;
        }

        _toList.IsVisible = _history.IsVisible = done;
        _undo.IsVisible = done && RevertService.CanRevert(_result!.Run);
        _toList.IsEnabled = _history.IsEnabled = _undo.IsEnabled = !_busy;
        _takeOver.IsEnabled = _hideOffer.IsEnabled = !_busy;
    }

    /// <summary>A restart after a run (only on this click): Explorer, Finder, Dock or the menu bar – fixed commands, never with administrator rights.</summary>
    private async Task RestartAsync(TweakEffect effect)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        UpdateButtons();
        try
        {
            await TweakService.RestartAsync(effect);
            _restarted.Add(effect);
            FillEffects(); // the card no longer asks for the click it got
            _message.Show(Machine.IsThisComputer ? Texts.RestartedOf(effect)
                    : F("{0} (Auf dem Vorführrechner wird nichts neu gestartet.)", "{0} (Nothing is restarted on the demo computer.)", Texts.RestartedOf(effect)),
                InfoSeverity.Success);
        }
        catch (Exception exception)
        {
            _message.Show(ReviewSteps.MessageOf(exception), InfoBar.SeverityOf(exception));
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private List<TweakEntry> ChosenEntries() => _list is null ? [] : [.. _list.Available.Where(entry => _chosen.Contains(entry.Id))];

    private IEnumerable<TweakEntry> RecommendedOpen() =>
        _list?.Available.Where(entry => entry.IsRecommended && entry.CanApply && entry.State is not (TweakState.Applied or TweakState.Managed)) ?? [];

    /// <summary>A tweak gets a check box when it can be applied or set back – never a managed one, never under DisableTweaks.</summary>
    private static bool IsChoosable(TweakEntry entry) =>
        AccessGuard.CanApplyTweaks && entry.State is not (TweakState.Managed or TweakState.NotAvailable) && (entry.CanApply || entry.CanReset);

    // ---- The pictures -----------------------------------------------------------------------------------------------

    private static void Open(MainWindow window, Action<TweaksPage> then)
    {
        window.Show(Section.Tweaks);
        window.TweaksPage.WhenLoaded(then);
    }

    private static void SceneLeave(MainWindow window) => window.TweaksPage.ResetForScene();

    private void ConfirmScene(IReadOnlyCollection<string> ids)
    {
        Choose(ids);
        _ = ApplyChosenAsync();
    }

    /// <summary>After a picture: no sheet, no choice, no result, the list.</summary>
    private void ResetForScene()
    {
        CloseConfirmation();
        _chosen.Clear();
        _result = null;
        _view.Content = _listPage;
        Show(Step.List);
        Fill();
    }

    // ---- Cells ----------------------------------------------------------------------------------------------------

    private Control CheckOf(TweakEntry entry)
    {
        if (!IsChoosable(entry))
        {
            return new Panel();
        }

        return ReviewSteps.Check(_chosen.Contains(entry.Id), true, F("{0} auswählen", "Select {0}", entry.Tweak.Name), isChecked =>
        {
            if (isChecked)
            {
                _chosen.Add(entry.Id);
            }
            else
            {
                _chosen.Remove(entry.Id);
            }

            UpdateCount();
            UpdateButtons();
        });
    }

    /// <summary>
    /// The name with its badges right after it and what it does under it (the whole in the tool tip). The name comes first and keeps the line:
    /// where the column is too narrow for the name and its badges (the smallest window), the badges go under it – a name is never cut to nothing and
    /// a badge never loses its word.
    /// </summary>
    internal static StackPanel NameCell(TweakEntry entry, bool withHints = false)
    {
        var name = new TextBlock
        {
            Text = entry.Tweak.Name,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var top = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 4, Children = { name } };
        foreach (var badge in withHints ? BadgesOf(entry).Concat(HintsOf(entry)) : BadgesOf(entry))
        {
            badge.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(badge);
        }

        var cell = new StackPanel { Spacing = 2, Children = { top } };
        if (entry.Tweak.Description.Length > 0)
        {
            var line = new TextBlock { Text = entry.Tweak.Description, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
            line.TextWrapping = TextWrapping.NoWrap; // after the theme: MatText.Muted wraps
            cell.Children.Add(line);
        }

        ToolTip.SetTip(cell, $"{entry.Tweak.Name}\n{entry.Tweak.Description}");
        return cell;
    }

    /// <summary>When it shows ("nach Explorer-Neustart") and whether Windows asks for administrator rights – only where it applies.</summary>
    private static Control HintsCell(TweakEntry entry)
    {
        var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        hints.Children.AddRange(HintsOf(entry));
        return hints;
    }

    private static List<Control> HintsOf(TweakEntry entry)
    {
        var hints = new List<Control>();
        if (entry.Tweak.Effect != TweakEffect.Immediately)
        {
            hints.Add(Chips.Quiet(Texts.HintOf(entry.Tweak.Effect), Texts.IconOf(entry.Tweak.Effect), Texts.Of(entry.Tweak.Effect), "Mat.TextMuted"));
        }

        if (entry.Tweak.RequiresAdmin)
        {
            hints.Add(Chips.Quiet("Admin", "shield", T("Braucht Administratorrechte – Windows fragt beim Anwenden nach.", "Needs administrator rights – Windows asks when applying."), "Mat.TextMuted"));
        }

        return hints;
    }

    /// <summary>
    /// Below <see cref="CompactWidth"/> (the smallest window) the column "Hinweise" is left out and its marks stand under the name with the badges –
    /// the name and every badge keep their words; from that width on, the column is there again.
    /// </summary>
    private void UseCompact(bool compact)
    {
        if (compact == _compact)
        {
            return;
        }

        _compact = compact;
        _table.SetColumnHidden(2, compact);
    }

    private static Control StateCell(TweakEntry entry)
    {
        var (word, color) = Texts.StateOf(entry);
        var pill = new StatePill().Show(word, color);
        ToolTip.SetTip(pill, entry.Reason.Length > 0 ? entry.Reason : null);
        return pill;
    }
}
