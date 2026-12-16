using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The one way back of every page (docs/DESIGN.md › Revert): <see cref="RevertService"/> puts back what it can as the user, and what needs administrator
/// rights (an item of root on macOS, a place only an administrator may write) goes back through the elevated helper – the system asks once. Verlauf,
/// Speicher and Duplikate ask the person first (<see cref="RestOfAsync"/> with an approval); the result pages of Reinigung, the overview, Registry,
/// App-Reste, Autostart, Tweaks and Programme go on directly (<see cref="AllAsync"/>); the tray and the notification put back only what the user may
/// (<see cref="AsUserAsync"/>, the rest from Verlauf). The result counts both parts. Every way ends with the follow-up of the run's feature
/// (<see cref="RegisterFollowUp"/>: the tweaks write this device's tweak set again).
/// </summary>
public static class RunRevert
{
    private static readonly Dictionary<RunKind, Func<CancellationToken, Task>> FollowUps = [];

    /// <summary>
    /// What a feature does after any revert of one of its runs – also of chosen items, also when the helper's part failed (the tweaks: this device's
    /// tweak set follows what is applied now). It must not throw (a failure is the feature's to log: the revert is done). Register it once, e.g. from a
    /// module initializer of the feature.
    /// </summary>
    public static void RegisterFollowUp(RunKind kind, Func<CancellationToken, Task> followUp)
    {
        lock (FollowUps)
        {
            FollowUps[kind] = followUp;
        }
    }

    /// <summary>"Rückgängig machen" of a whole run: as the user, the rest through the helper (the system asks for the rights).</summary>
    public static Task<RevertResult> AllAsync(Guid runId, CancellationToken cancellationToken = default) =>
        RestOfAsync(RevertService.RevertRun(runId), approve: null, cancellationToken);

    /// <summary>
    /// "Letzten Lauf rückgängig machen" of the tray and "Rückgängig" of a notification: the whole run as the user only – what needs administrator rights
    /// stays in the backup (<see cref="RevertResult.NeedsAdmin"/>) for Verlauf and its question.
    /// </summary>
    public static async Task<RevertResult> AsUserAsync(Guid runId)
    {
        var result = RevertService.RevertRun(runId);
        await FollowUpAsync(result.Run.Kind).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// What a revert as the user (<paramref name="asUser"/>: <see cref="RevertService.RevertRun"/> or <see cref="RevertService.RevertItems"/>) left for
    /// administrator rights goes back through the elevated helper – when <paramref name="approve"/> agrees (it is asked with the number of those items;
    /// null: without a question). Declined, the result is the one as the user with its <see cref="RevertResult.NeedsAdmin"/>; else both together: every
    /// item with its last outcome, and only what still needs the rights in NeedsAdmin.
    /// </summary>
    public static async Task<RevertResult> RestOfAsync(RevertResult asUser, Func<int, Task<bool>>? approve, CancellationToken cancellationToken = default)
    {
        try
        {
            if (asUser.NeedsAdmin.Count == 0 || approve is not null && !await approve(asUser.NeedsAdmin.Count).ConfigureAwait(false))
            {
                return asUser;
            }

            var elevated = await RevertService.RevertElevatedAsync(asUser.Run.Id, asUser.NeedsAdmin, cancellationToken).ConfigureAwait(false);
            var items = asUser.Items.Where(item => elevated.Items.All(other => other.Id != item.Id)).Concat(elevated.Items).ToList();
            var stillNeedsAdmin = elevated.Items.Where(item => item.Outcome == RunItemOutcome.RestoreFailed && RevertService.IsAdminNeeded(item.Message)).Select(item => item.Id);
            return new RevertResult(elevated.Run, items) { NeedsAdmin = [.. stillNeedsAdmin] };
        }
        finally
        {
            // the part as the user is back whatever the helper's part did
            await FollowUpAsync(asUser.Run.Kind).ConfigureAwait(false);
        }
    }

    /// <summary>The follow-up of the run's feature (none for most kinds) – never cancelled: what went back stays back.</summary>
    private static Task FollowUpAsync(RunKind kind)
    {
        Func<CancellationToken, Task>? followUp;
        lock (FollowUps)
        {
            followUp = FollowUps.GetValueOrDefault(kind);
        }

        return followUp?.Invoke(CancellationToken.None) ?? Task.CompletedTask;
    }
}
