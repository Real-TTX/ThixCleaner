using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Pages;

/// <summary>Version and channel ("Version 1.0.0 · release", SETUP-07), build and where the data lives.</summary>
public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        BuildText.Text = AppInfo.BuildNumber > 0 ? $"#{AppInfo.BuildNumber}" : "–";
        SystemText.Text = $"{RuntimeInformation.OSDescription} ({UpdateService.PlatformKey}), .NET {Environment.Version}";
        DataText.Text = AppPaths.DataDirectory;
        AttachedToVisualTree += (_, _) => RefreshUpdate();
        UpdateCoordinator.Checked += (_, _) => Ui.Post(RefreshUpdate);
    }

    /// <summary>The picture of About: it tells this machine's system and folder, the picture shows a typical installation instead.</summary>
    public static IEnumerable<SnapshotScene> Scenes() =>
    [
        new("main-about", window =>
        {
            window.ShowAbout();
            var about = (AboutPage)window.CurrentPage!;
            about.SystemText.Text = OperatingSystem.IsMacOS()
                ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
                : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
            about.DataText.Text = OperatingSystem.IsMacOS() ? Snapshot.MacDataFolder : Snapshot.DataFolder;
        }),
    ];

    /// <summary>What the last update check found; the button leads to Einstellungen › Updates (install or check there).</summary>
    private void RefreshUpdate()
    {
        var result = UpdateService.LastResult;
        var available = result is { IsUpdateAvailable: true, Manifest: not null };
        UpdateTitle.Text = available ? F("Version {0} ist verfügbar", "Version {0} is available", result!.Manifest!.Version) : AppInfo.IsLocalBuild ? T("Lokaler Build", "Local build") : "Updates";
        UpdateText.Text = available
            ? T("Installieren dauert nur einen Moment, Verlauf und Sicherungen bleiben erhalten.", "Installing takes only a moment; history and backups are kept.")
            : AppInfo.IsLocalBuild
                ? MatVersion.LocalNote(AppInfo.Channel)
                : result is null
                    ? T("Noch nicht geprüft.", "Not checked yet.")
                    : F("{0} Zuletzt geprüft: {1}.", "{0} Last checked: {1}.", result.Message, UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–");
        UpdateLabel.Text = available ? T("Update installieren …", "Install update …") : T("Nach Updates suchen …", "Check for updates …");
        if (available)
        {
            UpdateButton.Themed("MatButton.Primary");
        }
        else
        {
            UpdateButton.ClearValue(ThemeProperty);
        }

        UpdateIcon.Use(MatIcon.ForegroundProperty, available ? "Mat.AccentText" : "Mat.TextMuted");
    }

    private void OnUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowSettings(SettingsPage.UpdatesTab);
        }
    }

    private void OnGitHubClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal($"https://github.com/{AppInfo.Repository}");

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowOverview();
        }
    }
}
