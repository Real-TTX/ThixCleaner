using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Ausgewählte beheben" of the page Registry (docs/DESIGN.md › Registry): the chosen problems in ONE run (<see cref="RunKind.Registry"/>) – a
/// registry value or key is snapshotted into the backup and registry.reg before it goes, a shortcut moves into the backup. Each problem is read
/// again first (<see cref="RegistryScanService.Recheck"/>): what is no problem any more is skipped. What needs administrator rights (HKLM, the
/// Start menu of all users) goes as one job through the elevated helper into the same run. The policy DisableRegistryCleaner refuses the whole
/// fix, DisableUninstall the uninstall entries. <see cref="RevertAsync"/> is the way back (RevertService, with the helper for HKLM).
/// </summary>
public static class RegistryFixService
{
    /// <summary>The pre-check of the confirmation (registry data and shortcuts are small: the limit is rarely the question, the mode is).</summary>
    public static BackupPlan Plan(IEnumerable<RegistryIssue> issues) => BackupService.Plan(issues.Select(issue => new BackupNeed(Math.Max(1, issue.Bytes))));

    /// <summary>How many of the problems need the elevated helper (this process has no administrator rights): the confirmation says the system will ask.</summary>
    public static int NeedingElevation(IEnumerable<RegistryIssue> issues) => issues.Count(issue => AccessGuard.NeedsElevation(issue.RequiresAdmin));

    /// <summary>
    /// Fixes the problems in one run and returns it (completed). <paramref name="plan"/> is the pre-check the person confirmed,
    /// <paramref name="allowWithoutBackup"/> their "Ohne Sicherung fortfahren". Throws a <see cref="BusinessException"/> on a Mac, under the policy
    /// DisableRegistryCleaner and without a problem.
    /// </summary>
    public static async Task<CleanRun> FixAsync(IReadOnlyCollection<RegistryIssue> issues, BackupPlan? plan = null, bool allowWithoutBackup = false,
        CancellationToken cancellationToken = default)
    {
        AccessGuard.EnsureRegistryFixAllowed();
        if (issues.Count == 0)
        {
            throw new BusinessException(T("Bitte zuerst die Probleme auswählen, die behoben werden sollen.", "Please select the problems to fix first."));
        }

        var session = BackupService.BeginRun(new RunStart(RunKind.Registry) { Plan = plan, AllowWithoutBackup = allowWithoutBackup });
        session.Log($"{GermanText.Count(issues.Count, "Problem", "Probleme")} der Registry ausgewählt.");
        try
        {
            var elevated = ApplyOrCollect(session, issues, cancellationToken);
            if (elevated.Count > 0)
            {
                session.Log($"{GermanText.Count(elevated.Count, "Eintrag braucht", "Einträge brauchen")} Administratorrechte.");
                await ElevationService.RunElevatedAsync(session, ElevationService.CreateJob(session, elevated), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return session.Complete(RunOutcome.Cancelled);
        }
        catch (Exception exception)
        {
            BackupService.Abort(session, exception);
            throw;
        }

        return session.Complete();
    }

    /// <summary>
    /// "Rückgängig machen": every value, key and shortcut of the run goes back; what needs administrator rights goes back through the elevated
    /// helper (the system asks once).
    /// </summary>
    public static Task<RevertResult> RevertAsync(Guid runId, CancellationToken cancellationToken = default) => RunRevert.AllAsync(runId, cancellationToken);

    /// <summary>
    /// Every chosen problem read again and fixed in the session – except what needs administrator rights: those come back as the operations of
    /// one job for the elevated helper.
    /// </summary>
    private static List<JobOperation> ApplyOrCollect(RunSession session, IReadOnlyCollection<RegistryIssue> issues, CancellationToken cancellationToken)
    {
        using var drives = ProgramPaths.RememberDrives();
        var elevated = new List<JobOperation>();
        foreach (var chosen in issues.DistinctBy(issue => issue.Id, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var options = new ItemOptions { CleanerId = RegistryScanService.CleanerIdOf(chosen.Type), Kind = KindOf(chosen) };
            if (chosen.Type == RegistryIssueType.ObsoleteUninstallEntry && AccessPolicy.IsUninstallDisabled)
            {
                session.Skip(chosen.Location, T("Deinstallationseinträge dürfen nicht entfernt werden – ein Administrator hat es abgeschaltet (Richtlinie DisableUninstall).",
                    "Uninstall entries may not be removed – an administrator turned it off (policy DisableUninstall)."), options);
                continue;
            }

            if (RegistryScanService.Recheck(chosen) is not { } issue)
            {
                session.Skip(chosen.Location, T("Kein Problem mehr – übersprungen.", "No longer a problem – skipped."), options);
                continue;
            }

            if (AccessGuard.NeedsElevation(issue.RequiresAdmin))
            {
                elevated.Add(OperationOf(issue, options));
                continue;
            }

            Apply(session, issue, options);
        }

        return elevated;
    }

    private static void Apply(RunSession session, RegistryIssue issue, ItemOptions options)
    {
        switch (issue.Fix)
        {
            case RegistryFix.RemoveValue:
                session.RemoveRegistryValue(issue.Key, issue.ValueName, options);
                break;
            case RegistryFix.RemoveKey:
                session.RemoveRegistryKey(issue.Key, options);
                break;
            default:
                session.RemoveFile(issue.Path, issue.Root, options);
                break;
        }
    }

    private static JobOperation OperationOf(RegistryIssue issue, ItemOptions options) => issue.Fix switch
    {
        RegistryFix.RemoveValue => JobOperation.RemoveRegistryValue(issue.Key, issue.ValueName, options),
        RegistryFix.RemoveKey => JobOperation.RemoveRegistryKey(issue.Key, options),
        _ => JobOperation.RemoveFile(issue.Path, issue.Root, options),
    };

    private static RunItemKind KindOf(RegistryIssue issue) => issue.Fix switch
    {
        RegistryFix.RemoveValue => RunItemKind.RegistryValue,
        RegistryFix.RemoveKey => RunItemKind.RegistryKey,
        _ => RunItemKind.File,
    };
}
