using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;
using ThixCleaner.Pages;
using ThixCleaner.Pages.Settings;

namespace ThixCleaner.Tests;

/// <summary>
/// "Profile" and the settings of the cleaning, driven like a person would (headless): a profile created, changed and deleted in its form with the
/// errors at their field (and the form switching to the tab of the field), "Standard" protected and following the defaults, the cleaners of the
/// other system kept, the schedule showing only what applies; exclusions and cookies created, changed and deleted in the settings (the domain
/// reduced); the backup mode and the limits saved, "Alle Sicherungen löschen"; this device's profile and the smart cleaning; the policies
/// LockConfiguration and RequireBackup in every view and in the business layer; the Mac demo.
/// </summary>
public sealed class ProfileSettingsTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static MatFormField FieldOf(Control root, string name) =>
        root.GetVisualDescendants().OfType<MatFormField>().Single(field => FormErrors.GetField(field) == name);

    private static IReadOnlyList<string> Names(ProfilesPage page) => [.. page.Profiles.Select(profile => profile.Name)];

    [AvaloniaFact]
    public void A_profile_is_created_changed_and_deleted_in_its_form_and_errors_show_at_their_field()
    {
        using var data = HistoryTests.Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        window.Show(Section.Profiles);
        PageDriver.Settle(window);
        var page = window.ProfilesPage;
        Assert.Equal(["Standard", SampleData.ThoroughProfile, SampleData.BrowserProfile], Names(page));
        Assert.Equal("3 Profile", page.CountText.Text);
        Assert.False(page.LockNote.IsVisible);
        Assert.False(page.EditButton.IsEnabled);
        page.Toolbar.FilterIndex = 1;
        Assert.Equal([SampleData.ThoroughProfile, SampleData.BrowserProfile], Names(page));
        page.Toolbar.FilterIndex = 2;
        Assert.Equal(["Standard"], Names(page));
        Assert.Equal("1 von 3 Profilen", page.CountText.Text);
        page.Toolbar.FilterIndex = 0;
        page.Toolbar.Search.Text = "browser";
        PageDriver.Settle(window);
        Assert.Equal([SampleData.BrowserProfile], Names(page));
        page.Toolbar.Search.Text = "";
        PageDriver.Settle(window);

        // a new profile: the name is missing
        Click(page.NewButton);
        PageDriver.Settle(window);
        var form = page.Form;
        Assert.Same(form, page.Content);
        Assert.False(form.DeleteButton.IsVisible);
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Equal("Bitte einen Namen für das Profil angeben.", form.NameField.Error);

        // a folder of the system: the error is at the own folders, the form shows their tab
        form.NameBox.Text = "Abends";
        form.Tree.SelectedIds = ["win.system.temp", "browser.edge.cache"];
        form.Folders.AddRow(new IncludeFolder { Path = @"C:\Windows\System32", Pattern = "*.log" });
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Equal(2, form.Tabs.SelectedIndex);
        Assert.Contains("Systemordner", FieldOf(form, nameof(ProfileInput.IncludeFolders)).Error, StringComparison.Ordinal);

        var downloads = Machine.Paths[KnownFolder.Downloads]!;
        form.Folders.Values = [new IncludeFolder { Path = downloads + "\\", Pattern = "*.part", MinAgeDays = 7, Subfolders = false }];
        form.Patterns.Values = ["*.kdbx", " ", "*.KDBX"];
        form.ScheduleKindBox.SelectedIndex = ProfileForm.ScheduleKinds.ToList().IndexOf(ScheduleKind.Weekly);
        form.TimeBox.SelectedTime = new TimeSpan(21, 30, 0);
        form.WeekdayBox.SelectedIndex = Texts.Weekdays.ToList().IndexOf(DayOfWeek.Friday);
        form.QuietBox.IsChecked = true;
        form.ThisDeviceBox.IsChecked = true;
        PageDriver.Save(window, "profile-new");
        Assert.True(form.Save());
        PageDriver.Settle(window);
        Assert.NotSame(form, page.Content);
        Assert.Equal("Das Profil „Abends“ ist gespeichert.", page.Message.Text);
        var saved = ProfileService.List().Single(profile => profile.Name == "Abends");
        Assert.Equal(new[] { "browser.edge.cache", "win.system.temp" }, saved.SelectedCleanerIds.Order());
        Assert.Equal(new Schedule { Kind = ScheduleKind.Weekly, Time = new TimeOnly(21, 30), Weekday = DayOfWeek.Friday }, saved.Schedule);
        Assert.True(saved.Quiet);
        var folder = Assert.Single(saved.IncludeFolders);
        Assert.Equal((MachinePath.Normalize(downloads), "*.part", 7, false), (folder.Path, folder.Pattern, folder.MinAgeDays, folder.Subfolders));
        Assert.Equal(["*.kdbx"], saved.ExcludePatterns);
        Assert.Equal(saved.Id, ProfileService.ForThisDevice().Id);
        Assert.Contains("Abends", Names(page));

        // changed: "Bei der Anmeldung" keeps the time it had
        page.ShowProfile(saved.Id, ProfileForm.ScheduleTab);
        PageDriver.Settle(window);
        Assert.True(form.DeleteButton.IsVisible);
        Assert.True(form.ThisDeviceBox.IsChecked);
        Assert.Equal(21, form.TimeBox.SelectedTime!.Value.Hours);
        form.ScheduleKindBox.SelectedIndex = ProfileForm.ScheduleKinds.ToList().IndexOf(ScheduleKind.AtLogin);
        form.DescriptionBox.Text = "Nach Feierabend";
        form.ThisDeviceBox.IsChecked = false;
        Assert.True(form.Save());
        var changed = ProfileService.Get(saved.Id)!;
        Assert.Equal((ScheduleKind.AtLogin, new TimeOnly(21, 30), "Nach Feierabend"), (changed.Schedule.Kind, changed.Schedule.Time, changed.Description));
        Assert.Null(SettingsService.Get().DefaultProfileId);

        // a name that is taken
        page.ShowNewProfile();
        form.NameBox.Text = "gründlich";
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Equal("Ein Profil „gründlich“ gibt es schon.", form.NameField.Error);

        // deleted after a question
        page.ShowProfile(saved.Id);
        var questions = new List<Confirmation>();
        form.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        PageDriver.Complete(form.DeleteAsync());
        PageDriver.Settle(window);
        var asked = Assert.Single(questions);
        Assert.True(asked.IsDestructive);
        Assert.Contains("auf allen deinen Geräten", asked.Message, StringComparison.Ordinal);
        Assert.Contains("Bei der Anmeldung", asked.Message, StringComparison.Ordinal);
        Assert.Null(ProfileService.Get(saved.Id));
        Assert.Equal("Das Profil „Abends“ ist gelöscht.", page.Message.Text);
        Assert.DoesNotContain("Abends", Names(page));
        window.Close();
    }

    [AvaloniaFact]
    public void Standard_cannot_be_deleted_or_renamed_and_follows_the_defaults_until_it_has_a_selection_of_its_own()
    {
        using var data = HistoryTests.Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        window.Show(Section.Profiles);
        var page = window.ProfilesPage;
        page.ShowProfile(ProfileService.DefaultProfileId, ProfileForm.AreasTab);
        PageDriver.Settle(window);
        var form = page.Form;
        Assert.False(form.DeleteButton.IsVisible);
        Assert.False(form.NameBox.IsEnabled);
        var defaults = CleanerCatalog.Defaults(OsPlatform.Windows).Select(cleaner => cleaner.Id).ToHashSet();
        Assert.True(defaults.SetEquals(form.Tree.SelectedIds));
        PageDriver.Save(window, "profile-standard-areas");

        // saved as it is: still the defaults of the catalog (no selection of its own)
        form.NameBox.Text = "Anders";
        Assert.True(form.Save());
        var standard = ProfileService.EnsureDefault();
        Assert.Equal(("Standard", 0), (standard.Name, standard.SelectedCleanerIds.Count));

        // a selection of its own on Windows: the Mac keeps its defaults
        page.ShowProfile(ProfileService.DefaultProfileId);
        var chosen = defaults.Skip(1).ToList();
        form.Tree.SelectedIds = chosen;
        Assert.True(form.Save());
        standard = ProfileService.EnsureDefault();
        Assert.True(chosen.ToHashSet().SetEquals(ProfileService.CleanersOf(standard).Select(cleaner => cleaner.Id)));
        var macOnly = CleanerCatalog.Defaults(OsPlatform.MacOS).Select(cleaner => cleaner.Id).Where(id => CleanerCatalog.ById(id, OsPlatform.Windows) is null).ToList();
        Assert.NotEmpty(macOnly);
        Assert.All(macOnly, id => Assert.Contains(id, standard.SelectedCleanerIds));

        Assert.Throws<BusinessException>(() => ProfileService.Delete(ProfileService.DefaultProfileId));
        window.Close();
    }

    [AvaloniaFact]
    public void A_profile_keeps_the_cleaners_of_the_other_system_and_the_schedule_shows_only_what_applies()
    {
        using var data = HistoryTests.Demo(OsPlatform.Windows);
        var both = ProfileService.Create(new ProfileInput { Name = "Beide", SelectedCleanerIds = ["win.system.temp", "mac.system.caches", "browser.edge.cache"] });
        var window = PageDriver.Open();
        window.Show(Section.Profiles);
        var page = window.ProfilesPage;
        page.ShowProfile(both.Id, ProfileForm.AreasTab);
        var form = page.Form;
        Assert.DoesNotContain("mac.system.caches", form.Tree.AllIds);
        Assert.Contains("win.system.temp", form.Tree.SelectedIds);
        form.Tree.SelectedIds = ["browser.edge.cache"];
        Assert.True(form.Save());
        Assert.Equal(["mac.system.caches", "browser.edge.cache"], ProfileService.Get(both.Id)!.SelectedCleanerIds);

        page.ShowNewProfile();
        form.SelectTab(ProfileForm.ScheduleTab);
        PageDriver.Settle(window);
        var expected = new (ScheduleKind Kind, bool Time, bool Weekday, bool Quiet)[]
        {
            (ScheduleKind.None, false, false, false),
            (ScheduleKind.AtLogin, false, false, true),
            (ScheduleKind.Daily, true, false, true),
            (ScheduleKind.Weekly, true, true, true),
        };
        foreach (var (kind, time, weekday, quiet) in expected)
        {
            form.ScheduleKindBox.SelectedIndex = ProfileForm.ScheduleKinds.ToList().IndexOf(kind);
            Assert.Equal((time, weekday, quiet), (form.TimeField.IsVisible, form.WeekdayField.IsVisible, form.QuietBox.IsVisible));
        }

        PageDriver.Save(window, "profile-schedule");

        // "Kein Zeitplan" is never quiet, whatever the switch said
        form.NameBox.Text = "Ohne";
        form.QuietBox.IsChecked = true;
        form.ScheduleKindBox.SelectedIndex = 0;
        Assert.False(form.Read().Quiet);
        window.Close();
    }

    [AvaloniaFact]
    public void Exclusions_are_created_changed_and_deleted_in_the_settings_with_the_errors_at_their_field()
    {
        using var data = new TestData();
        var window = PageDriver.Open();
        window.ShowSettings(SettingsPage.ExclusionsTab);
        PageDriver.Settle(window);
        var view = window.SettingsPage.ExclusionsView;
        Assert.Empty(view.Rules);
        Assert.StartsWith("Noch keine Ausnahme", view.Table.EmptyText, StringComparison.Ordinal);

        Click(view.NewButton);
        PageDriver.Settle(window);
        Assert.True(view.IsFormShown);
        var form = view.Form;
        Assert.False(form.DeleteButton.IsVisible);
        form.KindBox.SelectedIndex = ExclusionForm.Kinds.ToList().IndexOf(ExclusionKind.Pattern);
        Assert.False(form.BrowseButton.IsVisible);
        form.ValueBox.Text = "*";
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Contains("alles ausnehmen", form.ValueField.Error, StringComparison.Ordinal);
        form.ValueBox.Text = "*.kdbx";
        form.NoteBox.Text = "Passwörter";
        Assert.True(form.Save());
        PageDriver.Settle(window);
        Assert.False(view.IsFormShown);
        Assert.Equal("Die Ausnahme „*.kdbx“ ist gespeichert.", view.Message.Text);

        // a folder: a whole path, chosen with "Wählen…"
        view.ShowNewRule();
        form.KindBox.SelectedIndex = ExclusionForm.Kinds.ToList().IndexOf(ExclusionKind.Folder);
        Assert.True(form.BrowseButton.IsVisible);
        form.ValueBox.Text = "Projekte";
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Contains("vollständigen Pfad", form.ValueField.Error, StringComparison.Ordinal);
        form.Choose = _ => Task.FromResult<string?>(@"D:\Daten\Projekte\");
        Click(form.BrowseButton);
        PageDriver.Settle(window);
        Assert.Equal(@"D:\Daten\Projekte\", form.ValueBox.Text);
        Assert.True(form.Save());
        PageDriver.Settle(window);
        Assert.Equal(2, view.Rules.Count);
        Assert.Contains(view.Rules, rule => rule.Value == MachinePath.Normalize(@"D:\Daten\Projekte"));
        Assert.Equal("2 Ausnahmen", view.CountText.Text);
        view.Toolbar.FilterIndex = 3;
        Assert.Equal("*.kdbx", Assert.Single(view.Rules).Value);
        Assert.Equal("1 von 2 Ausnahmen", view.CountText.Text);
        view.Toolbar.FilterIndex = 0;
        PageDriver.Save(window, "settings-exclusions");

        // changed, then deleted after a question
        var pattern = ExclusionService.List().Single(rule => rule.Kind == ExclusionKind.Pattern);
        view.ShowRule(pattern.Id);
        Assert.True(form.DeleteButton.IsVisible);
        form.NoteBox.Text = "KeePass";
        Assert.True(form.Save());
        Assert.Equal("KeePass", ExclusionService.Get(pattern.Id)!.Note);
        view.ShowRule(pattern.Id);
        var questions = new List<Confirmation>();
        form.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        PageDriver.Complete(form.DeleteAsync());
        PageDriver.Settle(window);
        Assert.True(Assert.Single(questions).IsDestructive);
        Assert.Null(ExclusionService.Get(pattern.Id));
        Assert.Single(view.Rules);
        Assert.Equal("Die Ausnahme „*.kdbx“ ist gelöscht.", view.Message.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Cookies_are_kept_with_the_domain_reduced_and_changed_and_deleted_in_the_settings()
    {
        using var data = new TestData();
        var window = PageDriver.Open();
        window.ShowSettings(SettingsPage.CookiesTab);
        PageDriver.Settle(window);
        var view = window.SettingsPage.CookiesView;
        Assert.Empty(view.Keeps);
        view.ShowNewKeep();
        var form = view.Form;
        form.DomainBox.Text = "https://www.GitHub.com/login";
        PageDriver.Settle(window);
        Assert.Equal("Gespeichert wird „github.com“ – mit allen Subdomains (*.github.com).", form.DomainField.Hint);
        PageDriver.Save(window, "settings-cookie");
        Assert.True(form.Save());
        PageDriver.Settle(window);
        Assert.Equal("github.com", Assert.Single(view.Keeps).Domain);
        Assert.Equal("Die Cookies von github.com bleiben.", view.Message.Text);

        view.ShowNewKeep();
        form.DomainBox.Text = "GITHUB.com";
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Equal("Die Cookies von github.com werden schon behalten.", form.DomainField.Error);
        form.DomainBox.Text = "kein domain";
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Contains("keine gültige Domain", form.DomainField.Error, StringComparison.Ordinal);
        form.DomainBox.Text = "sparkasse.de";
        form.NoteBox.Text = "Online-Banking";
        Assert.True(form.Save());
        PageDriver.Settle(window);
        Assert.Equal(["github.com", "sparkasse.de"], view.Keeps.Select(keep => keep.Domain));
        view.Toolbar.FilterIndex = 1;
        Assert.Equal("sparkasse.de", Assert.Single(view.Keeps).Domain);
        view.Toolbar.FilterIndex = 0;

        var github = CookieKeepService.List().Single(keep => keep.Domain == "github.com");
        view.ShowKeep(github.Id);
        form.NoteBox.Text = "Angemeldet bleiben";
        Assert.True(form.Save());
        Assert.Equal("Angemeldet bleiben", CookieKeepService.Get(github.Id)!.Note);
        view.ShowKeep(github.Id);
        form.Confirm = _ => Task.FromResult(true);
        PageDriver.Complete(form.DeleteAsync());
        PageDriver.Settle(window);
        Assert.Equal("sparkasse.de", Assert.Single(view.Keeps).Domain);
        Assert.False(CookieKeepService.IsKept("api.github.com"));
        window.Close();
    }

    [AvaloniaFact]
    public void The_backup_mode_and_the_limits_are_saved_and_all_backups_go_after_a_question()
    {
        using var data = HistoryTests.Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        window.ShowSettings(SettingsPage.BackupTab);
        PageDriver.Settle(window);
        var view = window.SettingsPage.BackupView;
        Assert.Equal(0, view.ModeList.SelectedIndex);
        Assert.True(view.ModeList.IsEnabled);
        Assert.False(view.ModeLock.IsVisible);
        Assert.Equal(7m, view.RetentionBox.Value);
        Assert.Equal(10m, view.MaxSizeBox.Value);

        view.ModeList.SelectedIndex = BackupSettingsView.Modes.ToList().IndexOf(BackupMode.Important);
        view.RetentionBox.Value = 14;
        view.MaxSizeBox.Value = 20.5m;
        view.ConfirmSwitch.IsChecked = false;
        view.CloseBrowsersBox.SelectedIndex = 1;
        PageDriver.Settle(window);
        var settings = SettingsService.Get();
        Assert.Equal(BackupMode.Important, settings.BackupMode);
        Assert.Equal(BackupMode.Important, AccessGuard.EffectiveBackupMode);
        Assert.Equal(14, settings.BackupRetentionDays);
        Assert.Equal((long)(20.5 * AppSettings.GigaByte), settings.BackupMaxBytes);
        Assert.False(settings.ConfirmBeforeCleaning);
        Assert.Equal(BrowserCloseMode.Skip, settings.CloseBrowsers);

        // the control keeps the range; the business layer refuses what is outside it anyway
        view.RetentionBox.Value = 400;
        PageDriver.Settle(window);
        Assert.InRange(SettingsService.Get().BackupRetentionDays, SettingsService.MinRetentionDays, SettingsService.MaxRetentionDays);
        Assert.Equal(SettingsService.Get().BackupRetentionDays, (int)view.RetentionBox.Value!.Value);
        var refused = Assert.Throws<BusinessException>(() => SettingsService.Update(current => current with { BackupRetentionDays = 0 }));
        Assert.Equal(nameof(AppSettings.BackupRetentionDays), refused.Field);

        // the backups there are now, and all of them deleted after a question
        Assert.Equal(Ui.FormatSize(BackupService.TotalBytes()), view.BackupsValue.Text);
        Assert.True(view.DeleteAllButton.IsVisible);
        PageDriver.Save(window, "settings-backup");
        var questions = new List<Confirmation>();
        view.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(true);
        };
        PageDriver.Complete(view.DeleteAllBackupsAsync());
        PageDriver.Settle(window);
        var asked = Assert.Single(questions);
        Assert.True(asked.IsDestructive);
        Assert.StartsWith("5 Sicherungen", asked.Message, StringComparison.Ordinal);
        Assert.Equal(0, HistoryService.Totals().BackupBytes);
        Assert.False(view.DeleteAllButton.IsVisible);
        Assert.Equal("0 B", view.BackupsValue.Text);
        Assert.StartsWith("5 Sicherungen gelöscht", view.Message.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void The_schedule_tab_sets_this_devices_profile_and_the_smart_cleaning_and_leads_to_the_profiles()
    {
        using var data = HistoryTests.Demo(OsPlatform.Windows);
        var window = PageDriver.Open();
        window.ShowSettings(SettingsPage.ScheduleTab);
        PageDriver.Settle(window);
        var view = window.SettingsPage.ScheduleView;
        Assert.Equal("Standard", view.ProfileBox.SelectedItem);
        Assert.Contains("Gründlich Sonntags um 10:00 · leise", view.ScheduleLines);
        Assert.Contains("Nur Browser Täglich um 07:00 · leise", view.ScheduleLines);

        var thorough = ProfileService.List().Single(profile => profile.Name == SampleData.ThoroughProfile);
        view.ProfileBox.SelectedItem = SampleData.ThoroughProfile;
        PageDriver.Settle(window);
        Assert.Equal(thorough.Id, SettingsService.Get().DefaultProfileId);
        Assert.Equal(thorough.Id, ProfileService.ForThisDevice().Id);
        view.ProfileBox.SelectedItem = "Standard";
        PageDriver.Settle(window);
        Assert.Null(SettingsService.Get().DefaultProfileId);

        Assert.True(view.ThresholdRow.IsVisible);
        view.ThresholdBox.Value = 2048;
        view.SmartSwitch.IsChecked = false;
        PageDriver.Settle(window);
        Assert.Equal((false, 2048), (SettingsService.Get().SmartCleaning, SettingsService.Get().SmartCleaningThresholdMegabytes));
        Assert.False(view.ThresholdRow.IsVisible);

        Click(view.ProfilesButton);
        PageDriver.Settle(window);
        Assert.Equal(Section.Profiles, window.CurrentSection);
        window.Close();
    }

    [AvaloniaFact]
    public void The_policies_lock_every_view_and_the_business_layer_refuses_too()
    {
        using var data = HistoryTests.Demo(OsPlatform.Windows);
        SettingsService.Update(settings => settings with { BackupMode = BackupMode.None });
        AccessPolicy.UsePolicyReaderForTests(name => name is "LockConfiguration" or "RequireBackup");
        var window = PageDriver.Open();

        // Profile: only to look at
        window.Show(Section.Profiles);
        PageDriver.Settle(window);
        var profiles = window.ProfilesPage;
        Assert.False(profiles.NewButton.IsVisible);
        Assert.True(profiles.LockNote.IsVisible);
        Assert.Equal("Ansehen", ((IconLabel)profiles.EditButton.Content!).Text);
        var thorough = ProfileService.List().Single(profile => profile.Name == SampleData.ThoroughProfile);
        profiles.ShowProfile(thorough.Id);
        PageDriver.Settle(window);
        var form = profiles.Form;
        Assert.False(form.SaveButton.IsVisible);
        Assert.False(form.DeleteButton.IsVisible);
        Assert.Contains("LockConfiguration", form.Message.Text, StringComparison.Ordinal);
        Assert.False(form.NameBox.IsEffectivelyEnabled);
        Assert.False(form.Save());

        // the settings: the backup mode fixed with its reason, the rest read-only; deleting backups stays possible
        window.ShowSettings(SettingsPage.BackupTab);
        PageDriver.Settle(window);
        var backup = window.SettingsPage.BackupView;
        Assert.Equal(BackupSettingsView.Modes.ToList().IndexOf(BackupMode.All), backup.ModeList.SelectedIndex);
        Assert.False(backup.ModeList.IsEnabled);
        Assert.True(backup.ModeLock.IsVisible);
        Assert.Contains("RequireBackup", backup.ModeLock.Text, StringComparison.Ordinal);
        Assert.False(backup.RetentionBox.IsEnabled);
        Assert.False(backup.ConfirmSwitch.IsEnabled);
        Assert.True(backup.DeleteAllButton.IsVisible);
        PageDriver.Save(window, "settings-backup-locked");

        var exclusions = window.SettingsPage.ExclusionsView;
        Assert.False(exclusions.NewButton.IsVisible);
        exclusions.ShowRule(ExclusionService.List()[0].Id);
        Assert.False(exclusions.Form.SaveButton.IsVisible);
        Assert.False(exclusions.Form.DeleteButton.IsVisible);
        var cookies = window.SettingsPage.CookiesView;
        Assert.False(cookies.NewButton.IsVisible);
        cookies.ShowKeep(CookieKeepService.List()[0].Id);
        Assert.False(cookies.Form.SaveButton.IsVisible);
        window.ShowSettings(SettingsPage.ScheduleTab);
        PageDriver.Settle(window);
        Assert.False(window.SettingsPage.ScheduleView.ProfileBox.IsEffectivelyEnabled);

        Assert.Throws<BusinessException>(() => ProfileService.Create(new ProfileInput { Name = "Neu" }));
        Assert.Throws<BusinessException>(() => ProfileService.Delete(thorough.Id));
        Assert.Throws<BusinessException>(() => ExclusionService.Create(new ExclusionInput("*.tmp", ExclusionKind.Pattern)));
        Assert.Throws<BusinessException>(() => CookieKeepService.Create(new CookieKeepInput("example.com")));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { BackupRetentionDays = 3 }));
        Assert.Equal(BackupMode.All, AccessGuard.EffectiveBackupMode);

        // RequireBackup alone: the rest can change, the mode cannot
        AccessPolicy.UsePolicyReaderForTests(name => name == "RequireBackup");
        var refused = Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { BackupMode = BackupMode.Important }));
        Assert.Equal(nameof(AppSettings.BackupMode), refused.Field);
        SettingsService.Update(settings => settings with { BackupRetentionDays = 3 });
        window.Close();
    }

    [AvaloniaFact]
    public void On_the_mac_demo_the_profile_offers_the_cleaners_of_the_mac_and_paths_of_the_mac()
    {
        using var data = HistoryTests.Demo(OsPlatform.MacOS);
        var window = PageDriver.Open();
        window.Show(Section.Profiles);
        var page = window.ProfilesPage;
        page.ShowNewProfile();
        var form = page.Form;
        Assert.Contains("mac.system.caches", form.Tree.AllIds);
        Assert.DoesNotContain("win.system.temp", form.Tree.AllIds);
        form.NameBox.Text = "Mac";
        form.Folders.Values = [new IncludeFolder { Path = "/System/Library", Pattern = "*" }];
        Assert.False(form.Save());
        PageDriver.Settle(window);
        Assert.Contains("macOS", FieldOf(form, nameof(ProfileInput.IncludeFolders)).Error, StringComparison.Ordinal);
        form.Folders.Values = [new IncludeFolder { Path = "/Users/anna/Downloads", Pattern = "*.dmg", MinAgeDays = 30 }];
        Assert.True(form.Save());
        var mac = ProfileService.List().Single(profile => profile.Name == "Mac");
        Assert.Equal("/Users/anna/Downloads", Assert.Single(mac.IncludeFolders).Path);
        Assert.All(mac.SelectedCleanerIds, id => Assert.NotNull(CleanerCatalog.ById(id, OsPlatform.MacOS)));

        window.ShowSettings(SettingsPage.ExclusionsTab);
        var exclusions = window.SettingsPage.ExclusionsView;
        exclusions.ShowNewRule();
        Assert.StartsWith("/Users/", exclusions.Form.ValueBox.Watermark, StringComparison.Ordinal);
        Assert.Contains(exclusions.Rules, rule => rule.Value == "/Users/anna/Documents/Projekte");
        window.Close();
    }
}
