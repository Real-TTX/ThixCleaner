using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The one way back of every page (docs/DESIGN.md › Revert): <see cref="RevertService"/> puts back what it can as the user, and what needs administrator
/// rights (an item of root on macOS, a place only an administrator may write) goes back through the elevated helper – the system asks once. Verlauf,
/// Speicher and Duplikate ask the person first (<see cref="RestOfAsync"/> with an approval); the result pages of Reinigung, the overview, Registry,
/// App-Reste, Autostart and Programme go on directly (<see cref="AllAsync"/>). The result counts both parts.
/// </summary>
public static class RunRevert
{
    /// <summary>"Rückgängig machen" of a whole run: as the user, the rest through the helper (the system asks for the rights).</summary>
    public static Task<RevertResult> AllAsync(Guid runId, CancellationToken cancellationToken = default) =>
        RestOfAsync(RevertService.RevertRun(runId), approve: null, cancellationToken);

    /// <summary>
    /// What a revert as the user (<paramref name="asUser"/>: <see cref="RevertService.RevertRun"/> or <see cref="RevertService.RevertItems"/>) left for
    /// administrator rights goes back through the elevated helper – when <paramref name="approve"/> agrees (it is asked with the number of those items;
    /// null: without a question). Declined, the result is the one as the user with its <see cref="RevertResult.NeedsAdmin"/>; else both together: every
    /// item with its last outcome, and only what still needs the rights in NeedsAdmin.
    /// </summary>
    public static async Task<RevertResult> RestOfAsync(RevertResult asUser, Func<int, Task<bool>>? approve, CancellationToken cancellationToken = default)
    {
        if (asUser.NeedsAdmin.Count == 0 || approve is not null && !await approve(asUser.NeedsAdmin.Count).ConfigureAwait(false))
        {
            return asUser;
        }

        var elevated = await RevertService.RevertElevatedAsync(asUser.Run.Id, asUser.NeedsAdmin, cancellationToken).ConfigureAwait(false);
        var items = asUser.Items.Where(item => elevated.Items.All(other => other.Id != item.Id)).Concat(elevated.Items).ToList();
        var stillNeedsAdmin = elevated.Items.Where(item => item is { Outcome: RunItemOutcome.RestoreFailed, Message: RevertService.AdminNeeded }).Select(item => item.Id);
        return new RevertResult(elevated.Run, items) { NeedsAdmin = [.. stillNeedsAdmin] };
    }
}
