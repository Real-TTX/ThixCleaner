using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages;

/// <summary>
/// The create/update page of a cleaning profile (tabs Allgemein | Bereiche | Eigene Ordner | Ausnahmen | Zeitplan) with "Speichern", "Zurück" and –
/// with a gap – "Löschen" (never for "Standard": the business layer refuses too). Errors show at their field; <see cref="PageLayout.ShowError"/>
/// switches to its tab. The schedule shows its time only for "Täglich" / "Wöchentlich" and the weekday only for "Wöchentlich". The selection of
/// the other system (a profile is synced to every device) is kept as it is. Under the policy LockConfiguration the form is read-only.
/// </summary>
public sealed class ProfileForm : UserControl
{
    public const string GeneralTab = "general";
    public const string AreasTab = "areas";
    public const string FoldersTab = "folders";
    public const string ExclusionsTab = "exclusions";
    public const string ScheduleTab = "schedule";

    /// <summary>The kinds of schedule in the order of the choice.</summary>
    public static readonly IReadOnlyList<ScheduleKind> ScheduleKinds = [ScheduleKind.None, ScheduleKind.AtLogin, ScheduleKind.Daily, ScheduleKind.Weekly];

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab;
    private readonly TabItem _areasTab;
    private readonly TabItem _foldersTab;
    private readonly TabItem _exclusionsTab;
    private readonly TabItem _scheduleTab;

    private readonly TextBox _name = FormFields.TextBox();
    private readonly TextBox _description = FormFields.TextBox();
    private readonly MatFormField _nameField;
    private readonly CheckBox _thisDevice = FormFields.Check(T("Profil dieses Geräts", "Profile of this device"));
    private readonly CleanerTree _tree = new(Machine.Platform, scroll: false);
    private readonly TextBlock _areasCount = new();
    private readonly Button _defaultsButton = PageLayout.Button("refresh", T("Voreinstellungen wählen", "Choose the defaults"));
    private readonly RowsEditor<IncludeFolder> _folders;
    private readonly RowsEditor<string> _patterns;
    private readonly ComboBox _scheduleKind = new() { MinWidth = 220 };
    private readonly TimePicker _time = new() { ClockIdentifier = "24HourClock", MinuteIncrement = 5 };
    private readonly ComboBox _weekday = new() { MinWidth = 220 };
    private readonly CheckBox _quiet = FormFields.Check(T("Leise – kein Fenster, nur eine Mitteilung danach", "Quiet – no window, just a notification afterwards"));
    private readonly MatFormField _timeField;
    private readonly MatFormField _weekdayField;
    private readonly StackPanel _generalFields;
    private readonly StackPanel _areasFields;
    private readonly StackPanel _foldersFields;
    private readonly StackPanel _exclusionFields;
    private readonly StackPanel _scheduleFields;

    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _backButton = PageLayout.Back();
    private readonly Button _deleteButton = PageLayout.Delete();
    private CleanProfile? _profile;

    public ProfileForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Confirm = Confirmation.DialogFor(this);
        ChooseFolder = ChooseFolderAsync;
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_description, T("Beschreibung", "Description"));
        _description.AcceptsReturn = true;
        _description.TextWrapping = TextWrapping.Wrap;
        _description.MinHeight = 72;

        _nameField = FormFields.Field("Name", _name, nameof(ProfileInput.Name));
        _generalFields = FormFields.Column(
            _nameField,
            FormFields.Field(T("Beschreibung", "Description"), _description, nameof(ProfileInput.Description), T("Wofür das Profil gedacht ist – erscheint in der Liste.", "What the profile is meant for – shown in the list.")),
            FormFields.Field(T("Auf diesem Gerät", "On this device"), _thisDevice, nameof(AppSettings.DefaultProfileId),
                F("„Jetzt reinigen“ {0}, „Alles bereinigen“ und die intelligente Reinigung nehmen auf diesem Gerät dieses Profil. Die anderen Geräte wählen selbst.",
                    "“Clean now” {0}, “Clean all” and smart cleaning use this profile on this device. The other devices choose for themselves.", Ui.TrayPlace)));

        _areasCount.Themed("MatText.Muted");
        _areasCount.VerticalAlignment = VerticalAlignment.Center;
        _defaultsButton.Click += (_, _) => _tree.SelectedIds = [.. CleanerCatalog.Defaults(Machine.Platform).Select(cleaner => cleaner.Id)];
        _tree.SelectionChanged += (_, _) => ShowAreasCount();
        var areasHead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _defaultsButton, _areasCount } };
        _areasFields = FormFields.Column(
            Hint(F("Was dieses Profil auf {0} bereinigt. Die Auswahl für das andere System bleibt, wie sie ist – jedes Gerät nimmt seine.",
                "What this profile cleans on {0}. The choice for the other system stays as it is – each device takes its own.", Machine.IsMacOS ? "Macs" : Machine.IsLinux ? "Linux" : T("Windows-PCs", "Windows PCs"))),
            areasHead,
            FormFields.Field(T("Bereiche", "Areas"), _tree, nameof(ProfileInput.SelectedCleanerIds)));
        _areasFields.MaxWidth = 820;
        _areasFields.Spacing = 14;

        _folders = new RowsEditor<IncludeFolder>(T("Ordner hinzufügen", "Add folder"), FolderRow);
        _foldersFields = FormFields.Column(
            Hint(T("Eigene Ordner, die dieses Profil mit bereinigt – zum Beispiel alte Downloads. Nur Dateien, die zum Muster passen und älter als das " +
                   "Mindestalter sind; ob sie zuerst in die Sicherung kommen, legt „Reinigung & Sicherung“ in den Einstellungen fest. Ein Ordner, den es auf einem Gerät nicht gibt, wird dort übersprungen.",
                   "Folders of your own that this profile cleans as well – old downloads, for example. Only files that match the pattern and are older than the " +
                   "minimum age; whether they go into the backup first is set by “Cleaning & backup” in the settings. A folder that does not exist on a device is skipped there.")),
            FormFields.Field(T("Eigene Ordner", "Custom folders"), _folders, nameof(ProfileInput.IncludeFolders)));
        _foldersFields.MaxWidth = 820;
        _foldersFields.Spacing = 14;

        _patterns = new RowsEditor<string>(T("Muster hinzufügen", "Add pattern"), PatternRow);
        var globalExclusions = new Button { Content = new IconLabel { Icon = "external", Text = T("Globale Ausnahmen in den Einstellungen", "Global exclusions in the settings") } }.Themed("MatButton.Link");
        globalExclusions.Click += (_, _) => (Ui.WindowOf(this) as MainWindow)?.ShowSettings(SettingsPage.ExclusionsTab);
        _exclusionFields = FormFields.Column(
            Hint(F("Was dieses Profil nie entfernt – zusätzlich zu den globalen Ausnahmen. Ein Muster ohne Trennzeichen passt auf jeden Namen im Pfad " +
                   "(„*.kdbx“), eins mit Trennzeichen auf den ganzen Pfad („{0}“).",
                   "What this profile never removes – in addition to the global exclusions. A pattern without a separator matches any name in the path " +
                   "(“*.kdbx”), one with a separator the whole path (“{0}”).", Machine.IsMacOS ? "/Users/*/Projekte/*" : @"C:\Projekte\*")),
            FormFields.Field(T("Ausnahmen dieses Profils", "Exclusions of this profile"), _patterns, nameof(ProfileInput.ExcludePatterns)),
            globalExclusions);
        _exclusionFields.Spacing = 14;

        _scheduleKind.ItemsSource = ScheduleKinds.Select(Texts.Of).ToList();
        _scheduleKind.SelectionChanged += (_, _) => ShowScheduleFields();
        AutomationProperties.SetName(_scheduleKind, T("Zeitplan", "Schedule"));
        AutomationProperties.SetName(_time, T("Uhrzeit", "Time"));
        AutomationProperties.SetName(_weekday, T("Wochentag", "Weekday"));
        _weekday.ItemsSource = Texts.Weekdays.Select(Texts.Of).ToList();
        _timeField = FormFields.Field(T("Uhrzeit", "Time"), _time, "Time");
        _weekdayField = FormFields.Field(T("Wochentag", "Weekday"), _weekday, "Weekday");
        _scheduleFields = FormFields.Column(
            FormFields.Field(T("Wann", "When"), _scheduleKind, nameof(ProfileInput.Schedule)),
            _timeField,
            _weekdayField,
            _quiet,
            Hint(F("Zeitpläne laufen, solange ThixCleaner {0} läuft, ab der Anmeldung mit „Bei der Anmeldung starten“ (Einstellungen › Allgemein). " +
                   "Ist dort „Anwendung ins Tray minimieren“ aus, laufen sie nur, solange das Fenster offen ist. Eine verpasste " +
                   "Reinigung holt ThixCleaner nach dem Start einmal nach.",
                   "Schedules run while ThixCleaner runs {0}, from sign-in on with “Start at sign-in” (Settings › General). " +
                   "With “Minimize to tray” off there, they run only while the window is open. ThixCleaner makes up a missed " +
                   "cleaning once after the start.", Ui.TrayPlace)));

        _generalTab = PageLayout.Tab(T("Allgemein", "General"), _generalFields);
        _areasTab = PageLayout.Tab(T("Bereiche", "Areas"), _areasFields);
        _foldersTab = PageLayout.Tab(T("Eigene Ordner", "Custom folders"), _foldersFields);
        _exclusionsTab = PageLayout.Tab(T("Ausnahmen", "Exclusions"), _exclusionFields);
        _scheduleTab = PageLayout.Tab(T("Zeitplan", "Schedule"), _scheduleFields);
        foreach (var tab in new[] { _generalTab, _areasTab, _foldersTab, _exclusionsTab, _scheduleTab })
        {
            _tabs.Items.Add(tab);
        }

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) => Save();
        _backButton.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _tabs,
            new ActionBar { Children = { _saveButton, _backButton, _deleteButton } });
    }

    /// <summary>The form was left (with what to say on the list, or null).</summary>
    public event EventHandler<string?>? Closed;

    /// <summary>Asks before the deletion (the dialog; tests answer themselves).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    /// <summary>"Ordner wählen…": the folder dialog (null: cancelled; tests answer themselves).</summary>
    public Func<Task<string?>> ChooseFolder { get; set; }

    /// <summary>The profile being changed (null: a new one).</summary>
    public Guid? ProfileId => _profile?.Id;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public TextBox NameBox => _name;

    public MatFormField NameField => _nameField;

    public TextBox DescriptionBox => _description;

    public CheckBox ThisDeviceBox => _thisDevice;

    public CleanerTree Tree => _tree;

    public RowsEditor<IncludeFolder> Folders => _folders;

    public RowsEditor<string> Patterns => _patterns;

    public ComboBox ScheduleKindBox => _scheduleKind;

    public TimePicker TimeBox => _time;

    public ComboBox WeekdayBox => _weekday;

    public CheckBox QuietBox => _quiet;

    public MatFormField TimeField => _timeField;

    public MatFormField WeekdayField => _weekdayField;

    public Button SaveButton => _saveButton;

    public Button BackButton => _backButton;

    public Button DeleteButton => _deleteButton;

    /// <summary>Fills the form: a new profile (null) or a saved one, on a tab (<see cref="GeneralTab"/> …).</summary>
    public void Load(CleanProfile? profile, string? tab = null)
    {
        _profile = profile;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        var editable = AccessGuard.CanEditConfiguration;
        _title.Text = profile is null ? T("Neues Profil", "New profile") : F("Profil „{0}“", "Profile “{0}”", profile.Name);
        _subtitle.Text = profile switch
        {
            null => T("Wähle aus, was das Profil bereinigt, und ob es von selbst läuft.", "Choose what the profile cleans and whether it runs by itself."),
            { IsDefault: true } => T("Das eingebaute Profil – es kann nicht umbenannt oder gelöscht werden. Ohne eigene Auswahl sind es die Voreinstellungen.",
                "The built-in profile – it can’t be renamed or deleted. Without a choice of its own, it uses the defaults."),
            _ => $"{Texts.Count(ProfileService.CleanersOf(profile).Count, T("Bereich", "area"), T("Bereiche", "areas"))} · {Texts.Of(profile.Schedule)}",
        };
        _name.Text = profile?.Name ?? "";
        _name.IsEnabled = profile is not { IsDefault: true };
        _nameField.Hint = profile is { IsDefault: true } ? T("„Standard“ behält seinen Namen auf allen Geräten.", "“Standard” keeps its name on all devices.") : null;
        _description.Text = profile?.Description ?? "";
        _thisDevice.IsChecked = profile is not null && ProfileService.ForThisDevice().Id == profile.Id;
        _tree.SelectedIds = profile switch
        {
            null => [.. CleanerCatalog.Defaults(Machine.Platform).Select(cleaner => cleaner.Id)],
            _ => [.. ProfileService.CleanersOf(profile).Select(cleaner => cleaner.Id)],
        };
        _folders.Values = profile?.IncludeFolders ?? [];
        _patterns.Values = profile?.ExcludePatterns ?? [];
        var schedule = profile?.Schedule ?? new Schedule();
        _scheduleKind.SelectedIndex = Math.Max(0, ScheduleKinds.ToList().IndexOf(schedule.Kind));
        _time.SelectedTime = schedule.Time.ToTimeSpan();
        _weekday.SelectedIndex = Math.Max(0, Texts.Weekdays.ToList().IndexOf(schedule.Weekday));
        _quiet.IsChecked = profile?.Quiet ?? false;
        ShowScheduleFields();
        ShowAreasCount();

        foreach (var fields in new Control[] { _generalFields, _areasFields, _foldersFields, _exclusionFields, _scheduleFields })
        {
            fields.IsEnabled = editable;
        }

        _saveButton.IsVisible = editable;
        _deleteButton.IsVisible = editable && profile is { IsDefault: false };
        if (!editable)
        {
            _message.Show(Texts.LockedConfiguration, InfoSeverity.Info);
        }

        SelectTab(tab);
        if (editable && profile is null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _name.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    public void SelectTab(string? tab) => _tabs.SelectedItem = tab switch
    {
        AreasTab => _areasTab,
        FoldersTab => _foldersTab,
        ExclusionsTab => _exclusionsTab,
        ScheduleTab => _scheduleTab,
        _ => _generalTab,
    };

    /// <summary>What the form says now (the cleaners of the other system kept as they were).</summary>
    public ProfileInput Read()
    {
        var kind = ScheduleKinds[Math.Clamp(_scheduleKind.SelectedIndex, 0, ScheduleKinds.Count - 1)];
        var time = _time.SelectedTime ?? new TimeSpan(12, 0, 0);
        return new ProfileInput
        {
            Name = _name.Text ?? "",
            Description = _description.Text ?? "",
            SelectedCleanerIds = SelectedCleanerIds(),
            IncludeFolders = [.. _folders.Values.Where(folder => !string.IsNullOrWhiteSpace(folder.Path))],
            ExcludePatterns = _patterns.Values,
            Schedule = new Schedule
            {
                Kind = kind,
                Time = Texts.HasTime(kind) ? TimeOnly.FromTimeSpan(time) : _profile?.Schedule.Time ?? new TimeOnly(12, 0),
                Weekday = kind == ScheduleKind.Weekly ? Texts.Weekdays[Math.Clamp(_weekday.SelectedIndex, 0, 6)] : _profile?.Schedule.Weekday ?? DayOfWeek.Monday,
            },
            Quiet = kind != ScheduleKind.None && _quiet.IsChecked == true,
        };
    }

    /// <summary>"Speichern": creates or updates the profile, then whether it is this device's profile; false when the business layer refused.</summary>
    public bool Save()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            var saved = _profile is { } existing ? ProfileService.Update(existing.Id, Read()) : ProfileService.Create(Read());
            _profile = saved;
            ApplyThisDevice(saved);
            Closed?.Invoke(this, F("Das Profil „{0}“ ist gespeichert.", "The profile “{0}” is saved.", saved.Name));
            return true;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return false;
        }
    }

    /// <summary>"Löschen" (after the question).</summary>
    public async Task DeleteAsync()
    {
        if (_profile is not { } profile)
        {
            return;
        }

        var question = new Confirmation(T("Profil löschen?", "Delete profile?"),
            F("Das Profil „{0}“ wird auf allen deinen Geräten gelöscht", "The profile “{0}” is deleted on all your devices", profile.Name) +
            (profile.Schedule.Kind == ScheduleKind.None ? "." : F(", sein Zeitplan ({0}) endet.", ", its schedule ({0}) ends.", Texts.Of(profile.Schedule))) +
            T(" Der Verlauf und die Sicherungen seiner Reinigungen bleiben.", " The history and the backups of its cleanings stay."),
            T("Löschen", "Delete"), IsDestructive: true);
        if (!await Confirm(question))
        {
            return;
        }

        try
        {
            ProfileService.Delete(profile.Id);
            Closed?.Invoke(this, F("Das Profil „{0}“ ist gelöscht.", "The profile “{0}” is deleted.", profile.Name));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception);
        }
    }

    /// <summary>
    /// The ids to save: the tree's choice on this system, and what the profile has for the other one. "Standard" without its own selection stays
    /// so (the catalog's defaults) while the tree shows exactly the defaults; once it differs, the other system keeps its defaults.
    /// </summary>
    private IReadOnlyList<string> SelectedCleanerIds()
    {
        var platform = Machine.Platform;
        var own = _tree.AllIds.ToHashSet(StringComparer.Ordinal);
        var chosen = _tree.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var ordered = CleanerCatalog.For(platform).Select(cleaner => cleaner.Id).Where(chosen.Contains);
        if (_profile is { IsDefault: true, SelectedCleanerIds.Count: 0 })
        {
            var defaults = CleanerCatalog.Defaults(platform).Select(cleaner => cleaner.Id).ToHashSet(StringComparer.Ordinal);
            if (defaults.SetEquals(chosen))
            {
                return [];
            }

            var others = Enum.GetValues<OsPlatform>().Where(other => other != platform);
            return [.. others.SelectMany(CleanerCatalog.Defaults).Select(cleaner => cleaner.Id).Where(id => !own.Contains(id)).Distinct(), .. ordered];
        }

        var kept = _profile?.SelectedCleanerIds.Where(id => !own.Contains(id)) ?? [];
        return [.. kept, .. ordered];
    }

    private void ApplyThisDevice(CleanProfile saved)
    {
        var current = SettingsService.Get().DefaultProfileId;
        var isThis = ProfileService.ForThisDevice().Id == saved.Id;
        if (_thisDevice.IsChecked == true && !isThis)
        {
            SettingsService.Update(settings => settings with { DefaultProfileId = saved.IsDefault ? null : saved.Id });
        }
        else if (_thisDevice.IsChecked != true && current == saved.Id)
        {
            SettingsService.Update(settings => settings with { DefaultProfileId = null });
        }
    }

    private void ShowScheduleFields()
    {
        var kind = ScheduleKinds[Math.Clamp(_scheduleKind.SelectedIndex, 0, ScheduleKinds.Count - 1)];
        _timeField.IsVisible = Texts.HasTime(kind);
        _weekdayField.IsVisible = kind == ScheduleKind.Weekly;
        _quiet.IsVisible = kind != ScheduleKind.None;
    }

    private void ShowAreasCount()
    {
        var count = _tree.SelectedIds.Count;
        _areasCount.Text = F("{0} von {1} ausgewählt", "{0} of {1} selected", Ui.FormatCount(count), Texts.Count(_tree.AllIds.Count, T("Bereich", "area"), T("Bereichen", "areas")));
    }

    private static TextBlock Hint(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) }.Themed("MatText.Muted");

    private EditorRow<IncludeFolder> FolderRow(IncludeFolder? folder)
    {
        var path = FormFields.TextBox(Machine.IsLinux ? T("/home/name/Ordner", "/home/name/folder") : Machine.IsMacOS ? T("/Users/name/Ordner", "/Users/name/Folder") : T(@"C:\Pfad\zum\Ordner", @"C:\Path\to\Folder"), mono: true);
        path.Text = folder?.Path ?? "";
        AutomationProperties.SetName(path, T("Ordner", "Folder"));
        var browse = PageLayout.Button("folder-open", T("Wählen…", "Choose…"));
        browse.Click += async (_, _) =>
        {
            if (await ChooseFolder() is { Length: > 0 } chosen)
            {
                path.Text = chosen;
            }
        };
        var pattern = FormFields.TextBox("*", mono: true);
        pattern.Text = folder?.Pattern ?? "*";
        pattern.Width = 160;
        AutomationProperties.SetName(pattern, T("Muster", "Pattern"));
        var minAge = new NumericUpDown { Minimum = 0, Maximum = 3650, Increment = 1, FormatString = "0", Value = folder?.MinAgeDays ?? 0, Width = 130 };
        AutomationProperties.SetName(minAge, T("Mindestalter in Tagen", "Minimum age in days"));
        var subfolders = new CheckBox { Content = T("Mit Unterordnern", "With subfolders"), IsChecked = folder?.Subfolders ?? true, VerticalAlignment = VerticalAlignment.Center };

        var first = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        first.Children.Add(path);
        Grid.SetColumn(browse, 1);
        first.Children.Add(browse);
        var second = new WrapPanel { Orientation = Orientation.Horizontal };
        second.Children.Add(Labelled(T("Muster", "Pattern"), pattern));
        second.Children.Add(Labelled(T("Älter als", "Older than"), minAge, T("Tage", "days")));
        second.Children.Add(subfolders);
        var card = new Border { Child = new StackPanel { Spacing = 10, Children = { first, second } }, Padding = new Thickness(14, 12) }.Themed("MatCard");
        return new EditorRow<IncludeFolder>(card, () => new IncludeFolder
        {
            Path = path.Text ?? "",
            Pattern = pattern.Text ?? "",
            Subfolders = subfolders.IsChecked == true,
            MinAgeDays = (int)(minAge.Value ?? 0),
        });
    }

    private static StackPanel Labelled(string label, Control control, string? after = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
        panel.Children.Add(control);
        if (after is not null)
        {
            panel.Children.Add(new TextBlock { Text = after, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted"));
        }

        return panel;
    }

    private static EditorRow<string> PatternRow(string? pattern)
    {
        var box = FormFields.TextBox(Machine.IsMacOS ? T("*.kdbx oder /Users/*/Projekte/*", "*.kdbx or /Users/*/Projekte/*") : T(@"*.kdbx oder C:\Projekte\*", @"*.kdbx or C:\Projekte\*"), mono: true);
        box.Text = pattern ?? "";
        AutomationProperties.SetName(box, T("Muster", "Pattern"));
        return new EditorRow<string>(box, () => box.Text ?? "");
    }

    private async Task<string?> ChooseFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return null;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner für das Profil wählen", "Choose a folder for the profile"), AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
