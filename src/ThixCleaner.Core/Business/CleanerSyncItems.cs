using MatCloud.Contract;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// ThixCleaner's items in the general sync of MatCloud (app "clean"): one collection per kind of row (see <see cref="EntityKinds.Collection"/>;
/// docs/DESIGN.md: profiles, exclusions, cookies, runs), key = the GUID of the row, data = the record as JSON – the same JSON the store keeps.
/// The last writer wins by UpdatedAt (MatCloud's rule). A run goes as its summary only (no backup folder, no item, no path); profiles and
/// exclusions carry the folders the person typed.
/// </summary>
internal static class CleanerSyncItems
{
    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        var collection = EntityKinds.Collection(row.Kind);
        var key = row.Id.ToString("D");
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = collection, Key = key, UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var data = CleanerStore.ReadData(row.Kind, row.Id);
        if (data is not null && row.Kind == EntityKind.Run)
        {
            data = RunSummary(data);
        }

        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = collection, Key = key, Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>
    /// What the cloud gets of a run: its summary without the backup folder (<see cref="CleanRun.ForCloud"/>; the items never leave the device).
    /// A run of another device is not sent back (null: it stays on this device only).
    /// </summary>
    private static string? RunSummary(string data)
    {
        if (CleanerStore.Deserialize(EntityKind.Run, data) is not CleanRun run || run.IsRemote)
        {
            return null;
        }

        return System.Text.Json.JsonSerializer.Serialize(run.ForCloud(), CleanerStore.Json);
    }

    public static int OrderOf(SyncItemDto item) => EntityKinds.FromCollection(item.Collection) is { } kind ? (int)kind : int.MaxValue;

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has). An item of an unknown collection is left alone.</summary>
    public static void Apply(SyncItemDto item)
    {
        if (EntityKinds.FromCollection(item.Collection) is not { } kind || !Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var local = CleanerStore.StateOf(kind, id);
        if (local is { } known && known.Updated >= item.UpdatedAt)
        {
            return;
        }

        // the runs of this device are written here only: the cloud never changes or deletes one of them (their items and backups are here)
        if (kind == EntityKind.Run && local is { IsDeleted: false } && CleanerStore.Find<CleanRun>(id) is { IsRemote: false } own)
        {
            // the cloud holds a newer stamp (this device's clock was ahead once, a copied data folder): this device, the run's only writer,
            // stamps its run after it, so the next push wins instead of being refused again and again
            if (local is { State: SyncState.Pending })
            {
                CleanerStore.Save(own with { UpdateDate = item.UpdatedAt.AddMilliseconds(1) }, SyncState.Pending);
            }

            return;
        }

        // the tweak set of this device is written here only (what is applied on it), by the same rule as its runs
        if (kind == EntityKind.TweakSet && id == TweakService.ThisDeviceSetId && local is { IsDeleted: false } && CleanerStore.Find<TweakSet>(id) is { } ownSet)
        {
            if (local is { State: SyncState.Pending })
            {
                CleanerStore.Save(ownSet with { UpdateDate = item.UpdatedAt.AddMilliseconds(1) }, SyncState.Pending);
            }

            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            if (local is { IsDeleted: false })
            {
                CleanerStore.Delete(kind, id, AppClock.Stamp(), keepTombstone: false);
                DataEvents.Raise(kind, id, isRemote: true);
            }

            return;
        }

        if (CleanerStore.Deserialize(kind, item.Data) is not { } entity || entity.Id != id)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read");
            return;
        }

        if (entity is CleanRun run)
        {
            // a run of another device: only its summary, never a backup folder of this one
            entity = run with { IsRemote = true, BackupFolder = "" };
        }

        CleanerStore.Save(entity with { UpdateDate = item.UpdatedAt }, SyncState.Synced);
        DataEvents.Raise(kind, id, isRemote: true);
    }
}
