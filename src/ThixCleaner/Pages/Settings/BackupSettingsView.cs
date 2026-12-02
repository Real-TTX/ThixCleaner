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
/// "Reinigung &amp; Sicherung": what goes into the backup (BackupMode, each choice with what it means), how long backups stay and how big they may
/// grow, the backups there are now with "Alle Sicherungen löschen", whether every clean asks first and what happens when a browser runs. A change
/// applies at once through SettingsService (which checks values and policies). The policy RequireBackup fixes "Alles sichern" and says so;
/// LockConfiguration makes the settings read-only (deleting backups stays possible: it is no setting).
/// </summary>
public sealed class BackupSettingsView : UserControl
{
    /// <summary>The modes in the order of the choice.</summary>
    public static readonly IReadOnlyList<BackupMode> Modes = [BackupMode.All, BackupMode.Important, BackupMode.None];

    private const double GigaByte = AppSettings.GigaByte;

    private readonly ListBox _modes = new() { SelectionMode = SelectionMode.Single };
    private readonly InfoBar _modeLock = new();
    private readonly NumericUpDown _retention = new()
    {
        Minimum = SettingsService.MinRetentionDays, Maximum = SettingsService.MaxRetentionDays, Increment = 1, FormatString = "0", Width = 150,
    };

    private readonly NumericUpDown _maxSize = new()
    {
        Minimum = (decimal)(SettingsService.MinBackupBytes / GigaByte), Maximum = (decimal)(SettingsService.MaxBackupBytes / GigaByte), Increment = 1,
        FormatString = "0.##", Width = 150,
    };

    private readonly TextBlock _backupsValue = new() { FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _backupsDetail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _deleteAllButton = PageLayout.Delete("Alle Sicherungen löschen");
    private readonly ToggleSwitch _confirm = new() { OnContent = "", OffContent = "" };
    private readonly ComboBox _closeBrowsers = new() { MinWidth = 170 };
    private readonly InfoBar _message = new();
    private readonly StackPanel _settings;
    private bool _loading;

    public BackupSettingsView()
    {
        Confirm = Confirmation.DialogFor(this);
        _modes.Theme = Ui.Theme("MatList");
        _modes.ItemContainerTheme = Ui.Theme("MatChoiceRow");
        _modes.ItemsSource = Modes.Select(ModeChoice).ToList();
        AutomationProperties.SetName(_modes, "Was in die Sicherung kommt");
        _modes.SelectionChanged += (_, _) => Apply(() =>
        {
            if (_modes.SelectedIndex >= 0)
            {
                SettingsService.Update(settings => settings with { BackupMode = Modes[_modes.SelectedIndex] });
            }
        });
        AutomationProperties.SetName(_retention, "Tage, die eine Sicherung bleibt");
        _retention.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { BackupRetentionDays = (int)(_retention.Value ?? 7) }));
        AutomationProperties.SetName(_maxSize, "Höchstgröße aller Sicherungen in GB");
        _maxSize.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with
        {
            BackupMaxBytes = (long)Math.Round((double)(_maxSize.Value ?? 10) * GigaByte),
        }));
        AutomationProperties.SetName(_confirm, "Vor jeder Reinigung fragen");
        _confirm.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ConfirmBeforeCleaning = _confirm.IsChecked == true }));
        _closeBrowsers.ItemsSource = new[] { Texts.Of(BrowserCloseMode.Ask), Texts.Of(BrowserCloseMode.Skip) };
        AutomationProperties.SetName(_closeBrowsers, "Wenn ein Browser läuft");
        _closeBrowsers.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with
        {
            CloseBrowsers = _closeBrowsers.SelectedIndex == 1 ? BrowserCloseMode.Skip : BrowserCloseMode.Ask,
        }));
        _deleteAllButton.Click += async (_, _) => await DeleteAllBackupsAsync();
        ActionBar.SetSeparated(_deleteAllButton, false);

        var modeField = FormFields.Field("Was in die Sicherung kommt", new StackPanel { Spacing = 8, Children = { _modeLock, _modes } }, nameof(AppSettings.BackupMode));
        var limits = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,24,Auto") };
        var retentionField = FormFields.Field("Aufbewahren", Unit(_retention, "Tage"), nameof(AppSettings.BackupRetentionDays),
            $"{SettingsService.MinRetentionDays} bis {SettingsService.MaxRetentionDays} Tage; danach ist der Platz wieder frei.");
        var sizeField = FormFields.Field("Höchstens", Unit(_maxSize, "GB"), nameof(AppSettings.BackupMaxBytes),
            "Alle Sicherungen zusammen; die ältesten gehen zuerst.");
        limits.Children.Add(retentionField);
        Grid.SetColumn(sizeField, 2);
        limits.Children.Add(sizeField);
        retentionField.MaxWidth = sizeField.MaxWidth = 360;

        _settings = new StackPanel
        {
            Children =
            {
                SettingsParts.Intro("Was ThixCleaner entfernt, kommt zuerst in eine Sicherung – so lässt sich jede Reinigung im Verlauf rückgängig machen. " +
                                    "Den Platz gibt die Sicherung frei, sobald sie abläuft oder du sie löschst."),
                modeField,
                limits,
            },
        };

        var backups = new Border
        {
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "Sicherungen jetzt" }.Themed("MatText.Muted"),
                    _backupsValue,
                    _backupsDetail.Themed("MatText.Muted"),
                    new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { _deleteAllButton } },
                },
            },
            Margin = new Thickness(0, 6, 0, 18),
        }.Themed("MatCard");

        var cleaning = new StackPanel
        {
            Children =
            {
                SettingsParts.Section("Reinigung"),
                new MatSettingRow
                {
                    Title = "Vor jeder Reinigung fragen",
                    Description = "Zeigt vorher, was entfernt wird, wie viel in die Sicherung kommt und was endgültig ist. Zeitpläne fragen nie.",
                    Content = _confirm,
                },
                new MatSettingRow
                {
                    Title = "Wenn ein Browser läuft",
                    Description = "Cookies und Verlauf lassen sich nur bei geschlossenem Browser bereinigen – Caches immer. „Nachfragen“ bittet darum, ihn zu " +
                                  "schließen; „Überspringen“ lässt Cookies und Verlauf dann aus.",
                    Content = _closeBrowsers,
                    BorderThickness = new Thickness(0),
                },
            },
        };

        Content = new StackPanel { Children = { _message, _settings, backups, cleaning } };
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Run)
            {
                Ui.Post(ShowBackups);
            }
        };
        SettingsService.Changed += (_, _) => Ui.Post(Load);
        Load();
    }

    /// <summary>Asks before "Alle Sicherungen löschen" (the dialog; tests answer themselves).</summary>
    public Func<Confirmation, Task<bool>> Confirm { get; set; }

    public ListBox ModeList => _modes;

    public InfoBar ModeLock => _modeLock;

    public NumericUpDown RetentionBox => _retention;

    public NumericUpDown MaxSizeBox => _maxSize;

    public ToggleSwitch ConfirmSwitch => _confirm;

    public ComboBox CloseBrowsersBox => _closeBrowsers;

    public TextBlock BackupsValue => _backupsValue;

    public Button DeleteAllButton => _deleteAllButton;

    public InfoBar Message => _message;

    /// <summary>Shows the stored settings (again after every change, also from elsewhere).</summary>
    public void Load()
    {
        _loading = true;
        try
        {
            var settings = SettingsService.Get();
            var editable = AccessGuard.CanEditConfiguration;
            _modes.SelectedIndex = Modes.ToList().IndexOf(AccessGuard.EffectiveBackupMode);
            _modes.IsEnabled = editable && !AccessGuard.IsBackupModeFixed;
            if (AccessGuard.IsBackupModeFixed)
            {
                _modeLock.Show("Von deiner Organisation festgelegt: es wird immer alles gesichert, nichts wird ohne Sicherung entfernt (Richtlinie RequireBackup).",
                    InfoSeverity.Info);
            }
            else
            {
                _modeLock.Hide();
            }

            _retention.Value = settings.BackupRetentionDays;
            _maxSize.Value = (decimal)Math.Round(settings.BackupMaxBytes / GigaByte, 2);
            _confirm.IsChecked = settings.ConfirmBeforeCleaning;
            _closeBrowsers.SelectedIndex = settings.CloseBrowsers == BrowserCloseMode.Skip ? 1 : 0;
            _retention.IsEnabled = _maxSize.IsEnabled = _confirm.IsEnabled = _closeBrowsers.IsEnabled = editable;
            if (!editable)
            {
                _message.Show(Texts.LockedConfiguration, InfoSeverity.Info);
            }

            ShowBackups();
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>"Alle Sicherungen löschen" (after the question): every backup of this device goes, no run can be reverted any more.</summary>
    public async Task DeleteAllBackupsAsync()
    {
        var totals = HistoryService.Totals();
        if (totals.RevertibleRuns == 0)
        {
            return;
        }

        var question = new Confirmation("Alle Sicherungen löschen?",
            $"{Texts.Count(totals.RevertibleRuns, "Sicherung", "Sicherungen")} ({Ui.FormatSize(totals.BackupBytes)}) werden gelöscht – der Platz ist sofort frei. " +
            "Danach lässt sich keiner dieser Läufe mehr rückgängig machen. Die Protokolle bleiben." + Texts.DisabledStartupLoss(StartupService.DisabledInBackupCount()),
            "Alle löschen", IsDestructive: true);
        if (!await Confirm(question))
        {
            return;
        }

        try
        {
            var (runs, bytes) = HistoryActions.DeleteAllBackups();
            ShowBackups();
            _message.Show($"{Texts.Count(runs, "Sicherung", "Sicherungen")} gelöscht – {Ui.FormatSize(bytes)} sind wieder frei.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void ShowBackups()
    {
        var totals = HistoryService.Totals();
        _backupsValue.Text = Ui.FormatSize(totals.BackupBytes);
        _backupsDetail.Text = totals.RevertibleRuns == 0
            ? "Gerade liegt nichts in der Sicherung."
            : $"in {Texts.Count(totals.RevertibleRuns, "Sicherung", "Sicherungen")}" +
              (totals.NextExpiry is { } expiry ? $" – die erste läuft am {Texts.Until(expiry)} ab." : ".") +
              " Löschen gibt den Platz sofort frei; die Läufe lassen sich dann nicht mehr rückgängig machen.";
        _deleteAllButton.IsVisible = totals.RevertibleRuns > 0;
    }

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
                _message.Show(exception.Message, InfoSeverity.Error);
            }

            Load();
        }
    }

    private static Control ModeChoice(BackupMode mode) => new StackPanel
    {
        Spacing = 2,
        Margin = new Thickness(0, 9),
        Children =
        {
            new TextBlock { Text = Texts.Of(mode), FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = Texts.Explain(mode), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.Normal },
            new TextBlock { Text = Texts.BackupModeHint(mode), TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.Normal }
                .Themed("MatText.Muted"),
        },
    };

    private static StackPanel Unit(Control control, string unit) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 10,
        Children = { control, new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted") },
    };
}
