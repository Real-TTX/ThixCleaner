using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;

namespace ThixCleaner.Controls;

/// <summary>One row of a <see cref="RowsEditor{T}"/>: its controls and how to read its value.</summary>
public sealed record EditorRow<T>(Control Content, Func<T> Read);

/// <summary>
/// A list of rows to fill in (folders of a profile, exclusions, cookies to keep): each row with a remove button at its end, "… hinzufügen" below. The rows are
/// built by the page (<c>createRow</c>), the editor keeps them in order. Several on one form work.
/// </summary>
public sealed class RowsEditor<T> : StackPanel
{
    private readonly Func<T?, EditorRow<T>> _createRow;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly List<EditorRow<T>> _entries = [];

    public RowsEditor(string addText, Func<T?, EditorRow<T>> createRow, Control? header = null)
    {
        _createRow = createRow;
        Spacing = 8;
        if (header is not null)
        {
            Children.Add(header);
        }

        Children.Add(_rows);
        var add = new Button { Content = new IconLabel { Icon = "plus", Text = addText }, HorizontalAlignment = HorizontalAlignment.Left }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(add, addText);
        add.Click += (_, _) =>
        {
            var row = AddRow(default);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => FirstInput(row.Content)?.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        };
        Children.Add(add);
    }

    /// <summary>The values of every row, in order (empty rows too: the business layer leaves them out).</summary>
    public IReadOnlyList<T> Values
    {
        get => _entries.Select(entry => entry.Read()).ToList();
        set
        {
            _entries.Clear();
            _rows.Children.Clear();
            foreach (var item in value)
            {
                AddRow(item);
            }
        }
    }

    public int Count => _entries.Count;

    public EditorRow<T> AddRow(T? value)
    {
        var entry = _createRow(value);
        var remove = new Button { Content = new MatIcon { Icon = "x", Size = 14 }, VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        AutomationProperties.SetName(remove, MatLanguage.T("Zeile entfernen", "Remove row"));
        ToolTip.SetTip(remove, MatLanguage.T("Entfernen", "Remove"));
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        line.Children.Add(entry.Content);
        Grid.SetColumn(remove, 1);
        line.Children.Add(remove);
        remove.Click += (_, _) =>
        {
            _entries.Remove(entry);
            _rows.Children.Remove(line);
        };
        _entries.Add(entry);
        _rows.Children.Add(line);
        return entry;
    }

    private static Control? FirstInput(Control control) => control switch
    {
        TextBox or ComboBox or NumericUpDown => control,
        Panel panel => panel.Children.Select(FirstInput).FirstOrDefault(found => found is not null),
        _ => null,
    };
}

