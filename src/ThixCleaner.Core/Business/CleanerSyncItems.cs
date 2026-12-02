using MatCloud.Contract;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// ThixCleaner's items in the general sync of MatCloud (app "clean"): one collection per kind of row (see <see cref="EntityKinds.Collection"/>;
/// docs/DESIGN.md: profiles, exclusions, cookies, runs), key = the GUID of the row, data = the record as JSON – the same JSON the store keeps.
/// The last writer wins by UpdatedAt (MatCloud's rule). No path of this computer is in an item.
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
        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = collection, Key = key, Data = data, UpdatedAt = row.ClientUpdateDate };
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

        CleanerStore.Save(entity with { UpdateDate = item.UpdatedAt }, SyncState.Synced);
        DataEvents.Raise(kind, id, isRemote: true);
    }
}
