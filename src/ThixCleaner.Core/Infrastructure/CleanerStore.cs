using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// The kinds of synced rows ThixCleaner keeps: one table each, one collection of the general sync each (docs/DESIGN.md). A new kind is a member
/// here and one line in <see cref="EntityKinds"/>. The items of a run (table RunItem) are local only and no kind.
/// </summary>
public enum EntityKind
{
    Profile,
    Exclusion,
    CookieKeep,
    Run,
    TweakSet,
}

/// <summary>Table, collection and type of each <see cref="EntityKind"/>.</summary>
public static class EntityKinds
{
    /// <summary>
    /// Every kind of row: its table, its collection in the general sync of MatCloud (app "clean") and its record type, e.g.
    /// <c>[EntityKind.Profile] = ("Profile", "profiles", typeof(CleanProfile)),</c>.
    /// </summary>
    private static readonly Dictionary<EntityKind, (string Table, string Collection, Type Type)> Kinds = new()
    {
        [EntityKind.Profile] = ("Profile", "profiles", typeof(CleanProfile)),
        [EntityKind.Exclusion] = ("Exclusion", "exclusions", typeof(ExclusionRule)),
        [EntityKind.CookieKeep] = ("CookieKeep", "cookies", typeof(CookieKeep)),
        [EntityKind.Run] = ("Run", "runs", typeof(CleanRun)),
        [EntityKind.TweakSet] = ("TweakSet", "tweaks", typeof(TweakSet)),
    };

    /// <summary>Every kind, in the order of the enum (the sync applies the items of the cloud in this order).</summary>
    public static readonly IReadOnlyList<EntityKind> All = [.. Kinds.Keys.Order()];

    public static string Table(EntityKind kind) => Kinds[kind].Table;

    /// <summary>The collection of the general sync of MatCloud (app "clean").</summary>
    public static string Collection(EntityKind kind) => Kinds[kind].Collection;

    public static EntityKind? FromCollection(string? collection) =>
        All.Cast<EntityKind?>().FirstOrDefault(kind => Collection(kind!.Value) == collection);

    public static Type TypeOf(EntityKind kind) => Kinds[kind].Type;

    public static EntityKind Of<T>() where T : CleanerEntity => Of(typeof(T));

    public static EntityKind Of(Type type) => All.First(kind => TypeOf(kind) == type);
}

/// <summary>
/// What ThixCleaner keeps of its own, on disk (SQLite, cleaner.db). Only the business layer uses this class; the UI never sees a query.
///
/// One table per <see cref="EntityKind"/>, all of the same shape and following the relational rules of the project: PascalCase names, a
/// 64-bit key "Id", the audit columns CreateDate/CreateUserId/UpdateDate/UpdateUserId and UpdateState (0 deleted, 1 created, 2 updated).
/// "SyncId" is the key in the cloud (a GUID); "Name" orders the lists; "Data" is the record as JSON – exactly what the general sync of MatCloud
/// carries. A deleted row stays as a tombstone (UpdateState 0, without data) until the cloud has it. Dates are Unix milliseconds (UTC).
///
/// The items of a run are local only and have real columns (table RunItem: RunId → Run.Id, Kind, CleanerId, Location, BackupPath, Bytes,
/// FileCount, Outcome, Revertible, BackedUp, Message, Data + the audit columns; SyncId is the item's GUID – its name in the journal and in the
/// backup folder, never synced). They go with their run.
/// </summary>
internal static class CleanerStore
{
    /// <summary>The one local user of a desktop installation (CreateUserId / UpdateUserId).</summary>
    public const long LocalUserId = 1;

    private const int CurrentSchemaVersion = 1;

    /// <summary>The JSON of the records (also the data of the sync items): camelCase, enums as text.</summary>
    public static readonly JsonSerializerOptions Json = CreateJson();

    /// <summary>The JSON of the files people may read (journal.json, the jobs of the elevated helper): indented, umlauts as they are.</summary>
    public static readonly JsonSerializerOptions ReadableJson = new(Json) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly object Gate = new();
    private static SqliteConnection? _connection;
    private static SqliteTransaction? _transaction;
    private static string? _openedPath;

    // ---- Reading ---------------------------------------------------------------------------------------------------

    /// <summary>The rows of a kind (not deleted), by name.</summary>
    public static List<T> Load<T>() where T : CleanerEntity => Query<T>("UpdateState <> 0", null);

    /// <summary>One row (not deleted), or null.</summary>
    public static T? Find<T>(Guid id) where T : CleanerEntity =>
        Query<T>("UpdateState <> 0 AND SyncId = $id", command => command.Parameters.AddWithValue("$id", Key(id))).FirstOrDefault();

    /// <summary>The time a row was last changed on a device, and whether it is a tombstone (null: not there at all).</summary>
    public static (DateTimeOffset Updated, bool IsDeleted, SyncState State)? StateOf(EntityKind kind, Guid id)
    {
        lock (Gate)
        {
            using var command = NewCommand($"SELECT ClientUpdateDate, UpdateState, SyncState FROM {EntityKinds.Table(kind)} WHERE SyncId = $id");
            command.Parameters.AddWithValue("$id", Key(id));
            using var reader = command.ExecuteReader();
            return reader.Read() ? (FromMilliseconds(reader.GetInt64(0)), reader.GetInt32(1) == 0, (SyncState)reader.GetInt32(2)) : null;
        }
    }

    /// <summary>The JSON of a row as it is stored (the data of its sync item), or null when it is gone or a tombstone.</summary>
    public static string? ReadData(EntityKind kind, Guid id)
    {
        lock (Gate)
        {
            using var command = NewCommand($"SELECT Data FROM {EntityKinds.Table(kind)} WHERE SyncId = $id AND UpdateState <> 0");
            command.Parameters.AddWithValue("$id", Key(id));
            return command.ExecuteScalar() as string;
        }
    }

    // ---- Writing ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Inserts or replaces a row (by its SyncId) with the record as it is. <paramref name="state"/> Pending: it goes to the cloud;
    /// Synced: it came from there.
    /// </summary>
    public static void Save<T>(T entity, SyncState state = SyncState.Pending) where T : CleanerEntity
    {
        var kind = EntityKinds.Of(entity.GetType());
        lock (Gate)
        {
            using var command = NewCommand($"""
                INSERT INTO {EntityKinds.Table(kind)} (SyncId, Name, Data, ClientUpdateDate, SyncState, CreateDate, CreateUserId, UpdateDate, UpdateUserId, UpdateState)
                VALUES ($id, $name, $data, $clientUpdate, $state, $now, $user, $now, $user, 1)
                ON CONFLICT (SyncId) DO UPDATE SET Name = excluded.Name, Data = excluded.Data, ClientUpdateDate = excluded.ClientUpdateDate,
                    SyncState = excluded.SyncState, UpdateDate = excluded.UpdateDate, UpdateUserId = excluded.UpdateUserId, UpdateState = 2;
                """);
            command.Parameters.AddWithValue("$id", Key(entity.Id));
            command.Parameters.AddWithValue("$name", NameOf(entity));
            command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(entity, entity.GetType(), Json));
            command.Parameters.AddWithValue("$clientUpdate", ToMilliseconds(entity.UpdateDate));
            command.Parameters.AddWithValue("$state", (int)state);
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$user", LocalUserId);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Marks a row deleted (tombstone without data, goes to the cloud), or removes it at once when <paramref name="keepTombstone"/> is false.</summary>
    public static void Delete(EntityKind kind, Guid id, DateTimeOffset when, bool keepTombstone)
    {
        lock (Gate)
        {
            var table = EntityKinds.Table(kind);
            if (kind == EntityKind.Run)
            {
                // the items go with their run (a tombstone keeps the row of the run, so the foreign key would not take them)
                DeleteItems(id);
            }

            using var command = NewCommand(keepTombstone
                ? $"UPDATE {table} SET Data = '', Name = '', ClientUpdateDate = $when, SyncState = 1, UpdateDate = $now, UpdateUserId = $user, UpdateState = 0 WHERE SyncId = $id"
                : $"DELETE FROM {table} WHERE SyncId = $id");
            command.Parameters.AddWithValue("$id", Key(id));
            command.Parameters.AddWithValue("$when", ToMilliseconds(when));
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$user", LocalUserId);
            command.ExecuteNonQuery();
        }
    }

    // ---- The items of a run (local only) ---------------------------------------------------------------------------

    /// <summary>Inserts or updates items (by their GUID) in one transaction. Their run must be stored already.</summary>
    public static void SaveItems(IEnumerable<RunItem> items)
    {
        lock (Gate)
        {
            InTransaction(() =>
            {
                foreach (var item in items)
                {
                    using var command = NewCommand("""
                        INSERT INTO RunItem (SyncId, RunId, Kind, CleanerId, Location, BackupPath, Bytes, FileCount, Outcome, Revertible, BackedUp, Message, Data,
                                             CreateDate, CreateUserId, UpdateDate, UpdateUserId, UpdateState)
                        VALUES ($id, (SELECT Id FROM Run WHERE SyncId = $run), $kind, $cleaner, $location, $backup, $bytes, $files, $outcome, $revertible, $backedUp,
                                $message, $data, $created, $user, $updated, $user, 1)
                        ON CONFLICT (SyncId) DO UPDATE SET Kind = excluded.Kind, CleanerId = excluded.CleanerId, Location = excluded.Location,
                            BackupPath = excluded.BackupPath, Bytes = excluded.Bytes, FileCount = excluded.FileCount, Outcome = excluded.Outcome,
                            Revertible = excluded.Revertible, BackedUp = excluded.BackedUp, Message = excluded.Message, Data = excluded.Data,
                            UpdateDate = excluded.UpdateDate, UpdateUserId = excluded.UpdateUserId, UpdateState = 2;
                        """);
                    command.Parameters.AddWithValue("$id", Key(item.Id));
                    command.Parameters.AddWithValue("$run", Key(item.RunId));
                    command.Parameters.AddWithValue("$kind", item.Kind.ToString());
                    command.Parameters.AddWithValue("$cleaner", item.CleanerId);
                    command.Parameters.AddWithValue("$location", item.Location);
                    command.Parameters.AddWithValue("$backup", item.BackupPath);
                    command.Parameters.AddWithValue("$bytes", item.Bytes);
                    command.Parameters.AddWithValue("$files", item.FileCount);
                    command.Parameters.AddWithValue("$outcome", item.Outcome.ToString());
                    command.Parameters.AddWithValue("$revertible", item.Revertible ? 1 : 0);
                    command.Parameters.AddWithValue("$backedUp", item.BackedUp ? 1 : 0);
                    command.Parameters.AddWithValue("$message", item.Message);
                    command.Parameters.AddWithValue("$data", item.Data);
                    command.Parameters.AddWithValue("$created", ToMilliseconds(item.CreateDate));
                    command.Parameters.AddWithValue("$updated", ToMilliseconds(item.UpdateDate));
                    command.Parameters.AddWithValue("$user", LocalUserId);
                    command.ExecuteNonQuery();
                }
            });
        }
    }

    /// <summary>The items of a run, in the order they happened.</summary>
    public static List<RunItem> LoadItems(Guid runId) =>
        QueryItems("r.SyncId = $run", command => command.Parameters.AddWithValue("$run", Key(runId)));

    /// <summary>One item, or null.</summary>
    public static RunItem? FindItem(Guid itemId) =>
        QueryItems("i.SyncId = $item", command => command.Parameters.AddWithValue("$item", Key(itemId))).FirstOrDefault();

    public static int CountItems(Guid runId)
    {
        lock (Gate)
        {
            using var command = NewCommand("SELECT COUNT(*) FROM RunItem i JOIN Run r ON r.Id = i.RunId WHERE r.SyncId = $run AND i.UpdateState <> 0");
            command.Parameters.AddWithValue("$run", Key(runId));
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The backup of a run is gone: none of its items can be put back any more.</summary>
    public static void SetItemsNotRevertible(Guid runId)
    {
        lock (Gate)
        {
            using var command = NewCommand("""
                UPDATE RunItem SET Revertible = 0, UpdateDate = $now, UpdateUserId = $user, UpdateState = 2
                WHERE Revertible = 1 AND RunId = (SELECT Id FROM Run WHERE SyncId = $run)
                """);
            command.Parameters.AddWithValue("$run", Key(runId));
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$user", LocalUserId);
            command.ExecuteNonQuery();
        }
    }

    public static void DeleteItems(Guid runId)
    {
        lock (Gate)
        {
            using var command = NewCommand("DELETE FROM RunItem WHERE RunId = (SELECT Id FROM Run WHERE SyncId = $run)");
            command.Parameters.AddWithValue("$run", Key(runId));
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Runs <paramref name="action"/> in one transaction (nested calls join the outer one).</summary>
    public static void InTransaction(Action action)
    {
        lock (Gate)
        {
            var connection = Connection;
            if (_transaction is not null)
            {
                action();
                return;
            }

            _transaction = connection.BeginTransaction();
            try
            {
                action();
                _transaction.Commit();
            }
            catch
            {
                _transaction.Rollback();
                throw;
            }
            finally
            {
                _transaction.Dispose();
                _transaction = null;
            }
        }
    }

    private static List<RunItem> QueryItems(string where, Action<SqliteCommand> bind)
    {
        lock (Gate)
        {
            using var command = NewCommand($"""
                SELECT i.SyncId, r.SyncId, i.Kind, i.CleanerId, i.Location, i.BackupPath, i.Bytes, i.FileCount, i.Outcome, i.Revertible, i.BackedUp,
                       i.Message, i.Data, i.CreateDate, i.UpdateDate
                FROM RunItem i JOIN Run r ON r.Id = i.RunId
                WHERE i.UpdateState <> 0 AND {where}
                ORDER BY i.Id
                """);
            bind(command);
            using var reader = command.ExecuteReader();
            var items = new List<RunItem>();
            while (reader.Read())
            {
                items.Add(new RunItem
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    RunId = Guid.Parse(reader.GetString(1)),
                    Kind = Enum.TryParse<RunItemKind>(reader.GetString(2), out var kind) ? kind : RunItemKind.File,
                    CleanerId = reader.GetString(3),
                    Location = reader.GetString(4),
                    BackupPath = reader.GetString(5),
                    Bytes = reader.GetInt64(6),
                    FileCount = reader.GetInt32(7),
                    Outcome = Enum.TryParse<RunItemOutcome>(reader.GetString(8), out var outcome) ? outcome : RunItemOutcome.Failed,
                    Revertible = reader.GetInt32(9) == 1,
                    BackedUp = reader.GetInt32(10) == 1,
                    Message = reader.GetString(11),
                    Data = reader.GetString(12),
                    CreateDate = FromMilliseconds(reader.GetInt64(13)),
                    UpdateDate = FromMilliseconds(reader.GetInt64(14)),
                    SyncState = SyncState.LocalOnly,
                });
            }

            return items;
        }
    }

    // ---- Sync ------------------------------------------------------------------------------------------------------

    /// <summary>What has to go to the cloud: rows that changed here (SyncState Pending), tombstones included.</summary>
    public static List<PendingRow> Pending(int limit)
    {
        lock (Gate)
        {
            var rows = new List<PendingRow>();
            foreach (var kind in EntityKinds.All)
            {
                if (rows.Count >= limit)
                {
                    break;
                }

                using var command = NewCommand($"SELECT SyncId, ClientUpdateDate, UpdateState FROM {EntityKinds.Table(kind)} WHERE SyncState = 1 LIMIT $limit");
                command.Parameters.AddWithValue("$limit", limit - rows.Count);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add(new PendingRow(kind, Guid.Parse(reader.GetString(0)), FromMilliseconds(reader.GetInt64(1)), reader.GetInt32(2) == 0));
                }
            }

            return rows;
        }
    }

    /// <summary>The cloud has the row as it was sent: synced (unless it changed again meanwhile); a tombstone goes.</summary>
    public static void SetSynced(EntityKind kind, Guid id, DateTimeOffset sentUpdate)
    {
        lock (Gate)
        {
            var table = EntityKinds.Table(kind);
            using var command = NewCommand($"""
                DELETE FROM {table} WHERE SyncId = $id AND UpdateState = 0 AND ClientUpdateDate <= $sent;
                UPDATE {table} SET SyncState = 0 WHERE SyncId = $id AND ClientUpdateDate <= $sent AND SyncState = 1;
                """);
            command.Parameters.AddWithValue("$id", Key(id));
            command.Parameters.AddWithValue("$sent", ToMilliseconds(sentUpdate));
            command.ExecuteNonQuery();
        }
    }

    /// <summary>A live row stays here only (the cloud cannot take it) – a row deleted meanwhile is a tombstone that must still go up.</summary>
    public static void SetLiveRowLocalOnly(EntityKind kind, Guid id)
    {
        lock (Gate)
        {
            using var command = NewCommand($"UPDATE {EntityKinds.Table(kind)} SET SyncState = 2 WHERE SyncId = $id AND UpdateState <> 0");
            command.Parameters.AddWithValue("$id", Key(id));
            command.ExecuteNonQuery();
        }
    }

    /// <summary>The row the cloud refused stays here only – unless it changed since it was sent (a newer edit, a delete: that goes up).</summary>
    public static void SetLocalOnlyIfUnchanged(PendingRow sent)
    {
        lock (Gate)
        {
            using var command = NewCommand($"""
                UPDATE {EntityKinds.Table(sent.Kind)} SET SyncState = 2
                WHERE SyncId = $id AND SyncState = 1 AND ClientUpdateDate <= $sent AND (UpdateState <> 0 OR $sentDeleted = 1)
                """);
            command.Parameters.AddWithValue("$id", Key(sent.Id));
            command.Parameters.AddWithValue("$sent", ToMilliseconds(sent.ClientUpdateDate));
            command.Parameters.AddWithValue("$sentDeleted", sent.IsDeleted ? 1 : 0);
            command.ExecuteNonQuery();
        }
    }

    public static void SetSyncState(EntityKind kind, Guid id, SyncState state)
    {
        lock (Gate)
        {
            using var command = NewCommand($"UPDATE {EntityKinds.Table(kind)} SET SyncState = $state WHERE SyncId = $id");
            command.Parameters.AddWithValue("$id", Key(id));
            command.Parameters.AddWithValue("$state", (int)state);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Everything goes up again (a new connection to the cloud): every row becomes Pending.</summary>
    public static void MarkAllPending()
    {
        lock (Gate)
        {
            foreach (var kind in EntityKinds.All)
            {
                using var command = NewCommand($"UPDATE {EntityKinds.Table(kind)} SET SyncState = 1 WHERE SyncState <> 2");
                command.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// Removes the tombstones nobody needs any more (the cloud refused them). A pending tombstone stays: it is a delete the cloud does not know
    /// yet (made while offline or signed out) and goes up with the next sign-in; only <see cref="SetSynced"/> removes it.
    /// </summary>
    public static void RemoveSettledTombstones()
    {
        lock (Gate)
        {
            foreach (var kind in EntityKinds.All)
            {
                using var command = NewCommand($"DELETE FROM {EntityKinds.Table(kind)} WHERE UpdateState = 0 AND SyncState <> 1");
                command.ExecuteNonQuery();
            }
        }
    }

    /// <summary>The schema version the database file has (PRAGMA user_version; opens and creates it when needed – the self test).</summary>
    public static int SchemaVersion()
    {
        lock (Gate)
        {
            using var command = NewCommand("PRAGMA user_version");
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Closes the database (exit, tests).</summary>
    public static void Close()
    {
        lock (Gate)
        {
            _transaction?.Dispose();
            _transaction = null;
            _connection?.Dispose();
            _connection = null;
            _openedPath = null;
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>The record of a row's JSON (null when it cannot be read).</summary>
    public static CleanerEntity? Deserialize(EntityKind kind, string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, EntityKinds.TypeOf(kind), Json) as CleanerEntity;
        }
        catch (JsonException exception)
        {
            Log.Warning($"A {kind} could not be read ({exception.Message})");
            return null;
        }
    }

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private static List<T> Query<T>(string where, Action<SqliteCommand>? bind) where T : CleanerEntity
    {
        var kind = EntityKinds.Of<T>();
        lock (Gate)
        {
            using var command = NewCommand($"SELECT Data, SyncState FROM {EntityKinds.Table(kind)} WHERE {where} ORDER BY Name COLLATE NOCASE");
            bind?.Invoke(command);
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read())
            {
                if (Deserialize(kind, reader.GetString(0)) is T entity)
                {
                    rows.Add(entity with { SyncState = (SyncState)reader.GetInt32(1) });
                }
            }

            return rows;
        }
    }

    /// <summary>The name a list is sorted by (the column "Name").</summary>
    private static string NameOf(CleanerEntity entity) => entity.SortName();

    private static SqliteCommand NewCommand(string text)
    {
        var command = Connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = text;
        return command;
    }

    private static SqliteConnection Connection
    {
        get
        {
            var path = AppPaths.DatabaseFile;
            if (_connection is not null && _openedPath == path)
            {
                return _connection;
            }

            _connection?.Dispose();
            _transaction = null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            _connection.Open();
            _openedPath = path;
            CreateSchema(_connection);
            return _connection;
        }
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        var tables = string.Join(Environment.NewLine, EntityKinds.All.Select(kind => $"""
            CREATE TABLE IF NOT EXISTS {EntityKinds.Table(kind)} (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SyncId TEXT NOT NULL UNIQUE,
                Name TEXT NOT NULL DEFAULT '',
                Data TEXT NOT NULL,
                ClientUpdateDate INTEGER NOT NULL,
                SyncState INTEGER NOT NULL DEFAULT 0,
                CreateDate INTEGER NOT NULL,
                CreateUserId INTEGER NOT NULL,
                UpdateDate INTEGER NOT NULL,
                UpdateUserId INTEGER NOT NULL,
                UpdateState INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS IX_{EntityKinds.Table(kind)}_Sync ON {EntityKinds.Table(kind)} (SyncState);
            """));
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            {tables}
            CREATE TABLE IF NOT EXISTS RunItem (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SyncId TEXT NOT NULL UNIQUE,
                RunId INTEGER NOT NULL REFERENCES Run (Id) ON DELETE CASCADE,
                Kind TEXT NOT NULL,
                CleanerId TEXT NOT NULL DEFAULT '',
                Location TEXT NOT NULL DEFAULT '',
                BackupPath TEXT NOT NULL DEFAULT '',
                Bytes INTEGER NOT NULL DEFAULT 0,
                FileCount INTEGER NOT NULL DEFAULT 0,
                Outcome TEXT NOT NULL,
                Revertible INTEGER NOT NULL DEFAULT 0,
                BackedUp INTEGER NOT NULL DEFAULT 0,
                Message TEXT NOT NULL DEFAULT '',
                Data TEXT NOT NULL DEFAULT '',
                CreateDate INTEGER NOT NULL,
                CreateUserId INTEGER NOT NULL,
                UpdateDate INTEGER NOT NULL,
                UpdateUserId INTEGER NOT NULL,
                UpdateState INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS IX_RunItem_RunId ON RunItem (RunId);
            PRAGMA user_version = {CurrentSchemaVersion};
            """;
        command.ExecuteNonQuery();
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static string Key(Guid id) => id.ToString("D");

    private static long Now() => AppClock.UtcNow.ToUnixTimeMilliseconds();

    private static long ToMilliseconds(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    private static DateTimeOffset FromMilliseconds(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value);
}

/// <summary>A row that has to go to the cloud.</summary>
internal sealed record PendingRow(EntityKind Kind, Guid Id, DateTimeOffset ClientUpdateDate, bool IsDeleted);
