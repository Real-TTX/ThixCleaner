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
/// that is not "Quiet" also shows its result in the window). While another run or a revert is in progress – in the window, the tray or in another
/// ThixCleaner process ("--clean" of a task) – a due profile waits for the next minute (a quiet line in the log; it stays due, "Bei der Anmeldung"
/// too): a quick look before the analysis, and the lock of runs and reverts when the run begins (one that began during the analysis). The smart
/// cleaning looks at most daily and says "1,2 GB können bereinigt werden". Every hour expired backups are released
/// (<see cref="BackupService.PruneWhenIdle"/>: never while a run or a revert is in progress).
/// </summary>
internal sealed class Scheduler : IDisposable
{
    /// <summary>How often the schedule releases expired backups (the start of the app and every run do it too).</summary>
    public static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    /// <summary>The first look after the start (the window and the sync come first).</summary>
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly App _app;
    private readonly bool _atLogin;
    private readonly DispatcherTimer _timer = new() { Interval = Interval };
    private readonly CancellationTokenSource _stop = new();

    /// <summary>The due moment a profile's run failed at before it could start (no run row: the profile stays due) – tried once, not every minute.</summary>
    private readonly Dictionary<Guid, DateTimeOffset> _failed = [];

    /// <summary>The profiles of "Bei der Anmeldung" that ran (or were tried) at this start – the others still wait for their turn.</summary>
    private readonly HashSet<Guid> _ranAtLogin = [];
    private bool _busy;
    private bool _first = true;
    private bool _waiting;

    /// <summary>The last release of expired backups (the start of the app did one).</summary>
    private DateTimeOffset _lastPrune;

    public Scheduler(App app, bool atLogin)
    {
        _app = app;
        _atLogin = atLogin;
        _lastPrune = AppClock.Now;
        _timer.Tick += (_, _) => _ = TickAsync();
    }

    /// <summary>A due profile waits because another run is in progress (tests).</summary>
    internal bool IsWaiting => _waiting;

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

        var undo = new Button { Content = T("Rückgängig", "Undo"), Margin = new Thickness(-2, 8, 0, 0) }.Themed("MatButton.Link");
        undo.Click += async (_, _) =>
        {
            toast.Close();
            await RevertAsync(app, run);
        };
        text.Children.Add(undo);
        return toast;
    }

    /// <summary>
    /// "Rückgängig" of a notification or "Letzten Lauf rückgängig machen" of the tray: the run goes back as the user (<see cref="RunRevert.AsUserAsync"/> –
    /// the way back of every page, with the follow-up of its feature), a notification says how it went; what needs administrator rights waits in Verlauf.
    /// </summary>
    public static async Task RevertAsync(App app, CleanRun run)
    {
        try
        {
            var result = await RunRevert.AsUserAsync(run.Id);
            if (result.NeedsAdmin.Count > 0)
            {
                app.ShowMainWindow(window => window.ShowRun(run.Id));
                var restored = Texts.Count(result.Restored, T("Element", "item"), T("Elemente", "items"));
                app.Notify(T("Teilweise wiederhergestellt", "Partly restored"), result.Restored == 1
                    ? F("{0} ist zurück; der Rest braucht Administratorrechte – im Verlauf zurückholen.", "{0} is back; the rest needs administrator rights – bring it back in History.", restored)
                    : F("{0} sind zurück; der Rest braucht Administratorrechte – im Verlauf zurückholen.", "{0} are back; the rest needs administrator rights – bring it back in History.", restored), isWarning: true);
                return;
            }

            app.Notify(result.Failed == 0 ? T("Wiederhergestellt", "Restored") : T("Teilweise wiederhergestellt", "Partly restored"),
                Texts.AreBack(result.Restored, run) +
                (result.Failed > 0 ? F(" {0} nicht – Einzelheiten im Verlauf.", " {0} not – details in History.", Texts.Count(result.Failed, T("Element", "item"), T("Elemente", "items"))) : ""),
                isWarning: result.Failed > 0, navigate: window => window.ShowRun(run.Id, Pages.RunDetailView.ItemsTab));
        }
        catch (BusinessException exception)
        {
            app.Notify(T("Nicht rückgängig gemacht", "Not undone"), exception.Message, isWarning: true);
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
            await PruneAsync();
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

    /// <summary>
    /// The due profiles, one after the other. While another run or a revert is in progress (<see cref="BackupService.IsAnyRunActive"/> before the
    /// analysis: the window, the tray, "--clean" of a task; <see cref="RunBusyException"/> when one began during the analysis) the rest waits for the
    /// next tick – nothing is lost: a timed profile stays due until its scheduled run started, and "Bei der Anmeldung" stays pending for the profiles
    /// that have not run yet.
    /// </summary>
    internal async Task RunDueAsync()
    {
        var atLogin = _atLogin && _first;
        var postponed = false;
        try
        {
            var due = await Task.Run(() => ScheduleService.DueRuns(AppClock.Now, atLogin));
            foreach (var run in due.Where(run => !_failed.TryGetValue(run.Profile.Id, out var failedAt) || run.DueAt > failedAt))
            {
                var isAtLogin = run.Profile.Schedule.Kind == ScheduleKind.AtLogin;
                if (isAtLogin && _ranAtLogin.Contains(run.Profile.Id))
                {
                    continue;
                }

                if (await Task.Run(BackupService.IsAnyRunActive) || !await RunProfileAsync(run))
                {
                    postponed = true;
                    if (!_waiting)
                    {
                        Log.Info($"The scheduled clean of the profile {run.Profile.Name} waits: another run or a revert is in progress (tried again every minute)");
                    }

                    break;
                }

                if (isAtLogin)
                {
                    _ranAtLogin.Add(run.Profile.Id);
                }
            }
        }
        finally
        {
            _waiting = postponed;
            // "Bei der Anmeldung" belongs to the first check – unless that check waited for another run
            _first = _first && postponed;
        }
    }

    /// <summary>The release of expired backups, at most every <see cref="PruneInterval"/> and only while no run or revert is in progress.</summary>
    internal async Task PruneAsync()
    {
        var now = AppClock.Now;
        if (now - _lastPrune < PruneInterval)
        {
            return;
        }

        if (await Task.Run(BackupService.PruneWhenIdle) is not null)
        {
            _lastPrune = now;
        }
    }

    /// <summary>
    /// One due profile; false when it could not begin because another run or a revert holds the lock of runs and reverts (one that began during the
    /// analysis) – it stays due and waits for the next tick, without a word to the person. A failure (a full disk, the database) is told once and
    /// remembered for this due moment: the profile is not analysed again every minute, and the other due profiles still run.
    /// </summary>
    private async Task<bool> RunProfileAsync(DueRun run)
    {
        Log.Info($"Scheduled clean of the profile {run.Profile.Name} ({(run.Missed ? "missed" : "due")} {run.DueAt:yyyy-MM-dd HH:mm})");
        CleanResult result;
        try
        {
            result = await CleanService.RunProfileAsync(run.Profile, RunTrigger.Schedule, quiet: true, _stop.Token);
        }
        catch (RunBusyException)
        {
            Log.Info($"The scheduled clean of the profile {run.Profile.Name} did not begin: another run or a revert began during its analysis");
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or InvalidOperationException
                                              or Microsoft.Data.Sqlite.SqliteException
                                          || exception is OperationCanceledException && !_stop.IsCancellationRequested)
        {
            _failed[run.Profile.Id] = run.DueAt;
            Log.Warning($"The scheduled clean of the profile {run.Profile.Name} failed: {exception.Message}");
            _app.Notify(T("Geplante Reinigung nicht gelaufen", "Scheduled cleaning did not run"),
                F("Das Profil „{0}“ konnte nicht laufen: {1}", "The profile “{0}” could not run: {1}", run.Profile.Name, exception.Message), isWarning: true);
            return true;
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

        return true;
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
            _app.Notify(F("{0} können bereinigt werden", "{0} can be cleaned", Ui.FormatSize(smart.Bytes)),
                F("Das Profil „{0}“ hat Platz gefunden. Klicke, um es dir anzusehen – oder „Jetzt reinigen“ ", "The profile “{0}” found space. Click to look at it – or “Clean now” ", smart.ProfileName) +
                (OperatingSystem.IsMacOS() ? T("in der Menüleiste.", "in the menu bar.") : T("im Infobereich.", "in the notification area.")),
                navigate: window => window.Show(Section.Clean));
        }
    }
}
