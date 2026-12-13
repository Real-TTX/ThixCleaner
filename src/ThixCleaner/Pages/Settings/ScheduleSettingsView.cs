using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixCleaner.Controls;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Pages.Settings;

/// <summary>
/// "Zeitplan": the profile of this device ("Jetzt reinigen", "Alles bereinigen", the smart cleaning), the smart cleaning with its threshold (shown
/// only while it is on), and – because schedules belong to the profiles – the profiles that run by themselves with the way to "Profile". A change
/// applies at once through SettingsService; LockConfiguration makes it read-only.
/// </summary>
public sealed class ScheduleSettingsView : UserControl
{
    private readonly ComboBox _profile = new() { MinWidth = 220 };
    private readonly ToggleSwitch _smart = new() { OnContent = "", OffContent = "" };
    private readonly NumericUpDown _threshold = new()
    {
        Minimum = SettingsService.MinSmartCleaningMegabytes, Maximum = SettingsService.MaxSmartCleaningMegabytes, Increment = 100, FormatString = "0", Width = 150,
    };

    private readonly MatSettingRow _thresholdRow;
    private readonly StackPanel _schedules = new() { Spacing = 8 };
    private readonly Button _profilesButton = PageLayout.Button("list-checks", "Zeitpläne in den Profilen");
    private readonly InfoBar _message = new();
    private readonly StackPanel _settings;
    private List<CleanProfile> _profiles = [];
    private bool _loading;

    public ScheduleSettingsView()
    {
        AutomationProperties.SetName(_profile, "Profil dieses Geräts");
        AutomationProperties.SetName(_smart, "Intelligente Reinigung");
        AutomationProperties.SetName(_threshold, "Ab dieser Menge melden (MB)");
        _profile.SelectionChanged += (_, _) => Apply(() =>
        {
            if (_profile.SelectedIndex < 0 || _profile.SelectedIndex >= _profiles.Count)
            {
                return;
            }

            var chosen = _profiles[_profile.SelectedIndex];
            SettingsService.Update(settings => settings with { DefaultProfileId = chosen.IsDefault ? null : chosen.Id });
        });
        _smart.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { SmartCleaning = _smart.IsChecked == true }));
        _threshold.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with
        {
            SmartCleaningThresholdMegabytes = (int)(_threshold.Value ?? 1024),
        }));
        _profilesButton.Click += (_, _) => (Ui.WindowOf(this) as MainWindow)?.Show(Section.Profiles);

        _thresholdRow = new MatSettingRow
        {
            Title = "Melden ab",
            Description = "So viel muss sich angesammelt haben, bevor ThixCleaner sich meldet.",
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { _threshold, new TextBlock { Text = "MB", VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted") },
            },
            BorderThickness = new Thickness(0),
        };
        _settings = new StackPanel
        {
            Children =
            {
                new MatSettingRow
                {
                    Title = "Profil dieses Geräts",
                    Description = $"„Jetzt reinigen“ {Ui.TrayPlace}, „Alles bereinigen“ in der Übersicht und die intelligente Reinigung nehmen dieses Profil. " +
                                  "Jedes Gerät wählt sein eigenes.",
                    Content = _profile,
                },
                new MatSettingRow
                {
                    Title = "Intelligente Reinigung",
                    Description = "Höchstens einmal am Tag prüft ThixCleaner leise, was das Profil dieses Geräts bereinigen würde, und meldet sich, wenn es " +
                                  "sich lohnt – „1,2 GB können bereinigt werden“. Entfernt wird dabei nichts.",
                    Content = _smart,
                },
                _thresholdRow,
            },
        };

        var schedules = new Border
        {
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Zeitpläne gehören zu den Profilen: jedes Profil kann bei der Anmeldung, täglich oder wöchentlich von selbst laufen – auf jedem " +
                               $"Gerät, das es hat, solange ThixCleaner {Ui.TrayPlace} läuft – ist „Anwendung ins Tray minimieren“ (Einstellungen › Allgemein) aus, nur " +
                               "solange das Fenster offen ist. Eine verpasste Reinigung wird nach dem Start einmal nachgeholt.",
                        TextWrapping = TextWrapping.Wrap,
                    }.Themed("MatText.Muted"),
                    _schedules,
                    new ActionBar { Margin = new Thickness(0, 4, 0, 0), Children = { _profilesButton } },
                },
            },
            Margin = new Thickness(0, 4, 0, 0),
        }.Themed("MatCard");

        Content = new StackPanel { Children = { _message, _settings, SettingsParts.Section("Zeitpläne", 18), schedules } };
        SettingsService.Changed += (_, _) => Ui.Post(Load);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Profile)
            {
                Ui.Post(Load);
            }
        };
        Load();
    }

    public ComboBox ProfileBox => _profile;

    public ToggleSwitch SmartSwitch => _smart;

    public NumericUpDown ThresholdBox => _threshold;

    public MatSettingRow ThresholdRow => _thresholdRow;

    public Button ProfilesButton => _profilesButton;

    public InfoBar Message => _message;

    /// <summary>The lines of the profiles with a schedule ("Gründlich – Sonntags um 10:00 · leise").</summary>
    public IReadOnlyList<string> ScheduleLines => [.. _schedules.Children.OfType<Control>().Select(LineText)];

    public void Load()
    {
        _loading = true;
        try
        {
            var settings = SettingsService.Get();
            var editable = AccessGuard.CanEditConfiguration;
            _profiles = [.. ProfileService.List()];
            _profile.ItemsSource = _profiles.Select(profile => profile.Name).ToList();
            _profile.SelectedIndex = _profiles.FindIndex(profile => profile.Id == ProfileService.ForThisDevice().Id);
            _smart.IsChecked = settings.SmartCleaning;
            _threshold.Value = settings.SmartCleaningThresholdMegabytes;
            _thresholdRow.IsVisible = settings.SmartCleaning;
            _settings.IsEnabled = editable;
            if (!editable)
            {
                _message.Show(Texts.LockedConfiguration, InfoSeverity.Info);
            }

            ShowSchedules();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowSchedules()
    {
        _schedules.Children.Clear();
        var scheduled = _profiles.Where(profile => profile.Schedule.Kind != ScheduleKind.None).ToList();
        if (scheduled.Count == 0)
        {
            _schedules.Children.Add(new TextBlock { Text = "Gerade läuft kein Profil von selbst." });
            return;
        }

        foreach (var profile in scheduled)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            line.Children.Add(new MatIcon { Icon = "clock", Size = 15, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"));
            line.Children.Add(new TextBlock { Text = profile.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock
            {
                Text = Texts.Of(profile.Schedule) + (profile.Quiet ? " · leise" : ""),
                VerticalAlignment = VerticalAlignment.Center,
            }.Themed("MatText.Muted"));
            _schedules.Children.Add(line);
        }
    }

    private static string LineText(Control line) => line switch
    {
        TextBlock text => text.Text ?? "",
        Panel panel => string.Join(" ", panel.Children.OfType<TextBlock>().Select(text => text.Text)),
        _ => "",
    };

    private void Apply(Action change)
    {
        if (_loading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            _message.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                _message.Show(exception);
            }

            Load();
        }
    }
}
