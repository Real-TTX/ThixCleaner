using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixCleaner 1.0.0", the state in words, "ThixCleaner öffnen", ThixCleaner's own items, "Update installieren …" while one
/// waits, "Beenden". The own items of docs/DESIGN.md: "Zustand prüfen" (the overview checks), "Jetzt reinigen" (the profile of this device, with the
/// notification and its "Rückgängig"), "Letzten Lauf rückgängig machen" (<see cref="Update"/>). Windows: a left click opens the window, the right
/// button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _app.ExitApplication())
        {
            Open = () => _app.ShowMainWindow(),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: ready (the green dot). The features say more (junk found, a run going on).</summary>
    public static MatState State => MatState.Custom("Bereit", "--mat-success", MatStateMark.None);

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixCleaner/Assets/tray-macos.png" : "avares://ThixCleaner/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixCleaner's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose() => _tray.Dispose();

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, ThixCleaner's own items and whether an update waits.</summary>
    private void Update()
    {
        _menu.State = State;
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        _menu.AddOwn("Zustand prüfen", () => _app.ShowMainWindow(window =>
        {
            window.ShowOverview();
            window.OverviewPage.StartCheck();
        }));
        _menu.AddOwn(_cleaning ? "Reinigt …" : "Jetzt reinigen", () => _ = CleanNowAsync(), enabled: !_cleaning);
        _menu.AddOwn("Letzten Lauf rückgängig machen", RevertLast, enabled: !_cleaning && HistoryService.LastRevertibleRun() is not null);
    }

    private bool _cleaning;

    /// <summary>
    /// "Jetzt reinigen": the profile of this device (default "Standard") – analysed, confirmed when the setting asks for it, cleaned through one run
    /// (trigger "Infobereich" / "Menüleiste"); then the notification with "Rückgängig".
    /// </summary>
    private async Task CleanNowAsync()
    {
        if (_cleaning)
        {
            return;
        }

        _cleaning = true;
        Refresh();
        try
        {
            var profile = ProfileService.ForThisDevice();
            var scan = await ScanService.ScanAsync(ScanService.RequestFor(profile));
            var preview = CleanService.Preview(scan);
            if (preview.Cleaned.Count == 0)
            {
                ShowNotification("Nichts zu bereinigen", $"Das Profil „{profile.Name}“ hat nichts gefunden.");
                return;
            }

            var allowWithoutBackup = false;
            if (SettingsService.Get().ConfirmBeforeCleaning || preview.Plan.NeedsDecision)
            {
                var question = CleanNowQuestion(profile.Name, preview);
                var confirmed = await Dialogs.ConfirmDialog.AskAsync(_app.IsMainWindowShown ? _app.MainWindow : null, "Jetzt reinigen?", question,
                    preview.Plan.NeedsDecision ? "Ohne Sicherung fortfahren" : "Reinigen", isDestructive: preview.Plan.NeedsDecision);
                if (!confirmed || preview.Plan.NeedsDecision && !AccessGuard.CanRemoveWithoutBackup)
                {
                    return;
                }

                allowWithoutBackup = preview.Plan.NeedsDecision;
            }

            var result = await CleanService.CleanAsync(scan, new CleanOptions { Trigger = RunTrigger.Tray, Plan = preview.Plan, AllowWithoutBackup = allowWithoutBackup });
            Scheduler.NotifyCleaned(_app, result.Run);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            ShowNotification("Nicht bereinigt", exception.Message, isWarning: true);
        }
        finally
        {
            _cleaning = false;
            Refresh();
        }
    }

    /// <summary>
    /// The question of "Jetzt reinigen": what goes, the backup line of the confirmation and – as on the sheet of "Reinigung" – what is "Endgültig"
    /// and what is skipped.
    /// </summary>
    internal static string CleanNowQuestion(string profileName, CleanPreview preview) =>
        $"Das Profil „{profileName}“ entfernt {Ui.FormatSize(preview.Bytes)}. {Texts.BackupOf(preview)}" +
        (preview.Final.Count > 0 && Texts.BacksUp(preview) ? $" Endgültig – lässt sich nicht zurückholen: {Texts.NamesOf(preview.Final)}." : "") +
        (preview.Skipped.Count > 0 ? $" Übersprungen wird: {Texts.NamesOf(preview.Skipped)}." : "");

    /// <summary>"Letzten Lauf rückgängig machen": the newest run of this device whose backup is still there.</summary>
    private void RevertLast()
    {
        if (HistoryService.LastRevertibleRun() is { } run)
        {
            Scheduler.Revert(_app, run);
        }

        Refresh();
    }
}
