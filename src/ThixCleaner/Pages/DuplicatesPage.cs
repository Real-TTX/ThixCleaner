using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Models;
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// "Duplikate" (docs/DESIGN.md › UI 8): the duplicate finder. The search form (folders as rows, the criteria, the minimum size, hidden and system
/// files) → "Suchen" (progress, cancellable) → the groups as a table: a heading per group, a check box per file and its word ("Bleibt" / "Wird
/// entfernt"), toolbar above (search, filter by kind, sort by wasted space), pagination. Below: "Auswählen" (alle außer der neuesten / ältesten /
/// dem ersten Ordner, Auswahl aufheben), "Im Ordner zeigen", "Rückgängig machen" (after a removal), "Neue Suche", and with a gap "Ausgewählte
/// entfernen" – after a confirmation that tells what goes into the backup. Every rule lives in DuplicateService: one copy of a group always stays.
/// </summary>
public sealed class DuplicatesPage : UserControl, IPage
{
    public static string Heading => T("Duplikate", "Duplicates");

    public static string Intro => T("Gleiche Dateien in deinen Ordnern finden – nach Name, Größe, Datum oder Inhalt – und die überflüssigen Kopien entfernen.",
        "Find identical files in your folders – by name, size, date or content – and remove the copies you don’t need.");

    /// <summary>What the results say when a search found nothing.</summary>
    public static string EmptyText => T("Keine Duplikate gefunden – jede Datei gibt es nur einmal.", "No duplicates found – every file exists only once.");

    private static (string Text, long Bytes)[] MinimumSizes =>
    [
        (T("Alle Dateien", "All files"), 0), (T("ab 100 KB", "100 KB or more"), 100 * 1024), (T("ab 1 MB", "1 MB or more"), 1024 * 1024),
        (T("ab 10 MB", "10 MB or more"), 10 * 1024 * 1024), (T("ab 100 MB", "100 MB or more"), 100 * 1024 * 1024),
    ];

    private static string[] Sorts => [T("Meiste Verschwendung", "Most wasted space"), T("Größte Dateien", "Largest files"), T("Meiste Kopien", "Most copies"), T("Name", "Name")];

    // the search form
    private readonly Grid _form;
    private readonly InfoBar _formMessage = new();
    private readonly RowsEditor<string> _folders;
    private readonly CheckBox _byName = FormFields.Check(T("Name", "Name"));
    private readonly CheckBox _bySize = FormFields.Check(T("Größe", "Size"));
    private readonly CheckBox _byDate = FormFields.Check(T("Änderungsdatum", "Date modified"));
    private readonly CheckBox _byContent = FormFields.Check(T("Inhalt (SHA-256)", "Content (SHA-256)"));
    private readonly ComboBox _minimumSize = new() { ItemsSource = MinimumSizes.Select(size => size.Text).ToList(), SelectedIndex = 2, MinWidth = 180 };
    private readonly CheckBox _skipHidden = FormFields.Check(T("Versteckte Dateien und Ordner überspringen", "Skip hidden files and folders"));
    private readonly CheckBox _skipSystem = FormFields.Check(T("Systemdateien überspringen", "Skip system files"));
    private readonly Button _search = PageLayout.Primary("search", T("Suchen", "Search"));
    private readonly Button _backToResult = new() { Content = new IconLabel { Icon = "back", Text = T("Zum Ergebnis", "Back to result") }, IsCancel = true };

    // the search in progress
    private readonly Grid _progressView;
    private readonly TextBlock _progressTitle = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _progressCounts = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _progressPlace = new() { HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 620 };
    private readonly Button _cancelSearch = new() { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, HorizontalAlignment = HorizontalAlignment.Center };

    // the result
    private readonly Grid _resultView;
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly ListToolbar _toolbar;
    private readonly TextBlock _count = new();
    private readonly DataTable _table;
    private readonly Button _select = PageLayout.Button("check-square", T("Auswählen", "Select"));
    private readonly Button _reveal = PageLayout.Button("external", T("Im Ordner zeigen", "Show in folder"));
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _newSearch = PageLayout.Button("search", T("Suche ändern", "Change search"));
    private readonly Button _remove = PageLayout.Delete(T("Ausgewählte entfernen", "Remove selected"));

    private DuplicateResult? _result;
    private DuplicateResult? _beforeRemoval;
    private FileRemovalResult? _lastRemoval;
    private IReadOnlySet<string> _selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _searchCancel;
    private bool _busy;

    public DuplicatesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = Confirmation.DialogFor(this);
        _folders = new RowsEditor<string>(T("Ordner hinzufügen", "Add folder"), FolderRow);
        _folders.Values = Core.Business.DuplicateService.DefaultFolders();
        _form = BuildForm();
        _progressView = BuildProgress();
        _toolbar = new ListToolbar(T("Dateien suchen", "Search files"), [T("Alle Arten", "All kinds"), .. Enum.GetValues<FileCategory>().Select(Texts.Of)], Sorts);
        _table = new DataTable(Columns(), T("Duplikate", "Duplicates")) { KeyOf = item => item switch { DuplicateFile file => file.Path, TableGroup group => group.Key, _ => item }, EmptyText = EmptyText };
        _resultView = BuildResult();

        _byContent.IsCheckedChanged += (_, _) => ApplyContentRule();
        _bySize.IsChecked = true;
        _byContent.IsChecked = true;
        _skipHidden.IsChecked = true;
        _skipSystem.IsChecked = true;
        _search.Click += (_, _) => StartSearch();
        _backToResult.Click += (_, _) => ShowResultView();
        _cancelSearch.Click += (_, _) => _searchCancel?.Cancel();
        _toolbar.Changed += (_, _) => Fill();
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, _) => Reveal();
        _select.Flyout = SelectionMenu();
        _reveal.Click += (_, _) => Reveal();
        _undo.Click += async (_, _) => await UndoAsync();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _lastRemoval?.Run);
        _history.IsVisible = false;
        _newSearch.Click += (_, _) => ShowSearch();
        _remove.Click += async (_, _) => await ConfirmRemoveAsync();
        ShowSearch();
    }

    /// <summary>What the search found (null: none yet).</summary>
    public DuplicateResult? Result => _result;

    /// <summary>The files chosen for removal.</summary>
    public IReadOnlySet<string> Selection => _selection;

    public bool IsSearching => _searchCancel is not null;

    public InfoBar Message => _message;

    public InfoBar FormMessage => _formMessage;

    /// <summary>Asks before the rest of a revert goes back with administrator rights (the dialog; a test answers itself and reads the question).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    public DataTable Table => _table;

    public ListToolbar Toolbar => _toolbar;

    public RowsEditor<string> Folders => _folders;

    public Button RemoveButton => _remove;

    public Button UndoButton => _undo;

    /// <summary>The pictures of the page: the search form, and the groups of the demo's pictures, documents and downloads with "alle außer der neuesten".</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-duplicates-search", window =>
        {
            window.Show(Section.Duplicates);
            window.DuplicatesPage.ShowSearch();
        }),
        new("main-duplicates", window =>
        {
            window.Show(Section.Duplicates);
            var page = window.DuplicatesPage;
            page.ShowResult(DuplicateService.Search(new DuplicateSearch { Folders = DuplicateService.DefaultFolders() }));
            page.SelectAllBut(DuplicateKeep.Newest);
        })
        {
            Leave = window => window.DuplicatesPage.ShowSearch(),
        },
    ];

    public void Refresh()
    {
    }

    public void Leave() => _searchCancel?.Cancel();

    /// <summary>The search form (the result stays: "Zum Ergebnis" goes back to it).</summary>
    public void ShowSearch()
    {
        _formMessage.Hide();
        _backToResult.IsVisible = _result is not null;
        Content = _form;
    }

    /// <summary>Shows what a search found (the selection is cleared).</summary>
    public void ShowResult(DuplicateResult result, bool keepMessage = false)
    {
        _result = result;
        _selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!keepMessage)
        {
            ShowNotes(result);
        }

        ShowResultView();
    }

    /// <summary>A selection helper of DuplicateService (never every file of a group).</summary>
    public void SelectAllBut(DuplicateKeep keep)
    {
        if (_result is not { } result)
        {
            return;
        }

        _selection = DuplicateService.SelectAllBut(result, keep);
        Fill();
    }

    /// <summary>Ticks or unticks a file; a tick that would take every file of its group is refused with the reason.</summary>
    public void Toggle(string path, bool selected)
    {
        if (_result is not { } result)
        {
            return;
        }

        try
        {
            _selection = DuplicateService.Toggle(result, _selection, path, selected);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Warning);
        }

        // the cells show the selection again (also a refused tick goes back)
        Ui.Post(Fill);
    }

    /// <summary>Removes the chosen files (after the confirmation, or directly from a test): one run, the groups counted down, "Rückgängig machen".</summary>
    internal async Task RemoveAsync(BackupPlan? plan = null, bool allowWithoutBackup = false)
    {
        if (_result is not { } result || _selection.Count == 0)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var request = new DuplicateRemovalRequest(result, [.. _selection]) { Plan = plan, AllowWithoutBackup = allowWithoutBackup };
            var removal = await Task.Run(() => DuplicateService.Remove(request));
            _beforeRemoval = result;
            _lastRemoval = removal;
            ShowResult(DuplicateService.AfterRemoval(result, removal.Items), keepMessage: true);
            var skipped = removal.Items.FirstOrDefault(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed);
            _message.Show(Texts.DiskRemovalLine(removal) + (skipped is null ? "" : $" – {skipped.Message}"),
                removal.Removed == 0 ? InfoSeverity.Warning : skipped is null ? InfoSeverity.Success : InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>
    /// "Rückgängig machen": the last removal goes back – as the user, and what needs administrator rights (a file of root on macOS) after the question of
    /// Verlauf through the elevated helper (<see cref="RunRevert.RestOfAsync"/>); the groups as they are now are shown again.
    /// </summary>
    internal async Task UndoAsync()
    {
        if (_lastRemoval is not { } removal || _beforeRemoval is not { } before)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var asUser = await Task.Run(() => RevertService.RevertRun(removal.Run.Id));
            var revert = await RunRevert.RestOfAsync(asUser, Confirmation.ApproveAdminRevert(Confirm));
            _lastRemoval = null;
            _beforeRemoval = null;
            ShowResult(DuplicateService.Refresh(before), keepMessage: true);
            _message.Show(revert.Failed == 0
                ? F("Wiederhergestellt: {0}.", "Restored: {0}.", Texts.Count(revert.Restored, T("Datei", "file"), T("Dateien", "files")))
                : F("{0} wiederhergestellt, {1} nicht – siehe Verlauf.", "{0} restored, {1} not – see History.",
                    Texts.Count(revert.Restored, T("Datei", "file"), T("Dateien", "files")), Texts.Count(revert.Failed, T("Datei", "file"), T("Dateien", "files"))),
                revert.Failed == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>The search of the form (what the business layer validates: folders, criteria, minimum size).</summary>
    internal DuplicateSearch SearchOfForm()
    {
        var criteria = DuplicateCriteria.None;
        if (_byName.IsChecked == true)
        {
            criteria |= DuplicateCriteria.Name;
        }

        if (_bySize.IsChecked == true)
        {
            criteria |= DuplicateCriteria.Size;
        }

        if (_byDate.IsChecked == true)
        {
            criteria |= DuplicateCriteria.Date;
        }

        if (_byContent.IsChecked == true)
        {
            criteria |= DuplicateCriteria.Content | DuplicateCriteria.Size;
        }

        return new DuplicateSearch
        {
            Folders = _folders.Values.Select(folder => (folder ?? "").Trim()).Where(folder => folder.Length > 0).ToList(),
            Criteria = criteria,
            MinimumBytes = MinimumSizes[Math.Clamp(_minimumSize.SelectedIndex, 0, MinimumSizes.Length - 1)].Bytes,
            SkipHidden = _skipHidden.IsChecked == true,
            SkipSystem = _skipSystem.IsChecked == true,
        };
    }

    // ---- The search -------------------------------------------------------------------------------------------------

    private Grid BuildForm()
    {
        var folders = FormFields.Field(T("Ordner", "Folders"), _folders, "folders",
            T("Die Ordner werden mit allen Unterordnern durchsucht; Verknüpfungen werden nie verfolgt.", "The folders are searched with all their subfolders; links are never followed."));
        var criteria = FormFields.Field(T("Gleich, wenn diese Angaben übereinstimmen", "Identical when these match"),
            new WrapPanel { Orientation = Orientation.Horizontal, Children = { Spaced(_byName), Spaced(_bySize), Spaced(_byDate), Spaced(_byContent) } },
            "criteria", T("Der Inhalt wird nur bei gleich großen Dateien verglichen (SHA-256) – das sicherste Merkmal.",
                "The content is compared only for files of the same size (SHA-256) – the most reliable criterion."));
        var minimum = FormFields.Field(T("Mindestgröße", "Minimum size"), _minimumSize, "minimumSize",
            T("Kleinere Dateien werden übergangen; leere Dateien immer.", "Smaller files are skipped; empty files always."));
        var skip = FormFields.Field(T("Überspringen", "Skip"), new StackPanel { Children = { _skipHidden, _skipSystem } }, "skip");
        var header = PageLayout.Header(new TextBlock { Text = Heading }, new TextBlock { Text = Intro });
        var body = new ScrollViewer
        {
            Content = FormFields.Column(folders, criteria, minimum, skip),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        return PageLayout.Form(header, _formMessage, body, new ActionBar { Children = { _search, _backToResult } });
    }

    private static CheckBox Spaced(CheckBox box)
    {
        box.Margin = new Thickness(0, 2, 22, 8);
        return box;
    }

    private EditorRow<string> FolderRow(string? value)
    {
        var box = FormFields.TextBox(Core.Machines.Machine.IsWindows ? T(@"C:\Users\…\Bilder", @"C:\Users\…\Pictures") : "/Users/…/Pictures");
        box.Text = value ?? "";
        AutomationProperties.SetName(box, T("Ordner", "Folder"));
        var choose = PageLayout.Button("folder-open", T("Wählen …", "Choose…"));
        choose.Click += async (_, _) =>
        {
            if (await PickFolderAsync() is { } path)
            {
                box.Text = path;
            }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { box } };
        Grid.SetColumn(choose, 1);
        row.Children.Add(choose);
        return new EditorRow<string>(row, () => box.Text ?? "");
    }

    private async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return null;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner für die Suche wählen", "Choose a folder for the search"), AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    /// <summary>The content is only compared after the size: "Inhalt" takes "Größe" with it.</summary>
    private void ApplyContentRule()
    {
        var content = _byContent.IsChecked == true;
        if (content)
        {
            _bySize.IsChecked = true;
        }

        _bySize.IsEnabled = !content;
        ToolTip.SetTip(_bySize, content ? T("Der Inhalt wird immer erst nach der Größe verglichen.", "The content is always compared after the size.") : null);
    }

    private Grid BuildProgress()
    {
        _progressCounts.Themed("MatText.Muted");
        _progressPlace.Themed("MatText.Faint");
        var bar = new ProgressBar { IsIndeterminate = true, Width = 420, HorizontalAlignment = HorizontalAlignment.Center }.Themed("MatProgress");
        var column = new StackPanel
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 60),
            Children =
            {
                new MatIcon { Icon = "copy", Size = 40, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint"),
                _progressTitle, bar, _progressCounts, _progressPlace, _cancelSearch,
            },
        };
        var header = PageLayout.Header(new TextBlock { Text = Heading });
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = PageLayout.PageMargin, Children = { header } };
        Grid.SetRow(column, 1);
        grid.Children.Add(column);
        return grid;
    }

    private async void StartSearch()
    {
        var search = SearchOfForm();
        try
        {
            DuplicateService.Validate(search);
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(_form, null, _formMessage, exception);
            return;
        }

        _searchCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _searchCancel = cancel;
        _progressTitle.Text = T("Duplikate werden gesucht", "Searching for duplicates");
        _progressCounts.Text = T("Ordner werden gelesen …", "Reading folders…");
        _progressPlace.Text = "";
        Content = _progressView;
        var progress = new Progress<DuplicateProgress>(report =>
        {
            if (ReferenceEquals(cancel, _searchCancel))
            {
                ShowProgress(report);
            }
        });
        try
        {
            var result = await Task.Run(() => DuplicateService.Search(search with { Progress = progress }, cancel.Token), cancel.Token);
            if (ReferenceEquals(cancel, _searchCancel))
            {
                _searchCancel = null;
                _beforeRemoval = null;
                _lastRemoval = null;
                ShowResult(result);
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(cancel, _searchCancel))
            {
                _searchCancel = null;
                ShowSearch();
                _formMessage.Show(T("Die Suche wurde abgebrochen.", "The search was cancelled."), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            if (ReferenceEquals(cancel, _searchCancel))
            {
                _searchCancel = null;
                ShowSearch();
                PageLayout.ShowError(_form, null, _formMessage, exception);
            }
        }
        finally
        {
            cancel.Dispose();
        }
    }

    private void ShowProgress(DuplicateProgress report)
    {
        _progressCounts.Text = report.ToCompare > 0
            ? F("Inhalte vergleichen: {0} von {1} Dateien · {2} gelesen", "Comparing contents: {0} of {1} files · {2} read",
                Ui.FormatCount(report.Compared), Ui.FormatCount(report.ToCompare), Ui.FormatSize(report.Bytes))
            : F("{0} gefunden", "{0} found", Texts.Count(report.Files, T("Datei", "file"), T("Dateien", "files")));
        _progressPlace.Text = report.Location;
    }

    // ---- The result -------------------------------------------------------------------------------------------------

    private Grid BuildResult()
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"), Margin = PageLayout.PageMargin };
        var title = new TextBlock { Text = Heading, Margin = new Thickness(0, 0, 0, 4) }.Themed("MatText.PageTitle");
        grid.Children.Add(title);
        _subtitle.Themed("MatText.Muted");
        _subtitle.TextWrapping = TextWrapping.Wrap;
        _subtitle.MaxWidth = 860;
        _subtitle.HorizontalAlignment = HorizontalAlignment.Left;
        _subtitle.Margin = new Thickness(0, 0, 0, 16);
        Grid.SetRow(_subtitle, 1);
        grid.Children.Add(_subtitle);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _toolbar } };
        _count.Themed("MatText.Muted");
        _count.Margin = new Thickness(12, 9, 0, 0);
        _count.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_count, 1);
        head.Children.Add(_count);
        Grid.SetRow(head, 2);
        grid.Children.Add(head);
        Grid.SetRow(_message, 3);
        grid.Children.Add(_message);
        Grid.SetRow(_table, 4);
        grid.Children.Add(_table);
        var actions = new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _select, _reveal, _history, _undo, _newSearch, _remove } };
        Grid.SetRow(actions, 5);
        grid.Children.Add(actions);
        return grid;
    }

    private MenuFlyout SelectionMenu()
    {
        var menu = new MenuFlyout();
        foreach (var keep in Enum.GetValues<DuplicateKeep>())
        {
            var item = new MenuItem { Header = Texts.Of(keep) };
            item.Click += (_, _) => SelectAllBut(keep);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var none = new MenuItem { Header = T("Auswahl aufheben", "Clear selection") };
        none.Click += (_, _) =>
        {
            _selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Fill();
        };
        menu.Items.Add(none);
        return menu;
    }

    private void ShowResultView()
    {
        if (_result is not { } result)
        {
            ShowSearch();
            return;
        }

        var folders = string.Join(", ", result.Search.Folders.Select(Core.Machines.MachinePath.GetFileName));
        _subtitle.Text = result.Groups.Count == 0
            ? F("Nichts doppelt in {0} ({1}) · {2} verglichen", "No duplicates in {0} ({1}) · {2} compared",
                folders, Texts.Describe(result.Search.Criteria), Texts.Count(result.ScannedFiles, T("Datei", "file"), T("Dateien", "files")))
            : F("{0} · {1} · {2} überflüssig – in {3} ({4})", "{0} · {1} · {2} wasted – in {3} ({4})",
                Texts.Count(result.Groups.Count, T("Gruppe", "group"), T("Gruppen", "groups")), Texts.Count(result.DuplicateFiles, T("Datei", "file"), T("Dateien", "files")),
                Ui.FormatSize(result.WastedBytes), folders, Texts.Describe(result.Search.Criteria));
        Content = _resultView;
        Fill();
    }

    private void ShowNotes(DuplicateResult result)
    {
        var notes = new List<string>();
        if (result.UnreadableCount > 0)
        {
            notes.Add(F("{0} nicht lesbar und fehlen im Vergleich.", "{0} unreadable and missing from the comparison.",
                Texts.Count(result.UnreadableCount, T("Ordner oder Datei war", "folder or file was"), T("Ordner oder Dateien waren", "folders or files were"))));
        }

        if (result.LinkCount > 0)
        {
            notes.Add(F("{0} nicht verfolgt.", "{0} not followed.", Texts.Count(result.LinkCount, T("Verknüpfung wurde", "link was"), T("Verknüpfungen wurden", "links were"))));
        }

        if (notes.Count == 0)
        {
            _message.Hide();
            return;
        }

        _message.Show(string.Join(" ", notes), InfoSeverity.Info);
    }

    private void Fill()
    {
        if (_result is not { } result)
        {
            return;
        }

        var filter = _toolbar.FilterIndex;
        var groups = result.Groups
            .Where(group => filter == 0 || (int)DiskAnalyzerService.CategoryOf(group.Name) == filter - 1)
            .Where(group => _toolbar.Matches(group.Name) || group.Files.Any(file => _toolbar.Matches(file.Path)))
            .ToList();
        IEnumerable<DuplicateGroup> sorted = _toolbar.SortIndex switch
        {
            1 => groups.OrderByDescending(group => group.Files.Max(file => file.Bytes)),
            2 => groups.OrderByDescending(group => group.Files.Count).ThenByDescending(group => group.WastedBytes),
            3 => groups.OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => groups.OrderByDescending(group => group.WastedBytes),
        };
        var rows = new List<object>();
        foreach (var group in sorted)
        {
            rows.Add(new TableGroup(group.Key, group.Name, DetailOf(group), "copy"));
            rows.AddRange(group.Files);
        }

        _table.Items = rows;
        var files = groups.Sum(group => group.Files.Count);
        _count.Text = $"{Texts.Count(files, T("Datei", "file"), T("Dateien", "files"))} in {Texts.Count(groups.Count, T("Gruppe", "group"), T("Gruppen", "groups"))}";
        UpdateActions();
    }

    private string DetailOf(DuplicateGroup group)
    {
        var sizes = group.Files.Select(file => file.Bytes).Distinct().Count();
        var size = sizes == 1 ? F("je {0}", "{0} each", Ui.FormatSize(group.Files[0].Bytes)) : F("{0} zusammen", "{0} in total", Ui.FormatSize(group.TotalBytes));
        var chosen = group.Files.Count(file => _selection.Contains(file.Path));
        var selection = chosen > 0 ? F(" · {0} ausgewählt", " · {0} selected", chosen) : "";
        return F("{0} · {1} · {2} überflüssig{3}", "{0} · {1} · {2} wasted{3}",
            Texts.Count(group.Files.Count, T("Datei", "file"), T("Dateien", "files")), size, Ui.FormatSize(group.WastedBytes), selection);
    }

    private IReadOnlyList<TableColumn> Columns() =>
    [
        new("", new GridLength(28), item => CheckCell((DuplicateFile)item)),
        new(T("Datei", "File"), new GridLength(1, GridUnitType.Star), item => DataTable.TwoLines(((DuplicateFile)item).Name, ((DuplicateFile)item).Folder,
            Texts.IconOf(DiskAnalyzerService.CategoryOf(((DuplicateFile)item).Path)))),
        new(T("Geändert", "Modified"), new GridLength(140), item => DataTable.Text(Ui.FormatDateTime(((DuplicateFile)item).LastWriteTime), muted: true)),
        new(T("Größe", "Size"), new GridLength(100), item => DataTable.Text(Ui.FormatSize(((DuplicateFile)item).Bytes), strong: true), HorizontalAlignment.Right),
        new("", new GridLength(130), item => StateCell((DuplicateFile)item)),
    ];

    private CheckBox CheckCell(DuplicateFile file)
    {
        var box = new CheckBox { IsChecked = _selection.Contains(file.Path), MinWidth = 0, Padding = new Thickness(0) };
        AutomationProperties.SetName(box, F("{0} entfernen", "Remove {0}", file.Name));
        box.IsCheckedChanged += (_, _) => Toggle(file.Path, box.IsChecked == true);
        return box;
    }

    /// <summary>The word of the state beside its dot: "Wird entfernt" or "Bleibt".</summary>
    private Control StateCell(DuplicateFile file) => _selection.Contains(file.Path)
        ? new StatePill().Show(T("Wird entfernt", "Will be removed"), "Mat.Danger")
        : new StatePill().Show(T("Bleibt", "Stays"), "Mat.Success");

    // ---- Actions ----------------------------------------------------------------------------------------------------

    private IReadOnlyList<DuplicateFile> SelectedRows => _table.SelectedItems.OfType<DuplicateFile>().ToList();

    private void UpdateActions()
    {
        _select.IsEnabled = !_busy && _result is { Groups.Count: > 0 };
        _reveal.IsEnabled = !_busy && SelectedRows.Count == 1;
        _remove.IsEnabled = !_busy && _selection.Count > 0;
        if (_remove.Content is IconLabel label)
        {
            label.Text = _selection.Count > 0 && _result is { } result
                ? F("{0} entfernen ({1})", "Remove {0} ({1})",
                    Texts.Count(_selection.Count, T("Datei", "file"), T("Dateien", "files")), Ui.FormatSize(DuplicateService.SelectedBytes(result, [.. _selection])))
                : T("Ausgewählte entfernen", "Remove selected");
        }

        _undo.IsVisible = _lastRemoval is { } removal && removal.Run.HasBackup;
        _history.IsVisible = _lastRemoval is not null;
        _undo.IsEnabled = !_busy;
        _newSearch.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateActions();
    }

    private void Reveal()
    {
        if (SelectedRows is not [var file])
        {
            return;
        }

        try
        {
            if (!DuplicateService.ShowInFolder(file.Path))
            {
                _message.Show(F("Auf dem Demo-Computer gibt es keinen echten Ordner: „{0}“.", "There is no real folder on the demo computer: “{0}”.", file.Path), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Warning);
        }
    }

    private async Task ConfirmRemoveAsync()
    {
        if (_result is not { } result || _selection.Count == 0)
        {
            return;
        }

        BackupPlan plan;
        try
        {
            DuplicateService.CheckSelection(result, [.. _selection]);
            plan = DuplicateService.PlanRemoval(result, [.. _selection]);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
            return;
        }

        var bytes = DuplicateService.SelectedBytes(result, [.. _selection]);
        var message = F("{0} entfernt ({1}). Von jeder Gruppe bleibt mindestens eine Datei. ", "{0} removed ({1}). At least one file of every group stays. ",
                          Texts.Count(_selection.Count, T("Datei wird", "file will be"), T("Dateien werden", "files will be")), Ui.FormatSize(bytes)) +
                      Texts.DiskPlanLine(plan);
        var owner = Ui.WindowOf(this);
        if (!await ConfirmDialog.AskAsync(owner, T("Duplikate entfernen?", "Remove duplicates?"), message,
                plan.IsFinal ? T("Endgültig entfernen", "Remove permanently") : T("Entfernen", "Remove"), isDestructive: true))
        {
            return;
        }

        var allowWithoutBackup = false;
        if (plan.NeedsDecision)
        {
            if (!AccessGuard.CanRemoveWithoutBackup)
            {
                _message.Show(F("{0} Ohne Sicherung darf nichts entfernt werden (Richtlinie) – bitte weniger auswählen.",
                    "{0} Nothing may be removed without a backup (policy) – please select less.", Texts.DoesNotFit(plan)), InfoSeverity.Warning);
                return;
            }

            allowWithoutBackup = await ConfirmDialog.AskAsync(owner, T("Nicht alles passt in die Sicherung", "Not everything fits in the backup"),
                F("{0} Dieser Teil wäre endgültig weg.", "{0} This part would be gone for good.", Texts.DoesNotFit(plan)),
                T("Ohne Sicherung fortfahren", "Continue without backup"), isDestructive: true);
            if (!allowWithoutBackup)
            {
                return;
            }
        }

        await RemoveAsync(plan, allowWithoutBackup);
    }
}
