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
/// "Autostart" (docs/DESIGN.md › UI 4): what starts at sign-in – the toolbar (search, Quelle, Status, sort) above the table, the numbers of the health
/// check as tiles, the actions below (Aktivieren / Deaktivieren, Details, Im Ordner zeigen, Neu einlesen, &lt;gap&gt; Löschen) and the detail of one
/// entry (<see cref="StartupDetailView"/>). Every change goes through <see cref="StartupService"/>; the sources follow the machine's system.
/// </summary>
public sealed class StartupPage : UserControl, IPage
{
    public static string Heading => T("Autostart", "Startup");

    public static string Intro => T("Was beim Anmelden mitstartet. Deaktivieren und Löschen lassen sich im Verlauf rückgängig machen.",
        "What starts at sign-in. Disabling and deleting can be undone in History.");

    public static string EmptyText => T("Keine Autostart-Einträge gefunden.", "No startup entries found.");

    private static string[] WindowsSources =>
        [T("Alle Quellen", "All sources"), T("Registry", "Registry"), T("Autostart-Ordner", "Startup folder"), T("Geplante Aufgaben", "Scheduled tasks"), T("App-Pakete", "App packages")];
    private static string[] MacSources => [T("Alle Quellen", "All sources"), T("Anmeldeobjekte", "Login items"), "LaunchAgents", "LaunchDaemons"];
    private static string[] States =>
        [T("Alle Zustände", "All states"), T("Aktiviert", "Enabled"), T("Deaktiviert", "Disabled"), T("Programm fehlt", "Program missing"), T("Hohe Auswirkung", "High impact")];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Nach Status", "By status"), T("Nach Auswirkung", "By impact"), T("Nach Quelle", "By source")];

    private readonly ListToolbar _toolbar = new(T("Autostart durchsuchen", "Search startup"), WindowsSources);
    private readonly ComboBox _state = new() { MinWidth = 160, ItemsSource = States, SelectedIndex = 0 };
    private readonly ComboBox _sort = new() { MinWidth = 160, ItemsSource = Sorts, SelectedIndex = 0 };
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly StatTile _enabledTile = new("power", T("Aktiviert", "Enabled"), compact: true);
    private readonly StatTile _highTile = new("activity", T("Hohe Auswirkung", "High impact"), compact: true);
    private readonly StatTile _missingTile = new("alert", T("Programm fehlt", "Program missing"), compact: true);
    private readonly Button _toggle = PageLayout.Primary("pause", T("Deaktivieren", "Disable"));
    private readonly Button _details = PageLayout.Button("eye", T("Details", "Details"));
    private readonly Button _reveal = PageLayout.Button("folder-open", T("Im Ordner zeigen", "Show in folder"));
    private readonly Button _reload = PageLayout.Button("refresh", T("Neu einlesen", "Reload"));
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _delete = PageLayout.Delete();
    private readonly Grid _list;
    private readonly StartupDetailView _detail = new();
    private IReadOnlyList<StartupEntry> _entries = [];

    /// <summary>The run of the last "Löschen" that went into the backup: "Rückgängig machen" and "Im Verlauf ansehen" until the next change or "Neu einlesen".</summary>
    private CleanRun? _lastRun;
    private CancellationTokenSource? _loading;
    private OsPlatform? _platform;
    private string? _wanted;
    private bool _busy;

    public StartupPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = Confirmation.DialogFor(this);
        AutomationProperties.SetName(_state, T("Status", "Status"));
        ToolTip.SetTip(_state, T("Status", "Status"));
        AutomationProperties.SetName(_sort, T("Sortierung", "Sort order"));
        ToolTip.SetTip(_sort, T("Sortierung", "Sort order"));
        _toolbar.AddExtra(_state);
        _toolbar.AddExtra(_sort);
        _toolbar.Changed += (_, _) => ShowRows();
        _state.SelectionChanged += (_, _) => ShowRows();
        _sort.SelectionChanged += (_, _) => ShowRows();

        _table = new DataTable(
        [
            new TableColumn(T("Name", "Name"), new GridLength(2.2, GridUnitType.Star), row => NameCell((StartupEntry)row)),
            new TableColumn(T("Quelle", "Source"), new GridLength(1, GridUnitType.Star), row => DataTable.Text(Texts.SourceOf((StartupEntry)row), muted: true)),
            new TableColumn(T("Auswirkung", "Impact"), new GridLength(110), row => DataTable.Text(Texts.Of(((StartupEntry)row).Impact))),
            new TableColumn(T("Status", "Status"), new GridLength(150), row => StateCell((StartupEntry)row)),
        ], T("Autostart-Einträge", "Startup entries"), pageSize: 50)
        {
            KeyOf = row => ((StartupEntry)row).Id,
            EmptyText = EmptyText,
        };
        _table.SelectionChanged += (_, _) => UpdateButtons();
        _table.RowActivated += (_, row) => ShowDetail((StartupEntry)row);

        _toggle.Click += async (_, _) => await ToggleAsync(Selected);
        _details.Click += (_, _) =>
        {
            if (Selected is { } entry)
            {
                ShowDetail(entry);
            }
        };
        _reveal.Click += (_, _) => Reveal(Selected);
        _reload.Click += async (_, _) =>
        {
            _lastRun = null;
            await LoadAsync();
        };
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _lastRun);
        _undo.Click += async (_, _) => await UndoAsync();
        _delete.Click += async (_, _) => await DeleteAsync(Selected);

        _detail.ToggleRequested += async (_, _) => await ToggleAsync(_detail.Entry);
        _detail.RevealRequested += (_, _) => Reveal(_detail.Entry);
        _detail.DeleteRequested += async (_, _) => await DeleteAsync(_detail.Entry);
        _detail.BackRequested += (_, _) => ShowList();

        var tiles = new TilePanel { MinTileWidth = 200, Children = { _enabledTile, _highTile, _missingTile } };
        _list = PageLayout.List(Heading, Intro, _toolbar, _message, _table,
            new ActionBar { Children = { _toggle, _details, _reveal, _reload, _history, _undo, _delete } }, _count, tiles);
        Content = _list;
        UpdateButtons();
    }

    /// <summary>
    /// The pictures of the page: the list, the detail of an entry ("Spotify": disabled in Task Manager's way) and, on Windows, the startup task
    /// of a packaged app (the new Teams; on a Mac the login item of Spotify instead).
    /// </summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-startup", window => window.Show(Section.Startup)),
        new("main-startup-entry", window =>
        {
            window.Show(Section.Startup);
            window.StartupPage.ShowEntry(Machine.IsMacOS ? "SpotifyWebHelper" : "Spotify");
        })
        {
            Leave = window => window.StartupPage.ShowList(),
        },
        new("main-startup-package", window =>
        {
            window.Show(Section.Startup);
            window.StartupPage.ShowEntry(Machine.IsMacOS ? "Spotify" : "Microsoft Teams");
        })
        {
            Leave = window => window.StartupPage.ShowList(),
        },
    ];

    /// <summary>The entries of the last reading (tests).</summary>
    public IReadOnlyList<StartupEntry> Entries => _entries;

    public DataTable Table => _table;

    /// <summary>Search and the filter "Quelle" (tests).</summary>
    public ListToolbar Toolbar => _toolbar;

    public StartupDetailView Detail => _detail;

    public InfoBar Message => _message;

    /// <summary>How the page asks before "Löschen" (the dialog; a test answers itself).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    /// <summary>"Rückgängig machen" of the last "Löschen" (shown while there is one; tests).</summary>
    public Button UndoButton => _undo;

    public Button HistoryButton => _history;

    /// <summary>Whether the detail of an entry is shown.</summary>
    public bool IsDetailShown => Content == _detail;

    private StartupEntry? Selected => _table.SelectedItem as StartupEntry;

    public void Refresh() => _ = LoadAsync();

    public void Leave() => _loading?.Cancel();

    /// <summary>Shows the detail of the entry of that name (once the list is read).</summary>
    public void ShowEntry(string name)
    {
        if (_entries.FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } entry)
        {
            ShowDetail(entry);
            return;
        }

        _wanted = name;
    }

    public void ShowList()
    {
        Content = _list;
        UpdateButtons();
    }

    /// <summary>Reads the entries again (the detail shows the fresh state of its entry, or the list when it is gone).</summary>
    public async Task LoadAsync()
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        UpdateSources();
        StartupList list;
        try
        {
            list = await StartupService.ListAsync(loading.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            _message.Show(F("Die Autostart-Einträge ließen sich nicht lesen: {0}", "The startup entries could not be read: {0}", exception.Message), InfoSeverity.Error);
            return;
        }

        if (loading.IsCancellationRequested)
        {
            return;
        }

        _entries = list.Entries;
        if (list.Notes.Count > 0 && !_message.IsVisible)
        {
            _message.Show(string.Join(Environment.NewLine, list.Notes), InfoSeverity.Info);
        }

        var summary = StartupService.Summary(_entries);
        _enabledTile.Value = F("{0} von {1}", "{0} of {1}", Ui.FormatCount(summary.Enabled), Ui.FormatCount(summary.Total));
        _enabledTile.SetDetail(T("starten bei der Anmeldung", "start at sign-in"));
        _highTile.Value = Ui.FormatCount(summary.HighImpact);
        _highTile.SetDetail(summary.HighImpact == 0 ? T("nichts bremst die Anmeldung spürbar", "nothing slows sign-in noticeably") : T("aktivierte Einträge, die die Anmeldung bremsen", "enabled entries that slow sign-in"),
            summary.HighImpact == 0 ? "check-circle" : null, summary.HighImpact == 0 ? "Mat.SuccessText" : null);
        _missingTile.Value = Ui.FormatCount(summary.MissingProgram);
        _missingTile.SetDetail(summary.MissingProgram == 0 ? T("jedes Programm ist da", "every program is there") : T("Reste entfernter Programme – löschen", "leftovers of removed programs – delete them"),
            summary.MissingProgram == 0 ? "check-circle" : "alert", summary.MissingProgram == 0 ? "Mat.SuccessText" : "Mat.WarningText");
        ShowRows();
        if (_wanted is { } wanted)
        {
            _wanted = null;
            ShowEntry(wanted);
        }
        else if (IsDetailShown && _detail.Entry is { } shown)
        {
            if (_entries.FirstOrDefault(entry => entry.Id == shown.Id) is { } fresh)
            {
                _detail.Show(fresh, _busy);
            }
            else
            {
                ShowList();
            }
        }
    }

    private void ShowDetail(StartupEntry entry)
    {
        _detail.Show(entry, _busy);
        Content = _detail;
    }

    /// <summary>The source filter of the machine's system (the demo may show the other one).</summary>
    private void UpdateSources()
    {
        if (_platform == Machine.Platform || _toolbar.Filter is not { } filter)
        {
            return;
        }

        _platform = Machine.Platform;
        filter.ItemsSource = Machine.IsMacOS ? MacSources : WindowsSources;
        filter.SelectedIndex = 0;
    }

    private void ShowRows()
    {
        var mac = Machine.IsMacOS;
        var rows = _entries.Where(entry => _toolbar.Matches(entry.Name, entry.Command, entry.Publisher, entry.Label, Texts.SourceOf(entry)));
        rows = (_toolbar.FilterIndex, mac) switch
        {
            (1, false) => rows.Where(entry => entry.Source is StartupSource.Run or StartupSource.RunOnce),
            (2, false) => rows.Where(entry => entry.Source == StartupSource.StartupFolder),
            (3, false) => rows.Where(entry => entry.Source == StartupSource.ScheduledTask),
            (4, false) => rows.Where(entry => entry.Source == StartupSource.PackagedApp),
            (1, true) => rows.Where(entry => entry.Source == StartupSource.LoginItem),
            (2, true) => rows.Where(entry => entry.Source == StartupSource.LaunchAgent),
            (3, true) => rows.Where(entry => entry.Source == StartupSource.LaunchDaemon),
            _ => rows,
        };
        rows = Math.Max(0, _state.SelectedIndex) switch
        {
            1 => rows.Where(entry => entry.IsEnabled),
            2 => rows.Where(entry => !entry.IsEnabled),
            3 => rows.Where(entry => entry.IsProgramMissing),
            4 => rows.Where(entry => entry is { IsEnabled: true, Impact: StartupImpact.High }),
            _ => rows,
        };
        rows = Math.Max(0, _sort.SelectedIndex) switch
        {
            1 => rows.OrderBy(entry => entry.IsEnabled && entry.IsProgramMissing ? 0 : entry.IsEnabled ? 1 : 2).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => rows.OrderByDescending(entry => entry.Impact).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => rows.OrderBy(entry => entry.Source).ThenBy(entry => entry.Scope).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var shown = rows.ToList();
        _table.Items = shown;
        var enabled = _entries.Count(entry => entry.IsEnabled);
        _count.Text = shown.Count == _entries.Count
            ? F("{0} · {1} aktiviert", "{0} · {1} enabled", Texts.Entries(_entries.Count), Ui.FormatCount(enabled))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(shown.Count), Texts.Entries(_entries.Count));
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var entry = Selected;
        var label = (IconLabel)_toggle.Content!;
        label.Text = entry is { IsEnabled: false } ? T("Aktivieren", "Enable") : T("Deaktivieren", "Disable");
        label.Icon = entry is { IsEnabled: false } ? "play" : "pause";
        _toggle.IsEnabled = !_busy && entry is { CanToggle: true };
        _details.IsEnabled = entry is not null;
        _reveal.IsEnabled = !_busy && entry is not null && StartupService.RevealPathOf(entry) is not null;
        _delete.IsEnabled = !_busy && entry is { CanDelete: true };
        _reload.IsEnabled = !_busy;
        _undo.IsVisible = _history.IsVisible = _lastRun is not null;
        _undo.IsEnabled = !_busy;
    }

    /// <summary>"Rückgängig machen" of the last "Löschen": its run goes back (what needs administrator rights through the helper), the list is read again.</summary>
    public async Task UndoAsync()
    {
        if (_lastRun is not { } run)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await StartupService.RevertAsync(run.Id);
            _lastRun = null;
            CurrentMessage.Show(Texts.RevertOutcome(result), result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        });
    }

    private async Task ToggleAsync(StartupEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        var verb = entry.IsEnabled ? T("deaktiviert", "disabled") : T("aktiviert", "enabled");
        await RunAsync(async () =>
        {
            // "Aktivieren" is the way back of a disable: the entry stays in the list
            _lastRun = null;
            var result = entry.IsEnabled ? await StartupService.DisableAsync(entry) : await StartupService.EnableAsync(entry);
            Report(entry, result, verb);
        });
    }

    public async Task DeleteAsync(StartupEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        var plan = StartupService.PlanDelete(entry);
        var text = plan.IsFinal
            ? T("Endgültig – unter der Einstellung „Nichts sichern“ kommt nichts in die Sicherung.", "Permanent – with the setting “Back up nothing”, nothing goes into the backup.")
            : T("Der Eintrag kommt in die Sicherung; „Rückgängig machen“ im Verlauf holt ihn zurück.", "The entry goes into the backup; “Undo” in History brings it back.");
        if (entry.RequiresAdmin)
        {
            text += Machine.IsMacOS
                ? T(" macOS fragt nach dem Passwort eines Administrators.", " macOS asks for the password of an administrator.")
                : T(" Windows fragt nach Administratorrechten.", " Windows asks for administrator rights.");
        }

        if (!await Confirm(new Confirmation(F("„{0}“ aus dem Autostart löschen?", "Delete “{0}” from startup?", entry.Name), text, T("Löschen", "Delete"), IsDestructive: true)))
        {
            return;
        }

        await RunAsync(async () =>
        {
            _lastRun = null;
            var result = await StartupService.DeleteAsync(entry, plan);
            if (result.Succeeded)
            {
                ShowList();
                // the entry left the list: the way back is offered right here
                _lastRun = RevertService.CanRevert(result.Run) ? result.Run : null;
            }

            Report(entry, result, T("gelöscht", "deleted"));
        });
    }

    private void Reveal(StartupEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        try
        {
            var path = StartupService.Reveal(entry);
            if (!Machine.IsThisComputer)
            {
                CurrentMessage.Show(F("Im Ordner zeigen: {0} (auf dem Vorführrechner öffnet sich kein Ordner).", "Show in folder: {0} (no folder opens on the demo computer).", path), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            CurrentMessage.Show(exception);
        }
    }

    private InfoBar CurrentMessage => IsDetailShown ? _detail.Message : _message;

    /// <summary>Runs an action (one at a time), shows its error and reads the list again.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        UpdateButtons();
        if (IsDetailShown && _detail.Entry is { } shown)
        {
            _detail.Show(shown, busy: true);
        }

        try
        {
            await action();
        }
        catch (BusinessException exception)
        {
            CurrentMessage.Show(exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("A startup change failed", exception);
            CurrentMessage.Show(F("Das ging nicht: {0}", "That did not work: {0}", exception.Message), InfoSeverity.Error);
        }
        finally
        {
            _busy = false;
            await LoadAsync();
        }
    }

    private void Report(StartupEntry entry, ChangeResult result, string verb)
    {
        if (result.Succeeded)
        {
            var message = result.Items.FirstOrDefault(item => item.Kind == RunItemKind.StartupEntry)?.Message ?? $"{verb}.";
            CurrentMessage.Show(F("„{0}“: {1}", "“{0}”: {1}", entry.Name, message), InfoSeverity.Success);
            return;
        }

        CurrentMessage.Show(F("„{0}“ wurde nicht {1}: {2}", "“{0}” was not {1}: {2}", entry.Name, verb, result.Problem), InfoSeverity.Warning);
    }

    /// <summary>
    /// A name with a muted line under it, both on one line and shortened with "…" when the column is too narrow (the long names of tasks, the paths of
    /// missing programs) – the full text is the tool tip. Used by the tables of Autostart, Programme and Software-Updates.
    /// </summary>
    internal static Control NameCell(string first, string second, string? icon = null) => ReviewSteps.TwoLines(first, second, icon);

    private static Control NameCell(StartupEntry entry)
    {
        var second = entry.IsProgramMissing ? F("Programm fehlt: {0}", "Program missing: {0}", entry.ProgramPath)
            : entry.Publisher.Length > 0 ? entry.Publisher
            : entry.Command;
        return NameCell(entry.Name, second, Texts.IconOf(entry.Source));
    }

    private static Control StateCell(StartupEntry entry)
    {
        var (word, color) = Texts.StateOf(entry);
        return new StatePill().Show(word, color);
    }
}
