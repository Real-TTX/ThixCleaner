using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Controls;

/// <summary>
/// The cleaners of a system as a tree (shared control of "Reinigung" and the profiles): category › group › cleaner, each with a check box, the
/// risk badge ("Vorsicht"), the revert badge ("Rückgängig möglich" / "Teilweise" / "Endgültig") and the hint for administrator rights. A group's
/// box shows whether all, some or none of its cleaners are chosen; a click chooses all of them, or none when all were chosen. A group with one
/// cleaner is one row. <see cref="ShowFindings"/> writes what an analysis found at the right of every row. Nothing is static: several trees on one
/// page work.
/// </summary>
public sealed class CleanerTree : UserControl
{
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private readonly List<GroupRow> _groups = [];
    private readonly Dictionary<string, CleanerRow> _rows = new(StringComparer.Ordinal);
    private bool _syncing;

    /// <param name="platform">The system whose cleaners the tree shows.</param>
    /// <param name="scroll">Whether the tree scrolls by itself; false inside a page that already scrolls (the profile's tab "Bereiche").</param>
    public CleanerTree(OsPlatform platform, bool scroll = true)
    {
        Platform = platform;
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 14, 12) };
        // the legend of the quiet mark: most of it can be brought back, the exceptions say so in words
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4, 0, 0, 4) };
        legend.Children.Add(CleanerRow.Quiet(null, "restore", Texts.Of(Revertibility.Full)));
        legend.Children.Add(new TextBlock { Text = "lässt sich rückgängig machen – was nicht, steht dabei.", FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }
            .Use(TextBlock.ForegroundProperty, "Mat.TextMuted"));
        stack.Children.Add(legend);
        foreach (var category in CleanerCatalog.Tree(platform))
        {
            stack.Children.Add(new TextBlock
            {
                Text = Texts.Of(category.Category).ToUpperInvariant(),
                FontSize = MatTokens.Type.FsXs,
                FontWeight = FontWeight.SemiBold,
                LetterSpacing = 0.6,
                Margin = new Thickness(4, stack.Children.Count == 0 ? 0 : 14, 0, 2),
            }.Themed("MatText.Muted"));
            var rows = new StackPanel();
            foreach (var group in category.Groups)
            {
                if (rows.Children.Count > 0)
                {
                    rows.Children.Add(new Border { Height = 1, Margin = new Thickness(12, 0) }.Use(Border.BackgroundProperty, "Mat.Border"));
                }

                var row = new GroupRow(this, group);
                _groups.Add(row);
                rows.Children.Add(row);
            }

            stack.Children.Add(new Border { Padding = new Thickness(0, 4), Child = rows }.Themed("MatCard"));
        }

        Content = scroll ? new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } : stack;
        AutomationProperties.SetName(this, "Bereiche der Reinigung");
    }

    /// <summary>The chosen cleaners changed (by a click; not when <see cref="SelectedIds"/> is set).</summary>
    public event EventHandler? SelectionChanged;

    public OsPlatform Platform { get; }

    /// <summary>The ids of every cleaner in the tree.</summary>
    public IReadOnlyCollection<string> AllIds => _rows.Keys;

    /// <summary>The chosen cleaners (ids of the other system are ignored).</summary>
    public IReadOnlyCollection<string> SelectedIds
    {
        get => [.. _rows.Keys.Where(_selected.Contains)];
        set
        {
            _selected.Clear();
            _selected.UnionWith(value.Where(_rows.ContainsKey));
            Sync();
        }
    }

    /// <summary>Whether a cleaner is chosen (tests).</summary>
    public bool IsSelected(string id) => _selected.Contains(id);

    /// <summary>The check box of a cleaner (tests, keyboard).</summary>
    public CheckBox? CheckBoxOf(string id) => _rows.GetValueOrDefault(id)?.Box;

    /// <summary>The check box of a group (tests).</summary>
    public CheckBox? GroupBoxOf(string group) => _groups.FirstOrDefault(row => row.Group.Name == group)?.Box;

    /// <summary>Opens or closes a group (null: every group).</summary>
    public void Expand(string? group, bool expanded = true)
    {
        foreach (var row in _groups.Where(row => group is null || row.Group.Name == group))
        {
            row.IsExpanded = expanded;
        }
    }

    /// <summary>What an analysis found, at the right of every cleaner and group (null clears it).</summary>
    public void ShowFindings(ScanResult? scan)
    {
        foreach (var (id, row) in _rows)
        {
            row.Show(scan?.Find(id));
        }

        foreach (var group in _groups)
        {
            group.ShowTotal(scan);
        }
    }

    /// <summary>A click on a cleaner.</summary>
    private void Toggle(string id, bool chosen)
    {
        if (_syncing)
        {
            return;
        }

        if (chosen)
        {
            _selected.Add(id);
        }
        else
        {
            _selected.Remove(id);
        }

        Sync();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A click on a group: all of it, or none when all were chosen.</summary>
    private void ToggleGroup(CleanerGroup group)
    {
        if (_syncing)
        {
            return;
        }

        var ids = group.Cleaners.Select(cleaner => cleaner.Id).ToList();
        if (ids.All(_selected.Contains))
        {
            _selected.ExceptWith(ids);
        }
        else
        {
            _selected.UnionWith(ids);
        }

        Sync();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The boxes as the selection is.</summary>
    private void Sync()
    {
        _syncing = true;
        try
        {
            foreach (var (id, row) in _rows)
            {
                row.Box.IsChecked = _selected.Contains(id);
            }

            foreach (var group in _groups)
            {
                group.SyncBox();
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    // ---- The rows -----------------------------------------------------------------------------------------------

    /// <summary>A group: its box, its name, the chevron that opens it, its cleaners (one cleaner: the group is its row).</summary>
    private sealed class GroupRow : StackPanel
    {
        private readonly CleanerTree _tree;
        private readonly StackPanel _children = new() { IsVisible = false };
        private readonly MatIcon _chevron = new() { Icon = "chevron-right", Size = 14 };
        private readonly TextBlock _total = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm };
        private readonly CleanerRow? _single;
        private ScanResult? _lastScan;

        public GroupRow(CleanerTree tree, CleanerGroup group)
        {
            _tree = tree;
            Group = group;
            _total.Themed("MatText.Muted");
            _total.TextWrapping = TextWrapping.NoWrap;
            if (group.Cleaners.Count == 1)
            {
                // one cleaner: the row of the group is the cleaner's (its name beside the group's)
                _single = new CleanerRow(tree, group.Cleaners[0], indent: false, title: group.Name);
                Box = _single.Box;
                Children.Add(_single);
                return;
            }

            Box = new CheckBox
            {
                Content = new TextBlock { Text = group.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                VerticalAlignment = VerticalAlignment.Center,
                IsThreeState = false,
            };
            AutomationProperties.SetName(Box, group.Name);
            Box.Click += (_, _) => _tree.ToggleGroup(Group);
            var expander = new Button { Content = _chevron, Width = 28, Height = 28, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center }
                .Themed("MatButton.Ghost");
            ToolTip.SetTip(expander, "Auf- und zuklappen");
            AutomationProperties.SetName(expander, $"{group.Name} auf- und zuklappen");
            expander.Click += (_, _) => IsExpanded = !IsExpanded;
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(6, 2, 14, 2), MinHeight = 34 };
            header.Children.Add(expander);
            Grid.SetColumn(Box, 1);
            Box.Margin = new Thickness(2, 0, 0, 0);
            header.Children.Add(Box);
            Grid.SetColumn(_total, 2);
            header.Children.Add(_total);
            Children.Add(header);
            foreach (var cleaner in group.Cleaners)
            {
                _children.Children.Add(new CleanerRow(tree, cleaner, indent: true));
            }

            Children.Add(_children);
            // the system's own group is open, the others show how much of them is chosen
            IsExpanded = group.Category == Category.System;
        }

        public CleanerGroup Group { get; }

        public CheckBox Box { get; }

        public bool IsExpanded
        {
            get => _children.IsVisible;
            set
            {
                if (_single is not null)
                {
                    return;
                }

                _children.IsVisible = value;
                _chevron.Icon = value ? "chevron-down" : "chevron-right";
                SyncBox();
            }
        }

        /// <summary>The group's box: checked, unchecked or in between; closed it says how many are chosen.</summary>
        public void SyncBox()
        {
            if (_single is not null)
            {
                return;
            }

            var chosen = Group.Cleaners.Count(cleaner => _tree._selected.Contains(cleaner.Id));
            Box.IsChecked = chosen == 0 ? false : chosen == Group.Cleaners.Count ? true : null;
            if (_lastScan is null)
            {
                _total.Text = IsExpanded ? "" : $"{chosen} von {Group.Cleaners.Count}";
            }
        }

        /// <summary>The total of the group's findings at the right of its row (its bytes, else its cookies or entries).</summary>
        public void ShowTotal(ScanResult? scan)
        {
            _lastScan = scan;
            if (_single is not null)
            {
                return;
            }

            if (scan is null)
            {
                SyncBox();
                return;
            }

            var findings = Group.Cleaners.Select(cleaner => scan.Find(cleaner.Id)).OfType<ScanFinding>().ToList();
            var bytes = findings.Sum(finding => finding.Bytes);
            var rows = findings.FirstOrDefault(finding => finding.Entries > 0);
            _total.Text = findings.Count == 0 ? "" : bytes > 0 ? Ui.FormatSize(bytes) : rows is not null ? Texts.Amount(rows) : "";
        }
    }

    /// <summary>A cleaner: its box with the name, the badges, what the analysis found.</summary>
    private sealed class CleanerRow : Grid
    {
        private readonly TextBlock _amount = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm, TextWrapping = TextWrapping.NoWrap };

        public CleanerRow(CleanerTree tree, CleanerDefinition cleaner, bool indent, string? title = null)
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto");
            Margin = new Thickness(indent ? 62 : 36, 1, 14, 1);
            MinHeight = 32;
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            if (title is not null)
            {
                name.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                name.Children.Add(new TextBlock { Text = cleaner.Name, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
            }
            else
            {
                name.Children.Add(new TextBlock { Text = cleaner.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            }

            foreach (var badge in Badges(cleaner))
            {
                name.Children.Add(badge);
            }

            Box = new CheckBox { Content = name, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(Box, cleaner.Description);
            AutomationProperties.SetName(Box, $"{Texts.Title(cleaner)} – {Texts.Of(cleaner.Revertibility)}{(cleaner.Risk == Risk.Caution ? ", Vorsicht" : "")}");
            Box.IsCheckedChanged += (_, _) => tree.Toggle(cleaner.Id, Box.IsChecked == true);
            Children.Add(Box);
            _amount.Themed("MatText.Muted");
            _amount.TextWrapping = TextWrapping.NoWrap;
            _amount.Margin = new Thickness(10, 0, 0, 0);
            SetColumn(_amount, 1);
            Children.Add(_amount);
            if (title is not null)
            {
                Margin = new Thickness(36, 2, 14, 2);
                MinHeight = 34;
            }

            tree._rows[cleaner.Id] = this;
        }

        public CheckBox Box { get; }

        public void Show(ScanFinding? finding)
        {
            _amount.Text = finding switch
            {
                null => "",
                { State: FindingState.Blocked } => "läuft",
                { IsCommand: true } => "",
                _ when finding.IsEmpty => "–",
                _ => Texts.Amount(finding),
            };
            ToolTip.SetTip(_amount, finding is null ? null : Texts.NoteOf(finding) is { Length: > 0 } note ? note : null);
        }

        /// <summary>"Vorsicht", the revert badge and the administrator hint – always with their words.</summary>
        private static IEnumerable<Control> Badges(CleanerDefinition cleaner)
        {
            if (cleaner.Risk == Risk.Caution)
            {
                yield return Chip("Vorsicht", "Mat.WarningBg", "Mat.WarningText");
            }

            // the usual case quietly (its icon, the words in the tool tip and for screen readers), the exceptions with their words
            yield return cleaner.Revertibility switch
            {
                Revertibility.None => Chip(Texts.Of(Revertibility.None), "Mat.DangerBg", "Mat.DangerText"),
                Revertibility.Partial => Chip(Texts.Of(Revertibility.Partial), "Mat.InfoBg", "Mat.InfoText"),
                _ => Quiet(null, "restore", $"{Texts.Of(Revertibility.Full)} – kommt zuerst in die Sicherung."),
            };
            if (cleaner.RequiresAdmin)
            {
                yield return Quiet("Admin", "shield", "Braucht Administratorrechte – das System fragt beim Reinigen nach.");
            }
        }

        private static Border Chip(string text, string background, string foreground) => new Border
        {
            Child = new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, foreground),
            Padding = new Thickness(6, 1),
            VerticalAlignment = VerticalAlignment.Center,
        }.Use(Border.BackgroundProperty, background).Use(Border.CornerRadiusProperty, "Mat.RadiusPill");

        /// <summary>A quiet mark: an icon (and a short word) in the faint colour; the tool tip and the name for screen readers say what it means.</summary>
        internal static StackPanel Quiet(string? text, string icon, string tip)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new MatIcon { Icon = icon, Size = 12, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint") },
            };
            if (text is not null)
            {
                panel.Children.Add(new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.TextFaint"));
            }

            ToolTip.SetTip(panel, tip);
            AutomationProperties.SetName(panel, tip);
            return panel;
        }
    }
}
