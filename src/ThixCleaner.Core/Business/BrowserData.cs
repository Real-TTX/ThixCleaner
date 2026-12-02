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
            return session.Skip(path, $"Die Datenbank ist noch geöffnet ({MachinePath.GetFileName(journal)}) – bitte {cleaner.Group} einmal starten und wieder beenden.", options);
        }

        var item = session.BackUpBeforeChange(path, root, options);
        if (item.Outcome != RunItemOutcome.Removed)
        {
            return item;
        }

        try
        {
            var (removed, kept, changed) = Work(cleaner.Action, path, keeps, change: true);
            if (changed is not null)
            {
                Machine.Files.WriteAllBytes(path, changed);
            }

            var what = cleaner.Action == CleanerAction.BrowserCookies
                ? $"{GermanText.Count(removed, "Cookie", "Cookies")} entfernt" + (kept > 0 ? $" ({GermanText.Count(kept)} behalten)" : "")
                : $"{GermanText.Count(removed, "Eintrag", "Einträge")} des Verlaufs entfernt";
            var backup = item.BackedUp ? "Die Datenbank ist in der Sicherung." : "Ohne Sicherung.";
            return session.Update(item with { FileCount = removed, Message = $"{what}. {backup}" });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            return session.Update(item with
            {
                Outcome = RunItemOutcome.Failed,
                Revertible = false,
                Message = $"Die Datenbank konnte nicht bereinigt werden ({exception.Message.Trim()}).",
            });
        }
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
            throw new InvalidDataException("keine SQLite-Datenbank");
        }

        var folder = Path.Combine(Path.GetTempPath(), "thixcleaner-sqlite", Guid.NewGuid().ToString("N"));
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
                    _ => throw new InvalidDataException("keine Datenbank-Aktion"),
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
            : throw new InvalidDataException("unbekanntes Format der Cookies");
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

        throw new InvalidDataException("unbekanntes Format des Verlaufs");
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
