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
    public const string Heading = "Profile";

    public const string Intro = "Reinigungsprofile: welche Bereiche, eigene Ordner, Ausnahmen und ein Zeitplan. „Standard“ sind die Voreinstellungen.";

    /// <summary>The filters of the toolbar.</summary>
    public static readonly string[] Filters = ["Alle Profile", "Mit Zeitplan", "Ohne Zeitplan"];

    /// <summary>The orders of the toolbar.</summary>
    public static readonly string[] Sorts = ["Nach Name", "Zuletzt geändert"];

    private readonly ListToolbar _toolbar = new("Profile durchsuchen", Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly InfoBar _lockNote = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("plus", "Neues Profil");
    private readonly Button _editButton = PageLayout.Button("edit", "Bearbeiten");
    private readonly Control _listView;
    private readonly ProfileForm _form = new();
    private List<CleanProfile> _profiles = [];

    public ProfilesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn("Profil", new GridLength(3, GridUnitType.Star), row => NameCell(Profile(row))),
            new TableColumn("Bereiche", new GridLength(1.3, GridUnitType.Star), row => AreasCell(Profile(row))),
            new TableColumn("Eigene Ordner", new GridLength(1, GridUnitType.Star), row => TableCells.Text(
                Profile(row).IncludeFolders.Count == 0 ? "–" : Texts.Count(Profile(row).IncludeFolders.Count, "Ordner", "Ordner"), muted: Profile(row).IncludeFolders.Count == 0)),
            new TableColumn("Zeitplan", new GridLength(1.6, GridUnitType.Star), row => ScheduleCell(Profile(row))),
            new TableColumn("Dieses Gerät", new GridLength(1.2, GridUnitType.Star), row => DeviceCell(Profile(row))),
        ], "Profile")
        {
            KeyOf = row => Profile(row).Id,
            EmptyText = "Kein Profil passt zur Suche oder zum Filter.",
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
            _message.Show("Dieses Profil gibt es nicht mehr.", InfoSeverity.Warning);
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
        ((IconLabel)_editButton.Content!).Text = editable ? "Bearbeiten" : "Ansehen";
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
            _message.Show("Das Profil wurde auf einem anderen Gerät gelöscht.", InfoSeverity.Info);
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
            ? Texts.Count(_profiles.Count, "Profil", "Profile")
            : $"{Ui.FormatCount(list.Count)} von {Texts.Count(_profiles.Count, "Profil", "Profilen")}";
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

        DataTable.AddBadge(cell, new Border { Child = new TextBlock { Text = "Eingebaut" } }.Themed("MatBadge.Soft"));
        return cell;
    }

    private static Control AreasCell(CleanProfile profile)
    {
        var count = Texts.Count(ProfileService.CleanersOf(profile).Count, "Bereich", "Bereiche");
        return TableCells.Pair(count, profile.IsDefault && profile.SelectedCleanerIds.Count == 0 ? "die Voreinstellungen" : "");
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
                new TextBlock { Text = profile.Quiet ? "leise – nur eine Mitteilung" : "mit Fenster", FontSize = MatTokens.Type.FsXs, Margin = new Thickness(22, 0, 0, 0) }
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
        var mark = new IconLabel { Icon = "check", Text = "Gewählt", IconSize = 14, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(mark, "Dieses Profil nehmen „Jetzt reinigen“, „Alles bereinigen“ und die intelligente Reinigung auf diesem Gerät.");
        return mark;
    }
}
