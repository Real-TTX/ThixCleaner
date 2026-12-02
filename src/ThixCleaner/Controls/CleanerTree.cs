using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Controls;

/// <summary>
/// The cleaners of a system as a tree with check boxes: category › group › cleaner, each with its risk ("Vorsicht"), whether it can be reverted
/// ("Rückgängig möglich" / "Teilweise" / "Endgültig") and a hint when it needs administrator rights. Several on one page work (nothing static).
///
/// MINIMAL version of the area "history" (the profile form needs it): the area "clean" owns this control and replaces it with the real one at the
/// merge – the public API (constructor, <see cref="SelectedIds"/>, <see cref="SelectionChanged"/>) stays.
/// </summary>
public sealed class CleanerTree : UserControl
{
    private readonly Dictionary<string, CheckBox> _boxes = new(StringComparer.Ordinal);
    private bool _setting;

    public CleanerTree(OsPlatform platform)
    {
        Platform = platform;
        var column = new StackPanel { Spacing = 18 };
        foreach (var category in CleanerCatalog.Tree(platform))
        {
            var section = new StackPanel { Spacing = 6 };
            section.Children.Add(new TextBlock { Text = Texts.Of(category.Category) }.Themed("MatText.SectionTitle"));
            foreach (var group in category.Groups)
            {
                section.Children.Add(new TextBlock { Text = group.Name, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) }.Themed("MatText.Muted"));
                foreach (var cleaner in group.Cleaners)
                {
                    section.Children.Add(Row(cleaner));
                }
            }

            column.Children.Add(section);
        }

        Content = column;
    }

    /// <summary>The system whose cleaners the tree shows.</summary>
    public OsPlatform Platform { get; }

    /// <summary>The ids of the cleaners of the tree (only cleaners of <see cref="Platform"/>).</summary>
    public IReadOnlyCollection<string> Ids => _boxes.Keys;

    /// <summary>The ids of the checked cleaners; setting it checks exactly those (ids of the other system are ignored).</summary>
    public IReadOnlyCollection<string> SelectedIds
    {
        get => [.. _boxes.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key)];
        set
        {
            var chosen = value.ToHashSet(StringComparer.Ordinal);
            _setting = true;
            try
            {
                foreach (var (id, box) in _boxes)
                {
                    box.IsChecked = chosen.Contains(id);
                }
            }
            finally
            {
                _setting = false;
            }

            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A check box was changed (also after <see cref="SelectedIds"/> was set).</summary>
    public event EventHandler? SelectionChanged;

    private Control Row(CleanerDefinition cleaner)
    {
        var line = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(new TextBlock { Text = cleaner.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        if (cleaner.Risk == Risk.Caution)
        {
            line.Children.Add(Badge(Texts.Of(Risk.Caution), soft: false));
        }

        line.Children.Add(Badge(Texts.Of(cleaner.Revertibility), soft: true));
        if (cleaner.RequiresAdmin)
        {
            line.Children.Add(Badge("Administratorrechte", soft: true));
        }

        var box = new CheckBox { Content = line, Margin = new Thickness(0, 0, 0, 2) };
        AutomationProperties.SetName(box, cleaner.Name);
        ToolTip.SetTip(box, cleaner.Description.Length > 0 ? cleaner.Description : null);
        box.IsCheckedChanged += (_, _) =>
        {
            if (!_setting)
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        _boxes[cleaner.Id] = box;
        return box;
    }

    private static Border Badge(string text, bool soft)
    {
        var badge = DataTable.Badge(text, soft);
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.Margin = new Thickness(0, 0, 6, 0);
        return badge;
    }
}
