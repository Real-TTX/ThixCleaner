using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The schedule of the profiles (docs/DESIGN.md › Profiles, schedule): which profile is due now – "Täglich" / "Wöchentlich" at its time (local),
/// "Bei der Anmeldung" once when the tray process starts with the log-in – and the smart cleaning. A run that was missed (the computer was off)
/// runs once after the start, never twice: a profile is due when no scheduled run of it started since its last due moment, and only when that
/// moment lies after its last change. The tray process asks every minute (Scheduler) and runs a due profile through
/// <see cref="CleanService.RunProfileAsync"/>.
/// </summary>
public static class ScheduleService
{
    /// <summary>A due moment longer ago than this is a missed run (the computer was off or ThixCleaner did not run).</summary>
    public static readonly TimeSpan MissedAfter = TimeSpan.FromMinutes(5);

    /// <summary>The smart cleaning looks at most this often.</summary>
    public static readonly TimeSpan SmartCleaningInterval = TimeSpan.FromHours(24);

    /// <summary>The last moment the schedule was due at or before <paramref name="now"/> (local time); null for "Kein Zeitplan" and "Bei der Anmeldung".</summary>
    public static DateTimeOffset? LastDue(Schedule schedule, DateTimeOffset now)
    {
        var local = now.ToLocalTime();
        switch (schedule.Kind)
        {
            case ScheduleKind.Daily:
            {
                var today = At(local.Date, schedule.Time);
                return today <= now ? today : At(local.Date.AddDays(-1), schedule.Time);
            }

            case ScheduleKind.Weekly:
            {
                var back = ((int)local.DayOfWeek - (int)schedule.Weekday + 7) % 7;
                var day = At(local.Date.AddDays(-back), schedule.Time);
                return day <= now ? day : day.AddDays(-7);
            }

            default:
                return null;
        }
    }

    /// <summary>The next moment the schedule is due after <paramref name="now"/>; null for "Kein Zeitplan" and "Bei der Anmeldung".</summary>
    public static DateTimeOffset? NextDue(Schedule schedule, DateTimeOffset now)
    {
        if (LastDue(schedule, now) is not { } last)
        {
            return null;
        }

        var local = last.ToLocalTime();
        return At(local.Date.AddDays(schedule.Kind == ScheduleKind.Weekly ? 7 : 1), schedule.Time);
    }

    /// <summary>
    /// Whether a timed schedule is due: its last due moment lies after the profile's last change and no scheduled run started since that moment.
    /// </summary>
    public static bool IsDue(Schedule schedule, DateTimeOffset now, DateTimeOffset? lastRun, DateTimeOffset changedAt)
    {
        if (LastDue(schedule, now) is not { } due)
        {
            return false;
        }

        return due >= changedAt && (lastRun is null || lastRun < due);
    }

    /// <summary>
    /// The profiles due now: the timed ones by <see cref="IsDue"/> (a missed one once), and with <paramref name="atLogin"/> (the first check of a tray
    /// process started at the log-in) those of "Bei der Anmeldung".
    /// </summary>
    public static IReadOnlyList<DueRun> DueRuns(DateTimeOffset now, bool atLogin = false)
    {
        var due = new List<DueRun>();
        foreach (var profile in ProfileService.List())
        {
            switch (profile.Schedule.Kind)
            {
                case ScheduleKind.AtLogin when atLogin:
                    due.Add(new DueRun(profile, now, Missed: false));
                    break;
                case ScheduleKind.Daily or ScheduleKind.Weekly when IsDue(profile.Schedule, now, LastScheduledRun(profile), profile.UpdateDate):
                    var at = LastDue(profile.Schedule, now)!.Value;
                    due.Add(new DueRun(profile, at, Missed: now - at > MissedAfter));
                    break;
            }
        }

        return due;
    }

    /// <summary>When the last scheduled run of the profile on this device started (null: never).</summary>
    public static DateTimeOffset? LastScheduledRun(CleanProfile profile) =>
        BackupService.LocalRuns()
            .Where(run => run is { Kind: RunKind.Clean, Trigger: RunTrigger.Schedule } && string.Equals(run.ProfileName, profile.Name, StringComparison.CurrentCultureIgnoreCase))
            .Select(run => (DateTimeOffset?)run.StartedAt)
            .Max();

    /// <summary>The smart cleaning is on and has not looked for a day.</summary>
    public static bool IsSmartCheckDue(DateTimeOffset now)
    {
        var settings = SettingsService.Get();
        return settings.SmartCleaning && (settings.LastSmartCleaningCheck is not { } last || now - last >= SmartCleaningInterval);
    }

    /// <summary>
    /// The smart cleaning: when it is due, a quick analysis of this device's profile (remembered first, so it never runs twice a day); null when it is
    /// not due. Above the threshold the tray says "1,2 GB können bereinigt werden".
    /// </summary>
    public static SmartCleaningResult? SmartCheck(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!IsSmartCheckDue(now))
        {
            return null;
        }

        SettingsService.Remember(settings => settings with { LastSmartCleaningCheck = now });
        var profile = ProfileService.ForThisDevice();
        var scan = ScanService.Scan(ScanService.RequestFor(profile), cancellationToken: cancellationToken);
        var threshold = SettingsService.Get().SmartCleaningThresholdMegabytes * 1024L * 1024;
        var bytes = scan.Findings.Where(finding => finding.CanClean && finding.State == FindingState.Ready).Sum(finding => finding.Bytes);
        Log.Info($"Smart cleaning: {GermanText.Size(bytes)} can be cleaned with the profile {profile.Name}");
        return new SmartCleaningResult(bytes, threshold, profile.Name);
    }

    /// <summary>The local moment of a day at a time.</summary>
    private static DateTimeOffset At(DateTime day, TimeOnly time)
    {
        var moment = DateTime.SpecifyKind(day.Date + time.ToTimeSpan(), DateTimeKind.Unspecified);
        return new DateTimeOffset(moment, TimeZoneInfo.Local.GetUtcOffset(moment));
    }
}
