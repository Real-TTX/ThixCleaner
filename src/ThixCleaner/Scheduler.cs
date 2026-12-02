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
    private bool _busy;
    private bool _first = true;

    public Scheduler(App app, bool atLogin)
    {
        _app = app;
        _atLogin = atLogin;
        _timer.Tick += (_, _) => _ = TickAsync();
    }

    public void Start()
    {
        DispatcherTimer.RunOnce(() => _ = TickAsync(), FirstCheck);
        _timer.Start();
    }

    public void Dispose()
    {
        _timer.Stop();
        _stop.Cancel();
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

    /// <summary>"Rückgängig" of a notification or "Letzte Reinigung rückgängig machen" of the tray: the run goes back, a notification says how it went.</summary>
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

    private async Task RunDueAsync()
    {
        var atLogin = _atLogin && _first;
        _first = false;
        var due = await Task.Run(() => ScheduleService.DueRuns(AppClock.Now, atLogin));
        foreach (var run in due)
        {
            Log.Info($"Scheduled clean of the profile {run.Profile.Name} ({(run.Missed ? "missed" : "due")} {run.DueAt:yyyy-MM-dd HH:mm})");
            var result = await CleanService.RunProfileAsync(run.Profile, RunTrigger.Schedule, quiet: true, _stop.Token);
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
