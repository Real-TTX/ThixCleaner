using System.Globalization;
using System.Runtime.ExceptionServices;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Tweaks" (docs/DESIGN.md › Tweaks): the state of every tweak of the machine (<see cref="ListAsync"/>), the exact changes of applying tweaks or
/// setting them back to the standard (<see cref="PlanAsync"/>, the confirmation), and the run that makes them (<see cref="ApplyAsync"/>): ONE run of
/// kind <see cref="RunKind.Tweak"/> with one item per change – on Windows through the registry primitives of <see cref="RunSession"/> (HKLM
/// through the elevated helper, whose allow-list is the catalog), on macOS through <c>defaults</c> with the value before (type and data) in the
/// journal. Nothing is written beside the run. The way back is the one of Verlauf (<see cref="RevertAsync"/>): a value changed since is never
/// overwritten. The page names tweaks by their ids only – keys and values always come from the catalog and the machine.
///
/// Refused here, whatever the page shows: the policy DisableTweaks (a revert of applied tweaks stays possible), tweaks an organisation manages, tweaks this system
/// does not have, values that cannot be read. Restarting Explorer, Finder or Dock is the person's click (<see cref="RestartAsync"/>), never
/// automatic.
/// </summary>
public static partial class TweakService
{
    /// <summary>How long a restart of the Explorer waits for Windows to start it again before it starts it itself.</summary>
    internal static TimeSpan ExplorerRestartWait { get; set; } = TimeSpan.FromSeconds(5);

    // ---- Reading ------------------------------------------------------------------------------------------------------

    /// <summary>Every tweak of the machine with its state (the tweaks this system does not have are counted, the page hides them).</summary>
    public static async Task<TweakList> ListAsync(CancellationToken cancellationToken = default)
    {
        var list = await ReadAsync(TweakCatalog.ForThisMachine(), cancellationToken).ConfigureAwait(false);
        UpdateThisDevice(list.Entries, createRow: false);
        return list;
    }

    /// <summary>One tweak with its state (an unknown id is refused).</summary>
    public static async Task<TweakEntry> GetAsync(string tweakId, CancellationToken cancellationToken = default)
    {
        var list = await ReadAsync([Known(tweakId)], cancellationToken).ConfigureAwait(false);
        return list.Entries[0];
    }

    /// <summary>
    /// What the page shows of a list: never what this system does not have; the filter (Geändert = applied, in part or with a value of its own;
    /// Empfohlen = recommended and not applied), the area, the search (name, description, area, the names of the values) and the order.
    /// </summary>
    public static IReadOnlyList<TweakEntry> Query(TweakList list, TweakQuery query)
    {
        IEnumerable<TweakEntry> entries = list.Available;
        entries = query.Filter switch
        {
            TweakFilter.Changed => entries.Where(entry => entry.IsChanged),
            TweakFilter.Default => entries.Where(entry => entry.State == TweakState.Default),
            TweakFilter.Recommended => entries.Where(entry => entry.IsRecommended && entry.State is not (TweakState.Applied or TweakState.Managed)),
            _ => entries,
        };
        if (query.Category is { } category)
        {
            entries = entries.Where(entry => entry.Tweak.Category == category);
        }

        if (query.Search.Trim() is { Length: > 0 } search)
        {
            entries = entries.Where(entry => Matches(entry.Tweak, search));
        }

        var byName = StringComparer.Create(CultureInfo.GetCultureInfo("de-DE"), ignoreCase: true);
        return query.Sort switch
        {
            TweakSort.Name => [.. entries.OrderBy(entry => entry.Tweak.Name, byName)],
            TweakSort.State => [.. entries.OrderBy(entry => StateOrder(entry.State)).ThenBy(entry => entry.Tweak.Name, byName)],
            _ => [.. entries.OrderBy(entry => entry.Tweak.Category).ThenBy(entry => entry.Tweak.Name, byName)],
        };
    }

    // ---- Planning and applying ------------------------------------------------------------------------------------------

    /// <summary>
    /// What applying the tweaks (or setting them back to the standard) will do: only the changes not at their target yet, the tweaks left out with
    /// their reason, the restarts, the backup's pre-check. An unknown id is refused; so is everything under the policy DisableTweaks.
    /// </summary>
    public static async Task<TweakPlan> PlanAsync(IReadOnlyCollection<string> tweakIds, TweakSide side, CancellationToken cancellationToken = default)
    {
        AccessGuard.EnsureTweaksAllowed();
        var tweaks = KnownAll(tweakIds);
        var list = await ReadAsync(tweaks, cancellationToken).ConfigureAwait(false);
        var (targets, skipped) = TargetsOf(list.Entries, side);
        var steps = targets.Select(target => new TweakStep(target.Tweak, target.State.Change, target.Before, target.After, target.NeedsAdmin)).ToList();
        return new TweakPlan
        {
            Side = side,
            TweakIds = [.. tweaks.Select(tweak => tweak.Id)],
            Steps = steps,
            Skipped = skipped,
            Effects = targets.Select(target => target.Tweak.Effect).Where(effect => effect != TweakEffect.Immediately).ToHashSet(),
            Backup = BackupService.Plan(targets.Select(target => new BackupNeed(Math.Max(1, target.Bytes)))),
            NeedsAdmin = targets.Any(target => target.NeedsAdmin),
        };
    }

    /// <summary>Plans and applies the tweaks in one go (the confirmation was elsewhere: tests, "Übernehmen" after its sheet).</summary>
    public static async Task<TweakResult> ApplyAsync(IReadOnlyCollection<string> tweakIds, CancellationToken cancellationToken = default) =>
        await ApplyAsync(await PlanAsync(tweakIds, TweakSide.Applied, cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>Plans and sets the tweaks back to the standard in one go.</summary>
    public static async Task<TweakResult> ResetAsync(IReadOnlyCollection<string> tweakIds, CancellationToken cancellationToken = default) =>
        await ApplyAsync(await PlanAsync(tweakIds, TweakSide.Default, cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Makes the confirmed plan: every tweak of it is read again (the plan names ids, never keys), and only the confirmed changes that are still to do
    /// are made – one run of kind Tweak, one item per change. "Schon so eingestellt" when nothing is left. A BusinessException of
    /// <see cref="BackupService.BeginRun"/> (<see cref="RunBusyException"/>: another run or revert of any ThixCleaner process holds the lock;
    /// RequireBackup) goes to the caller unchanged and leaves nothing behind. Once the run has begun, nothing fails outside the guard that completes it:
    /// a cancellation completes it as cancelled, any other error through <see cref="BackupService.Abort"/> – never a run left active with its lock.
    /// </summary>
    public static async Task<TweakResult> ApplyAsync(TweakPlan plan, bool allowWithoutBackup = false, CancellationToken cancellationToken = default)
    {
        AccessGuard.EnsureTweaksAllowed();
        var tweaks = KnownAll(plan.TweakIds);
        var list = await ReadAsync(tweaks, cancellationToken).ConfigureAwait(false);
        var targets = TargetsOf(list.Entries, plan.Side).Targets
            .Where(target => plan.Steps.Any(step => step.Tweak.Id == target.Tweak.Id && SamePlace(step.Change, target.State.Change)))
            .ToList();
        if (targets.Count == 0)
        {
            throw new BusinessException(plan.Side == TweakSide.Applied
                ? T("Schon so eingestellt – es gibt nichts anzuwenden.", "Already set this way – there is nothing to apply.")
                : T("Steht schon auf Standard – es gibt nichts zurückzusetzen.", "Already at default – there is nothing to reset."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        // made before the run begins: between BeginRun and the guard below nothing may fail (the run would stay active and keep its lock)
        var done = targets.Select(target => target.Tweak).DistinctBy(tweak => tweak.Id).ToList();
        var session = BackupService.BeginRun(new RunStart(RunKind.Tweak) { Plan = plan.Backup, AllowWithoutBackup = allowWithoutBackup });
        OperationCanceledException? cancelled = null;
        ExceptionDispatchInfo? failure = null;
        try
        {
            try
            {
                if (Machine.IsWindows)
                {
                    await ApplyRegistryAsync(session, targets, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ApplyPreferencesAsync(session, targets, plan.Side, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException exception)
            {
                // what was changed until then is recorded: the run is completed as cancelled below
                cancelled = exception;
            }

            Polish(session, plan.Side);
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            failure = ExceptionDispatchInfo.Capture(exception);
        }

        if (failure is not null || cancelled is not null)
        {
            if (cancelled is not null && failure is null)
            {
                session.Complete(RunOutcome.Cancelled, SummaryOf(plan.Side, done, session.Items, cancelled: true));
            }

            // the values it changed until then are applied: this device's tweak set tells so (it never throws, the error stays the run's own)
            await RememberThisDeviceAsync(CancellationToken.None).ConfigureAwait(false);
            (failure ?? ExceptionDispatchInfo.Capture(cancelled!)).Throw();
        }

        // what happened is recorded: the run is completed even when the token was cancelled meanwhile
        var items = session.Items;
        var run = session.Complete(summary: SummaryOf(plan.Side, done, items, cancelled: false));
        await RememberThisDeviceAsync(CancellationToken.None).ConfigureAwait(false);
        var pending = done
            .Where(tweak => tweak.Effect != TweakEffect.Immediately && items.Any(item => item.CleanerId == tweak.CleanerId && item.Outcome == RunItemOutcome.Removed))
            .Select(tweak => tweak.Effect)
            .Distinct()
            .ToList();
        return new TweakResult(run, items, pending, plan.Side);
    }

    /// <summary>
    /// "Rückgängig machen" of a run of tweaks (the result card): the one way back of every page (<see cref="RunRevert.AllAsync"/> – as the user, HKLM
    /// through the helper; this device's tweak set is written again by the follow-up every revert of a run of tweaks ends with) – also under
    /// DisableTweaks for a run that applied them (it puts back the system's values), never for a run that set them to the standard
    /// (<see cref="RevertRefusal"/>: that would apply them again).
    /// </summary>
    public static Task<RevertResult> RevertAsync(Guid runId, CancellationToken cancellationToken = default) => RunRevert.AllAsync(runId, cancellationToken);

    /// <summary>
    /// The guard of every revert of a run of tweaks (Verlauf, the page, the tray – <see cref="RevertService.RegisterGuard"/>): under DisableTweaks the
    /// items of a tweak a run set to its standard do not go back, because putting back what was there before would apply the tweak again.
    /// </summary>
    internal static string? RevertRefusal(IReadOnlyList<RunItem> items)
    {
        if (AccessGuard.CanApplyTweaks)
        {
            return null;
        }

        var reapplied = items.GroupBy(item => item.CleanerId)
            .Select(group => TweakCatalog.FromCleanerId(group.Key) is { } tweak && SideOf(tweak, [.. group]) == TweakSide.Default ? tweak : null)
            .OfType<TweakDefinition>()
            .ToList();
        return reapplied.Count == 0
            ? null
            : F("Tweaks wurden von einem Administrator deaktiviert (Richtlinie DisableTweaks) – {0} ",
                  "Tweaks were turned off by an administrator (policy DisableTweaks) – {0} ", NamesOf(reapplied)) +
              (reapplied.Count == 1
                  ? T("bleibt auf Standard, denn Rückgängigmachen würde den Tweak wieder anwenden.", "stays at default, because undoing would apply the tweak again.")
                  : T("bleiben auf Standard, denn Rückgängigmachen würde die Tweaks wieder anwenden.", "stay at default, because undoing would apply the tweaks again."));
    }

    /// <summary>"„A“", "„A“ und „B“", "„A“, „B“ und 2 weitere" – the names of tweaks in a sentence (quotes in a name nested: ‚Bilder‘).</summary>
    internal static string NamesOf(IReadOnlyList<TweakDefinition> tweaks)
    {
        var names = tweaks.Select(tweak => GermanText.Quoted(tweak.Name)).ToList();
        return names.Count switch
        {
            0 => "",
            1 => names[0],
            2 or 3 => F("{0} und {1}", "{0} and {1}", string.Join(", ", names[..^1]), names[^1]),
            _ => F("{0} und {1} weitere", "{0} and {1} more", string.Join(", ", names[..2]), GermanText.Count(names.Count - 2)),
        };
    }

    /// <summary>The runs of this device that changed the tweak (newest first), each with its way and how it ended.</summary>
    public static IReadOnlyList<TweakHistoryEntry> HistoryOf(string tweakId)
    {
        var tweak = Known(tweakId);
        var runs = HistoryService.Runs(new RunQuery { Kind = RunKind.Tweak, Local = true, PageSize = 100_000 }).Runs;
        var history = new List<TweakHistoryEntry>();
        foreach (var run in runs)
        {
            var items = HistoryService.Items(run.Id).Where(item => item.CleanerId == tweak.CleanerId).ToList();
            if (items.Count == 0)
            {
                continue;
            }

            var side = SideOf(tweak, items);
            var outcome = items.Any(item => item.Outcome == RunItemOutcome.Restored) ? RunItemOutcome.Restored
                : items.Any(item => item.Outcome == RunItemOutcome.RestoreFailed) ? RunItemOutcome.RestoreFailed
                : items.Any(item => item.Outcome == RunItemOutcome.Failed) ? RunItemOutcome.Failed
                : items.All(item => item.Outcome == RunItemOutcome.Skipped) ? RunItemOutcome.Skipped
                : RunItemOutcome.Removed;
            var verb = side == TweakSide.Applied ? T("Angewendet", "Applied") : T("Auf Standard zurückgesetzt", "Reset to default");
            var message = outcome switch
            {
                RunItemOutcome.Restored => F("{0} – rückgängig gemacht", "{0} – undone", verb),
                RunItemOutcome.RestoreFailed => F("{0} – nicht rückgängig gemacht", "{0} – not undone", verb),
                RunItemOutcome.Failed => F("{0} – mit Fehlern", "{0} – with errors", verb),
                RunItemOutcome.Skipped => F("{0} – übersprungen", "{0} – skipped", verb),
                _ => verb,
            };
            history.Add(new TweakHistoryEntry(run, side, outcome, message));
        }

        return history;
    }

    // ---- Restarts -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Restarts what a tweak needs to show (only when the person clicks it): Windows ends the Explorer of this session (Windows starts it again; if
    /// not, ThixCleaner does – refused while ThixCleaner itself runs with administrator rights), macOS ends Finder, Dock or the menu bar
    /// (SystemUIServer) with killall – fixed commands, never with administrator rights, no data changes (no run). Signing out or a restart of the
    /// computer is never done here.
    /// </summary>
    public static async Task RestartAsync(TweakEffect effect, CancellationToken cancellationToken = default)
    {
        switch (effect)
        {
            case TweakEffect.ExplorerRestart when Machine.IsWindows:
                await RestartExplorerAsync(cancellationToken).ConfigureAwait(false);
                return;
            case TweakEffect.FinderRestart when Machine.IsMacOS:
                await KillAllAsync("Finder", cancellationToken).ConfigureAwait(false);
                return;
            case TweakEffect.DockRestart when Machine.IsMacOS:
                await KillAllAsync("Dock", cancellationToken).ConfigureAwait(false);
                return;
            case TweakEffect.MenuBarRestart when Machine.IsMacOS:
                await KillAllAsync("SystemUIServer", cancellationToken).ConfigureAwait(false);
                return;
            default:
                throw new BusinessException(effect switch
                {
                    TweakEffect.SignOut => T("Das wirkt nach dem nächsten Abmelden – ThixCleaner meldet nicht selbst ab.",
                        "This takes effect after the next sign-out – ThixCleaner does not sign you out itself."),
                    TweakEffect.Restart => T("Das wirkt nach einem Neustart des Computers – ThixCleaner startet ihn nicht selbst neu.",
                        "This takes effect after a restart of the computer – ThixCleaner does not restart it itself."),
                    TweakEffect.Immediately => T("Das wirkt sofort – ein Neustart ist nicht nötig.", "This takes effect at once – no restart is needed."),
                    _ => T("Diesen Neustart gibt es auf diesem System nicht.", "This restart does not exist on this system."),
                });
        }
    }

    /// <summary>
    /// The Explorer of this session only: <c>taskkill /f /fi "SESSION eq &lt;id&gt;" /im explorer.exe</c>, then the wait for an Explorer in this session
    /// (another signed-in user's never counts and is never ended). Never from a ThixCleaner with administrator rights: taskkill would reach every
    /// session, and a shell it started would run with those rights.
    /// </summary>
    private static async Task RestartExplorerAsync(CancellationToken cancellationToken)
    {
        if (Machine.IsElevated)
        {
            throw new BusinessException(T("ThixCleaner läuft mit Administratorrechten – so startet es den Explorer nicht neu (er liefe danach mit diesen " +
                                          "Rechten). Bitte abmelden und wieder anmelden.",
                                          "ThixCleaner runs with administrator rights – so it does not restart the Explorer (it would then run with these " +
                                          "rights). Please sign out and sign in again."));
        }

        var system = Machine.Paths[KnownFolder.System];
        var taskkill = system is null ? "taskkill" : MachinePath.Combine(system, "taskkill.exe");
        if (Machine.Commands.Find(taskkill) is null)
        {
            throw new BusinessException(T("taskkill fehlt – der Explorer lässt sich nicht neu starten.", "taskkill is missing – the Explorer cannot be restarted."));
        }

        // Windows starts the shell again by itself (AutoRestartShell); when it does not within a few seconds, ThixCleaner starts it
        string[] session = Machine.Processes.ThisSession is { } id ? ["/fi", $"SESSION eq {id.ToString(CultureInfo.InvariantCulture)}"] : [];
        await Machine.Commands.RunAsync(taskkill, ["/f", .. session, "/im", "explorer.exe"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var wait = ExplorerRestartWait;
        var until = DateTimeOffset.UtcNow + wait;
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(TimeSpan.FromTicks(Math.Min(wait.Ticks, TimeSpan.FromSeconds(1).Ticks)), cancellationToken).ConfigureAwait(false);
        }

        while (!Machine.Processes.IsRunningInThisSession("explorer") && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        if (Machine.Processes.IsRunningInThisSession("explorer"))
        {
            return;
        }

        var cmd = system is null ? "cmd" : MachinePath.Combine(system, "cmd.exe");
        var started = await Machine.Commands.RunAsync(cmd, ["/c", "start", "", "explorer.exe"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!started.Succeeded)
        {
            throw new BusinessException(F("Der Explorer ließ sich nicht wieder starten ({0}). Bitte abmelden und wieder anmelden.",
                "The Explorer could not be started again ({0}). Please sign out and sign in again.", started.Message));
        }
    }

    private static async Task KillAllAsync(string process, CancellationToken cancellationToken)
    {
        if (Machine.IsElevated)
        {
            // as root, killall would end that program of every signed-in user
            throw new BusinessException(F("ThixCleaner läuft mit Administratorrechten – so startet es „{0}“ nicht neu. Bitte abmelden und wieder anmelden.",
                "ThixCleaner runs with administrator rights – so it does not restart “{0}”. Please sign out and sign in again.", process));
        }

        const string killall = "/usr/bin/killall";
        if (Machine.Commands.Find(killall) is null)
        {
            throw new BusinessException(T("killall fehlt – bitte abmelden und wieder anmelden.", "killall is missing – please sign out and sign in again."));
        }

        var result = await Machine.Commands.RunAsync(killall, [process], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new BusinessException(F("„{0}“ ließ sich nicht neu starten ({1}).", "“{0}” could not be restarted ({1}).", process, result.Message));
        }
    }

    // ---- The version of the system ----------------------------------------------------------------------------------------

    private static (MachineContext Machine, Version? Version)? _macVersion;

    /// <summary>
    /// The version of the system: Windows 10.0.&lt;CurrentBuild&gt;.&lt;UBR&gt; from the registry (never ProductName – it says "Windows 10" on
    /// Windows 11), macOS from <c>sw_vers -productVersion</c> (16.x is 26, the compatibility number), kept per machine. Null when it cannot be read.
    /// </summary>
    public static async Task<Version?> SystemVersionAsync(CancellationToken cancellationToken = default)
    {
        if (Machine.IsWindows)
        {
            return WindowsVersion();
        }

        var current = Machine.Current;
        if (_macVersion is { } cached && ReferenceEquals(cached.Machine, current))
        {
            return cached.Version;
        }

        var version = await MacVersionAsync(cancellationToken).ConfigureAwait(false);
        _macVersion = (current, version);
        return version;
    }

    /// <summary>"Windows 11 23H2", "macOS 14 Sonoma".</summary>
    public static string VersionName(Version version, OsPlatform platform)
    {
        if (platform == OsPlatform.MacOS)
        {
            var name = version.Major switch
            {
                13 => " Ventura",
                14 => " Sonoma",
                15 => " Sequoia",
                26 => " Tahoe",
                27 => " Golden Gate",
                _ => "",
            };
            return $"macOS {version.Major}{name}";
        }

        var build = Math.Max(0, version.Build);
        var release = build switch
        {
            >= 26200 => "Windows 11 25H2",
            >= 26100 => "Windows 11 24H2",
            >= 22631 => "Windows 11 23H2",
            >= 22621 => "Windows 11 22H2",
            >= 22000 => "Windows 11",
            >= 19045 => "Windows 10 22H2",
            >= 19042 => "Windows 10 20H2",
            >= 19041 => "Windows 10 2004",
            >= 17134 => "Windows 10 1803",
            >= 15063 => "Windows 10 1703",
            >= 14393 => "Windows 10 1607",
            _ => "Windows 10",
        };
        return version.Revision > 0 ? $"{release} (Build {build}.{version.Revision})" : release;
    }

    private static Version? WindowsVersion()
    {
        const string key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        try
        {
            var major = Machine.Registry.GetValue(key, "CurrentMajorVersionNumber")?.Number;
            var minor = Machine.Registry.GetValue(key, "CurrentMinorVersionNumber")?.Number ?? 0;
            var buildText = Machine.Registry.GetValue(key, "CurrentBuild")?.Text ?? Machine.Registry.GetValue(key, "CurrentBuildNumber")?.Text;
            var revision = Machine.Registry.GetValue(key, "UBR")?.Number ?? 0;
            if (major is null || !int.TryParse(buildText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var build))
            {
                return null;
            }

            return new Version((int)major, (int)minor, build, (int)Math.Clamp(revision, 0, int.MaxValue));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static async Task<Version?> MacVersionAsync(CancellationToken cancellationToken)
    {
        if (Machine.Commands.Find("sw_vers") is null)
        {
            return null;
        }

        var result = await Machine.Commands.RunAsync("sw_vers", ["-productVersion"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var text = result.Output.Trim();
        if (!result.Succeeded || text.Length == 0)
        {
            return null;
        }

        if (!text.Contains('.', StringComparison.Ordinal))
        {
            text += ".0";
        }

        if (!Version.TryParse(text, out var version))
        {
            return null;
        }

        // a program built for an older SDK hears 16.x on macOS 26
        return version.Major == 16 ? new Version(26, Math.Max(0, version.Minor)) : version;
    }

    // ---- Plumbing -----------------------------------------------------------------------------------------------------

    private static TweakDefinition Known(string tweakId) =>
        TweakCatalog.ById(tweakId) ?? throw new BusinessException(F("Den Tweak „{0}“ gibt es nicht.", "The tweak “{0}” does not exist.", tweakId));

    private static List<TweakDefinition> KnownAll(IReadOnlyCollection<string> tweakIds)
    {
        if (tweakIds.Count == 0)
        {
            throw new BusinessException(T("Bitte mindestens einen Tweak auswählen.", "Please select at least one tweak."));
        }

        return [.. tweakIds.Distinct(StringComparer.Ordinal).Select(Known)];
    }

    private static bool Matches(TweakDefinition tweak, string search) =>
        tweak.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || tweak.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || TweakCatalog.CategoryName(tweak.Category).Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || tweak.Changes.Any(change => change.Name.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static int StateOrder(TweakState state) => state switch
    {
        TweakState.Applied => 0,
        TweakState.Partial => 1,
        TweakState.Unknown => 2,
        TweakState.Default => 3,
        TweakState.Managed => 4,
        _ => 5,
    };

    private static bool SamePlace(TweakChange first, TweakChange second) =>
        first.Place.Equals(second.Place, StringComparison.OrdinalIgnoreCase) && first.Name.Equals(second.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "„Dateiendungen anzeigen“ angewendet", "„Vorschläge in den Einstellungen aus“ teilweise angewendet · 1 Wert übersprungen", "3 Tweaks auf
    /// Standard zurückgesetzt" – tweaks counted as tweaks, what was skipped or failed as values; never a path.
    /// </summary>
    private static string SummaryOf(TweakSide side, IReadOnlyList<TweakDefinition> tweaks, IReadOnlyList<RunItem> items, bool cancelled)
    {
        var done = tweaks.Where(tweak => DoneOf(tweak, items) == true).ToList();
        var partial = tweaks.Where(tweak => DoneOf(tweak, items) is null).ToList();
        var verb = side == TweakSide.Applied ? T("angewendet", "applied") : T("auf Standard zurückgesetzt", "reset to default");
        var parts = new List<string>();
        if (done.Count > 0)
        {
            parts.Add(done.Count == 1 ? $"{GermanText.Quoted(done[0].Name)} {verb}" : F("{0} Tweaks {1}", "{0} tweaks {1}", GermanText.Count(done.Count), verb));
        }

        if (partial.Count > 0)
        {
            parts.Add(partial.Count == 1
                ? F("{0} teilweise {1}", "{0} partially {1}", GermanText.Quoted(partial[0].Name), verb)
                : F("{0} Tweaks teilweise {1}", "{0} tweaks partially {1}", GermanText.Count(partial.Count), verb));
        }

        if (parts.Count == 0)
        {
            parts.Add(side == TweakSide.Applied ? T("Kein Tweak angewendet", "No tweak applied") : T("Kein Tweak zurückgesetzt", "No tweak reset"));
        }

        var skipped = items.Count(item => item.Outcome == RunItemOutcome.Skipped);
        var failed = items.Count(item => item.Outcome == RunItemOutcome.Failed);
        if (skipped > 0)
        {
            parts.Add(F("{0} übersprungen", "{0} skipped", GermanText.Count(skipped, T("Wert", "value"), T("Werte", "values"))));
        }

        if (failed > 0)
        {
            parts.Add(F("{0} fehlgeschlagen", "{0} failed", GermanText.Count(failed, T("Wert", "value"), T("Werte", "values"))));
        }

        if (cancelled)
        {
            parts.Add(T("abgebrochen", "cancelled"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// How a run went for a tweak: true – every value of it changed; null – some did and some were skipped or failed (applied in part); false –
    /// none did.
    /// </summary>
    internal static bool? DoneOf(TweakDefinition tweak, IReadOnlyList<RunItem> items)
    {
        var own = items.Where(item => item.CleanerId == tweak.CleanerId).ToList();
        var changed = own.Count(item => item.Outcome == RunItemOutcome.Removed);
        return changed == 0 ? false : changed == own.Count ? true : null;
    }

    /// <summary>"Wirkt nach einem Neustart des Explorers." – the sentence of an effect (empty: at once).</summary>
    internal static string EffectSentence(TweakEffect effect) => effect switch
    {
        TweakEffect.ExplorerRestart => T("Wirkt nach einem Neustart des Explorers.", "Takes effect after a restart of the Explorer."),
        TweakEffect.FinderRestart => T("Wirkt nach einem Neustart des Finders.", "Takes effect after a restart of the Finder."),
        TweakEffect.DockRestart => T("Wirkt nach einem Neustart des Docks.", "Takes effect after a restart of the Dock."),
        TweakEffect.MenuBarRestart => T("Wirkt nach einem Neustart der Menüleiste.", "Takes effect after a restart of the menu bar."),
        TweakEffect.SignOut => T("Wirkt nach dem nächsten Abmelden.", "Takes effect after the next sign-out."),
        TweakEffect.Restart => T("Wirkt nach einem Neustart des Computers.", "Takes effect after a restart of the computer."),
        _ => "",
    };
}
