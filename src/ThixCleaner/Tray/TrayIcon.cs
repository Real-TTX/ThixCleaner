using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixCleaner 1.0.0", the state in words, "ThixCleaner öffnen", ThixCleaner's own items, "Update installieren …" while one
/// waits, "Beenden". The own items of docs/DESIGN.md (Zustand prüfen, Jetzt reinigen, Letzte Reinigung rückgängig machen) come with their
/// features (<see cref="Update"/>). Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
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
    }
}
