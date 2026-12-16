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
using ThixCleaner.Dialogs;

namespace ThixCleaner.Pages;

/// <summary>
/// "Speicher" (docs/DESIGN.md › UI 7): the disk analyzer. It starts with a card per drive (used and free in words and as a bar) and a card for a
/// folder (typed or chosen); "Analysieren" scans with progress (cancellable) and shows the result in tabs: Kategorien (a bar per category in its
/// colour, a click opens its files) | Größte Ordner | Größte Dateien (toolbar above: search, filter, sort; table with pagination). Below: "Im
/// Ordner zeigen", "Rückgängig machen" (after a removal), "Erneut analysieren", "Zurück", and with a gap "Entfernen" – after a confirmation that
/// tells what goes into the backup. Everything goes through DiskAnalyzerService (SafetyGuard, RunSession, the backup).
/// </summary>
public sealed class DiskPage : UserControl, IPage
{
    public static string Heading => T("Speicher", "Disk");

    public static string Intro => T("Was den Platz belegt: die größten Ordner und Dateien eines Laufwerks oder Ordners, nach Art (Bilder, Videos, Dokumente …).",
        "What takes up the space: the largest folders and files of a drive or folder, by kind (pictures, videos, documents…).");

    /// <summary>What the start shows when the machine names no drive (the folder card stays).</summary>
    public static string EmptyText => T("Keine Laufwerke gefunden – wähle einen Ordner.", "No drives found – choose a folder.");

    public static string CategoriesTab => T("Kategorien", "Categories");

    public static string FoldersTab => T("Größte Ordner", "Largest folders");

    public static string FilesTab => T("Größte Dateien", "Largest files");

    private static string[] FolderSorts => [T("Größte zuerst", "Largest first"), T("Meiste Dateien", "Most files"), T("Name", "Name")];

    private static string[] FileSorts => [T("Größte zuerst", "Largest first"), T("Name", "Name"), T("Neueste zuerst", "Newest first"), T("Älteste zuerst", "Oldest first")];

    private readonly TextBlock _title = new() { Text = Heading };
    private readonly TextBlock _subtitle = new() { Text = Intro };
    private readonly InfoBar _message = new();
    private readonly ContentControl _body = new();
    private readonly Grid _form;

    // the start: drives and a folder
    private readonly TilePanel _cards = new() { MinTileWidth = 300, Spacing = 16, Margin = new Thickness(0, 0, 2, 2) };
    private readonly TextBlock _noDrives = new() { Text = EmptyText, Margin = new Thickness(0, 0, 0, 12), IsVisible = false };
    private readonly TextBox _folderBox = FormFields.TextBox(Core.Machines.Machine.IsWindows ? @"C:\Users\…\Videos" : "/Users/…/Movies");
    private readonly Button _chooseFolder = new() { Content = new IconLabel { Icon = "folder-open", Text = T("Ordner wählen …", "Choose folder…"), IsTextVisible = false }, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Button _analyzeFolder = PageLayout.Button("bar-chart", T("Analysieren", "Analyze"));
    private readonly Border _folderCard;
    private readonly ScrollViewer _start;

    // the scan in progress
    private readonly TextBlock _scanTitle = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _scanCounts = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _scanFolder = new() { HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 620 };
    private readonly Button _cancelScan = new() { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, HorizontalAlignment = HorizontalAlignment.Center };

    // the result
    private readonly TabControl _tabs = new();
    private readonly CategoryBars _categories = new();
    private readonly ListToolbar _folderToolbar = new(T("Ordner suchen", "Search folders"), [T("Alle Ordner", "All folders"), T("Nur entfernbare", "Removable only")], FolderSorts);
    private readonly ListToolbar _fileToolbar;
    private readonly TextBlock _folderCount = new();
    private readonly TextBlock _fileCount = new();
    private readonly DataTable _folderTable;
    private readonly DataTable _fileTable;
    private readonly Button _reveal = PageLayout.Button("external", T("Im Ordner zeigen", "Show in folder"));
    private readonly Button _undo = ReviewSteps.UndoButton();
    private readonly Button _history = ReviewSteps.HistoryButton();
    private readonly Button _rescan = PageLayout.Button("refresh", T("Erneut analysieren", "Analyze again"));
    private readonly Button _back = new() { Content = new IconLabel { Icon = "back", Text = T("Andere Auswahl", "Other choice") }, IsCancel = true };
    private readonly Button _remove = PageLayout.Delete(T("Entfernen", "Remove"));
    private readonly ActionBar _actions;

    private DiskScanResult? _scan;
    private DiskScanResult? _beforeRemoval;
    private FileRemovalResult? _lastRemoval;
    private CancellationTokenSource? _scanCancel;
    private bool _busy;

    public DiskPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = Confirmation.DialogFor(this);
        _fileToolbar = new ListToolbar(T("Dateien suchen", "Search files"), [T("Alle Arten", "All kinds"), .. Enum.GetValues<FileCategory>().Select(Texts.Of)], FileSorts);
        _folderTable = new DataTable(FolderColumns(), T("Größte Ordner", "Largest folders")) { KeyOf = item => item is DiskEntry entry ? entry.Path : item, EmptyText = T("Keine Ordner gefunden.", "No folders found.") };
        _fileTable = new DataTable(FileColumns(), T("Größte Dateien", "Largest files")) { KeyOf = item => item is DiskEntry entry ? entry.Path : item, EmptyText = T("Keine Dateien gefunden.", "No files found.") };
        _actions = new ActionBar { Children = { _reveal, _history, _undo, _rescan, _back, _remove } };
        // the path and, beside it, the button that chooses it ("Ordner wählen …": the system's folder picker)
        ToolTip.SetTip(_chooseFolder, T("Ordner wählen …", "Choose folder…"));
        AutomationProperties.SetName(_chooseFolder, T("Ordner wählen …", "Choose folder…"));
        var pathRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { _folderBox } };
        Grid.SetColumn(_chooseFolder, 1);
        pathRow.Children.Add(_chooseFolder);
        _folderCard = DiskCards.Folder(FormFields.Field(T("Pfad", "Path"), pathRow, "folder"), _analyzeFolder);
        _noDrives.Themed("MatText.Muted");
        _start = new ScrollViewer
        {
            Content = new StackPanel { Children = { _noDrives, _cards } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _undo.IsVisible = false;
        _history.IsVisible = false;

        _form = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), Margin = PageLayout.PageMargin };
        _title.Themed("MatText.PageTitle");
        _title.Margin = new Thickness(0, 0, 0, 4);
        _form.Children.Add(_title);
        _subtitle.Themed("MatText.Muted");
        _subtitle.TextWrapping = TextWrapping.Wrap;
        _subtitle.MaxWidth = 860;
        _subtitle.HorizontalAlignment = HorizontalAlignment.Left;
        _subtitle.Margin = new Thickness(0, 0, 0, 16);
        Grid.SetRow(_subtitle, 1);
        _form.Children.Add(_subtitle);
        Grid.SetRow(_message, 2);
        _form.Children.Add(_message);
        Grid.SetRow(_body, 3);
        _form.Children.Add(_body);
        _actions.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_actions, 4);
        _form.Children.Add(_actions);
        Content = _form;

        _tabs.Items.Add(PageLayout.Tab(CategoriesTab, CategoriesView()));
        _tabs.Items.Add(PageLayout.Tab(FoldersTab, ListView(_folderToolbar, _folderCount, _folderTable), scroll: false));
        _tabs.Items.Add(PageLayout.Tab(FilesTab, ListView(_fileToolbar, _fileCount, _fileTable), scroll: false));
        _tabs.SelectionChanged += (_, _) => UpdateActions();

        _folderToolbar.Changed += (_, _) => FillFolders();
        _fileToolbar.Changed += (_, _) => FillFiles();
        _folderTable.SelectionChanged += (_, _) => UpdateActions();
        _fileTable.SelectionChanged += (_, _) => UpdateActions();
        _folderTable.RowActivated += (_, _) => Reveal();
        _fileTable.RowActivated += (_, _) => Reveal();
        _categories.CategoryChosen += (_, category) => ShowCategory(category);

        AutomationProperties.SetName(_folderBox, T("Ordner", "Folder"));
        _folderBox.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                AnalyzeFolder();
            }
        };
        _chooseFolder.Click += async (_, _) => await ChooseFolderAsync();
        _analyzeFolder.Click += (_, _) => AnalyzeFolder();
        _cancelScan.Click += (_, _) => _scanCancel?.Cancel();
        _reveal.Click += (_, _) => Reveal();
        _undo.Click += async (_, _) => await UndoAsync();
        _history.Click += (_, _) => ReviewSteps.ShowInHistory(this, _lastRemoval?.Run);
        _rescan.Click += (_, _) =>
        {
            if (_scan is { } scan)
            {
                StartScan(scan.Root);
            }
        };
        _back.Click += (_, _) => ShowDrives();
        _remove.Click += async (_, _) => await ConfirmRemoveAsync();
        ShowDrives();
    }

    /// <summary>The scan shown (null: the drives).</summary>
    public DiskScanResult? Scan => _scan;

    /// <summary>A scan runs.</summary>
    public bool IsScanning => _scanCancel is not null;

    public InfoBar Message => _message;

    /// <summary>Asks before the rest of a revert goes back with administrator rights (the dialog; a test answers itself and reads the question).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    public CategoryBars Categories => _categories;

    public DataTable FolderTable => _folderTable;

    public DataTable FileTable => _fileTable;

    public ListToolbar FileToolbar => _fileToolbar;

    public ListToolbar FolderToolbar => _folderToolbar;

    public Button RemoveButton => _remove;

    public Button RevealButton => _reveal;

    public Button UndoButton => _undo;

    public TextBox FolderBox => _folderBox;

    /// <summary>The pictures of the page: the drives, a scan in progress, a scan of the system drive (categories) and its biggest files.</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-disk", window =>
        {
            window.Show(Section.Disk);
            window.DiskPage.ShowDrives();
        }),
        new("main-disk-scanning", window =>
        {
            // the view of a running scan with a fixed state (no scan runs: the picture must not depend on timing)
            var page = window.DiskPage;
            var drive = DiskAnalyzerService.Drives()[0];
            page.ShowScanning(DiskAnalyzerService.LabelOf(drive));
            page.ShowProgress(new DiskScanProgress(Core.Machines.MachinePath.Combine(drive.Root, Core.Machines.Machine.IsWindows ? @"Users\Anna\Music\iTunes" : "Users/anna/Music"),
                4_812, 1_204, 96L * 1024 * 1024 * 1024));
        })
        {
            Leave = window => window.DiskPage.ShowDrives(),
        },
        new("main-disk-result", window =>
        {
            window.Show(Section.Disk);
            window.DiskPage.ShowResult(DiskAnalyzerService.Scan(DiskAnalyzerService.Drives()[0].Root));
        }),
        new("main-disk-files", window =>
        {
            var page = window.DiskPage;
            page.ShowTab(FilesTab);
            page.FileTable.Select([.. page.FileTable.PageItems.OfType<DiskEntry>().Where(entry => entry.Protection is null).Skip(1).Take(1)]);
        })
        {
            Leave = window => window.DiskPage.ShowDrives(),
        },
    ];

    public void Refresh()
    {
        if (_scan is null && !IsScanning)
        {
            ShowDrives();
        }
    }

    public void Leave() => _scanCancel?.Cancel();

    /// <summary>The start: a card per drive and one for a folder.</summary>
    public void ShowDrives()
    {
        _scan = null;
        _beforeRemoval = null;
        _lastRemoval = null;
        _title.Text = Heading;
        _subtitle.Text = Intro;
        _message.Hide();
        _cards.Children.Clear();
        var drives = DiskAnalyzerService.Drives();
        foreach (var drive in drives)
        {
            _cards.Children.Add(DiskCards.Drive(drive, () => StartScan(drive.Root)));
        }

        _cards.Children.Add(_folderCard);
        _noDrives.IsVisible = drives.Count == 0;
        _body.Content = _start;
        _actions.IsVisible = false;
    }

    /// <summary>Shows a scan: the categories first.</summary>
    public void ShowResult(DiskScanResult scan, bool keepMessage = false)
    {
        _scan = scan;
        _title.Text = Heading;
        _subtitle.Text = SubtitleOf(scan);
        if (!keepMessage)
        {
            ShowScanNotes(scan);
        }

        // biggest first, "Sonstige" always last
        _categories.Show([.. scan.Categories
            .OrderBy(usage => usage.Category == FileCategory.Other)
            .ThenByDescending(usage => usage.Bytes)
            .Select(usage => new CategoryBar(usage.Category, usage.Bytes, usage.Files, scan.TotalBytes))]);
        FillFolders();
        FillFiles();
        if (_body.Content != _tabs)
        {
            _body.Content = _tabs;
            _tabs.SelectedIndex = 0;
        }

        _actions.IsVisible = true;
        UpdateActions();
    }

    /// <summary>Opens a tab of the result (<see cref="CategoriesTab"/>, <see cref="FoldersTab"/>, <see cref="FilesTab"/>).</summary>
    public void ShowTab(string header)
    {
        var tab = _tabs.Items.OfType<TabItem>().FirstOrDefault(item => Equals(item.Header, header));
        if (tab is not null)
        {
            _tabs.SelectedItem = tab;
        }
    }

    /// <summary>The biggest files of a category.</summary>
    public void ShowCategory(FileCategory category)
    {
        _fileToolbar.FilterIndex = (int)category + 1;
        ShowTab(FilesTab);
    }

    /// <summary>Scans a drive or folder in the background (progress, "Abbrechen"); an error shows at the folder or above.</summary>
    public async void StartScan(string root)
    {
        if (DiskAnalyzerService.CheckFolder(root) is { } refusal)
        {
            PageLayout.ShowError(_form, null, _message, new BusinessException(refusal, "folder"));
            return;
        }

        _scanCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _scanCancel = cancel;
        ShowScanning(DiskAnalyzerService.LabelOf(root));
        var progress = new Progress<DiskScanProgress>(report =>
        {
            if (ReferenceEquals(cancel, _scanCancel))
            {
                ShowProgress(report);
            }
        });
        try
        {
            var scan = await Task.Run(() => DiskAnalyzerService.Scan(root, progress, cancel.Token), cancel.Token);
            if (ReferenceEquals(cancel, _scanCancel))
            {
                _scanCancel = null;
                _beforeRemoval = null;
                _lastRemoval = null;
                ShowResult(scan);
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(cancel, _scanCancel))
            {
                _scanCancel = null;
                ShowDrives();
                _message.Show(T("Die Analyse wurde abgebrochen.", "The analysis was cancelled."), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            if (ReferenceEquals(cancel, _scanCancel))
            {
                _scanCancel = null;
                ShowDrives();
                PageLayout.ShowError(_form, null, _message, exception);
            }
        }
        finally
        {
            cancel.Dispose();
        }
    }

    /// <summary>
    /// Removes the chosen entries (after the confirmation, or directly from a test): one run, the scan counted down, the result line and "Rückgängig
    /// machen".
    /// </summary>
    internal async Task RemoveAsync(IReadOnlyList<string> paths, BackupPlan? plan = null, bool allowWithoutBackup = false)
    {
        if (_scan is not { } scan)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var request = new DiskRemovalRequest(scan, paths) { Plan = plan, AllowWithoutBackup = allowWithoutBackup };
            var result = await Task.Run(() => DiskAnalyzerService.Remove(request));
            _beforeRemoval = scan;
            _lastRemoval = result;
            ShowResult(DiskAnalyzerService.AfterRemoval(scan, result.Items), keepMessage: true);
            var skipped = result.Items.FirstOrDefault(item => item.Outcome is RunItemOutcome.Skipped or RunItemOutcome.Failed);
            _message.Show(Texts.DiskRemovalLine(result) + (skipped is null ? "" : $" – {skipped.Message}"),
                result.Removed == 0 ? InfoSeverity.Warning : skipped is null ? InfoSeverity.Success : InfoSeverity.Info);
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
    /// "Rückgängig machen": the last removal goes back – as the user, and what needs administrator rights (an item of root on macOS) after the question of
    /// Verlauf through the elevated helper (<see cref="RunRevert.RestOfAsync"/>); the scan before it is shown again (without what could not come back).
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
            ShowResult(DiskAnalyzerService.AfterRevert(before, revert), keepMessage: true);
            _message.Show(revert.Failed == 0
                ? F("Wiederhergestellt: {0}.", "Restored: {0}.", Texts.Count(revert.Restored, T("Element", "item"), T("Elemente", "items")))
                : F("{0} wiederhergestellt, {1} nicht – siehe Verlauf.", "{0} restored, {1} not – see History.",
                    Texts.Count(revert.Restored, T("Element", "item"), T("Elemente", "items")), Texts.Count(revert.Failed, T("Element", "item"), T("Elemente", "items"))),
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

    // ---- Views ------------------------------------------------------------------------------------------------------

    private Control CategoriesView()
    {
        var hint = new TextBlock { Text = T("Klicke auf eine Art, um ihre größten Dateien zu sehen.", "Click a kind to see its largest files."), Margin = new Thickness(12, 0, 0, 10) }.Themed("MatText.Muted");
        // as wide as the page allows, at most 980 px, at the left
        var column = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Children = { hint, _categories } };
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(1000, GridUnitType.Star) { MaxWidth = 980 }, new ColumnDefinition(1, GridUnitType.Star) } };
        grid.Children.Add(column);
        return grid;
    }

    private static Grid ListView(ListToolbar toolbar, TextBlock count, DataTable table)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(0, 14, 0, 0) };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(toolbar);
        count.Themed("MatText.Muted");
        count.Margin = new Thickness(12, 9, 0, 0);
        count.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        grid.Children.Add(head);
        Grid.SetRow(table, 1);
        grid.Children.Add(table);
        return grid;
    }

    internal void ShowScanning(string label)
    {
        _message.Hide();
        _subtitle.Text = F("Analysiere {0} …", "Analyzing {0}…", label);
        _scanTitle.Text = F("{0} wird analysiert", "Analyzing {0}", label);
        _scanCounts.Text = T("Ordner werden gelesen …", "Reading folders…");
        _scanCounts.Themed("MatText.Muted");
        _scanFolder.Text = "";
        _scanFolder.Themed("MatText.Faint");
        var bar = new ProgressBar { IsIndeterminate = true, Width = 420, HorizontalAlignment = HorizontalAlignment.Center }.Themed("MatProgress");
        _body.Content = new StackPanel
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 60),
            Children =
            {
                new MatIcon { Icon = "hard-drive", Size = 40, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint"),
                _scanTitle, bar, _scanCounts, _scanFolder, _cancelScan,
            },
        };
        _actions.IsVisible = false;
    }

    internal void ShowProgress(DiskScanProgress report)
    {
        _scanCounts.Text = $"{Texts.Count(report.Files, T("Datei", "file"), T("Dateien", "files"))} · {Texts.Count(report.Folders, T("Ordner", "folder"), T("Ordner", "folders"))} · {Ui.FormatSize(report.Bytes)}";
        _scanFolder.Text = report.Folder;
    }

    private void ShowScanNotes(DiskScanResult scan)
    {
        var notes = new List<string>();
        if (scan.UnreadableCount > 0)
        {
            var example = scan.UnreadableFolders.Count > 0 ? F(" (z. B. „{0}“)", " (e.g. “{0}”)", MachinePath.GetFileName(scan.UnreadableFolders[0])) : "";
            notes.Add(F("{0} nicht lesbar{1} – ihr Inhalt fehlt in den Zahlen.", "{0} unreadable{1} – their content is missing from the numbers.",
                Texts.Count(scan.UnreadableCount, T("Ordner war", "folder was"), T("Ordner waren", "folders were")), example));
        }

        if (scan.LinkCount > 0)
        {
            notes.Add(F("{0} nicht verfolgt.", "{0} not followed.", Texts.Count(scan.LinkCount, T("Verknüpfung wurde", "link was"), T("Verknüpfungen wurden", "links were"))));
        }

        if (scan.OtherVolumes.Count > 0)
        {
            notes.Add(F("Andere Laufwerke ({0}) zählen nicht mit.", "Other drives ({0}) are not counted.", string.Join(", ", scan.OtherVolumes.Select(MachinePath.GetFileName))));
        }

        if (notes.Count == 0)
        {
            _message.Hide();
            return;
        }

        _message.Show(string.Join(" ", notes), InfoSeverity.Info);
    }

    private static string SubtitleOf(DiskScanResult scan) =>
        F("{0} · {1} in {2} und {3} · analysiert {4}", "{0} · {1} in {2} and {3} · analyzed {4}",
            scan.IsDrive ? scan.Label : scan.Root, Ui.FormatSize(scan.TotalBytes), Texts.Count(scan.FileCount, T("Datei", "file"), T("Dateien", "files")),
            Texts.Count(scan.FolderCount, T("Ordner", "folder"), T("Ordnern", "folders")), Ui.FormatDateTimeInline(scan.ScannedAt));

    // ---- Lists ------------------------------------------------------------------------------------------------------

    private void FillFolders()
    {
        if (_scan is not { } scan)
        {
            return;
        }

        var rows = scan.Folders
            .Where(entry => _folderToolbar.FilterIndex == 0 || entry.Protection is null)
            .Where(entry => _folderToolbar.Matches(entry.Name, entry.Path))
            .ToList();
        IEnumerable<DiskEntry> sorted = _folderToolbar.SortIndex switch
        {
            1 => rows.OrderByDescending(entry => entry.Files).ThenByDescending(entry => entry.Bytes),
            2 => rows.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderByDescending(entry => entry.Bytes),
        };
        _folderTable.Items = [.. sorted];
        _folderCount.Text = Texts.Count(rows.Count, T("Ordner", "folder"), T("Ordner", "folders"));
    }

    private void FillFiles()
    {
        if (_scan is not { } scan)
        {
            return;
        }

        var filter = _fileToolbar.FilterIndex;
        var rows = scan.Files
            .Where(entry => filter == 0 || (int)entry.Category == filter - 1)
            .Where(entry => _fileToolbar.Matches(entry.Name, entry.Folder))
            .ToList();
        IEnumerable<DiskEntry> sorted = _fileToolbar.SortIndex switch
        {
            1 => rows.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => rows.OrderByDescending(entry => entry.LastWriteTime),
            3 => rows.OrderBy(entry => entry.LastWriteTime),
            _ => rows.OrderByDescending(entry => entry.Bytes),
        };
        _fileTable.Items = [.. sorted];
        _fileCount.Text = Texts.Count(rows.Count, T("Datei", "file"), T("Dateien", "files"));
    }

    private IReadOnlyList<TableColumn> FolderColumns() =>
    [
        new(T("Ordner", "Folder"), new GridLength(1, GridUnitType.Star), item => DataTable.TwoLines(((DiskEntry)item).Name, ((DiskEntry)item).Folder, "folder")),
        new(T("Größe", "Size"), new GridLength(110), item => DataTable.Text(Ui.FormatSize(((DiskEntry)item).Bytes), strong: true), HorizontalAlignment.Right),
        new(T("Anteil", "Share"), new GridLength(80), item => DataTable.Text(Texts.Share(((DiskEntry)item).Bytes, _scan?.TotalBytes ?? 0), muted: true), HorizontalAlignment.Right),
        new(T("Dateien", "Files"), new GridLength(90), item => DataTable.Text(Ui.FormatCount(((DiskEntry)item).Files), muted: true), HorizontalAlignment.Right),
        new("", new GridLength(110), item => ProtectionCell((DiskEntry)item)),
    ];

    private static IReadOnlyList<TableColumn> FileColumns() =>
    [
        new(T("Datei", "File"), new GridLength(1, GridUnitType.Star), item => DataTable.TwoLines(((DiskEntry)item).Name, ((DiskEntry)item).Folder, Texts.IconOf(((DiskEntry)item).Category))),
        new(T("Art", "Kind"), new GridLength(150), item => DataTable.Text(Texts.Of(((DiskEntry)item).Category), muted: true)),
        new(T("Größe", "Size"), new GridLength(110), item => DataTable.Text(Ui.FormatSize(((DiskEntry)item).Bytes), strong: true), HorizontalAlignment.Right),
        new(T("Geändert", "Modified"), new GridLength(110), item => DataTable.Text(Ui.FormatDate(((DiskEntry)item).LastWriteTime), muted: true), HorizontalAlignment.Right),
        new("", new GridLength(110), item => ProtectionCell((DiskEntry)item)),
    ];

    /// <summary>"Geschützt" with the reason as its tooltip (an entry that is never removed); nothing for the others.</summary>
    private static Control ProtectionCell(DiskEntry entry)
    {
        if (entry.Protection is not { } reason)
        {
            return new Panel();
        }

        var badge = DataTable.Badge(T("Geschützt", "Protected"));
        ToolTip.SetTip(badge, reason);
        AutomationProperties.SetName(badge, F("Geschützt: {0}", "Protected: {0}", reason));
        return badge;
    }

    // ---- Actions ----------------------------------------------------------------------------------------------------

    private DataTable? CurrentTable => _tabs.SelectedIndex switch
    {
        1 => _folderTable,
        2 => _fileTable,
        _ => null,
    };

    private IReadOnlyList<DiskEntry> Selected => CurrentTable?.SelectedItems.OfType<DiskEntry>().ToList() ?? [];

    private void UpdateActions()
    {
        var selected = Selected;
        var removable = selected.Where(entry => entry.Protection is null).ToList();
        // the categories are no list: nothing to show or remove there
        _reveal.IsVisible = CurrentTable is not null;
        _remove.IsVisible = CurrentTable is not null;
        _reveal.IsEnabled = !_busy && selected.Count == 1;
        _remove.IsEnabled = !_busy && removable.Count > 0;
        ToolTip.SetTip(_remove, selected.Count > 0 && removable.Count == 0 ? selected[0].Protection : null);
        _undo.IsVisible = _lastRemoval is { } removal && removal.Run.HasBackup;
        _history.IsVisible = _lastRemoval is not null;
        _undo.IsEnabled = !_busy;
        _rescan.IsEnabled = !_busy;
        _back.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateActions();
    }

    private void AnalyzeFolder()
    {
        var folder = (_folderBox.Text ?? "").Trim();
        StartScan(folder.Length == 0 ? " " : folder);
    }

    private async Task ChooseFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner zum Analysieren wählen", "Choose a folder to analyze"), AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            _folderBox.Text = path;
            StartScan(path);
        }
    }

    private void Reveal()
    {
        if (Selected is not [var entry])
        {
            return;
        }

        try
        {
            if (!DiskAnalyzerService.ShowInFolder(entry.Path))
            {
                _message.Show(F("Auf dem Demo-Computer gibt es keinen echten Ordner: „{0}“.", "There is no real folder on the demo computer: “{0}”.", entry.Path), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Warning);
        }
    }

    private async Task ConfirmRemoveAsync()
    {
        if (_scan is not { } scan)
        {
            return;
        }

        var selected = Selected;
        var removable = selected.Where(entry => entry.Protection is null).ToList();
        if (removable.Count == 0)
        {
            return;
        }

        var paths = removable.Select(entry => entry.Path).ToList();
        BackupPlan plan;
        try
        {
            plan = DiskAnalyzerService.PlanRemoval(scan, paths);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
            return;
        }

        var what = removable.Count == 1
            ? F("„{0}“ ({1}) wird entfernt.", "“{0}” ({1}) will be removed.", removable[0].Name, Ui.FormatSize(removable[0].Bytes))
            : F("{0} ({1}) werden entfernt.", "{0} ({1}) will be removed.", Texts.Count(removable.Count, T("Element", "item"), T("Elemente", "items")), Ui.FormatSize(removable.Sum(entry => entry.Bytes)));
        var kept = selected.Count - removable.Count;
        var message = $"{what} {Texts.DiskPlanLine(plan)}" + (kept > 0 ? $" {Texts.Count(kept, T("geschütztes Element bleibt", "protected item stays"), T("geschützte Elemente bleiben", "protected items stay"))}." : "");
        var owner = Ui.WindowOf(this);
        if (!await ConfirmDialog.AskAsync(owner, T("Entfernen?", "Remove?"), message,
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

        await RemoveAsync(paths, plan, allowWithoutBackup);
    }
}
