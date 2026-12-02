using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages.Settings;

/// <summary>
/// "Ausnahmen": the global exclusions (synced) – the list (toolbar: search, filter Art, order; the table; "Neue Ausnahme" and "Bearbeiten" below)
/// and the one create/update page with delete (<see cref="ExclusionForm"/>). Under the policy LockConfiguration they can only be looked at.
/// </summary>
public sealed class ExclusionsView : UserControl
{
    public static readonly string[] Filters = ["Alle Arten", "Ordner", "Dateien", "Muster"];

    public static readonly string[] Sorts = ["Nach Ausnahme", "Nach Art", "Zuletzt geändert"];

    private readonly ListToolbar _toolbar = new("Ausnahmen durchsuchen", Filters, Sorts);
    private readonly TextBlock _count = new();
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly Button _newButton = PageLayout.Primary("plus", "Neue Ausnahme");
    private readonly Button _editButton = PageLayout.Button("edit", "Bearbeiten");
    private readonly ExclusionForm _form = new();
    private readonly Control _listView;
    private List<ExclusionRule> _rules = [];

    public ExclusionsView()
    {
        _table = new DataTable(
        [
            new TableColumn("Ausnahme", new GridLength(3, GridUnitType.Star), row => TableCells.TwoLines(Rule(row).Value, Rule(row).Note, Texts.IconOf(Rule(row).Kind))),
            new TableColumn("Art", new GridLength(1, GridUnitType.Star), row => TableCells.Text(Texts.Of(Rule(row).Kind), muted: true)),
            new TableColumn("Geändert", new GridLength(1.3, GridUnitType.Star), row => TableCells.Text(SettingsParts.Changed(Rule(row).UpdateDate), muted: true)),
        ], "Ausnahmen")
        {
            KeyOf = row => Rule(row).Id,
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowRule(Rule(row).Id);
        _toolbar.Changed += (_, _) => Show();
        _newButton.Click += (_, _) => ShowNewRule();
        _editButton.Click += (_, _) =>
        {
            if (_table.SelectedItem is ExclusionRule rule)
            {
                ShowRule(rule.Id);
            }
        };
        _form.Closed += (_, done) =>
        {
            ShowList();
            if (done is not null)
            {
                _message.Show(done, InfoSeverity.Success);
            }
        };

        _listView = new StackPanel
        {
            Children =
            {
                SettingsParts.Intro("Was hier steht, entfernt ThixCleaner nie – in keiner Reinigung, keinem Profil, auf keinem deiner Geräte. Ein Profil " +
                                    "kann eigene Ausnahmen dazunehmen."),
                SettingsParts.ListHead(_toolbar, _count),
                _message,
                _table,
                new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _newButton, _editButton } },
            },
        };
        Content = _listView;
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Exclusion)
            {
                Ui.Post(OnChanged);
            }
        };
        Load();
    }

    public ListToolbar Toolbar => _toolbar;

    public DataTable Table => _table;

    public TextBlock CountText => _count;

    public InfoBar Message => _message;

    public Button NewButton => _newButton;

    public Button EditButton => _editButton;

    public ExclusionForm Form => _form;

    /// <summary>The form is shown instead of the list.</summary>
    public bool IsFormShown => Content == _form;

    public IReadOnlyList<ExclusionRule> Rules => [.. _table.Items.OfType<ExclusionRule>()];

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    public void ShowNewRule()
    {
        _message.Hide();
        _form.Load(null);
        Content = _form;
    }

    public void ShowRule(Guid id)
    {
        if (ExclusionService.Get(id) is not { } rule)
        {
            _message.Show("Diese Ausnahme gibt es nicht mehr.", InfoSeverity.Warning);
            Load();
            return;
        }

        _message.Hide();
        _form.Load(rule);
        Content = _form;
    }

    public void Load()
    {
        _rules = [.. ExclusionService.List()];
        var editable = AccessGuard.CanEditConfiguration;
        _newButton.IsVisible = editable;
        ((IconLabel)_editButton.Content!).Text = editable ? "Bearbeiten" : "Ansehen";
        _table.EmptyText = _rules.Count == 0 ? "Noch keine Ausnahme. ThixCleaner schützt die Ordner des Systems und deine eigenen Ordner ohnehin." : "Keine Ausnahme passt zur Suche oder zum Filter.";
        Show();
    }

    private static ExclusionRule Rule(object row) => (ExclusionRule)row;

    private void OnChanged()
    {
        if (Content == _form && _form.RuleId is { } id && ExclusionService.Get(id) is null)
        {
            ShowList();
            _message.Show("Die Ausnahme wurde auf einem anderen Gerät gelöscht.", InfoSeverity.Info);
            return;
        }

        if (Content == _listView)
        {
            Load();
        }
    }

    private void Show()
    {
        IEnumerable<ExclusionRule> shown = _rules.Where(rule => _toolbar.Matches(rule.Value, rule.Note));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(rule => rule.Kind == ExclusionKind.Folder),
            2 => shown.Where(rule => rule.Kind == ExclusionKind.File),
            3 => shown.Where(rule => rule.Kind == ExclusionKind.Pattern),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(rule => rule.Kind).ThenBy(rule => rule.Value, StringComparer.CurrentCultureIgnoreCase),
            2 => shown.OrderByDescending(rule => rule.UpdateDate),
            _ => shown.OrderBy(rule => rule.Value, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = shown.ToList();
        _table.Items = [.. list];
        _count.Text = list.Count == _rules.Count
            ? Texts.Count(_rules.Count, "Ausnahme", "Ausnahmen")
            : $"{Ui.FormatCount(list.Count)} von {Texts.Count(_rules.Count, "Ausnahme", "Ausnahmen")}";
        UpdateActions();
    }

    private void UpdateActions() => _editButton.IsEnabled = _table.SelectedItem is ExclusionRule;
}
