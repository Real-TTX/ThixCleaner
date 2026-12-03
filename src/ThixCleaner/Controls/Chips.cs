using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixCleaner.Controls;

/// <summary>
/// The small words and marks beside a name – one code base for the cleaner tree and the tweaks: a chip in the tint of a state ("Vorsicht",
/// "Endgültig", "Empfohlen") and a quiet mark (an icon and a short word, what it means in the tool tip and for screen readers). Never colour alone:
/// a chip always has its word.
/// </summary>
public static class Chips
{
    /// <summary>A word in a tinted pill ("Mat.WarningBg" behind "Mat.WarningText").</summary>
    public static Border Word(string text, string background, string foreground)
    {
        var chip = new Border
        {
            Child = new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, foreground),
            Padding = new Thickness(6, 1),
            VerticalAlignment = VerticalAlignment.Center,
        }.Use(Border.BackgroundProperty, background).Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        AutomationProperties.SetName(chip, text);
        return chip;
    }

    /// <summary>
    /// A quiet mark: an icon (and a short word) in a quiet colour (<paramref name="color"/>: the faint one of the cleaner tree, the muted one where it
    /// carries information); the tool tip and the name for screen readers say what it means.
    /// </summary>
    public static StackPanel Quiet(string? text, string icon, string tip, string color = "Mat.TextFaint")
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new MatIcon { Icon = icon, Size = 12, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, color) },
        };
        if (text is not null)
        {
            panel.Children.Add(new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, color));
        }

        ToolTip.SetTip(panel, tip);
        AutomationProperties.SetName(panel, tip);
        return panel;
    }
}
