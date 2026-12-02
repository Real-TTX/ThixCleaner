using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixCleaner.Controls;

/// <summary>
/// A state as a dot and a word ("Wiederhergestellt" green, "Teilweise" amber, "Fehlgeschlagen" red, "Abgelaufen" grey …). The colour never
/// stands alone: the word says it too.
/// </summary>
public sealed class StatePill : StackPanel
{
    private readonly Ellipse _dot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _word = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public StatePill()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        Children.Add(_dot);
        Children.Add(_word);
    }

    public string Word => _word.Text ?? "";

    /// <summary>Shows a word with the colour token of its kind ("Mat.Success", "Mat.Warning", "Mat.Danger", "Mat.TextFaint").</summary>
    public StatePill Show(string word, string colorToken)
    {
        _word.Text = word;
        _dot.Use(Shape.FillProperty, colorToken);
        AutomationProperties.SetName(this, word);
        return this;
    }
}
