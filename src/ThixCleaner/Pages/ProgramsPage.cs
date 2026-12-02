using Avalonia;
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
/// "Programme" (docs/DESIGN.md › UI 5): the installed programs with the toolbar (search, filter, sort) above the table, tiles with the count, the size
/// and the orphaned entries, the actions below (Details, Im Ordner zeigen, Neu einlesen, &lt;gap&gt; Deinstallieren, Eintrag entfernen) and the detail
/// (<see cref="ProgramDetailView"/>). Uninstalling goes through <see cref="ProgramService"/> (the policy DisableUninstall is checked there).
/// </summary>
public sealed class ProgramsPage : UserControl, IPage
{
    public const string Heading = "Programme";

    public const string Intro = "Die installierten Programme mit Version, Herausgeber und Größe – deinstallieren und verwaiste Einträge entfernen.";

    public const string EmptyText = "Keine Programme gefunden.";

    private static readonly string[] WindowsFilters = ["Alle Programme", "Verwaiste Einträge", "Für alle Benutzer", "Nur für mich"];
    private static readonly string[] MacFilters = ["Alle Programme", "Für alle Benutzer", "Nur für mich", "Gehört zu macOS"];
    private static readonly string[] Sorts = ["Nach Name", "Nach Größe", "Nach Datum", "Nach Herausgeber"];

    private readonly ListToolbar _toolbar = new("Programme durchsuchen", WindowsFilters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly StatTile _countTile = new("box", "Programme", compact: true);
    private readonly StatTile _sizeTile = new("hard-drive", "Belegt", compact: true);
    private readonly StatTile _orphanTile = new("alert", "Verwaiste Einträge", compact: true);
    private readonly Button _details = PageLayout.Primary("eye", "Details");
    private readonly Button _reveal = PageLayout.Button("folder-open", "Im Ordner zeigen");
    private readonly Button _reload = PageLayout.Button("refresh", "Neu einlesen");
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _uninstall = PageLayout.Delete("Deinstallieren");
    private readonly Button _removeEntry = PageLayout.Delete("Eintrag entfernen");
    private readonly Grid _list;
    private readonly ProgramDetailView _detail = new();
    private IReadOnlyList<InstalledProgram> _programs = [];

    /// <summary>The run of the last "Eintrag entfernen" or macOS "Deinstallieren" that went into the backup: "Rückgängig machen" and "Im Verlauf ansehen".</summary>
    private CleanRun? _lastRun;
    private CancellationTokenSource? _loading;
    private OsPlatform? _platform;
    private string? _wanted;
    private bool _busy;

    public ProgramsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = Confirmation.DialogFor(this);
        _toolbar.Changed += (_, _) => ShowRows();
        _table = new DataTable(
        [
            new TableColumn("Name", new GridLength(2.4, GridUnitType.Star), row => NameCell((InstalledProgram)row)),
            new TableColumn("Version", new GridLength(1, GridUnitType.Star), row => DataTable.Text(((InstalledProgram)row).Version, muted: true)),
            new TableColumn("Größe", new GridLength(100), row => DataTable.Text(((InstalledProgram)row).SizeBytes is { } size ? Ui.FormatSize(size) : "–"),
                HorizontalAlignment.Right),
            new TableColumn("Datum", new GridLength(110), row => DataTable.Text(((InstalledProgram)row).InstallDate is { } date ? Ui.FormatDate(date) : "–",
                muted: true), HorizontalAlignment.Right),
        ], "Programme", pageSize: 50)
        {
            KeyOf = row => ((InstalledProgram)row).Id,
            EmptyText = EmptyText,
        };
        _table.SelectionChanged += (_, _) => UpdateButtons();
        _table.RowActivated += (_, row) => ShowDetail((InstalledProgram)row);

        ActionBar.SetSeparated(_removeEntry, false);
        ((IconLabel)_removeEntry.Content!).Icon = "x";
        _details.Click += (_, _) =>
        {
            if (Selected is { } program)
            {
                ShowDetail(program);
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
        _uninstall.Click += async (_, _) => await UninstallAsync(Selected);
        _removeEntry.Click += async (_, _) => await RemoveEntryAsync(Selected);
        _detail.RevealRequested += (_, _) => Reveal(_detail.Program);
        _detail.BackRequested += (_, _) => ShowList();
        _detail.UninstallRequested += async (_, _) => await UninstallAsync(_detail.Program);
        _detail.RemoveEntryRequested += async (_, _) => await RemoveEntryAsync(_detail.Program);

        var tiles = new TilePanel { MinTileWidth = 200, Children = { _countTile, _sizeTile, _orphanTile } };
        _list = PageLayout.List(Heading, Intro, _toolbar, _message, _table,
            new ActionBar { Children = { _details, _reveal, _reload, _history, _undo, _uninstall, _removeEntry } }, _count, tiles);
        Content = _list;
        UpdateButtons();
    }

    /// <summary>The pictures of the page: the list and the detail of a program.</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-programs", window => window.Show(Section.Programs)),
        new("main-program", window =>
        {
            window.Show(Section.Programs);
            window.ProgramsPage.ShowProgram(Machine.IsMacOS ? "Slack" : "Mozilla Firefox (x64 de)");
        })
        {
            Leave = window => window.ProgramsPage.ShowList(),
        },
    ];

    public IReadOnlyList<InstalledProgram> Programs => _programs;

    public DataTable Table => _table;

    public ProgramDetailView Detail => _detail;

    public InfoBar Message => _message;

    /// <summary>How the page asks before a removal (the dialog; a test answers itself).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    /// <summary>"Rückgängig machen" of the last removal (shown while there is one; tests).</summary>
    public Button UndoButton => _undo;

    public Button HistoryButton => _history;

    public bool IsDetailShown => Content == _detail;

    private InstalledProgram? Selected => _table.SelectedItem as InstalledProgram;

    private InfoBar CurrentMessage => IsDetailShown ? _detail.Message : _message;

    public void Refresh() => _ = LoadAsync();

    public void Leave() => _loading?.Cancel();

    /// <summary>Shows the detail of the program of that name (once the list is read).</summary>
    public void ShowProgram(string name)
    {
        if (_programs.FirstOrDefault(program => program.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } program)
        {
            ShowDetail(program);
            return;
        }

        _wanted = name;
    }

    public void ShowList()
    {
        Content = _list;
        UpdateButtons();
    }

    public async Task LoadAsync()
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        UpdateFilters();
        IReadOnlyList<InstalledProgram> programs;
        try
        {
            programs = await ProgramService.ListAsync(loading.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException)
        {
            _message.Show($"Die Programme ließen sich nicht lesen: {exception.Message}", InfoSeverity.Error);
            return;
        }

        if (loading.IsCancellationRequested)
        {
            return;
        }

        _programs = programs;
        var orphans = programs.Count(program => program.IsOrphaned);
        _countTile.Value = Ui.FormatCount(programs.Count);
        _countTile.SetDetail(Machine.IsMacOS ? "Apps in „Programme“" : "mit Eintrag zum Deinstallieren");
        _sizeTile.Value = Ui.FormatSize(programs.Sum(program => program.SizeBytes ?? 0));
        _sizeTile.SetDetail(Machine.IsMacOS ? "die Größe der Apps" : "so viel geben die Programme an");
        _orphanTile.IsVisible = Machine.IsWindows;
        _orphanTile.Value = Ui.FormatCount(orphans);
        _orphanTile.SetDetail(orphans == 0 ? "jeder Eintrag hat sein Programm" : "Programm fehlt – „Eintrag entfernen“",
            orphans == 0 ? "check-circle" : "alert", orphans == 0 ? "Mat.SuccessText" : "Mat.WarningText");
        if (!AccessGuard.CanUninstall && !_message.IsVisible)
        {
            _message.Show("Das Deinstallieren hat ein Administrator abgeschaltet (Richtlinie DisableUninstall).", InfoSeverity.Info);
        }

        ShowRows();
        if (_wanted is { } wanted)
        {
            _wanted = null;
            ShowProgram(wanted);
        }
        else if (IsDetailShown && _detail.Program is { } shown)
        {
            if (_programs.FirstOrDefault(program => program.Id == shown.Id) is { } fresh)
            {
                _detail.Show(fresh, _busy);
            }
            else
            {
                ShowList();
            }
        }
    }

    private void ShowDetail(InstalledProgram program)
    {
        _detail.Show(program, _busy);
        Content = _detail;
    }

    private void UpdateFilters()
    {
        if (_platform == Machine.Platform || _toolbar.Filter is not { } filter)
        {
            return;
        }

        _platform = Machine.Platform;
        filter.ItemsSource = Machine.IsMacOS ? MacFilters : WindowsFilters;
        filter.SelectedIndex = 0;
        _removeEntry.IsVisible = Machine.IsWindows;
    }

    private void ShowRows()
    {
        var mac = Machine.IsMacOS;
        var rows = _programs.Where(program => _toolbar.Matches(program.Name, program.Publisher, program.Version, program.BundleId));
        rows = (_toolbar.FilterIndex, mac) switch
        {
            (1, false) => rows.Where(program => program.IsOrphaned),
            (2, false) or (1, true) => rows.Where(program => program.Scope == InstallScope.AllUsers),
            (3, false) or (2, true) => rows.Where(program => program.Scope == InstallScope.User),
            (3, true) => rows.Where(program => program.IsProtected),
            _ => rows,
        };
        rows = _toolbar.SortIndex switch
        {
            1 => rows.OrderByDescending(program => program.SizeBytes ?? -1).ThenBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => rows.OrderByDescending(program => program.InstallDate ?? DateTimeOffset.MinValue).ThenBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => rows.OrderBy(program => program.Publisher.Length == 0 ? 1 : 0).ThenBy(program => program.Publisher, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var shown = rows.ToList();
        _table.Items = shown;
        _count.Text = shown.Count == _programs.Count
            ? Texts.Count(_programs.Count, "Programm", "Programme")
            : $"{Ui.FormatCount(shown.Count)} von {Texts.Count(_programs.Count, "Programm", "Programmen")}";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var program = Selected;
        var allowed = AccessGuard.CanUninstall;
        _details.IsEnabled = program is not null;
        _reveal.IsEnabled = !_busy && program is not null && ProgramService.RevealPathOf(program) is not null;
        _reload.IsEnabled = !_busy;
        _uninstall.IsEnabled = !_busy && allowed && program is { CanUninstall: true };
        _removeEntry.IsEnabled = !_busy && allowed && program is { CanRemoveEntry: true };
        _undo.IsVisible = _history.IsVisible = _lastRun is not null;
        _undo.IsEnabled = !_busy;
    }

    private async Task UninstallAsync(InstalledProgram? program)
    {
        if (program is null)
        {
            return;
        }

        var plan = ProgramService.PlanUninstall(program);
        string text;
        if (Machine.IsWindows)
        {
            text = "Das Deinstallationsprogramm des Herstellers startet – es fragt vielleicht nach Administratorrechten und führt durch das Entfernen. " +
                   "Endgültig: das lässt sich nicht rückgängig machen.";
        }
        else
        {
            var leftovers = ProgramService.LeftoversOf(program);
            var what = leftovers.Count > 0 ? $"Die App und {Texts.Count(leftovers.Count, "Rest", "Reste")}" : "Die App";
            text = plan.IsFinal
                ? $"Endgültig – unter der Einstellung „Nichts sichern“ kommt nichts in die Sicherung ({Ui.FormatSize(plan.TotalBytes)})."
                : $"{what} ({Ui.FormatSize(plan.TotalBytes)}) kommen in die Sicherung; „Rückgängig machen“ im Verlauf holt sie zurück.";
            if (program.Scope == InstallScope.AllUsers)
            {
                text += " macOS fragt nach dem Passwort eines Administrators.";
            }
        }

        if (!await Confirm(new Confirmation($"„{program.Name}“ deinstallieren?", text, "Deinstallieren", IsDestructive: true)))
        {
            return;
        }

        var withoutBackup = false;
        if (plan.NeedsDecision)
        {
            withoutBackup = await Confirm(new Confirmation("Die Sicherung reicht nicht",
                $"{Ui.FormatSize(plan.OverLimitBytes)} passen nicht mehr in die Sicherung (höchstens {Ui.FormatSize(plan.LimitBytes)}). Ohne Sicherung fortfahren? " +
                "Was nicht passt, ist dann endgültig entfernt.", "Ohne Sicherung fortfahren", IsDestructive: true));
            if (!withoutBackup)
            {
                return;
            }
        }

        await RunAsync(async () =>
        {
            _lastRun = null;
            var result = await ProgramService.UninstallAsync(program, plan, withoutBackup);
            if (result.Succeeded)
            {
                ShowList();
                // a macOS app went into the backup: the way back right here (a Windows uninstall is final and offers none)
                _lastRun = RevertService.CanRevert(result.Run) ? result.Run : null;
            }

            Report(program, result, "deinstalliert");
        });
    }

    /// <summary>"Rückgängig machen" of the last removal: its run goes back (what needs administrator rights through the helper), the list is read again.</summary>
    public async Task UndoAsync()
    {
        if (_lastRun is not { } run)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await ProgramService.RevertAsync(run.Id);
            _lastRun = null;
            CurrentMessage.Show(Texts.RevertOutcome(result), result.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        });
    }

    public async Task RemoveEntryAsync(InstalledProgram? program)
    {
        if (program is null)
        {
            return;
        }

        var plan = ProgramService.PlanRemoveEntry(program);
        var text = (plan.IsFinal
                       ? "Endgültig – unter der Einstellung „Nichts sichern“ kommt nichts in die Sicherung."
                       : "Das Programm ist nicht mehr da, nur sein Eintrag. Er kommt in die Sicherung (und in registry.reg); „Rückgängig machen“ im Verlauf holt ihn zurück.")
                   + (program.Scope == InstallScope.AllUsers ? " Windows fragt nach Administratorrechten." : "");
        if (!await Confirm(new Confirmation($"Eintrag „{program.Name}“ entfernen?", text, "Eintrag entfernen", IsDestructive: true)))
        {
            return;
        }

        await RunAsync(async () =>
        {
            _lastRun = null;
            var result = await ProgramService.RemoveEntryAsync(program, plan);
            if (result.Succeeded)
            {
                ShowList();
                _lastRun = RevertService.CanRevert(result.Run) ? result.Run : null;
            }

            Report(program, result, "entfernt");
        });
    }

    private void Reveal(InstalledProgram? program)
    {
        if (program is null)
        {
            return;
        }

        try
        {
            var path = ProgramService.Reveal(program);
            if (!Machine.IsThisComputer)
            {
                CurrentMessage.Show($"Im Ordner zeigen: {path} (auf dem Vorführrechner öffnet sich kein Ordner).", InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            CurrentMessage.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        UpdateButtons();
        if (IsDetailShown && _detail.Program is { } shown)
        {
            _detail.Show(shown, busy: true);
        }

        try
        {
            await action();
        }
        catch (BusinessException exception)
        {
            CurrentMessage.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("A program change failed", exception);
            CurrentMessage.Show($"Das ging nicht: {exception.Message}", InfoSeverity.Error);
        }
        finally
        {
            _busy = false;
            await LoadAsync();
        }
    }

    private void Report(InstalledProgram program, ChangeResult result, string verb)
    {
        if (result.Succeeded)
        {
            var message = result.Items.FirstOrDefault(item => item.Kind == RunItemKind.Program)?.Message is { Length: > 0 } text ? text : $"{verb}.";
            CurrentMessage.Show($"„{program.Name}“: {message}", InfoSeverity.Success);
            return;
        }

        CurrentMessage.Show($"„{program.Name}“ wurde nicht {verb}: {result.Problem}", InfoSeverity.Warning);
    }

    private static Control NameCell(InstalledProgram program)
    {
        var second = program.IsOrphaned ? "Verwaister Eintrag – das Programm fehlt"
            : program.IsProtected && Machine.IsMacOS ? "Gehört zu macOS"
            : program.Publisher.Length > 0 ? program.Publisher
            : program.BundleId;
        return StartupPage.NameCell(program.Name, second, program.IsOrphaned ? "alert" : "box");
    }
}
