using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages;

/// <summary>
/// The cells of the tables of "Verlauf", "Profile" and the settings: <see cref="DataTable"/>'s cells, kept on one line (the theme's muted text
/// wraps; a row of a table stays one height – the whole text is the tool tip), and a quiet pair of lines (a value with a small line under it).
/// </summary>
internal static class TableCells
{
    public static TextBlock Text(string text, bool muted = false, bool mono = false, bool strong = false)
    {
        var block = DataTable.Text(text, muted, mono, strong);
        block.TextWrapping = TextWrapping.NoWrap;
        return block;
    }

    /// <summary><see cref="DataTable.TwoLines"/> with the whole text of a long line (the name too) as its tool tip.</summary>
    public static StackPanel TwoLines(string first, string second, string? icon = null)
    {
        var panel = DataTable.TwoLines(first, second, icon);
        foreach (var text in panel.Children.OfType<TextBlock>().Prepend(DataTable.TitleOf(panel)))
        {
            text.TextWrapping = TextWrapping.NoWrap;
            ToolTip.SetTip(text, text.Text is { Length: > 40 } whole ? whole : null);
        }

        return panel;
    }

    /// <summary>A value and a small muted line under it ("4 Bereiche" / "die Voreinstellungen"); <paramref name="indent"/> lines it up under a dot or icon.</summary>
    public static StackPanel Pair(Control first, string second, double indent = 0, HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        var panel = new StackPanel { Spacing = 2, Children = { first } };
        if (second.Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = second,
                FontSize = MatTokens.Type.FsXs,
                Margin = new Thickness(indent, 0, 0, 0),
                HorizontalAlignment = alignment,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }.Themed("MatText.Muted"));
            ((TextBlock)panel.Children[^1]).TextWrapping = TextWrapping.NoWrap;
        }

        return panel;
    }

    public static StackPanel Pair(string first, string second, HorizontalAlignment alignment = HorizontalAlignment.Left) =>
        Pair(new TextBlock { Text = first, HorizontalAlignment = alignment, TextTrimming = TextTrimming.CharacterEllipsis }, second, 0, alignment);
}
