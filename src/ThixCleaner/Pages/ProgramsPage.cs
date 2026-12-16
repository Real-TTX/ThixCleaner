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
    public static string Heading => T("Programme", "Programs");

    public static string Intro => T("Die installierten Programme mit Version, Herausgeber und Größe – deinstallieren und verwaiste Einträge entfernen.",
        "The installed programs with version, publisher and size – uninstall them and remove orphaned entries.");

    public static string EmptyText => T("Keine Programme gefunden.", "No programs found.");

    private static string[] WindowsFilters =>
        [T("Alle Programme", "All programs"), T("Verwaiste Einträge", "Orphaned entries"), T("Für alle Benutzer", "For all users"), T("Nur für mich", "Only for me")];
    private static string[] MacFilters =>
        [T("Alle Programme", "All programs"), T("Für alle Benutzer", "For all users"), T("Nur für mich", "Only for me"), T("Gehört zu macOS", "Part of macOS")];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Nach Größe", "By size"), T("Nach Datum", "By date"), T("Nach Herausgeber", "By publisher")];

    private readonly ListToolbar _toolbar = new(T("Programme durchsuchen", "Search programs"), WindowsFilters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly StatTile _countTile = new("box", T("Programme", "Programs"), compact: true);
    private readonly StatTile _sizeTile = new("hard-drive", T("Belegt", "Used"), compact: true);
    private readonly StatTile _orphanTile = new("alert", T("Verwaiste Einträge", "Orphaned entries"), compact: true);
    private readonly Button _details = PageLayout.Primary("eye", T("Details", "Details"));
    private readonly Button _reveal = PageLayout.Button("folder-open", T("Im Ordner zeigen", "Show in folder"));
    private readonly Button _reload = PageLayout.Button("refresh", T("Neu einlesen", "Reload"));
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _uninstall = PageLayout.Delete(T("Deinstallieren", "Uninstall"));
    private readonly Button _removeEntry = PageLayout.Delete(T("Eintrag entfernen", "Remove entry"));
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
            new TableColumn(T("Name", "Name"), new GridLength(2.4, GridUnitType.Star), row => NameCell((InstalledProgram)row)),
            new TableColumn(T("Version", "Version"), new GridLength(1, GridUnitType.Star), row => DataTable.Text(((InstalledProgram)row).Version, muted: true)),
            new TableColumn(T("Größe", "Size"), new GridLength(100), row => DataTable.Text(((InstalledProgram)row).SizeBytes is { } size ? Ui.FormatSize(size) : "–"),
                HorizontalAlignment.Right),
            new TableColumn(T("Datum", "Date"), new GridLength(110), row => DataTable.Text(((InstalledProgram)row).InstallDate is { } date ? Ui.FormatDate(date) : "–",
                muted: true), HorizontalAlignment.Right),
        ], T("Programme", "Programs"), pageSize: 50)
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
            _message.Show(F("Die Programme ließen sich nicht lesen: {0}", "The programs could not be read: {0}", exception.Message), InfoSeverity.Error);
            return;
        }

        if (loading.IsCancellationRequested)
        {
            return;
        }

        _programs = programs;
        var orphans = programs.Count(program => program.IsOrphaned);
        _countTile.Value = Ui.FormatCount(programs.Count);
        _countTile.SetDetail(Machine.IsMacOS ? T("Apps in „Programme“", "Apps in “Applications”") : T("mit Eintrag zum Deinstallieren", "with an uninstall entry"));
        _sizeTile.Value = Ui.FormatSize(programs.Sum(program => program.SizeBytes ?? 0));
        _sizeTile.SetDetail(Machine.IsMacOS ? T("die Größe der Apps", "the size of the apps") : T("so viel geben die Programme an", "as the programs state it"));
        _orphanTile.IsVisible = Machine.IsWindows;
        _orphanTile.Value = Ui.FormatCount(orphans);
        _orphanTile.SetDetail(orphans == 0 ? T("jeder Eintrag hat sein Programm", "every entry has its program") : T("Programm fehlt – „Eintrag entfernen“", "program missing – “Remove entry”"),
            orphans == 0 ? "check-circle" : "alert", orphans == 0 ? "Mat.SuccessText" : "Mat.WarningText");
        if (!AccessGuard.CanUninstall && !_message.IsVisible)
        {
            _message.Show(T("Das Deinstallieren hat ein Administrator abgeschaltet (Richtlinie DisableUninstall).",
                "An administrator has turned off uninstalling (policy DisableUninstall)."), InfoSeverity.Info);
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
            ? Texts.Count(_programs.Count, T("Programm", "program"), T("Programme", "programs"))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(shown.Count), Texts.Count(_programs.Count, T("Programm", "program"), T("Programmen", "programs")));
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
            text = T("Das Deinstallationsprogramm des Herstellers startet – es fragt vielleicht nach Administratorrechten und führt durch das Entfernen. " +
                   "Endgültig: das lässt sich nicht rückgängig machen.",
                "The vendor’s uninstaller starts – it may ask for administrator rights and guides you through the removal. Permanent: this cannot be undone.");
        }
        else
        {
            var leftovers = ProgramService.LeftoversOf(program);
            var what = leftovers.Count > 0
                ? F("Die App und {0}", "The app and {0}", Texts.Count(leftovers.Count, T("Rest", "leftover"), T("Reste", "leftovers")))
                : T("Die App", "The app");
            text = plan.IsFinal
                ? F("Endgültig – unter der Einstellung „Nichts sichern“ kommt nichts in die Sicherung ({0}).",
                    "Permanent – with the setting “Back up nothing”, nothing goes into the backup ({0}).", Ui.FormatSize(plan.TotalBytes))
                : F("{0} ({1}) kommen in die Sicherung; „Rückgängig machen“ im Verlauf holt sie zurück.",
                    "{0} ({1}) go into the backup; “Undo” in History brings them back.", what, Ui.FormatSize(plan.TotalBytes));
            if (program.Scope == InstallScope.AllUsers)
            {
                text += T(" macOS fragt nach dem Passwort eines Administrators.", " macOS asks for the password of an administrator.");
            }
        }

        if (!await Confirm(new Confirmation(F("„{0}“ deinstallieren?", "Uninstall “{0}”?", program.Name), text, T("Deinstallieren", "Uninstall"), IsDestructive: true)))
        {
            return;
        }

        var withoutBackup = false;
        if (plan.NeedsDecision)
        {
            withoutBackup = await Confirm(new Confirmation(T("Die Sicherung reicht nicht", "The backup is not big enough"),
                F("{0} Ohne Sicherung fortfahren? Was nicht passt, ist dann endgültig entfernt.",
                    "{0} Continue without backup? Whatever does not fit is then removed permanently.", Texts.DoesNotFit(plan)),
                T("Ohne Sicherung fortfahren", "Continue without backup"), IsDestructive: true));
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

            Report(program, result, T("deinstalliert", "uninstalled"));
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
                       ? T("Endgültig – unter der Einstellung „Nichts sichern“ kommt nichts in die Sicherung.",
                           "Permanent – with the setting “Back up nothing”, nothing goes into the backup.")
                       : T("Das Programm ist nicht mehr da, nur sein Eintrag. Er kommt in die Sicherung (und in registry.reg); „Rückgängig machen“ im Verlauf holt ihn zurück.",
                           "The program is gone, only its entry is left. It goes into the backup (and into registry.reg); “Undo” in History brings it back."))
                   + (program.Scope == InstallScope.AllUsers ? T(" Windows fragt nach Administratorrechten.", " Windows asks for administrator rights.") : "");
        if (!await Confirm(new Confirmation(F("Eintrag „{0}“ entfernen?", "Remove entry “{0}”?", program.Name), text, T("Eintrag entfernen", "Remove entry"), IsDestructive: true)))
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

            Report(program, result, T("entfernt", "removed"));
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
                CurrentMessage.Show(F("Im Ordner zeigen: {0} (auf dem Vorführrechner öffnet sich kein Ordner).", "Show in folder: {0} (no folder opens on the demo computer).", path), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            CurrentMessage.Show(exception);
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
            CurrentMessage.Show(exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("A program change failed", exception);
            CurrentMessage.Show(F("Das ging nicht: {0}", "That did not work: {0}", exception.Message), InfoSeverity.Error);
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
            CurrentMessage.Show(F("„{0}“: {1}", "“{0}”: {1}", program.Name, message), InfoSeverity.Success);
            return;
        }

        CurrentMessage.Show(F("„{0}“ wurde nicht {1}: {2}", "“{0}” was not {1}: {2}", program.Name, verb, result.Problem), InfoSeverity.Warning);
    }

    private static Control NameCell(InstalledProgram program)
    {
        var second = program.IsOrphaned ? T("Verwaister Eintrag – das Programm fehlt", "Orphaned entry – the program is missing")
            : program.IsProtected && Machine.IsMacOS ? T("Gehört zu macOS", "Part of macOS")
            : program.Publisher.Length > 0 ? program.Publisher
            : program.BundleId;
        return StartupPage.NameCell(program.Name, second, program.IsOrphaned ? "alert" : "box");
    }
}
