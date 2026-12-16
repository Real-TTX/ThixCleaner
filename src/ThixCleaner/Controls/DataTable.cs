using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;

namespace ThixCleaner.Controls;

/// <summary>A column of a <see cref="DataTable"/>: its header, its width and how a row shows its cell.</summary>
public sealed record TableColumn(string Header, GridLength Width, Func<object, Control> Cell, HorizontalAlignment Alignment = HorizontalAlignment.Left);

/// <summary>A heading between the rows of a table (a group of duplicates above its files); it can be selected like a row.</summary>
public sealed record TableGroup(string Key, string Title, string Detail, string Icon = "layers");

/// <summary>
/// The table of every list page (UI rule: one code base for tables): a header row, the rows as cards in the theme's list, several selectable
/// (Ctrl/Shift), Enter or a double click activates a row, an empty text, and the pagination below (<see cref="Pager"/>, only when there is
/// more than one page). The rows are any objects; <see cref="KeyOf"/> keeps the selection when the list is shown again. Several tables on one
/// page work.
/// </summary>
public sealed class DataTable : Grid
{
    private readonly IReadOnlyList<TableColumn> _columns;
    private readonly HashSet<int> _hidden = [];
    private readonly ListBox _list = new();
    private Grid _header;
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 18), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Pager _pager;
    private IReadOnlyList<object> _items = [];
    private IReadOnlyList<IReadOnlyList<object>> _pages = [];
    private bool _refilling;

    public DataTable(IReadOnlyList<TableColumn> columns, string name, int pageSize = 50)
    {
        _columns = columns;
        _pager = new Pager(pageSize);
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        _header = Header();
        Children.Add(_header);

        _list.Theme = Ui.Theme("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        _list.SelectionMode = SelectionMode.Multiple;
        _list.ItemTemplate = new FuncDataTemplate<object>((item, _) => item is null ? new Panel() : Build(item), supportsRecycling: false);
        AutomationProperties.SetName(_list, name);
        _list.SelectionChanged += (_, _) =>
        {
            if (!_refilling)
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        _list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is { DataContext: { } item })
            {
                RowActivated?.Invoke(this, item);
            }
        };
        // ListBox handles Enter itself: listen to handled events too
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is { } item)
            {
                e.Handled = true;
                RowActivated?.Invoke(this, item);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        SetRow(_list, 1);
        Children.Add(_list);

        _empty.Themed("MatText.Muted");
        _empty.IsVisible = false;
        SetRow(_empty, 1);
        Children.Add(_empty);

        _pager.PageChanged += (_, _) => ShowPage();
        _pager.Margin = new Thickness(0, 10, 0, 0);
        SetRow(_pager, 2);
        Children.Add(_pager);
    }

    /// <summary>The selection changed (not while the table refills itself).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>A row was opened (Enter or a double click).</summary>
    public event EventHandler<object>? RowActivated;

    public ListBox List => _list;

    public Pager Pager => _pager;

    /// <summary>What identifies a row over a refresh (an id); without it the objects themselves.</summary>
    public Func<object, object>? KeyOf { get; set; }

    /// <summary>The text while there are no rows ("Noch keine Reinigung").</summary>
    public string EmptyText
    {
        get => _empty.Text ?? "";
        set => _empty.Text = value;
    }

    /// <summary>All rows (every page); the selection is kept by <see cref="KeyOf"/>.</summary>
    public IReadOnlyList<object> Items
    {
        get => _items;
        set
        {
            var selected = SelectedItems.Select(KeyFor).ToHashSet();
            _items = value;
            _pages = Paginate(value, _pager.PageSize);
            _pager.Total = value.Count(item => item is not TableGroup);
            ShowPage(selected);
        }
    }

    /// <summary>The rows shown on the current page.</summary>
    public IReadOnlyList<object> PageItems => _list.ItemsSource as IReadOnlyList<object> ?? [];

    public object? SelectedItem
    {
        get => _list.SelectedItem;
        set => Select(value is null ? [] : [value]);
    }

    public IReadOnlyList<object> SelectedItems => _list.SelectedItems?.Cast<object>().ToList() ?? [];

    /// <summary>Selects rows (by key), switching to the page of the first one.</summary>
    public void Select(IReadOnlyList<object> rows)
    {
        var keys = rows.Select(KeyFor).ToHashSet();
        var index = _pages.ToList().FindIndex(page => page.Any(item => keys.Contains(KeyFor(item))));
        if (index >= 0)
        {
            _pager.Page = index;
        }

        ShowPage(keys);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Leaves a column out of the header and every row, or shows it again (a column of check boxes where nothing can be chosen takes no room, not
    /// even its gap).
    /// </summary>
    public void SetColumnHidden(int index, bool hidden)
    {
        if (!(hidden ? _hidden.Add(index) : _hidden.Remove(index)))
        {
            return;
        }

        Children.Remove(_header);
        _header = Header();
        Children.Insert(0, _header);
        _list.ItemsSource = null;
        ShowPage();
    }

    /// <summary>Whether a column is left out (<see cref="SetColumnHidden"/>).</summary>
    public bool IsColumnHidden(int index) => _hidden.Contains(index);

    private object KeyFor(object item) => KeyOf?.Invoke(item) ?? item;

    private Grid Header()
    {
        var header = Row(_columns.Select(column => (Control)new TextBlock
        {
            Text = column.Header,
            FontSize = MatTokens.Type.FsXs,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = column.Alignment,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }.Themed("MatText.Muted")).ToList());
        header.Margin = new Thickness(MatTokens.Size.Space4 + 1, 0, MatTokens.Size.Space4 + 1, 6);
        return header;
    }

    /// <summary>
    /// The pages: <paramref name="pageSize"/> rows each – headings (<see cref="TableGroup"/>) do not count, so "1–50 von 139" means rows.
    /// A heading stands above its rows on every page they are on (a group that goes on over the next page shows its heading again there);
    /// a heading without rows stays where it is.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<object>> Paginate(IReadOnlyList<object> items, int pageSize)
    {
        var pages = new List<IReadOnlyList<object>>();
        var page = new List<object>();
        var rows = 0;
        TableGroup? heading = null;
        var headingOnPage = false;
        foreach (var item in items)
        {
            if (item is TableGroup group)
            {
                if (heading is not null && !headingOnPage)
                {
                    page.Add(heading); // the heading before had no rows
                }

                heading = group;
                headingOnPage = false;
                continue;
            }

            if (rows == pageSize)
            {
                pages.Add(page);
                page = [];
                rows = 0;
                headingOnPage = false;
            }

            if (heading is not null && !headingOnPage)
            {
                page.Add(heading);
                headingOnPage = true;
            }

            page.Add(item);
            rows++;
        }

        if (heading is not null && !headingOnPage)
        {
            page.Add(heading);
        }

        if (page.Count > 0 || pages.Count == 0)
        {
            pages.Add(page);
        }

        return pages;
    }

    private void ShowPage() => ShowPage(SelectedItems.Select(KeyFor).ToHashSet());

    private void ShowPage(HashSet<object> selected)
    {
        _refilling = true;
        try
        {
            var page = _pages.Count > 0 ? _pages[Math.Min(_pager.Page, _pages.Count - 1)] : [];
            _list.ItemsSource = page;
            _list.SelectedItems?.Clear();
            foreach (var item in page.Where(item => selected.Contains(KeyFor(item))))
            {
                _list.SelectedItems?.Add(item);
            }

            _empty.IsVisible = page.Count == 0 && _empty.Text is { Length: > 0 };
        }
        finally
        {
            _refilling = false;
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private Control Build(object item)
    {
        if (item is TableGroup group)
        {
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            title.Children.Add(new MatIcon { Icon = group.Icon, Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"));
            title.Children.Add(new TextBlock { Text = group.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(new TextBlock { Text = group.Detail, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
            return title;
        }

        var cells = _columns.Select((column, index) =>
        {
            if (_hidden.Contains(index))
            {
                return new Panel();
            }

            var cell = column.Cell(item);
            cell.HorizontalAlignment = column.Alignment;
            cell.VerticalAlignment = VerticalAlignment.Center;
            return cell;
        }).ToList();
        return Row(cells);
    }

    /// <summary>A row of cells in the widths of the columns (a hidden column is left out with its cell).</summary>
    private Grid Row(IReadOnlyList<Control> cells)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        for (var index = 0; index < cells.Count; index++)
        {
            if (_hidden.Contains(index))
            {
                continue;
            }

            grid.ColumnDefinitions.Add(new ColumnDefinition(_columns[index].Width));
            SetColumn(cells[index], grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(cells[index]);
        }

        return grid;
    }

    // ---- Cells (the same look in every table) ---------------------------------------------------------------------------

    /// <summary>A text cell; <paramref name="muted"/> in the muted colour, <paramref name="mono"/> in the monospace font (ids, digests).</summary>
    public static TextBlock Text(string text, bool muted = false, bool mono = false, bool strong = false)
    {
        var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal };
        if (muted)
        {
            block.Themed("MatText.Muted");
        }

        if (mono)
        {
            block.FontFamily = MatTheme.MonoFont();
            block.FontSize = MatTokens.Type.FsSm;
        }

        ToolTip.SetTip(block, text.Length > 30 ? text : null);
        return block;
    }

    /// <summary>
    /// A name with a line under it (the path of a file, the publisher of a program), an icon before the name when given – the one two-line cell of
    /// every table. Both lines stay on one line and end in "…" when the column is too narrow: the name lies in a DockPanel, which gives it the
    /// width of the cell (a horizontal StackPanel would measure it without a limit and let it run into the next column). <paramref name="strong"/>:
    /// the name semi-bold.
    /// </summary>
    public static StackPanel TwoLines(string first, string second, string? icon = null, bool strong = true)
    {
        // left-aligned: a badge added with AddBadge sits right after the name, not at the far end of the cell
        var top = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        if (icon is not null)
        {
            var mark = new MatIcon { Icon = icon, Size = 15, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, "Mat.AccentText");
            DockPanel.SetDock(mark, Dock.Left);
            top.Children.Add(mark);
        }

        top.Children.Add(new TextBlock
        {
            Text = first,
            FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var panel = new StackPanel { Spacing = 2, Children = { top } };
        if (second.Length > 0)
        {
            var line = new TextBlock { Text = second, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
            line.TextWrapping = TextWrapping.NoWrap; // after the theme: MatText.Muted wraps
            panel.Children.Add(line);
        }

        return panel;
    }

    /// <summary>The name (first line) of a <see cref="TwoLines"/> cell.</summary>
    public static TextBlock TitleOf(StackPanel cell) => ((DockPanel)cell.Children[0]).Children.OfType<TextBlock>().Last();

    /// <summary>A badge right after the name of a <see cref="TwoLines"/> cell ("Eingebaut"); a long name still ends in "…" before it.</summary>
    public static void AddBadge(StackPanel cell, Control badge)
    {
        var top = (DockPanel)cell.Children[0];
        badge.Margin = new Thickness(8, 0, 0, 0);
        badge.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(badge, Dock.Right);
        top.Children.Insert(top.Children.Count - 1, badge); // before the name: the name fills what is left
    }

    /// <summary>A small badge ("Rückgängig möglich", "Endgültig").</summary>
    public static Border Badge(string text, bool soft = true) => new Border { Child = new TextBlock { Text = text }, HorizontalAlignment = HorizontalAlignment.Left }.Themed(soft ? "MatBadge.Soft" : "MatBadge");
}

/// <summary>
/// The pagination below a table (UI rule: below it, only when there is more than one page): "Zurück", "51–100 von 230", "Weiter".
/// </summary>
public sealed class Pager : StackPanel
{
    private readonly Button _back = new() { Content = new IconLabel { Icon = "chevron-left", Text = T("Zurück", "Back") } };
    private readonly Button _next = new() { Content = new IconLabel { Icon = "chevron-right", Text = T("Weiter", "Next") } };
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private int _page;
    private int _total;

    public Pager(int pageSize)
    {
        PageSize = Math.Max(1, pageSize);
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        HorizontalAlignment = HorizontalAlignment.Left;
        _text.Themed("MatText.Muted");
        AutomationProperties.SetName(_back, T("Vorherige Seite", "Previous page"));
        AutomationProperties.SetName(_next, T("Nächste Seite", "Next page"));
        _back.Click += (_, _) => Page--;
        _next.Click += (_, _) => Page++;
        Children.Add(_back);
        Children.Add(_text);
        Children.Add(_next);
        Update();
    }

    public event EventHandler? PageChanged;

    public int PageSize { get; }

    public int Pages => Math.Max(1, (_total + PageSize - 1) / PageSize);

    public string Text => _text.Text ?? "";

    public int Total
    {
        get => _total;
        set
        {
            _total = Math.Max(0, value);
            _page = Math.Min(_page, Pages - 1);
            Update();
        }
    }

    /// <summary>The page shown (from 0).</summary>
    public int Page
    {
        get => _page;
        set
        {
            var page = Math.Clamp(value, 0, Pages - 1);
            if (page == _page)
            {
                return;
            }

            _page = page;
            Update();
            PageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Update()
    {
        IsVisible = _total > PageSize;
        var first = _page * PageSize + 1;
        var last = Math.Min(_total, first + PageSize - 1);
        _text.Text = F("{0}–{1} von {2}", "{0}–{1} of {2}", first, last, Ui.FormatCount(_total));
        _back.IsEnabled = _page > 0;
        _next.IsEnabled = _page < Pages - 1;
    }
}
