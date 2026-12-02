using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// "Rückgängig machen" of a whole run of the registry or the app leftovers: <see cref="RevertService"/> puts back what it can as the user, what
/// needs administrator rights goes back through the elevated helper (the system asks once). The result counts both.
/// </summary>
internal static class RunRevert
{
    public static async Task<RevertResult> AllAsync(Guid runId, CancellationToken cancellationToken)
    {
        var result = RevertService.RevertRun(runId);
        if (result.NeedsAdmin.Count == 0)
        {
            return result;
        }

        var elevated = await RevertService.RevertElevatedAsync(runId, result.NeedsAdmin, cancellationToken).ConfigureAwait(false);
        var items = result.Items.Where(item => !result.NeedsAdmin.Contains(item.Id)).Concat(elevated.Items).ToList();
        var stillNeedsAdmin = elevated.Items.Where(item => item is { Outcome: RunItemOutcome.RestoreFailed, Message: RevertService.AdminNeeded }).Select(item => item.Id);
        return new RevertResult(elevated.Run, items) { NeedsAdmin = [.. stillNeedsAdmin] };
    }
}
