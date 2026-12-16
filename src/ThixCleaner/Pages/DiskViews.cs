using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>A row of <see cref="CategoryBars"/>: the category, its bytes and files, and its share of the whole.</summary>
public sealed record CategoryBar(FileCategory Category, long Bytes, int Files, long Total);

/// <summary>
/// The categories of a scan as horizontal bars (the bar chart of the disk analyzer): one row per category with its icon and name, a bar in the
/// category's colour of the data palette (relative to the biggest category), its size and its files – a colour never stands alone, the name and
/// the numbers are beside it. A row is a button: <see cref="CategoryChosen"/> opens its biggest files. Several instances work (nothing is static).
/// </summary>
public sealed class CategoryBars : StackPanel
{
    private readonly List<(Border Fill, FileCategory Category)> _fills = [];

    public CategoryBars()
    {
        Spacing = 2;
        ActualThemeVariantChanged += (_, _) => Paint();
    }

    /// <summary>A row was clicked (or chosen with the keyboard).</summary>
    public event EventHandler<FileCategory>? CategoryChosen;

    /// <summary>The rows shown (tests).</summary>
    public IReadOnlyList<CategoryBar> Bars { get; private set; } = [];

    public void Show(IReadOnlyList<CategoryBar> bars)
    {
        Bars = bars;
        Children.Clear();
        _fills.Clear();
        var biggest = Math.Max(1, bars.Count == 0 ? 1 : bars.Max(bar => bar.Bytes));
        foreach (var bar in bars)
        {
            Children.Add(Row(bar, biggest));
        }

        Paint();
    }

    private Button Row(CategoryBar bar, long biggest)
    {
        var name = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new MatIcon { Icon = Texts.IconOf(bar.Category), Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"),
                new TextBlock { Text = Texts.Of(bar.Category), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium },
            },
        };

        var fill = new Border { CornerRadius = new CornerRadius(5), MinWidth = bar.Bytes > 0 ? 4 : 0 };
        _fills.Add((fill, bar.Category));
        var share = (double)bar.Bytes / biggest;
        var track = new Grid
        {
            Height = 10,
            VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions($"{Math.Max(0.0001, share).ToString(System.Globalization.CultureInfo.InvariantCulture)}*,{Math.Max(0.0001, 1 - share).ToString(System.Globalization.CultureInfo.InvariantCulture)}*"),
        };
        var background = new Border { CornerRadius = new CornerRadius(5) }.Use(Border.BackgroundProperty, "Mat.Surface3");
        Grid.SetColumnSpan(background, 2);
        track.Children.Add(background);
        track.Children.Add(fill);

        var size = new TextBlock { Text = Ui.FormatSize(bar.Bytes), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        var detail = new TextBlock
        {
            Text = $"{Texts.Count(bar.Files, T("Datei", "file"), T("Dateien", "files"))} · {Texts.Share(bar.Bytes, bar.Total)}",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatText.Muted");
        detail.TextWrapping = TextWrapping.NoWrap;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*,100,170"), ColumnSpacing = 16 };
        grid.Children.Add(name);
        Grid.SetColumn(track, 1);
        grid.Children.Add(track);
        Grid.SetColumn(size, 2);
        grid.Children.Add(size);
        Grid.SetColumn(detail, 3);
        grid.Children.Add(detail);

        var tip = $"{Texts.Of(bar.Category)}: {Ui.FormatSize(bar.Bytes)} in {Texts.Count(bar.Files, T("Datei", "file"), T("Dateien", "files"))} ({Texts.Share(bar.Bytes, bar.Total)})";
        var row = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 10),
            IsEnabled = bar.Files > 0,
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(row, tip);
        ToolTip.SetTip(row, bar.Files > 0 ? F("{0} – die größten Dateien zeigen", "{0} – show the largest files", tip) : tip);
        row.Click += (_, _) => CategoryChosen?.Invoke(this, bar.Category);
        return row;
    }

    private void Paint()
    {
        var dark = ChartPaint.IsDark(this);
        foreach (var (fill, category) in _fills)
        {
            var color = Texts.ColorOf(category);
            fill.Background = color < 0 ? ChartPaint.Brush(this, "Mat.TextFaint") : DataColors.Brush(color, dark);
        }
    }
}

/// <summary>The cards of the start of "Speicher": one per drive (used and free as a segmented bar with its words) and one for a folder.</summary>
internal static class DiskCards
{
    /// <summary>A drive: its name, how much is used of how much, the bar with "Belegt" / "Frei", and "Analysieren".</summary>
    public static Border Drive(DriveSpace drive, Action analyze)
    {
        var label = DiskAnalyzerService.LabelOf(drive);
        var header = new DockPanel { Children = { CardIcon("hard-drive"), new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } };
        var used = new TextBlock { Text = F("{0} belegt", "{0} used", Ui.FormatSize(drive.UsedBytes)), FontSize = 22, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 0) }.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var of = new TextBlock { Text = F("von {0} · {1} frei{2}", "of {0} · {1} free{2}", Ui.FormatSize(drive.TotalBytes), Ui.FormatSize(drive.FreeBytes),
            drive.IsRemovable ? T(" · Wechseldatenträger", " · removable drive") : ""), Margin = new Thickness(0, 2, 0, 14) }.Themed("MatText.Muted");
        var bar = new SegmentedBar
        {
            ColorIndex = 0,
            Segments =
            [
                new BarSegment(T("Belegt", "Used"), drive.UsedBytes, Ui.FormatSize(drive.UsedBytes),
                    F("Belegt: {0} ({1})", "Used: {0} ({1})", Ui.FormatSize(drive.UsedBytes), Ui.FormatShare(drive.UsedBytes, drive.TotalBytes))),
                new BarSegment(T("Frei", "Free"), drive.FreeBytes, Ui.FormatSize(drive.FreeBytes),
                    F("Frei: {0} ({1})", "Free: {0} ({1})", Ui.FormatSize(drive.FreeBytes), Ui.FormatShare(drive.FreeBytes, drive.TotalBytes))),
            ],
        };
        var button = PageLayout.Button("bar-chart", T("Analysieren", "Analyze"));
        AutomationProperties.SetName(button, F("{0} analysieren", "Analyze {0}", label));
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 6, 0, 0);
        button.Click += (_, _) => analyze();
        // the button at the foot: every card of a row has its button on the same line
        DockPanel.SetDock(button, Dock.Bottom);
        var card = new Border { Child = new DockPanel { Children = { button, new StackPanel { Children = { header, used, of, bar } } } } }.Themed("MatCard");
        card.Padding = new Thickness(20, 18);
        AutomationProperties.SetName(card, F("{0}: {1} von {2} belegt", "{0}: {1} of {2} used", label, Ui.FormatSize(drive.UsedBytes), Ui.FormatSize(drive.TotalBytes)));
        return card;
    }

    /// <summary>A folder: a path (typed, or chosen with the button beside it) and "Analysieren".</summary>
    public static Border Folder(Control path, Button analyze)
    {
        var header = new DockPanel { Children = { CardIcon("folder"), new TextBlock { Text = T("Ordner", "Folder"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } };
        var title = new TextBlock { Text = T("Einen Ordner analysieren", "Analyze a folder"), FontSize = 22, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap }.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var line = new TextBlock { Text = T("Videos, Downloads, ein Projekt – was darin am meisten Platz braucht.", "Videos, downloads, a project – what takes up the most space in it."), Margin = new Thickness(0, 2, 0, 14), TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
        var buttons = new ActionBar { Margin = new Thickness(0, 6, 0, 0), Children = { analyze } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var card = new Border { Child = new DockPanel { Children = { buttons, new StackPanel { Children = { header, title, line, path } } } } }.Themed("MatCard");
        card.Padding = new Thickness(20, 18);
        return card;
    }

    private static MatIcon CardIcon(string icon)
    {
        var mark = new MatIcon { Icon = icon, Size = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        DockPanel.SetDock(mark, Dock.Left);
        return mark;
    }
}
