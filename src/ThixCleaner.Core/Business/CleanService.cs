using System.Text.Json;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Reinigen": cleans an analysis (<see cref="ScanService"/>) through ONE run (<see cref="BackupService.BeginRun"/>) – the golden rule: every
/// removal goes through the <see cref="RunSession"/> (SafetyGuard, the backup by the mode, the journal). Files of a rule below its roots (deepest
/// first, as the analysis counted), the recycle bin (each entry with its original place; the Trash of macOS goes back into the Trash), the
/// browsers' cookies and history with SQL on a backed-up database (<see cref="BrowserData"/>), the DNS cache and the clipboard as commands. What
/// needs administrator rights goes as one job through <see cref="ElevationService"/> into the same run (one prompt); a quiet run (schedule, tray,
/// command line) skips it unless the process has the rights. A program that must be closed and runs is skipped with the reason.
/// <see cref="Preview"/> is what the confirmation shows (<see cref="BackupService.Plan"/>: sizes, backup, "Endgültig", skipped).
/// </summary>
public static class CleanService
{
    /// <summary>What the clean of the analysis needs in the backup (the pre-check of the confirmation).</summary>
    public static IReadOnlyList<BackupNeed> NeedsOf(ScanResult scan)
    {
        var needs = new List<BackupNeed>();
        foreach (var finding in scan.Findings.Where(finding => finding.CanClean))
        {
            var canBackUp = finding.Cleaner.Revertibility != Revertibility.None;
            foreach (var location in finding.Locations)
            {
                switch (location.Kind)
                {
                    case ScanLocationKind.Database when location.Entries > 0:
                        needs.Add(new BackupNeed(location.DatabaseBytes));
                        break;
                    case ScanLocationKind.Files or ScanLocationKind.Entry when location.Bytes > 0:
                        needs.Add(new BackupNeed(location.Bytes, finding.Cleaner.Recreatable, canBackUp, Divisible: location.Kind == ScanLocationKind.Files));
                        break;
                }
            }
        }

        return needs;
    }

    /// <summary>The confirmation: the backup plan, what is final, what is skipped, what asks for administrator rights and until when the backup stays.</summary>
    public static CleanPreview Preview(ScanResult scan)
    {
        var plan = BackupService.Plan(NeedsOf(scan));
        var cleaned = scan.Findings.Where(finding => finding.CanClean).ToList();
        var finalAll = plan.Mode == BackupMode.None;
        var backsUp = plan.BackupBytes > 0 || plan.Mode != BackupMode.None && cleaned.Any(finding => finding.Entries > 0);
        return new CleanPreview
        {
            Plan = plan,
            Cleaned = cleaned,
            Final = [.. cleaned.Where(finding => finalAll || finding.Cleaner.Revertibility == Revertibility.None)],
            Skipped = [.. scan.Findings.Where(finding => finding.State is FindingState.Blocked or FindingState.NoAccess)],
            NeedsAdmin = [.. cleaned.Where(finding => finding.State == FindingState.NeedsAdmin)],
            Bytes = cleaned.Sum(finding => finding.Bytes),
            Files = cleaned.Sum(finding => finding.Files),
            Entries = cleaned.Sum(finding => finding.Entries),
            BackupUntil = backsUp ? AppClock.Now.AddDays(SettingsService.Get().BackupRetentionDays) : null,
        };
    }

    /// <summary>Cleans the analysis through one run; the run and its items come back (a cancelled clean is a run "Abgebrochen" with what it did).</summary>
    public static Task<CleanResult> CleanAsync(ScanResult scan, CleanOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => CleanCoreAsync(scan, options ?? new CleanOptions(), cancellationToken));

    /// <summary>
    /// The run of a profile (schedule, tray, command line, "Alles bereinigen"): its cleaners on this machine, its own folders and its patterns,
    /// analysed and cleaned. <paramref name="quiet"/>: no prompt – what needs administrator rights is skipped unless the process has them.
    /// </summary>
    public static async Task<CleanResult> RunProfileAsync(CleanProfile profile, RunTrigger trigger, bool quiet, CancellationToken cancellationToken = default)
    {
        var scan = await ScanService.ScanAsync(ScanService.RequestFor(profile), null, cancellationToken).ConfigureAwait(false);
        if (scan.Cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        return await CleanAsync(scan, new CleanOptions { Trigger = trigger, Quiet = quiet }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// "Sicherungen freigeben" of the overview: every backup of this device goes (<see cref="HistoryActions.DeleteAllBackups"/>, the same as
    /// "Alle Sicherungen löschen" in the settings – the space is free at once; those runs can no longer be reverted). The bytes released.
    /// </summary>
    public static long ReleaseBackups() => HistoryActions.DeleteAllBackups().Bytes;

    private static async Task<CleanResult> CleanCoreAsync(ScanResult scan, CleanOptions options, CancellationToken cancellationToken)
    {
        var findings = scan.Findings
            .Where(finding => finding.CanClean || finding.State is FindingState.Blocked or FindingState.NoAccess)
            .Select((finding, index) => (Finding: finding, Index: index))
            .OrderByDescending(pair => ScanService.DepthOf(pair.Finding))
            .ThenBy(pair => pair.Index)
            .Select(pair => pair.Finding)
            .ToList();
        var spared = SparedPatterns(scan, findings);
        // read before the run begins: between BeginRun and the try below nothing may fail (the run would stay active and keep its lock)
        var keeps = CookieKeepService.List();
        var session = BackupService.BeginRun(new RunStart(RunKind.Clean, options.Trigger)
        {
            ProfileName = scan.ProfileName,
            Plan = options.Plan,
            AllowWithoutBackup = options.AllowWithoutBackup,
            ExcludePatterns = [.. scan.ExcludePatterns, .. spared],
            Progress = options.Progress,
        });
        var jobs = new List<JobOperation>();
        RunOutcome? outcome = null;
        try
        {
            foreach (var finding in findings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await CleanFindingAsync(session, finding, keeps, jobs, cancellationToken).ConfigureAwait(false);
            }

            if (jobs.Count > 0)
            {
                await RunJobsAsync(session, jobs, options, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            outcome = RunOutcome.Cancelled;
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        var run = session.Complete(outcome);
        Log.Info($"Clean {run.Id} ({options.Trigger}): {run.Summary}");
        return new CleanResult(run, session.Items);
    }

    /// <summary>One cleaner: skipped with the reason, or its places through the session (what needs administrator rights into the job).</summary>
    private static async Task CleanFindingAsync(RunSession session, ScanFinding finding, IReadOnlyList<CookieKeep> keeps, List<JobOperation> jobs,
        CancellationToken cancellationToken)
    {
        var cleaner = finding.Cleaner;
        var options = ItemOptions.For(cleaner.Id, cleaner.Recreatable);
        if (ScanService.BlockingProcessOf(cleaner) is not null)
        {
            session.Skip($"{cleaner.Group} – {cleaner.Name}", F("{0} läuft – {1} übersprungen. Bitte {0} schließen und noch einmal.",
                    "{0} is running – {1} skipped. Please close {0} and try again.", cleaner.Group, cleaner.Name),
                options with { Kind = KindOf(cleaner) });
            return;
        }

        if (finding.State == FindingState.NoAccess)
        {
            var place = finding.Locations.FirstOrDefault()?.Path ?? cleaner.Name;
            session.Skip(place, Machine.IsMacOS
                ? T("Nicht lesbar – ThixCleaner braucht dafür „Festplattenvollzugriff“ (Systemeinstellungen › Datenschutz & Sicherheit).",
                    "Unreadable – ThixCleaner needs “Full Disk Access” for it (System Settings › Privacy & Security).")
                : T("Nicht lesbar – übersprungen.", "Unreadable – skipped."), options with { Kind = KindOf(cleaner) });
            return;
        }

        var elevate = AccessGuard.NeedsElevation(cleaner.RequiresAdmin);
        foreach (var location in finding.Locations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (location.Kind)
            {
                case ScanLocationKind.Files when location.Rule is { } rule && (location.Files > 0 || elevate && location.Unreadable):
                    if (elevate)
                    {
                        jobs.Add(JobOperation.RemoveRuleMatches(rule, location.Root, options));
                    }
                    else
                    {
                        session.RemoveRuleMatches(rule, location.Root, options, cancellationToken);
                    }

                    break;
                case ScanLocationKind.Entry when !location.Unreadable && location.Files + location.Bytes > 0:
                    RemoveEntry(session, location, options);
                    break;
                case ScanLocationKind.Database when location.Entries > 0 || location.Unreadable && !MachinePath.AreEqual(location.Path, location.Root):
                    // a database that was locked during the analysis (its browser ran) is counted again now
                    BrowserData.Clean(session, cleaner, location.Path, location.Root, keeps);
                    break;
                case ScanLocationKind.Command:
                    await RunCommandAsync(session, cleaner, elevate, jobs, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>An entry of the recycle bin (with its metadata file on Windows) or of the Trash: into the backup with its original place.</summary>
    private static void RemoveEntry(RunSession session, ScanLocation location, ItemOptions options)
    {
        var data = location.OriginalPath.Length > 0
            ? JsonSerializer.Serialize(new RecycleBinItemData { OriginalPath = location.OriginalPath }, CleanerStore.Json)
            : null;
        var item = session.RemoveFile(location.Path, location.Root, options with { Data = data });
        if (location.CompanionPath.Length > 0 && item.Outcome == RunItemOutcome.Removed)
        {
            // the $I file is marked: the history shows it with its $R file's name and restores the two together
            var companion = JsonSerializer.Serialize(new RecycleBinItemData { OriginalPath = location.OriginalPath, IsCompanion = true }, CleanerStore.Json);
            session.RemoveFile(location.CompanionPath, location.Root, options with { Data = companion, Kind = RunItemKind.File });
        }
    }

    /// <summary>The DNS cache (Windows: ipconfig; macOS as administrator: dscacheutil and mDNSResponder) or the clipboard.</summary>
    private static async Task RunCommandAsync(RunSession session, CleanerDefinition cleaner, bool elevate, List<JobOperation> jobs, CancellationToken cancellationToken)
    {
        var options = new ItemOptions { CleanerId = cleaner.Id, Kind = RunItemKind.Command };
        (string Description, string Program, string[] Arguments)[] commands = (cleaner.Action, Machine.IsWindows) switch
        {
            (CleanerAction.FlushDns, true) => [(T("DNS-Cache geleert", "DNS cache flushed"), "ipconfig", new[] { "/flushdns" })],
            (CleanerAction.FlushDns, false) =>
            [
                (T("DNS-Cache geleert", "DNS cache flushed"), "/usr/bin/dscacheutil", new[] { "-flushcache" }),
                (T("mDNSResponder neu gestartet", "mDNSResponder restarted"), "/usr/bin/killall", new[] { "-HUP", "mDNSResponder" }),
            ],
            (CleanerAction.ClearClipboard, true) => [(T("Zwischenablage geleert", "Clipboard cleared"), "cmd", new[] { "/c", "echo off | clip" })],
            _ => [(T("Zwischenablage geleert", "Clipboard cleared"), "osascript", new[] { "-e", "set the clipboard to \"\"" })],
        };
        foreach (var (description, program, arguments) in commands)
        {
            if (elevate)
            {
                jobs.Add(JobOperation.RunCommand(description, program, arguments, options));
            }
            else
            {
                await session.RunCommandAsync(description, program, arguments, options, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>What needs administrator rights: one job, one prompt – or, in a quiet run without the rights, skipped with the reason.</summary>
    private static async Task RunJobsAsync(RunSession session, List<JobOperation> jobs, CleanOptions options, CancellationToken cancellationToken)
    {
        if (options.Quiet)
        {
            foreach (var job in jobs)
            {
                session.Skip(job.Kind == JobOperationKind.RunCommand ? job.Description : job.Root,
                    T("Braucht Administratorrechte – bei einer Reinigung ohne Fenster übersprungen.", "Needs administrator rights – skipped in a cleaning without a window."),
                    new ItemOptions { CleanerId = job.CleanerId, Kind = job.Kind == JobOperationKind.RunCommand ? RunItemKind.Command : RunItemKind.Files });
            }

            return;
        }

        await ElevationService.RunElevatedAsync(session, ElevationService.CreateJob(session, jobs), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The roots of findings left out of the clean that lie inside a root of a cleaned finding (the caches of a browser in the user caches): patterns
    /// that keep the wider clean off them, so it takes what the analysis counted.
    /// </summary>
    private static List<string> SparedPatterns(ScanResult scan, IReadOnlyList<ScanFinding> cleaned)
    {
        var roots = cleaned.SelectMany(finding => finding.Locations).Where(location => location.Kind == ScanLocationKind.Files).Select(location => location.Path).ToList();
        return
        [
            .. scan.Spared
                .Where(spared => roots.Any(root => MachinePath.IsInside(spared, root)))
                .Select(spared => MachinePath.Normalize(spared).Replace('\\', '/') + "/*"),
        ];
    }

    private static RunItemKind KindOf(CleanerDefinition cleaner) => cleaner.Action switch
    {
        CleanerAction.BrowserCookies or CleanerAction.BrowserHistory => RunItemKind.DatabaseRows,
        CleanerAction.FlushDns or CleanerAction.ClearClipboard => RunItemKind.Command,
        _ => RunItemKind.Files,
    };
}
