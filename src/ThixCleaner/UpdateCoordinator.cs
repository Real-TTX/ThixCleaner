using Avalonia.Threading;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;

namespace ThixCleaner;

/// <summary>
/// When to look for updates and what to do with one: check shortly after start and every 6 hours (when enabled),
/// install on its own with "full auto update", otherwise only point to it (tray, settings). A full auto update never restarts ThixCleaner
/// under the hands of an author: while the window is open and was used in the last minutes, it waits and tries again later. It never cuts a run
/// either: while something is removed or changed (<see cref="App.IsBusy"/>: also a scheduled run being analysed, or "Bei der Anmeldung" that has
/// still to run after a start at the log-in) it waits too; an install from the settings is refused then.
/// </summary>
internal static class UpdateCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = UpdateService.CheckInterval };

    /// <summary>How long the window has to be left alone before a full auto update installs while it is open.</summary>
    private static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(10);

    /// <summary>How long a full auto update waits before it looks again while a run removes or changes something (or "Bei der Anmeldung" waits).</summary>
    private static readonly TimeSpan BusyRetry = TimeSpan.FromMinutes(2);

    /// <summary>Raised on the UI thread with the newest result.</summary>
    public static event EventHandler<UpdateCheckResult>? Checked;

    public static void Start()
    {
        if (!UpdateService.CanUpdate)
        {
            return;
        }

        Timer.Tick += async (_, _) => await CheckInBackgroundAsync();
        Timer.Start();

        // The first check waits a bit: the sign-in has more important things to do.
        DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), TimeSpan.FromSeconds(45));
    }

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        var result = await UpdateService.CheckAsync();
        Checked?.Invoke(null, result);
        return result;
    }

    /// <summary>
    /// Downloads and starts the installation, then ends ThixCleaner; the update starts it again - with its window when the update was asked
    /// for there (<paramref name="showWindow"/>) or the window was open, else quietly in the tray.
    /// </summary>
    public static async Task InstallAsync(UpdateManifest manifest, IProgress<double>? progress = null, bool showWindow = false)
    {
        // the restart would cut a run in the middle (and an elevated part of it would never reach the journal)
        if (BackupService.HasActiveRuns)
        {
            throw new Core.Models.BusinessException(T("Gerade läuft eine Reinigung oder Änderung – das Update lässt sich installieren, sobald sie fertig ist.",
                "A cleaning or change is running right now – the update can be installed as soon as it’s done."));
        }

        await UpdateService.DownloadAndStartInstallerAsync(manifest, progress, showWindowAfter: showWindow || App.Instance.IsMainWindowShown);
        App.Instance.ExitApplication(forUpdate: true);
    }

    private static int _notifiedFailedBuild;

    /// <summary>Says once per version and run that the update did not install (the tray; the settings offer "Update installieren").</summary>
    private static void NotifyFailedOnce(UpdateManifest manifest)
    {
        if (_notifiedFailedBuild == manifest.BuildNumber)
        {
            return;
        }

        _notifiedFailedBuild = manifest.BuildNumber;
        App.Instance.Notify(T("Update nicht installiert", "Update not installed"),
            F("ThixCleaner {0} ließ sich nicht installieren (Details in update.log). Einstellungen › Updates › „Update installieren“ versucht es erneut.",
                "ThixCleaner {0} could not be installed (details in update.log). Settings › Updates › “Install update” tries again.", manifest.Version),
            isWarning: true);
    }

    /// <summary>Whether a full auto update must wait now: a run is going on, the schedule is busy, or the window was used in the last minutes.</summary>
    internal static TimeSpan? WaitBeforeInstall(bool busy, bool windowShown, DateTime lastActivity, DateTime now) =>
        busy ? BusyRetry
        : windowShown && now - lastActivity < QuietTime ? QuietTime
        : null;

    private static async Task CheckInBackgroundAsync()
    {
        // The new version could not start while the display of a Mac sleeps: the update waits for it, and this one works through the night.
        if (MatDesktop.MatDisplay.PostponeUntilOn(CheckInBackgroundAsync))
        {
            return;
        }

        var settings = SettingsService.Get();
        if (!settings.CheckForUpdates)
        {
            return;
        }

        try
        {
            var result = await CheckAsync();
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && settings.InstallUpdatesAutomatically)
            {
                if (!result.CanInstall)
                {
                    return; // ThixCleaner may not replace itself here: the settings name the way, nothing is downloaded
                }

                if (UpdateService.FailedBefore(manifest))
                {
                    // installed before and the old version came back: no loop of downloads and restarts; the settings still offer it
                    Log.Warning($"Full auto update: {manifest.Version} failed to install before; not again for now");
                    NotifyFailedOnce(manifest);
                    return;
                }

                // a run removes something (the restart would cut it), "Bei der Anmeldung" has still to run, or somebody uses the window: the
                // update waits and looks again
                var app = App.Instance;
                var window = app.MainWindow;
                if (WaitBeforeInstall(app.IsBusy, app.IsMainWindowShown && window is not null, window?.LastActivity ?? DateTime.MinValue, DateTime.UtcNow) is { } wait)
                {
                    Log.Info($"Full auto update: {manifest.Version} waits {wait.TotalMinutes:0} min ({(app.IsBusy ? "a run is in progress" : "the window is in use")})");
                    DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), wait);
                    return;
                }

                Log.Info($"Full auto update: installing {manifest.Version}");
                await InstallAsync(manifest);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
        catch (Exception exception)
        {
            // a timer callback: nothing may escape, but nothing may pass unnoticed either
            Log.Error("Automatic update failed", exception);
        }
    }
}
