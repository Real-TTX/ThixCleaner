using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages.Settings;

/// <summary>
/// "Cookies": the domains whose cookies stay when the browsers are cleaned (synced) – the list (toolbar: search, filter, order; the table; "Domain
/// hinzufügen" and "Bearbeiten" below) and the one create/update page with delete (<see cref="CookieForm"/>). Under the policy LockConfiguration
/// they can only be looked at.
/// </summary>
public sealed class CookiesView : UserControl
{
    public static string[] Filters => [T("Alle Domains", "All domains"), T("Mit Notiz", "With note"), T("Ohne Notiz", "Without note")];

    public static string[] Sorts => [T("Nach Domain", "By domain"), T("Zuletzt geändert", "Last changed")];

    private readonly ListToolbar _toolbar = new(T("Domains durchsuchen", "Search domains"), Filters, Sorts);
    private readonly TextBlock _count = new();
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly Button _newButton = PageLayout.Primary("plus", T("Domain hinzufügen", "Add domain"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly CookieForm _form = new();
    private readonly Control _listView;
    private List<CookieKeep> _keeps = [];

    public CookiesView()
    {
        _table = new DataTable(
        [
            new TableColumn("Domain", new GridLength(2.4, GridUnitType.Star), row => TableCells.TwoLines(Keep(row).Domain, Keep(row).Note, "globe")),
            new TableColumn(T("Gilt auch für", "Also applies to"), new GridLength(1.6, GridUnitType.Star), row => TableCells.Text($"*.{Keep(row).Domain}", muted: true, mono: true)),
            new TableColumn(T("Geändert", "Changed"), new GridLength(1.3, GridUnitType.Star), row => TableCells.Text(SettingsParts.Changed(Keep(row).UpdateDate), muted: true)),
        ], T("Cookies behalten", "Keep cookies"))
        {
            KeyOf = row => Keep(row).Id,
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowKeep(Keep(row).Id);
        _toolbar.Changed += (_, _) => Show();
        _newButton.Click += (_, _) => ShowNewKeep();
        _editButton.Click += (_, _) =>
        {
            if (_table.SelectedItem is CookieKeep keep)
            {
                ShowKeep(keep.Id);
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
                SettingsParts.Intro(T("Die Cookies dieser Domains bleiben, wenn ThixCleaner die Cookies der Browser bereinigt – so bleibst du dort angemeldet. " +
                                      "Eine Domain schließt ihre Subdomains ein. Die Liste gilt auf allen deinen Geräten.",
                                      "The cookies of these domains stay when ThixCleaner cleans the browsers’ cookies – so you stay signed in there. " +
                                      "A domain includes its subdomains. The list applies on all your devices.")),
                SettingsParts.ListHead(_toolbar, _count),
                _message,
                _table,
                new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _newButton, _editButton } },
            },
        };
        Content = _listView;
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.CookieKeep)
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

    public CookieForm Form => _form;

    public bool IsFormShown => Content == _form;

    public IReadOnlyList<CookieKeep> Keeps => [.. _table.Items.OfType<CookieKeep>()];

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    public void ShowNewKeep()
    {
        _message.Hide();
        _form.Load(null);
        Content = _form;
    }

    public void ShowKeep(Guid id)
    {
        if (CookieKeepService.Get(id) is not { } keep)
        {
            _message.Show(T("Diesen Eintrag gibt es nicht mehr.", "This entry no longer exists."), InfoSeverity.Warning);
            Load();
            return;
        }

        _message.Hide();
        _form.Load(keep);
        Content = _form;
    }

    public void Load()
    {
        _keeps = [.. CookieKeepService.List()];
        var editable = AccessGuard.CanEditConfiguration;
        _newButton.IsVisible = editable;
        ((IconLabel)_editButton.Content!).Text = editable ? T("Bearbeiten", "Edit") : T("Ansehen", "View");
        _table.EmptyText = _keeps.Count == 0
            ? T("Noch keine Domain. Ohne Eintrag entfernt die Cookie-Reinigung alle Cookies.", "No domain yet. Without an entry, the cookie cleaning removes all cookies.")
            : T("Keine Domain passt zur Suche oder zum Filter.", "No domain matches the search or the filter.");
        Show();
    }

    private static CookieKeep Keep(object row) => (CookieKeep)row;

    private void OnChanged()
    {
        if (Content == _form && _form.KeepId is { } id && CookieKeepService.Get(id) is null)
        {
            ShowList();
            _message.Show(T("Der Eintrag wurde auf einem anderen Gerät gelöscht.", "The entry was deleted on another device."), InfoSeverity.Info);
            return;
        }

        if (Content == _listView)
        {
            Load();
        }
    }

    private void Show()
    {
        IEnumerable<CookieKeep> shown = _keeps.Where(keep => _toolbar.Matches(keep.Domain, keep.Note));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(keep => keep.Note.Length > 0),
            2 => shown.Where(keep => keep.Note.Length == 0),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderByDescending(keep => keep.UpdateDate),
            _ => shown.OrderBy(keep => keep.Domain, StringComparer.Ordinal),
        };
        var list = shown.ToList();
        _table.Items = [.. list];
        _count.Text = list.Count == _keeps.Count
            ? Texts.Count(_keeps.Count, T("Domain", "domain"), T("Domains", "domains"))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(list.Count), Texts.Count(_keeps.Count, T("Domain", "domain"), T("Domains", "domains")));
        UpdateActions();
    }

    private void UpdateActions() => _editButton.IsEnabled = _table.SelectedItem is CookieKeep;
}
