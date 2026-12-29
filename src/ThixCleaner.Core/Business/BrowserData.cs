using Microsoft.Data.Sqlite;
using ThixCleaner.Core.Infrastructure;
using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The browsers' databases (cookies, history) – changed with SQL, never deleted: Chromium "cookies" (host_key) and "urls"/"visits", Firefox
/// "moz_cookies" (host) and places.sqlite (the history goes, the bookmarks and the file stay), Safari History.db. The work happens on a copy in a
/// temporary folder of ThixCleaner's own (the machine may be the demo in memory); the changed copy is written back through <see cref="Machine"/>.
/// A clean first backs up the file through the run (<see cref="RunSession.BackUpBeforeChange"/>), so a revert puts it back. A database that is
/// still open (a write-ahead log or a journal next to it) is left alone.
/// </summary>
internal static class BrowserData
{
    /// <summary>The tables of a Chromium history that hold visited pages, searches and downloads (the meta table and the schema stay).</summary>
    private static readonly string[] ChromiumHistoryTables =
    [
        "visits", "visit_source", "urls", "keyword_search_terms", "segments", "segment_usage", "content_annotations", "context_annotations", "clusters",
        "clusters_and_visits", "cluster_keywords", "cluster_visit_duplicates", "visited_links", "downloads", "downloads_url_chains", "downloads_slices",
    ];

    /// <summary>How many rows a cookie or history cleaner would remove from a database and how many stay; null when it cannot be read now.</summary>
    public static (int Remove, int Keep)? CountOf(CleanerAction action, string path, IReadOnlyList<CookieKeep> keeps)
    {
        try
        {
            var (remove, keep, _) = Work(action, path, keeps, change: false);
            return (remove, keep);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            Log.Info($"The database {MachinePath.GetFileName(path)} could not be read: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Cleans one database in the run: it must be closed (no write-ahead log, no journal), it is backed up first, then its rows go (cookies of kept
    /// domains stay) and the item tells how many.
    /// </summary>
    public static RunItem Clean(RunSession session, CleanerDefinition cleaner, string path, string root, IReadOnlyList<CookieKeep> keeps)
    {
        var options = new ItemOptions { CleanerId = cleaner.Id, Kind = RunItemKind.DatabaseRows };
        if (OpenJournalOf(path) is { } journal)
        {
            return session.Skip(path, F("Die Datenbank ist noch geöffnet ({0}) – bitte {1} einmal starten und wieder beenden.",
                "The database is still open ({0}) – please start {1} once and quit it again.", MachinePath.GetFileName(journal), cleaner.Group), options);
        }

        var item = session.BackUpBeforeChange(path, root, options);
        if (item.Outcome != RunItemOutcome.Removed)
        {
            return item;
        }

        var writing = false;
        try
        {
            var (removed, kept, changed) = Work(cleaner.Action, path, keeps, change: true);
            if (changed is not null)
            {
                writing = true;
                Machine.Files.WriteAllBytes(path, changed);
            }

            var what = cleaner.Action == CleanerAction.BrowserCookies
                ? F("{0} entfernt", "{0} removed", GermanText.Count(removed, "Cookie", "Cookies")) + (kept > 0 ? F(" ({0} behalten)", " ({0} kept)", GermanText.Count(kept)) : "")
                : F("{0} des Verlaufs entfernt", "{0} of the history removed", GermanText.Count(removed, T("Eintrag", "entry"), T("Einträge", "entries")));
            var backup = item.BackedUp ? T("Die Datenbank ist in der Sicherung.", "The database is in the backup.") : T("Ohne Sicherung.", "Without a backup.");
            return session.Update(item with { FileCount = removed, Message = $"{what}. {backup}" });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            var reason = F("Die Datenbank konnte nicht bereinigt werden ({0}).", "The database could not be cleaned ({0}).", exception.Message.Trim());
            if (writing && item.BackedUp)
            {
                // a write that failed half way may have left a truncated database: the copy of the backup goes back at once
                try
                {
                    Machine.Files.CopyFile(MachinePath.Combine(session.BackupFolder, item.BackupPath), path, overwrite: true);
                    reason += T(" Die Datenbank ist unverändert (aus der Sicherung zurückgelegt).", " The database is unchanged (put back from the backup).");
                }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                {
                    // the copy stays in the backup: "Rückgängig machen" puts it back once the file is free
                    return session.Update(item with
                    {
                        Outcome = RunItemOutcome.RestoreFailed,
                        Revertible = true,
                        Message = F("{0} Die Kopie liegt in der Sicherung – „Rückgängig machen“ legt sie zurück.", "{0} The copy is in the backup – “Undo” puts it back.", reason),
                    });
                }
            }

            return session.Update(item with { Outcome = RunItemOutcome.Failed, Revertible = false, Message = reason });
        }
    }

    /// <summary>
    /// The revert of a clean: the rows the clean removed go back into the database as it is NOW (<paramref name="copy"/> is the copy taken before the
    /// clean) – what the browser wrote since (bookmarks, logins, newer history) stays. A database that is missing gets the copy; one that cannot be
    /// read as a database any more is kept next to the copy in the backup and the copy goes in its place. The file as it was before the revert
    /// always stays in the backup folder (<paramref name="keepAs"/>). Returns null when it worked, else the German reason; <paramref name="note"/>
    /// tells what happened when it is not the usual.
    /// </summary>
    public static string? RestoreRows(CleanerAction action, string location, string copy, string keepAs, out string? note)
    {
        note = null;
        if (Machine.Files.Info(location) is null)
        {
            Machine.Files.CreateFolder(MachinePath.GetParent(location)!);
            Machine.Files.CopyFile(copy, location);
            return null;
        }

        // nothing of the database as it is now is lost, whatever happens below
        if (Machine.Files.Info(keepAs) is null)
        {
            Machine.Files.CopyFile(location, keepAs);
        }

        byte[] merged;
        try
        {
            merged = Merge(action, Machine.Files.ReadAllBytes(location), Machine.Files.ReadAllBytes(copy));
        }
        catch (InvalidDataException)
        {
            // the database is broken (not a database any more): the copy takes its place, the broken file stays in the backup
            Machine.Files.CopyFile(copy, location, overwrite: true);
            note = T("Wiederhergestellt – die Datenbank war beschädigt; sie liegt in der Sicherung, die Kopie von vor der Reinigung ist wieder an ihrem Platz.",
                "Restored – the database was damaged; it is in the backup, and the copy from before the cleaning is back in its place.");
            return null;
        }
        catch (SqliteException exception)
        {
            return F("Die Einträge ließen sich nicht zurücklegen ({0}); die Datenbank ist unverändert.", "The entries could not be put back ({0}); the database is unchanged.",
                exception.Message.Trim());
        }

        Machine.Files.WriteAllBytes(location, merged);
        return null;
    }

    /// <summary>The current database with the rows of the copy that it lacks (on temporary copies; the new bytes come back).</summary>
    private static byte[] Merge(CleanerAction action, byte[] current, byte[] copy)
    {
        if (!IsSqlite(current))
        {
            throw new InvalidDataException(T("keine SQLite-Datenbank", "not an SQLite database"));
        }

        if (!IsSqlite(copy))
        {
            throw new SqliteException(T("Die Kopie in der Sicherung ist keine Datenbank.", "The copy in the backup is not a database."), 26);
        }

        var folder = Path.Combine(LinuxFiles.TemporaryFolder("thixcleaner-sqlite"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "data.sqlite");
        var old = Path.Combine(folder, "old.sqlite");
        try
        {
            File.WriteAllBytes(file, current);
            File.WriteAllBytes(old, copy);
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
            {
                connection.Open();
                try
                {
                    Execute(connection, "PRAGMA quick_check");
                }
                catch (SqliteException exception) when (exception.SqliteErrorCode is 11 or 26)
                {
                    throw new InvalidDataException(exception.Message, exception);
                }

                using (var attach = connection.CreateCommand())
                {
                    attach.CommandText = "ATTACH DATABASE $old AS old";
                    attach.Parameters.AddWithValue("$old", old);
                    attach.ExecuteNonQuery();
                }

                using var transaction = connection.BeginTransaction();
                var merge = new RowMerge(connection, transaction);
                if (action == CleanerAction.BrowserCookies)
                {
                    foreach (var table in new[] { "cookies", "moz_cookies" }.Where(merge.InBoth))
                    {
                        merge.Rows(table, merge.IntegerKeyOf(table), [], []);
                    }
                }
                else
                {
                    MergeHistory(merge);
                }

                transaction.Commit();
                Execute(connection, "DETACH DATABASE old");
            }

            return File.ReadAllBytes(file);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"A temporary copy of a database could not be deleted: {exception.Message}");
            }
        }
    }

    /// <summary>The history tables of Firefox, Chromium and Safari, parents first, the ids of the copy mapped to the ids of the database now.</summary>
    private static void MergeHistory(RowMerge merge)
    {
        if (merge.InBoth("moz_places"))
        {
            var origins = merge.Rows("moz_origins", "id", ["prefix", "host"], []);
            var places = merge.Rows("moz_places", "id", merge.HasColumn("moz_places", "url_hash") ? ["url_hash", "url"] : ["url"],
                [new("origin_id", origins, Required: false, None: DBNull.Value)], ["visit_count", "last_visit_date"]);
            merge.Rows("moz_historyvisits", "id", [], [new("place_id", places, Required: true), new("from_visit", null, Required: false, None: 0L)]);
            merge.Rows("moz_inputhistory", null, [], [new("place_id", places, Required: true)]);
            merge.Rows("moz_annos", "id", [], [new("place_id", places, Required: true)]);
            return;
        }

        if (merge.InBoth("urls"))
        {
            var urls = merge.Rows("urls", "id", ["url"], [], ["visit_count", "typed_count", "last_visit_time"]);
            var visits = merge.Rows("visits", "id", [],
                [new("url", urls, Required: true), new("from_visit", null, Required: false, None: 0L), new("opener_visit", null, Required: false, None: 0L)]);
            merge.Rows("visit_source", null, [], [new("id", visits, Required: true)]);
            merge.Rows("content_annotations", null, [], [new("visit_id", visits, Required: true)]);
            merge.Rows("context_annotations", null, [], [new("visit_id", visits, Required: true)]);
            merge.Rows("keyword_search_terms", null, [], [new("url_id", urls, Required: true)]);
            var segments = merge.Rows("segments", "id", ["name"], [new("url_id", urls, Required: false, None: 0L)]);
            merge.Rows("segment_usage", "id", [], [new("segment_id", segments, Required: true)]);
            merge.Rows("visited_links", "id", [], [new("link_url_id", urls, Required: true)]);
            var downloads = merge.Rows("downloads", "id", ["guid"], []);
            merge.Rows("downloads_url_chains", null, [], [new("id", downloads, Required: true)]);
            merge.Rows("downloads_slices", null, [], [new("download_id", downloads, Required: true)]);
            return;
        }

        if (merge.InBoth("history_items"))
        {
            var items = merge.Rows("history_items", "id", ["url"], [], ["visit_count"]);
            merge.Rows("history_visits", "id", [],
            [
                new("history_item", items, Required: true), new("redirect_source", null, Required: false, None: DBNull.Value),
                new("redirect_destination", null, Required: false, None: DBNull.Value),
            ]);
            return;
        }

        throw new SqliteException(T("unbekanntes Format des Verlaufs", "unknown format of the history"), 1);
    }

    private static bool IsSqlite(byte[] bytes) =>
        bytes.Length >= 16 && System.Text.Encoding.ASCII.GetString(bytes, 0, 15).Equals("SQLite format 3", StringComparison.Ordinal);

    /// <summary>A column of the copy that points to a row (of another table, or with <see cref="Map"/> null of its own): its id is mapped.</summary>
    private sealed record Reference(string Column, Dictionary<long, long>? Map, bool Required, object? None = null);

    /// <summary>Puts rows of the attached copy ("old") into the database ("main") that it lacks, parents first, with their ids mapped.</summary>
    private sealed class RowMerge(SqliteConnection connection, SqliteTransaction transaction)
    {
        public bool InBoth(string table) => HasTable("main", table) && HasTable("old", table);

        public bool HasColumn(string table, string column) => ColumnsOf("main", table).Contains(column, StringComparer.OrdinalIgnoreCase);

        /// <summary>The column that is the rowid of the table (INTEGER PRIMARY KEY), or null.</summary>
        public string? IntegerKeyOf(string table)
        {
            using var command = Command($"SELECT name, type, pk FROM pragma_table_info('{table}', 'main')");
            using var reader = command.ExecuteReader();
            var keys = new List<(string Name, string Type)>();
            while (reader.Read())
            {
                if (reader.GetInt32(2) > 0)
                {
                    keys.Add((reader.GetString(0), reader.IsDBNull(1) ? "" : reader.GetString(1)));
                }
            }

            return keys.Count == 1 && keys[0].Type.Equals("INTEGER", StringComparison.OrdinalIgnoreCase) ? keys[0].Name : null;
        }

        /// <summary>
        /// The rows of the copy's table that the database lacks go in (a row whose <paramref name="naturalKey"/> is there already is that row: the
        /// database now wins, only the <paramref name="maxColumns"/> take the larger value); the id of a new row is the database's; the old ids
        /// map to the new ones.
        /// </summary>
        public Dictionary<long, long> Rows(string table, string? idColumn, string[] naturalKey, Reference[] references, string[]? maxColumns = null)
        {
            var map = new Dictionary<long, long>();
            if (!InBoth(table))
            {
                return map;
            }

            var mainColumns = ColumnsOf("main", table);
            var columns = ColumnsOf("old", table).Where(column => mainColumns.Contains(column, StringComparer.OrdinalIgnoreCase)).ToList();
            if (idColumn is not null && !columns.Contains(idColumn, StringComparer.OrdinalIgnoreCase)
                || naturalKey.Any(key => !columns.Contains(key, StringComparer.OrdinalIgnoreCase)))
            {
                return map;
            }

            var inserted = columns.Where(column => idColumn is null || !column.Equals(idColumn, StringComparison.OrdinalIgnoreCase)).ToList();
            var refs = references.Where(reference => columns.Contains(reference.Column, StringComparer.OrdinalIgnoreCase)).ToList();
            var maxima = (maxColumns ?? []).Where(column => columns.Contains(column, StringComparer.OrdinalIgnoreCase)).ToList();
            using var insert = Command($"INSERT OR IGNORE INTO main.\"{table}\" ({string.Join(", ", inserted.Select(Quote))}) " +
                                      $"VALUES ({string.Join(", ", inserted.Select((_, index) => "$p" + index))})");
            using var find = naturalKey.Length > 0 && idColumn is not null
                ? Command($"SELECT {Quote(idColumn)} FROM main.\"{table}\" WHERE {string.Join(" AND ", naturalKey.Select((key, index) => $"{Quote(key)} IS $k{index}"))} LIMIT 1")
                : null;
            using var read = Command($"SELECT {string.Join(", ", columns.Select(Quote))} FROM old.\"{table}\"" + (idColumn is null ? "" : $" ORDER BY {Quote(idColumn)}"));
            var rows = new List<Dictionary<string, object>>();
            using (var reader = read.ExecuteReader())
            {
                while (reader.Read())
                {
                    var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    for (var index = 0; index < columns.Count; index++)
                    {
                        row[columns[index]] = reader.GetValue(index);
                    }

                    rows.Add(row);
                }
            }

            foreach (var row in rows)
            {
                var oldId = idColumn is not null && row[idColumn] is long id ? id : (long?)null;
                if (!MapReferences(row, refs, map))
                {
                    continue;
                }

                if (find is not null && oldId is { } known && Existing(find, naturalKey, row) is { } existing)
                {
                    map[known] = existing;
                    foreach (var column in maxima.Where(column => row[column] is not DBNull))
                    {
                        using var update = Command($"UPDATE main.\"{table}\" SET {Quote(column)} = MAX(IFNULL({Quote(column)}, 0), $value) WHERE {Quote(idColumn!)} = $id");
                        update.Parameters.AddWithValue("$value", row[column]);
                        update.Parameters.AddWithValue("$id", existing);
                        update.ExecuteNonQuery();
                    }

                    continue;
                }

                insert.Parameters.Clear();
                for (var index = 0; index < inserted.Count; index++)
                {
                    insert.Parameters.AddWithValue("$p" + index, row[inserted[index]]);
                }

                if (insert.ExecuteNonQuery() == 1 && oldId is { } previous)
                {
                    using var last = Command("SELECT last_insert_rowid()");
                    map[previous] = Convert.ToInt64(last.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            return map;
        }

        /// <summary>The references of a row mapped to the ids of the database now; false when a required one has no row there (the row stays out).</summary>
        private static bool MapReferences(Dictionary<string, object> row, IReadOnlyList<Reference> references, Dictionary<long, long> own)
        {
            foreach (var reference in references)
            {
                if (row[reference.Column] is not long value || value == 0)
                {
                    if (reference.Required)
                    {
                        return false;
                    }

                    continue;
                }

                if ((reference.Map ?? own).TryGetValue(value, out var mapped))
                {
                    row[reference.Column] = mapped;
                }
                else if (reference.Required)
                {
                    return false;
                }
                else
                {
                    row[reference.Column] = reference.None ?? DBNull.Value;
                }
            }

            return true;
        }

        private static long? Existing(SqliteCommand find, string[] naturalKey, Dictionary<string, object> row)
        {
            find.Parameters.Clear();
            for (var index = 0; index < naturalKey.Length; index++)
            {
                find.Parameters.AddWithValue("$k" + index, row[naturalKey[index]]);
            }

            return find.ExecuteScalar() is long id ? id : null;
        }

        private bool HasTable(string schema, string table)
        {
            using var command = Command($"SELECT COUNT(*) FROM {schema}.sqlite_master WHERE type = 'table' AND name = $name");
            command.Parameters.AddWithValue("$name", table);
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
        }

        private List<string> ColumnsOf(string schema, string table)
        {
            using var command = Command($"SELECT name FROM pragma_table_info('{table}', '{schema}')");
            using var reader = command.ExecuteReader();
            var columns = new List<string>();
            while (reader.Read())
            {
                columns.Add(reader.GetString(0));
            }

            return columns;
        }

        private SqliteCommand Command(string sql)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command;
        }

        private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>The write-ahead log or rollback journal that says the database is still open (or was not closed cleanly), or null.</summary>
    public static string? OpenJournalOf(string path)
    {
        foreach (var suffix in new[] { "-wal", "-journal" })
        {
            if (Machine.Files.Info(path + suffix) is { Kind: FileEntryKind.File, Length: > 0 } entry)
            {
                return entry.Path;
            }
        }

        return null;
    }

    /// <summary>Counts (and with <paramref name="change"/> removes) on a copy of the database; the changed bytes come back (null: nothing changed).</summary>
    private static (int Remove, int Keep, byte[]? Changed) Work(CleanerAction action, string path, IReadOnlyList<CookieKeep> keeps, bool change)
    {
        var bytes = Machine.Files.ReadAllBytes(path);
        if (bytes.Length < 16 || !System.Text.Encoding.ASCII.GetString(bytes, 0, 15).Equals("SQLite format 3", StringComparison.Ordinal))
        {
            throw new InvalidDataException(T("keine SQLite-Datenbank", "not an SQLite database"));
        }

        var folder = Path.Combine(LinuxFiles.TemporaryFolder("thixcleaner-sqlite"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "data.sqlite");
        try
        {
            File.WriteAllBytes(file, bytes);
            int remove, keep;
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
            {
                connection.Open();
                (remove, keep) = action switch
                {
                    CleanerAction.BrowserCookies => Cookies(connection, keeps, change),
                    CleanerAction.BrowserHistory => History(connection, change),
                    _ => throw new InvalidDataException(T("keine Datenbank-Aktion", "not a database action")),
                };
                if (change && remove > 0)
                {
                    // the rows must be gone from the file, not only marked free
                    Execute(connection, "VACUUM");
                }
            }

            return (remove, keep, change && remove > 0 ? File.ReadAllBytes(file) : null);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"A temporary copy of a database could not be deleted: {exception.Message}");
            }
        }
    }

    /// <summary>Chromium "cookies" (host_key) or Firefox "moz_cookies" (host): every row whose host is not kept.</summary>
    private static (int Remove, int Keep) Cookies(SqliteConnection connection, IReadOnlyList<CookieKeep> keeps, bool change)
    {
        var (table, column) = HasTable(connection, "cookies") ? ("cookies", "host_key")
            : HasTable(connection, "moz_cookies") ? ("moz_cookies", "host")
            : throw new InvalidDataException(T("unbekanntes Format der Cookies", "unknown format of the cookies"));
        var hosts = new List<(string Host, int Count)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT {column}, COUNT(*) FROM {table} GROUP BY {column}";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                hosts.Add((reader.IsDBNull(0) ? "" : reader.GetString(0), reader.GetInt32(1)));
            }
        }

        var gone = hosts.Where(host => !CookieKeepService.IsKept(host.Host, keeps)).ToList();
        var remove = gone.Sum(host => host.Count);
        var keep = hosts.Sum(host => host.Count) - remove;
        if (change && remove > 0)
        {
            using var transaction = connection.BeginTransaction();
            foreach (var (host, _) in gone)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table} WHERE {column} = $host";
                command.Parameters.AddWithValue("$host", host);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        return (remove, keep);
    }

    /// <summary>
    /// The history of Chromium (urls, visits, searches, downloads), Firefox (visits; places without a bookmark – the bookmarks stay with their
    /// places) or Safari (history_items, history_visits).
    /// </summary>
    private static (int Remove, int Keep) History(SqliteConnection connection, bool change)
    {
        if (HasTable(connection, "moz_places") && HasTable(connection, "moz_historyvisits"))
        {
            return FirefoxHistory(connection, change);
        }

        if (HasTable(connection, "urls") && HasTable(connection, "visits"))
        {
            var count = Scalar(connection, "SELECT COUNT(*) FROM urls");
            if (change && count > 0)
            {
                InTransaction(connection, ChromiumHistoryTables.Where(table => HasTable(connection, table)).Select(table => $"DELETE FROM {table}"));
            }

            return (count, 0);
        }

        if (HasTable(connection, "history_items") && HasTable(connection, "history_visits"))
        {
            var count = Scalar(connection, "SELECT COUNT(*) FROM history_items");
            if (change && count > 0)
            {
                InTransaction(connection, ["DELETE FROM history_visits", "DELETE FROM history_items"]);
            }

            return (count, 0);
        }

        throw new InvalidDataException(T("unbekanntes Format des Verlaufs", "unknown format of the history"));
    }

    /// <summary>Firefox: visits go; a place stays when a bookmark (or a keyword) points to it – only its visit counts are reset.</summary>
    private static (int Remove, int Keep) FirefoxHistory(SqliteConnection connection, bool change)
    {
        var bookmarked = HasColumn(connection, "moz_places", "foreign_count") ? "foreign_count > 0 OR " : "";
        var keptPlace = $"({bookmarked}id IN (SELECT fk FROM moz_bookmarks WHERE fk IS NOT NULL))";
        var visited = Scalar(connection, "SELECT COUNT(*) FROM moz_places WHERE visit_count > 0 OR last_visit_date IS NOT NULL");
        var bookmarks = HasTable(connection, "moz_bookmarks") ? Scalar(connection, $"SELECT COUNT(*) FROM moz_places WHERE {keptPlace}") : 0;
        if (!change || visited == 0)
        {
            return (visited, bookmarks);
        }

        var statements = new List<string> { "DELETE FROM moz_historyvisits" };
        statements.AddRange(new[] { "moz_inputhistory", "moz_places_metadata", "moz_places_metadata_search_queries" }
            .Where(table => HasTable(connection, table)).Select(table => $"DELETE FROM {table}"));
        statements.Add(HasTable(connection, "moz_bookmarks")
            ? $"DELETE FROM moz_places WHERE NOT {keptPlace}"
            : "DELETE FROM moz_places" + (bookmarked.Length > 0 ? " WHERE foreign_count = 0" : ""));
        statements.Add("UPDATE moz_places SET visit_count = 0, last_visit_date = NULL");
        if (HasTable(connection, "moz_annos"))
        {
            statements.Add("DELETE FROM moz_annos WHERE place_id NOT IN (SELECT id FROM moz_places)");
        }

        if (HasTable(connection, "moz_origins") && HasColumn(connection, "moz_places", "origin_id"))
        {
            statements.Add("DELETE FROM moz_origins WHERE id NOT IN (SELECT origin_id FROM moz_places WHERE origin_id IS NOT NULL)");
        }

        InTransaction(connection, statements);
        return (visited, bookmarks);
    }

    private static void InTransaction(SqliteConnection connection, IEnumerable<string> statements)
    {
        using var transaction = connection.BeginTransaction();
        foreach (var sql in statements)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static bool HasTable(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $name";
        command.Parameters.AddWithValue("$name", column);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static int Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
