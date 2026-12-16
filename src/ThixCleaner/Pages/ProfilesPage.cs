using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// "Profile" (docs/DESIGN.md › UI 10): the cleaning profiles – the list (toolbar: search, filter Zeitplan, order; the table; "Neues Profil" and
/// "Bearbeiten" below) and the one create/update page with delete (<see cref="ProfileForm"/>: Allgemein | Bereiche | Eigene Ordner | Ausnahmen |
/// Zeitplan). "Standard" is built in: it cannot be deleted (the business layer refuses too). Under the policy LockConfiguration the profiles can
/// only be looked at.
/// </summary>
public sealed class ProfilesPage : UserControl, IPage
{
    public static string Heading => T("Profile", "Profiles");

    public static string Intro => T("Reinigungsprofile: welche Bereiche, eigene Ordner, Ausnahmen und ein Zeitplan. „Standard“ sind die Voreinstellungen.",
        "Cleaning profiles: which areas, custom folders, exclusions and a schedule. “Standard” uses the defaults.");

    /// <summary>The filters of the toolbar.</summary>
    public static string[] Filters => [T("Alle Profile", "All profiles"), T("Mit Zeitplan", "With schedule"), T("Ohne Zeitplan", "Without schedule")];

    /// <summary>The orders of the toolbar.</summary>
    public static string[] Sorts => [T("Nach Name", "By name"), T("Zuletzt geändert", "Last changed")];

    private readonly ListToolbar _toolbar = new(T("Profile durchsuchen", "Search profiles"), Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly InfoBar _lockNote = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("plus", T("Neues Profil", "New profile"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Control _listView;
    private readonly ProfileForm _form = new();
    private List<CleanProfile> _profiles = [];

    public ProfilesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Profil", "Profile"), new GridLength(3, GridUnitType.Star), row => NameCell(Profile(row))),
            new TableColumn(T("Bereiche", "Areas"), new GridLength(1.3, GridUnitType.Star), row => AreasCell(Profile(row))),
            new TableColumn(T("Eigene Ordner", "Custom folders"), new GridLength(1, GridUnitType.Star), row => TableCells.Text(
                Profile(row).IncludeFolders.Count == 0 ? "–" : Texts.Count(Profile(row).IncludeFolders.Count, T("Ordner", "folder"), T("Ordner", "folders")), muted: Profile(row).IncludeFolders.Count == 0)),
            new TableColumn(T("Zeitplan", "Schedule"), new GridLength(1.6, GridUnitType.Star), row => ScheduleCell(Profile(row))),
            new TableColumn(T("Dieses Gerät", "This device"), new GridLength(1.2, GridUnitType.Star), row => DeviceCell(Profile(row))),
        ], T("Profile", "Profiles"))
        {
            KeyOf = row => Profile(row).Id,
            EmptyText = T("Kein Profil passt zur Suche oder zum Filter.", "No profile matches the search or the filter."),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowProfile(Profile(row).Id);
        _toolbar.Changed += (_, _) => Show();
        _newButton.Click += (_, _) => ShowNewProfile();
        _editButton.Click += (_, _) =>
        {
            if (_table.SelectedItem is CleanProfile profile)
            {
                ShowProfile(profile.Id);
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

        _lockNote.Margin = new Thickness(0);
        _listView = PageLayout.List(Heading, Intro, _toolbar, _message, _table, new ActionBar { Children = { _newButton, _editButton } }, _count, _lockNote);
        Content = _listView;

        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Profile)
            {
                Ui.Post(OnProfilesChanged);
            }
        };
        SettingsService.Changed += (_, _) => Ui.Post(() =>
        {
            if (Content == _listView)
            {
                Load();
            }
        });
        Load();
    }

    public ListToolbar Toolbar => _toolbar;

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public InfoBar LockNote => _lockNote;

    public TextBlock CountText => _count;

    public Button NewButton => _newButton;

    public Button EditButton => _editButton;

    public ProfileForm Form => _form;

    /// <summary>The profiles shown (tests).</summary>
    public IReadOnlyList<CleanProfile> Profiles => [.. _table.Items.OfType<CleanProfile>()];

    /// <summary>The pictures: the list, and the profile "Gründlich" on its tab "Eigene Ordner".</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-profiles", window => window.Show(Section.Profiles)),
        new("main-profile", window =>
        {
            window.Show(Section.Profiles);
            if (ProfileService.List().FirstOrDefault(profile => profile.Name == SampleData.ThoroughProfile) is { } profile)
            {
                window.ProfilesPage.ShowProfile(profile.Id, ProfileForm.FoldersTab);
            }
        })
        {
            Leave = window => window.ProfilesPage.ShowList(),
        },
    ];

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    public void ShowNewProfile()
    {
        _message.Hide();
        _form.Load(null);
        Content = _form;
    }

    /// <summary>Opens a profile in its form (on a tab: <see cref="ProfileForm.GeneralTab"/> …).</summary>
    public void ShowProfile(Guid id, string? tab = null)
    {
        if (ProfileService.Get(id) is not { } profile)
        {
            _message.Show(T("Dieses Profil gibt es nicht mehr.", "This profile no longer exists."), InfoSeverity.Warning);
            Load();
            return;
        }

        _message.Hide();
        _form.Load(profile, tab);
        Content = _form;
    }

    public void Load()
    {
        _profiles = [.. ProfileService.List()];
        var editable = AccessGuard.CanEditConfiguration;
        _newButton.IsVisible = editable;
        ((IconLabel)_editButton.Content!).Text = editable ? T("Bearbeiten", "Edit") : T("Ansehen", "View");
        ((IconLabel)_editButton.Content!).Icon = editable ? "edit" : "eye";
        if (editable)
        {
            _lockNote.Hide();
        }
        else
        {
            _lockNote.Show(Texts.LockedConfiguration, InfoSeverity.Info);
        }

        Show();
    }

    private static CleanProfile Profile(object row) => (CleanProfile)row;

    private void OnProfilesChanged()
    {
        if (Content == _form && _form.ProfileId is { } id && ProfileService.Get(id) is null)
        {
            ShowList();
            _message.Show(T("Das Profil wurde auf einem anderen Gerät gelöscht.", "The profile was deleted on another device."), InfoSeverity.Info);
            return;
        }

        if (Content == _listView)
        {
            Load();
        }
    }

    private void Show()
    {
        IEnumerable<CleanProfile> shown = _profiles.Where(profile => _toolbar.Matches(profile.Name, profile.Description));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(profile => profile.Schedule.Kind != ScheduleKind.None),
            2 => shown.Where(profile => profile.Schedule.Kind == ScheduleKind.None),
            _ => shown,
        };
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderByDescending(profile => profile.UpdateDate),
            _ => shown.OrderBy(profile => profile.SortName(), StringComparer.CurrentCultureIgnoreCase),
        };
        var list = shown.ToList();
        _table.Items = [.. list];
        _count.Text = list.Count == _profiles.Count
            ? Texts.Count(_profiles.Count, T("Profil", "profile"), T("Profile", "profiles"))
            : F("{0} von {1}", "{0} of {1}", Ui.FormatCount(list.Count), Texts.Count(_profiles.Count, T("Profil", "profile"), T("Profilen", "profiles")));
        UpdateActions();
    }

    private void UpdateActions() => _editButton.IsEnabled = _table.SelectedItem is CleanProfile;

    private static Control NameCell(CleanProfile profile)
    {
        var cell = TableCells.TwoLines(profile.Name, profile.Description, profile.IsDefault ? "star" : "list-checks");
        if (!profile.IsDefault)
        {
            return cell;
        }

        DataTable.AddBadge(cell, new Border { Child = new TextBlock { Text = T("Eingebaut", "Built in") } }.Themed("MatBadge.Soft"));
        return cell;
    }

    private static Control AreasCell(CleanProfile profile)
    {
        var count = Texts.Count(ProfileService.CleanersOf(profile).Count, T("Bereich", "area"), T("Bereiche", "areas"));
        return TableCells.Pair(count, profile.IsDefault && profile.SelectedCleanerIds.Count == 0 ? T("die Voreinstellungen", "the defaults") : "");
    }

    private static Control ScheduleCell(CleanProfile profile)
    {
        if (profile.Schedule.Kind == ScheduleKind.None)
        {
            return TableCells.Text(Texts.Of(profile.Schedule), muted: true);
        }

        return new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new IconLabel { Icon = "clock", Text = Texts.Of(profile.Schedule), IconSize = 14 },
                new TextBlock { Text = profile.Quiet ? T("leise – nur eine Mitteilung", "quiet – just a notification") : T("mit Fenster", "with window"), FontSize = MatTokens.Type.FsXs, Margin = new Thickness(22, 0, 0, 0) }
                    .Themed("MatText.Muted"),
            },
        };
    }

    private static Control DeviceCell(CleanProfile profile)
    {
        if (ProfileService.ForThisDevice().Id != profile.Id)
        {
            return new Panel();
        }

        // a word that describes (the column says "Dieses Gerät"), not a command that looks like a button
        var mark = new IconLabel { Icon = "check", Text = T("Gewählt", "Chosen"), IconSize = 14, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(mark, T("Dieses Profil nehmen „Jetzt reinigen“, „Alles bereinigen“ und die intelligente Reinigung auf diesem Gerät.",
            "“Clean now”, “Clean all” and smart cleaning use this profile on this device."));
        return mark;
    }
}
