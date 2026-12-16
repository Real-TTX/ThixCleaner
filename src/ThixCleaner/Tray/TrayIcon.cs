using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixCleaner 1.0.0", the state in words, "ThixCleaner öffnen", ThixCleaner's own items, "Update installieren …" while one
/// waits, "Beenden". The own items of docs/DESIGN.md: "Zustand prüfen" (the overview checks), "Jetzt reinigen" (the profile of this device, with the
/// notification and its "Rückgängig"), "Letzten Lauf rückgängig machen" (after the question of "Verlauf": what comes back, what cannot). While a run
/// is in progress – in this process or in another ThixCleaner process ("--clean" of a task) – the state says so and both wait (<see cref="Update"/>).
/// Windows builds the menu only at a refresh (MatTray), so the tray refreshes itself when a run of this process begins or ends (DataEvents) and
/// looks for a run of another process every <see cref="WatchInterval"/> (<see cref="WatchAsync"/>).
/// Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    /// <summary>
    /// The words of a clean or revert that waits for the run or revert in progress – the same as when the lock of runs and reverts refuses it after the
    /// look (<see cref="RunBusyException"/>).
    /// </summary>
    public static string RunInProgress => RunBusyException.Localized;

    /// <summary>How often the tray looks whether a run of another ThixCleaner process began or ended (its state and items follow it).</summary>
    public static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(30);

    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private readonly DispatcherTimer _watch = new() { Interval = WatchInterval };
    private bool _updateAvailable;
    private bool _shownBusy;
    private bool _disposed;
    private int _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        Confirm = question => Dialogs.ConfirmDialog.AskAsync(_app.IsMainWindowShown ? _app.MainWindow : null, question.Title, question.Message, question.ConfirmText,
            question.IsDestructive);
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _app.ExitApplication())
        {
            Open = () => _app.ShowMainWindow(),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        DataEvents.Changed += OnDataChanged;
        BackupService.WorkEnded += OnWorkEnded;
        _watch.Tick += (_, _) => _ = WatchAsync();
        _watch.Start();
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The menu as the system shows it now – on Windows the one of the last refresh (tests).</summary>
    internal Avalonia.Controls.NativeMenu ShownMenu => _tray.NativeMenu;

    /// <summary>Asks before a clean or a revert of the tray (the general dialog; tests answer themselves and read the question).</summary>
    public Func<Pages.Confirmation, Task<bool>> Confirm { get; set; }

    /// <summary>The state of the tray: ready (the green dot). The features say more (junk found, a run going on).</summary>
    public static MatState State => MatState.Custom(T("Bereit", "Ready"), "--mat-success", MatStateMark.None);

    /// <summary>The state while a run is in progress (here or in another ThixCleaner process): "Jetzt reinigen" and the revert wait for it.</summary>
    public static MatState Busy => MatState.Custom(T("Ein Lauf ist im Gange", "A run is in progress"), "--mat-info", MatStateMark.Dot);

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixCleaner/Assets/tray-macos.png" : "avares://ThixCleaner/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixCleaner's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null)
    {
        LastNotification = (title, text);
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));
    }

    /// <summary>The title and the words of the last notification the tray showed (tests).</summary>
    internal (string Title, string Text)? LastNotification { get; private set; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watch.Stop();
        DataEvents.Changed -= OnDataChanged;
        BackupService.WorkEnded -= OnWorkEnded;
        _tray.Dispose();
    }

    /// <summary>
    /// A run of another ThixCleaner process ("--clean" of a task) began or ended since the menu was built: the menu is built again (Windows shows
    /// what the last refresh built). Nothing happens while the state shown is still right.
    /// </summary>
    internal async Task WatchAsync()
    {
        if (_disposed)
        {
            return;
        }

        bool busy;
        try
        {
            busy = _cleaning || _reverting || await Task.Run(BackupService.IsAnyRunActive);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning($"The tray could not look for runs in progress: {exception.Message}");
            return;
        }

        if (busy != _shownBusy)
        {
            Refresh();
        }
    }

    /// <summary>
    /// A run of this process began or ended, or its backup changed: the state and the items follow (on the UI thread; many changes at once – all
    /// backups deleted – refresh once).
    /// </summary>
    private void OnDataChanged(object? sender, DataChange change)
    {
        if (change.Kind == EntityKind.Run && !change.IsRemote)
        {
            PostRefresh();
        }
    }

    /// <summary>
    /// This process gave the lock of runs and reverts back: a revert, a pruning or a deletion of backups on another thread raised its last change while it
    /// still held the lock, so the refresh of that change may have shown "Ein Lauf ist im Gange" – the menu is ready again at once, not only at the next
    /// look of <see cref="WatchAsync"/>.
    /// </summary>
    private void OnWorkEnded(object? sender, EventArgs arguments) => PostRefresh();

    /// <summary>One refresh on the UI thread for any number of changes before it runs.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        Update();
        _tray.Refresh();
    }

    /// <summary>
    /// The model: the state, ThixCleaner's own items and whether an update waits. While a run is in progress (<see cref="BackupService.IsAnyRunActive"/>:
    /// also "--clean" in another process) the state says "Ein Lauf ist im Gange" and "Jetzt reinigen" / "Letzten Lauf rückgängig machen" wait (disabled);
    /// the menu is built again each time it opens (macOS), when a run of this process begins or ends and when <see cref="WatchAsync"/> sees a run of
    /// another process begin or end.
    /// </summary>
    internal void Update()
    {
        var busy = _cleaning || _reverting || BackupService.IsAnyRunActive();
        _shownBusy = busy;
        _menu.State = busy ? Busy : State;
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        _menu.AddOwn(T("Zustand prüfen", "Check health"), () => _app.ShowMainWindow(window =>
        {
            window.ShowOverview();
            window.OverviewPage.StartCheck();
        }));
        _menu.AddOwn(_cleaning ? T("Reinigt …", "Cleaning …") : T("Jetzt reinigen", "Clean now"), () => _ = CleanNowAsync(), enabled: !busy);
        _menu.AddOwn(T("Letzten Lauf rückgängig machen", "Undo last run"), () => _ = RevertLastAsync(), enabled: !busy && HistoryService.LastRevertibleRun() is not null);
    }

    private bool _cleaning;
    private bool _reverting;

    /// <summary>
    /// "Jetzt reinigen": the profile of this device (default "Standard") – analysed, confirmed when the setting asks for it or the backup does not fit
    /// (its limit or the free space of its drive: "Ohne Sicherung fortfahren" only without the policy RequireBackup), cleaned through one run
    /// (trigger "Infobereich" / "Menüleiste"); then the notification with "Rückgängig". While another run is in progress it waits (a notification
    /// says so) – also when one started during the analysis.
    /// </summary>
    internal async Task CleanNowAsync()
    {
        if (_cleaning || _reverting)
        {
            return;
        }

        if (BackupService.IsAnyRunActive())
        {
            ShowNotification(T("Nicht bereinigt", "Not cleaned"), RunInProgress, isWarning: true);
            Refresh();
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
                ShowNotification(T("Nichts zu bereinigen", "Nothing to clean"), F("Das Profil „{0}“ hat nichts gefunden.", "The profile “{0}” found nothing.", profile.Name));
                return;
            }

            var decision = preview.Plan.NeedsDecision;
            if (decision && !AccessGuard.CanRemoveWithoutBackup)
            {
                // RequireBackup: there is no "Ohne Sicherung fortfahren" – only a smaller choice in the window
                ShowNotification(T("Nicht bereinigt", "Not cleaned"), F("{0} Ein Administrator hat die Sicherung vorgeschrieben – bitte im Fenster weniger auswählen.",
                        "{0} An administrator requires the backup – please select less in the window.", Texts.DoesNotFit(preview.Plan)),
                    isWarning: true, navigate: window => window.Show(Section.Clean));
                return;
            }

            if ((SettingsService.Get().ConfirmBeforeCleaning || decision)
                && !await Confirm(new Pages.Confirmation(T("Jetzt reinigen?", "Clean now?"), CleanNowQuestion(profile.Name, preview),
                    decision ? T("Ohne Sicherung fortfahren", "Continue without backup") : T("Reinigen", "Clean"), IsDestructive: decision)))
            {
                return;
            }

            if (BackupService.IsAnyRunActive())
            {
                ShowNotification(T("Nicht bereinigt", "Not cleaned"), RunInProgress, isWarning: true);
                return;
            }

            var result = await CleanService.CleanAsync(scan, new CleanOptions { Trigger = RunTrigger.Tray, Plan = preview.Plan, AllowWithoutBackup = decision });
            Scheduler.NotifyCleaned(_app, result.Run);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            ShowNotification(T("Nicht bereinigt", "Not cleaned"), exception.Message, isWarning: true);
        }
        finally
        {
            _cleaning = false;
            Refresh();
        }
    }

    /// <summary>
    /// The question of "Jetzt reinigen": what goes, the backup line of the confirmation and – as on the sheet of "Reinigung" – what is "Endgültig",
    /// what does not fit into the backup (its limit or the free space of its drive) and what is skipped.
    /// </summary>
    internal static string CleanNowQuestion(string profileName, CleanPreview preview) =>
        F("Das Profil „{0}“ entfernt {1}. {2}", "The profile “{0}” removes {1}. {2}", profileName, Ui.FormatSize(preview.Bytes), Texts.BackupOf(preview)) +
        (preview.Final.Count > 0 && Texts.BacksUp(preview) ? F(" Endgültig – lässt sich nicht zurückholen: {0}.", " Permanent – cannot be brought back: {0}.", Texts.NamesOf(preview.Final)) : "") +
        (preview.Plan.NeedsDecision ? F(" {0} Ohne Sicherung fortfahren?", " {0} Continue without backup?", Texts.DoesNotFit(preview.Plan)) : "") +
        (preview.Skipped.Count > 0 ? F(" Übersprungen wird: {0}.", " Skipped: {0}.", Texts.NamesOf(preview.Skipped)) : "");

    /// <summary>
    /// "Letzten Lauf rückgängig machen": the newest run of this device whose backup is still there – after the same question as "Rückgängig machen" in
    /// "Verlauf" (which run, what comes back, what cannot: <see cref="Pages.RunDetailView.RevertQuestion"/>). Not while another run is in progress.
    /// </summary>
    internal async Task RevertLastAsync()
    {
        if (_reverting || HistoryService.LastRevertibleRun() is not { } run)
        {
            Refresh();
            return;
        }

        if (BackupService.IsAnyRunActive())
        {
            ShowNotification(T("Nicht rückgängig gemacht", "Not undone"), RunInProgress, isWarning: true);
            Refresh();
            return;
        }

        _reverting = true;
        Refresh();
        try
        {
            if (!await Confirm(Pages.RunDetailView.RevertQuestion(run)))
            {
                return;
            }

            // the run may have changed while the question was open (its backup released, another run started)
            if (BackupService.IsAnyRunActive())
            {
                ShowNotification(T("Nicht rückgängig gemacht", "Not undone"), RunInProgress, isWarning: true);
                return;
            }

            await Scheduler.RevertAsync(_app, HistoryService.Get(run.Id) ?? run);
        }
        finally
        {
            _reverting = false;
            Refresh();
        }
    }
}
