using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MatDesktop;
using ThixCleaner.Core.Business;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner;

/// <summary>
/// The schedule in the tray process (docs/DESIGN.md › Profiles, schedule): every minute it asks <see cref="ScheduleService"/> which profile is due
/// (a missed one once after the start; "Bei der Anmeldung" at the first check of a start at the log-in) and runs it through
/// <see cref="CleanService.RunProfileAsync"/> without a prompt; then the notification "ThixCleaner hat 1,2 GB bereinigt" with "Rückgängig" (a profile
/// that is not "Quiet" also shows its result in the window). The smart cleaning looks at most daily and says "1,2 GB können bereinigt werden".
/// </summary>
internal sealed class Scheduler : IDisposable
{
    /// <summary>The first look after the start (the window and the sync come first).</summary>
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly App _app;
    private readonly bool _atLogin;
    private readonly DispatcherTimer _timer = new() { Interval = Interval };
    private readonly CancellationTokenSource _stop = new();

    /// <summary>The due moment a profile's run failed at before it could start (no run row: the profile stays due) – tried once, not every minute.</summary>
    private readonly Dictionary<Guid, DateTimeOffset> _failed = [];
    private bool _busy;
    private bool _first = true;

    public Scheduler(App app, bool atLogin)
    {
        _app = app;
        _atLogin = atLogin;
        _timer.Tick += (_, _) => _ = TickAsync();
    }

    /// <summary>
    /// A scheduled run is being analysed or cleaned, or "Bei der Anmeldung" has still to run (a start at the log-in): an automatic update waits, so
    /// the restart (which says "--tray", not "--autostart") neither cuts the run nor skips it.
    /// </summary>
    public bool IsBusy => _busy || _atLogin && _first && !_stop.IsCancellationRequested;

    public void Start()
    {
        DispatcherTimer.RunOnce(() => _ = TickAsync(), FirstCheck);
        _timer.Start();
    }

    /// <summary>No new run starts; the run in progress is cancelled (it completes as "Abgebrochen" with what it did).</summary>
    public void Stop()
    {
        _timer.Stop();
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }
    }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    /// <summary>
    /// The notification after a scheduled or tray run: "ThixCleaner hat 1,2 GB bereinigt", the profile and the backup, "Rückgängig" (puts the run back)
    /// – a click elsewhere opens the history.
    /// </summary>
    public static MatNotification NotifyCleaned(App app, CleanRun run)
    {
        var toast = MatNotification.Show(Texts.CleanedTitle(run), Texts.CleanedText(run), onClick: () => app.ShowMainWindow(window => window.ShowRun(run.Id)));
        if (!RevertService.CanRevert(run) || toast.BodyText.Parent is not Panel text)
        {
            return toast;
        }

        var undo = new Button { Content = "Rückgängig", Margin = new Thickness(-2, 8, 0, 0) }.Themed("MatButton.Link");
        undo.Click += (_, _) =>
        {
            toast.Close();
            Revert(app, run);
        };
        text.Children.Add(undo);
        return toast;
    }

    /// <summary>"Rückgängig" of a notification or "Letzten Lauf rückgängig machen" of the tray: the run goes back, a notification says how it went.</summary>
    public static void Revert(App app, CleanRun run)
    {
        try
        {
            var result = RevertService.RevertRun(run.Id);
            if (result.NeedsAdmin.Count > 0)
            {
                app.ShowMainWindow(window => window.ShowRun(run.Id));
                app.Notify("Teilweise wiederhergestellt", $"{Texts.Count(result.Restored, "Element", "Elemente")} sind zurück; der Rest braucht Administratorrechte – im Verlauf zurückholen.", isWarning: true);
                return;
            }

            app.Notify(result.Failed == 0 ? "Wiederhergestellt" : "Teilweise wiederhergestellt",
                $"{Texts.Count(result.Restored, "Element", "Elemente")} der Reinigung von {Ui.FormatDateTime(run.StartedAt)} sind wieder da." +
                (result.Failed > 0 ? $" {Texts.Count(result.Failed, "Element", "Elemente")} nicht – Einzelheiten im Verlauf." : ""),
                isWarning: result.Failed > 0, navigate: window => window.ShowRun(run.Id, Pages.RunDetailView.ItemsTab));
        }
        catch (BusinessException exception)
        {
            app.Notify("Nicht rückgängig gemacht", exception.Message, isWarning: true);
        }
    }

    private async Task TickAsync()
    {
        if (_busy || _stop.IsCancellationRequested)
        {
            return;
        }

        _busy = true;
        try
        {
            await RunDueAsync();
            await SmartCheckAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or InvalidOperationException
                                              or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning($"The schedule could not run: {exception.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    internal async Task RunDueAsync()
    {
        var atLogin = _atLogin && _first;
        try
        {
            var due = await Task.Run(() => ScheduleService.DueRuns(AppClock.Now, atLogin));
            foreach (var run in due.Where(run => !_failed.TryGetValue(run.Profile.Id, out var failedAt) || run.DueAt > failedAt))
            {
                await RunProfileAsync(run);
            }
        }
        finally
        {
            _first = false;
        }
    }

    /// <summary>
    /// One due profile. A failure (a full disk, the database) is told once and remembered for this due moment: the profile is not analysed again every
    /// minute, and the other due profiles still run.
    /// </summary>
    private async Task RunProfileAsync(DueRun run)
    {
        Log.Info($"Scheduled clean of the profile {run.Profile.Name} ({(run.Missed ? "missed" : "due")} {run.DueAt:yyyy-MM-dd HH:mm})");
        CleanResult result;
        try
        {
            result = await CleanService.RunProfileAsync(run.Profile, RunTrigger.Schedule, quiet: true, _stop.Token);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or InvalidOperationException
                                              or Microsoft.Data.Sqlite.SqliteException
                                          || exception is OperationCanceledException && !_stop.IsCancellationRequested)
        {
            _failed[run.Profile.Id] = run.DueAt;
            Log.Warning($"The scheduled clean of the profile {run.Profile.Name} failed: {exception.Message}");
            _app.Notify("Geplante Reinigung nicht gelaufen", $"Das Profil „{run.Profile.Name}“ konnte nicht laufen: {exception.Message}", isWarning: true);
            return;
        }

        NotifyCleaned(_app, result.Run);
        if (!run.Profile.Quiet)
        {
            _app.ShowMainWindow(window =>
            {
                window.Show(Section.Clean);
                window.CleanPage.ShowDone(result.Run, result.Items);
            });
        }
    }

    private async Task SmartCheckAsync()
    {
        if (!ScheduleService.IsSmartCheckDue(AppClock.Now))
        {
            return;
        }

        var smart = await Task.Run(() => ScheduleService.SmartCheck(AppClock.Now, _stop.Token));
        if (smart is { IsAboveThreshold: true })
        {
            _app.Notify($"{Ui.FormatSize(smart.Bytes)} können bereinigt werden",
                $"Das Profil „{smart.ProfileName}“ hat Platz gefunden. Klicke, um es dir anzusehen – oder „Jetzt reinigen“ " +
                (OperatingSystem.IsMacOS() ? "in der Menüleiste." : "im Infobereich."),
                navigate: window => window.Show(Section.Clean));
        }
    }
}
