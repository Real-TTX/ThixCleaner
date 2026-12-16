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
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// "Software-Updates" (docs/DESIGN.md › UI 6): the state of the tools (winget; Homebrew and the App Store through mas) as tiles, "Nach Updates suchen",
/// the outdated programs with check boxes (toolbar above: search, source, sort) and "Ausgewählte aktualisieren" / "Alle aktualisieren" below – an
/// update is final. Opening the page shows the last search (<see cref="SoftwareUpdateService.LastCheck"/>); only the button asks the tools again.
/// </summary>
public sealed class SoftwareUpdatesPage : UserControl, IPage
{
    public static string Heading => T("Software-Updates", "Software updates");

    public static string Intro => T("Programme, für die es eine neuere Version gibt – unter Windows über winget, unter macOS über Homebrew und den App Store.",
        "Programs that have a newer version – on Windows through winget, on macOS through Homebrew and the App Store.");

    public static string EmptyText => T("Noch nicht gesucht – „Nach Updates suchen“ fragt nach neueren Versionen.", "Not searched yet – “Check for updates” asks for newer versions.");

    public static string NothingText => T("Alles ist auf dem neuesten Stand.", "Everything is up to date.");

    private static string[] WindowsSources => [T("Alle Quellen", "All sources"), "winget", "Microsoft Store"];
    private static string[] MacSources => [T("Alle Quellen", "All sources"), "Homebrew", "Homebrew Casks", "App Store"];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Nach Quelle", "By source")];

    private readonly ListToolbar _toolbar = new(T("Updates durchsuchen", "Search updates"), WindowsSources, Sorts);
    private readonly DataTable _table;
    private readonly StackPanel _empty;
    private readonly MatIcon _emptyIcon;
    private readonly TextBlock _emptyText;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly TilePanel _tiles = new() { MinTileWidth = 210 };
    private readonly StatTile _updatesTile = new("refresh", T("Updates", "Updates"), compact: true);
    private readonly Button _updateChosen = PageLayout.Primary("download", T("Ausgewählte aktualisieren", "Update selected"));
    private readonly Button _updateAll = PageLayout.Button("layers", T("Alle aktualisieren", "Update all"));
    private readonly Button _search = PageLayout.Button("search", T("Nach Updates suchen", "Check for updates"));
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    private UpdateCheck? _check;
    private OsPlatform? _platform;
    private bool _busy;

    public SoftwareUpdatesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _toolbar.Changed += (_, _) => ShowRows();
        _table = new DataTable(
        [
            new TableColumn("", new GridLength(40), row => CheckCell((OutdatedProgram)row)),
            new TableColumn(T("Name", "Name"), new GridLength(2.4, GridUnitType.Star), row => NameCell((OutdatedProgram)row)),
            new TableColumn(T("Installiert", "Installed"), new GridLength(1, GridUnitType.Star), row => DataTable.Text(((OutdatedProgram)row).InstalledVersion, muted: true)),
            new TableColumn(T("Verfügbar", "Available"), new GridLength(1, GridUnitType.Star), row => DataTable.Text(((OutdatedProgram)row).AvailableVersion, strong: true)),
            new TableColumn(T("Quelle", "Source"), new GridLength(130), row => DataTable.Text(((OutdatedProgram)row).Source, muted: true)),
        ], T("Software-Updates", "Software updates"), pageSize: 50)
        {
            KeyOf = row => ((OutdatedProgram)row).Key,
        };

        _emptyIcon = new MatIcon { Icon = "refresh", Size = 40, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        _emptyText = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, TextAlignment = Avalonia.Media.TextAlignment.Center, MaxWidth = 520 }.Themed("MatText.Muted");
        _empty = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 40),
            Children = { _emptyIcon, _emptyText },
        };
        var body = new Grid { Children = { _table, _empty } };

        _updateChosen.Click += async (_, _) => await UpdateAsync(all: false);
        _updateAll.Click += async (_, _) => await UpdateAsync(all: true);
        _search.Click += async (_, _) => await SearchAsync();
        Content = PageLayout.List(Heading, Intro, _toolbar, _message, body, new ActionBar { Children = { _updateChosen, _updateAll, _search } }, _count, _tiles);
        Show(SoftwareUpdateService.LastCheck());
    }

    /// <summary>The picture of the page: after a search on the demo computer (winget's German table; Homebrew and mas on a Mac).</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-software-updates", window =>
        {
            window.Show(Section.SoftwareUpdates);
            _ = window.SoftwareUpdatesPage.SearchAsync();
        }),
    ];

    public DataTable Table => _table;

    public InfoBar Message => _message;

    /// <summary>The keys of the checked programs (tests).</summary>
    public IReadOnlyCollection<string> Checked => _checked;

    public void Refresh() => Show(SoftwareUpdateService.LastCheck());

    /// <summary>"Nach Updates suchen": asks the tools (winget / brew / mas) and shows what they know.</summary>
    public async Task SearchAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, Machine.IsWindows
            ? T("Frage winget nach neueren Versionen …", "Asking winget for newer versions…")
            : T("Frage Homebrew und den App Store nach neueren Versionen …", "Asking Homebrew and the App Store for newer versions…"));
        try
        {
            var check = await SoftwareUpdateService.CheckAsync();
            _checked.Clear();
            _checked.UnionWith(check.Programs.Where(program => program is { CanUpdate: true, OnlyAlone: false }).Select(program => program.Key));
            Show(check);
            var failed = check.Tools.Where(tool => tool.Failed).Select(tool => tool.Note).ToList();
            if (failed.Count > 0)
            {
                _message.Show(string.Join(Environment.NewLine, failed), InfoSeverity.Warning);
            }
            else if (check.Tools.FirstOrDefault(tool => tool is { IsOptional: false, IsAvailable: false }) is { } missing)
            {
                _message.Show(missing.Note, InfoSeverity.Warning);
            }
            else
            {
                _message.Hide();
            }
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            _message.Show(F("Die Suche nach Updates ging nicht: {0}", "The search for updates did not work: {0}", exception.Message), InfoSeverity.Error);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private void Show(UpdateCheck? check)
    {
        _check = check;
        if (_platform != Machine.Platform && _toolbar.Filter is { } filter)
        {
            _platform = Machine.Platform;
            filter.ItemsSource = Machine.IsMacOS ? MacSources : WindowsSources;
            filter.SelectedIndex = 0;
        }

        _tiles.Children.Clear();
        foreach (var tool in check?.Tools is { Count: > 0 } tools ? tools : SoftwareUpdateService.Tools())
        {
            _tiles.Children.Add(ToolTile(tool));
        }

        _updatesTile.Value = check is null ? "–" : Ui.FormatCount(check.Programs.Count);
        _updatesTile.SetDetail(check is null ? T("noch nicht gesucht", "not searched yet") : F("gesucht {0}", "searched {0}", Ui.FormatDateTimeInline(check.CheckedAt)));
        _tiles.Children.Add(_updatesTile);
        ShowRows();
    }

    private void ShowRows()
    {
        var programs = _check?.Programs ?? [];
        var rows = programs.Where(program => _toolbar.Matches(program.Name, program.Id, program.Source));
        rows = (_toolbar.FilterIndex, Machine.IsMacOS) switch
        {
            (1, false) => rows.Where(program => !program.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase)),
            (2, false) => rows.Where(program => program.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase)),
            (1, true) => rows.Where(program => program is { Tool: UpdateTool.Homebrew, IsCask: false }),
            (2, true) => rows.Where(program => program is { Tool: UpdateTool.Homebrew, IsCask: true }),
            (3, true) => rows.Where(program => program.Tool == UpdateTool.AppStore),
            _ => rows,
        };
        rows = _toolbar.SortIndex == 1
            ? rows.OrderBy(program => program.Source, StringComparer.CurrentCultureIgnoreCase).ThenBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase)
            : rows.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase);
        var shown = rows.ToList();
        _table.Items = shown;
        _table.IsVisible = programs.Count > 0;
        _empty.IsVisible = programs.Count == 0;
        _emptyIcon.Icon = _check is null ? "refresh" : "check-circle";
        _emptyText.Text = _check is null ? EmptyText : NothingText;
        _table.EmptyText = programs.Count > 0 ? T("Keine Updates passen zur Suche.", "No updates match the search.") : "";
        _count.Text = programs.Count == 0 ? ""
            : F("{0} · {1} ausgewählt", "{0} · {1} selected",
                Texts.Count(programs.Count, T("Update", "update"), T("Updates", "updates")), Ui.FormatCount(_checked.Count(key => programs.Any(program => program.Key == key))));
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var programs = _check?.Programs ?? [];
        _updateChosen.IsEnabled = !_busy && programs.Any(program => _checked.Contains(program.Key) && program.CanUpdate);
        _updateAll.IsEnabled = !_busy && programs.Any(program => program is { CanUpdate: true, OnlyAlone: false });
        _search.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy, string? text)
    {
        _busy = busy;
        if (text is not null)
        {
            _message.Show(text, InfoSeverity.Info);
        }

        UpdateButtons();
    }

    private async Task UpdateAsync(bool all)
    {
        var programs = _check?.Programs ?? [];
        var chosen = all
            ? programs.Where(program => program is { CanUpdate: true, OnlyAlone: false }).ToList()
            : programs.Where(program => program.CanUpdate && _checked.Contains(program.Key)).ToList();
        if (_busy || chosen.Count == 0)
        {
            return;
        }

        var names = chosen.Count <= 3 ? string.Join(", ", chosen.Select(program => F("„{0}“", "“{0}”", program.Name))) : Texts.Count(chosen.Count, T("Programm", "program"), T("Programme", "programs"));
        var tool = Machine.IsWindows ? "winget" : T("Homebrew und den App Store", "Homebrew and the App Store");
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("{0} aktualisieren?", "Update {0}?", Texts.Count(chosen.Count, T("Programm", "program"), T("Programme", "programs"))),
                F("{0} werden über {1} aktualisiert – Installationsprogramme fragen vielleicht nach Administratorrechten. " +
                    "Endgültig: ein Update lässt sich nicht rückgängig machen.",
                    "{0} will be updated through {1} – installers may ask for administrator rights. Permanent: an update cannot be undone.", names, tool),
                T("Aktualisieren", "Update")))
        {
            return;
        }

        SetBusy(true, F("Aktualisiere {0} …", "Updating {0}…", names));
        try
        {
            var progress = new Progress<string>(text => _message.Show(text, InfoSeverity.Info));
            var result = all ? await SoftwareUpdateService.UpdateAllAsync(progress) : await SoftwareUpdateService.UpdateAsync(chosen, progress);
            var done = result.Items.Count(item => item.Outcome == RunItemOutcome.Removed);
            _checked.ExceptWith(chosen.Select(program => program.Key));
            Show(SoftwareUpdateService.LastCheck());
            if (result.Succeeded)
            {
                _message.Show(F("{0} aktualisiert – der Verlauf hat das Protokoll.", "{0} updated – History has the log.", Texts.Count(done, T("Programm", "program"), T("Programme", "programs"))), InfoSeverity.Success);
            }
            else
            {
                _message.Show(F("{0} von {1} aktualisiert. {2}", "{0} of {1} updated. {2}",
                    Ui.FormatCount(done), Texts.Count(result.Items.Count, T("Programm", "program"), T("Programmen", "programs")), result.Problem), InfoSeverity.Warning);
            }
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            _message.Show(exception);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private Control CheckCell(OutdatedProgram program)
    {
        var box = new CheckBox { IsChecked = _checked.Contains(program.Key) && program.CanUpdate, IsEnabled = program.CanUpdate, MinWidth = 0 };
        AutomationProperties.SetName(box, F("„{0}“ aktualisieren", "Update “{0}”", program.Name));
        box.IsCheckedChanged += (_, _) =>
        {
            if (box.IsChecked == true)
            {
                _checked.Add(program.Key);
            }
            else
            {
                _checked.Remove(program.Key);
            }

            var programs = _check?.Programs ?? [];
            _count.Text = F("{0} · {1} ausgewählt", "{0} · {1} selected",
                Texts.Count(programs.Count, T("Update", "update"), T("Updates", "updates")), Ui.FormatCount(_checked.Count(key => programs.Any(known => known.Key == key))));
            UpdateButtons();
        };
        return box;
    }

    private static Control NameCell(OutdatedProgram program)
    {
        // Homebrew names a formula by its id: the line under it tells what it is instead of repeating it
        var id = program.Tool == UpdateTool.Homebrew && program.Id == program.Name ? program.IsCask ? T("Cask (App)", "Cask (app)") : T("Formel (Kommandozeilenprogramm)", "Formula (command-line program)") : program.Id;
        var second = program.Note.Length > 0 ? $"{id} · {program.Note}"
            : program.OnlyAlone ? F("{0} · nur einzeln (wird bei „Alle aktualisieren“ ausgelassen)", "{0} · only on its own (left out by “Update all”)", id)
            : id;
        return StartupPage.NameCell(program.Name, second);
    }

    private static StatTile ToolTile(UpdateToolState state)
    {
        var tile = new StatTile(state.Tool == UpdateTool.AppStore ? "store" : "terminal", Texts.Of(state.Tool), compact: true)
        {
            Value = !state.IsAvailable ? state.IsOptional ? T("Nicht installiert", "Not installed") : T("Nicht verfügbar", "Not available")
                : state.Failed ? T("Fehler", "Error") : T("Bereit", "Ready"),
        };
        if (state.IsAvailable && !state.Failed)
        {
            tile.SetDetail(state.Path ?? "", "check-circle", "Mat.SuccessText");
        }
        else
        {
            tile.SetDetail(state.Note, state.IsOptional && !state.IsAvailable ? "info" : "alert", state.IsOptional && !state.IsAvailable ? "Mat.TextMuted" : "Mat.WarningText");
        }

        return tile;
    }
}
