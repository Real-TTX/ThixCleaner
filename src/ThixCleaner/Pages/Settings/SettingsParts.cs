using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;

namespace ThixCleaner.Pages.Settings;

/// <summary>
/// The pieces the tabs of the settings share (they live inside the page's scrolling column, so they bring no page margins of their own): a muted
/// intro, a section title, the head of a list (toolbar with the count at its right), the head of a form inside a tab.
/// </summary>
internal static class SettingsParts
{
    public static TextBlock Intro(string text) =>
        new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) }.Themed("MatText.Muted");

    public static TextBlock Section(string text, double top = 8) =>
        new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 6) }.Themed("MatText.SectionTitle");

    /// <summary>The toolbar of a list with its count at the right (the same as <see cref="PageLayout.List"/> does it).</summary>
    public static Grid ListHead(ListToolbar toolbar, TextBlock count)
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(toolbar);
        count.Themed("MatText.Muted");
        count.VerticalAlignment = VerticalAlignment.Top;
        count.Margin = new Thickness(12, 9, 0, 0);
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        return head;
    }

    /// <summary>The head of a form inside a tab: its title and a muted line.</summary>
    public static StackPanel FormHead(TextBlock title, TextBlock subtitle)
    {
        title.FontSize = MatTokens.Type.FsXl;
        title.FontWeight = FontWeight.SemiBold;
        subtitle.Themed("MatText.Muted");
        subtitle.TextWrapping = TextWrapping.Wrap;
        return new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 6), Children = { title, subtitle } };
    }

    /// <summary>"Heute, 13:47" / "12.11.2026, 13:47" – when a row was changed.</summary>
    public static string Changed(DateTimeOffset value) => Ui.FormatDateTime(value);
}
