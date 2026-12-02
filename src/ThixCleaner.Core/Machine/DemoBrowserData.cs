using Microsoft.Data.Sqlite;

namespace ThixCleaner.Core.Machines;

/// <summary>
/// Real SQLite databases for the browsers of the demo – the tables and columns the browsers have (Chromium: Cookies, History; Firefox:
/// cookies.sqlite, places.sqlite with bookmarks), filled with believable rows relative to "now". The cookie and history cleaners work on them
/// like on the real files. Made in a temporary file of ThixCleaner's own and read back as bytes.
/// </summary>
public static class DemoBrowserData
{
    /// <summary>The sites of the demo: host, title, visits.</summary>
    private static readonly (string Host, string Title, int Visits)[] Sites =
    [
        ("www.google.com", "Google", 140), ("mail.google.com", "Posteingang – anna.berger@gmail.com", 96), ("github.com", "GitHub", 61),
        ("www.amazon.de", "Amazon.de: Günstige Preise für Elektronik & Foto", 34), ("www.spiegel.de", "DER SPIEGEL – Nachrichten", 58),
        ("www.youtube.com", "YouTube", 77), ("www.sparkasse.de", "Sparkasse – Online-Banking", 22), ("www.wetter.com", "Wetter Hamburg", 41),
        ("www.wikipedia.org", "Wikipedia", 19), ("www.ebay-kleinanzeigen.de", "Kleinanzeigen", 12), ("www.chefkoch.de", "Chefkoch.de – Rezepte", 9),
        ("www.bahn.de", "DB Fahrplan & Buchung", 15), ("stackoverflow.com", "Stack Overflow", 27), ("www.zalando.de", "Zalando", 6),
    ];

    /// <summary>Hosts that set cookies (the sites and their trackers).</summary>
    private static readonly string[] CookieHosts =
    [
        ".google.com", "accounts.google.com", ".github.com", "github.com", ".amazon.de", "www.amazon.de", ".spiegel.de", ".youtube.com",
        ".sparkasse.de", "www.wetter.com", ".wikipedia.org", ".bahn.de", ".stackoverflow.com", ".zalando.de", ".doubleclick.net", ".adnxs.com",
        ".facebook.com", ".criteo.com", ".bing.com", ".chefkoch.de", ".outbrain.com", ".taboola.com",
    ];

    /// <summary>The Cookies database of a Chromium browser (Edge, Chrome …).</summary>
    public static byte[] ChromiumCookies(DateTimeOffset now, int seed) => Build(connection =>
    {
        Execute(connection, """
            CREATE TABLE meta(key LONGVARCHAR NOT NULL UNIQUE PRIMARY KEY, value LONGVARCHAR);
            CREATE TABLE cookies(creation_utc INTEGER NOT NULL, host_key TEXT NOT NULL, top_frame_site_key TEXT NOT NULL DEFAULT '', name TEXT NOT NULL,
                value TEXT NOT NULL, encrypted_value BLOB NOT NULL DEFAULT x'', path TEXT NOT NULL, expires_utc INTEGER NOT NULL, is_secure INTEGER NOT NULL,
                is_httponly INTEGER NOT NULL, last_access_utc INTEGER NOT NULL, has_expires INTEGER NOT NULL DEFAULT 1, is_persistent INTEGER NOT NULL DEFAULT 1,
                priority INTEGER NOT NULL DEFAULT 1, samesite INTEGER NOT NULL DEFAULT -1, source_scheme INTEGER NOT NULL DEFAULT 2,
                source_port INTEGER NOT NULL DEFAULT 443, last_update_utc INTEGER NOT NULL DEFAULT 0,
                UNIQUE (host_key, top_frame_site_key, name, path, source_scheme, source_port));
            INSERT INTO meta VALUES ('version', '23'), ('last_compatible_version', '23');
            """);
        var random = new Random(seed);
        foreach (var host in CookieHosts)
        {
            foreach (var name in new[] { "SID", "_ga", "session-id", "consent" }.Take(1 + random.Next(4)))
            {
                var created = now.AddDays(-random.Next(1, 300));
                Execute(connection, """
                    INSERT INTO cookies (creation_utc, host_key, name, value, encrypted_value, path, expires_utc, is_secure, is_httponly, last_access_utc, last_update_utc)
                    VALUES ($created, $host, $name, '', $encrypted, '/', $expires, 1, $httpOnly, $accessed, $created)
                    """,
                    ("$created", ChromiumTime(created)), ("$host", host), ("$name", name), ("$encrypted", RandomBytes(random, 48)),
                    ("$expires", ChromiumTime(now.AddDays(random.Next(30, 400)))), ("$httpOnly", random.Next(2)),
                    ("$accessed", ChromiumTime(now.AddHours(-random.Next(1, 500)))));
            }
        }
    });

    /// <summary>The History database of a Chromium browser.</summary>
    public static byte[] ChromiumHistory(DateTimeOffset now, int seed) => Build(connection =>
    {
        Execute(connection, """
            CREATE TABLE meta(key LONGVARCHAR NOT NULL UNIQUE PRIMARY KEY, value LONGVARCHAR);
            CREATE TABLE urls(id INTEGER PRIMARY KEY AUTOINCREMENT, url LONGVARCHAR, title LONGVARCHAR, visit_count INTEGER DEFAULT 0 NOT NULL,
                typed_count INTEGER DEFAULT 0 NOT NULL, last_visit_time INTEGER NOT NULL, hidden INTEGER DEFAULT 0 NOT NULL);
            CREATE TABLE visits(id INTEGER PRIMARY KEY AUTOINCREMENT, url INTEGER NOT NULL, visit_time INTEGER NOT NULL, from_visit INTEGER,
                transition INTEGER DEFAULT 0 NOT NULL, segment_id INTEGER, visit_duration INTEGER DEFAULT 0 NOT NULL);
            CREATE TABLE keyword_search_terms (keyword_id INTEGER NOT NULL, url_id INTEGER NOT NULL, term LONGVARCHAR NOT NULL, normalized_term LONGVARCHAR NOT NULL);
            INSERT INTO meta VALUES ('version', '69'), ('last_compatible_version', '16');
            """);
        var random = new Random(seed);
        foreach (var (host, title, visits) in Sites)
        {
            var count = Math.Max(1, visits / 3 + random.Next(visits / 2 + 1));
            var last = now.AddHours(-random.Next(1, 24 * 20));
            var id = Insert(connection, "INSERT INTO urls (url, title, visit_count, typed_count, last_visit_time) VALUES ($url, $title, $count, $typed, $last)",
                ("$url", $"https://{host}/"), ("$title", title), ("$count", count), ("$typed", random.Next(count + 1)), ("$last", ChromiumTime(last)));
            for (var visit = 0; visit < Math.Min(count, 12); visit++)
            {
                Execute(connection, "INSERT INTO visits (url, visit_time, transition, visit_duration) VALUES ($url, $time, 805306368, $duration)",
                    ("$url", id), ("$time", ChromiumTime(last.AddDays(-visit * 2.5))), ("$duration", random.Next(5_000_000, 600_000_000)));
            }
        }
    });

    /// <summary>cookies.sqlite of a Firefox profile.</summary>
    public static byte[] FirefoxCookies(DateTimeOffset now, int seed) => Build(connection =>
    {
        Execute(connection, """
            CREATE TABLE moz_cookies (id INTEGER PRIMARY KEY, originAttributes TEXT NOT NULL DEFAULT '', name TEXT, value TEXT, host TEXT, path TEXT,
                expiry INTEGER, lastAccessed INTEGER, creationTime INTEGER, isSecure INTEGER, isHttpOnly INTEGER, inBrowserElement INTEGER DEFAULT 0,
                sameSite INTEGER DEFAULT 0, rawSameSite INTEGER DEFAULT 0, schemeMap INTEGER DEFAULT 0, isPartitionedAttributeSet INTEGER DEFAULT 0,
                CONSTRAINT moz_uniqueid UNIQUE (name, host, path, originAttributes));
            PRAGMA user_version = 15;
            """);
        var random = new Random(seed);
        foreach (var host in CookieHosts)
        {
            foreach (var name in new[] { "NID", "_gid", "session", "euconsent-v2" }.Take(1 + random.Next(4)))
            {
                var created = now.AddDays(-random.Next(1, 300));
                Execute(connection, """
                    INSERT INTO moz_cookies (name, value, host, path, expiry, lastAccessed, creationTime, isSecure, isHttpOnly)
                    VALUES ($name, $value, $host, '/', $expiry, $accessed, $created, 1, $httpOnly)
                    """,
                    ("$name", name), ("$value", Convert.ToHexString(RandomBytes(random, 16))), ("$host", host),
                    ("$expiry", now.AddDays(random.Next(30, 400)).ToUnixTimeSeconds()), ("$accessed", PrTime(now.AddHours(-random.Next(1, 500)))),
                    ("$created", PrTime(created)), ("$httpOnly", random.Next(2)));
            }
        }
    });

    /// <summary>places.sqlite of a Firefox profile: history and bookmarks (a cleaner deletes history with SQL, never the file).</summary>
    public static byte[] FirefoxPlaces(DateTimeOffset now, int seed) => Build(connection =>
    {
        Execute(connection, """
            CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url LONGVARCHAR, title LONGVARCHAR, rev_host LONGVARCHAR, visit_count INTEGER DEFAULT 0,
                hidden INTEGER DEFAULT 0 NOT NULL, typed INTEGER DEFAULT 0 NOT NULL, frecency INTEGER DEFAULT -1 NOT NULL, last_visit_date INTEGER,
                guid TEXT, foreign_count INTEGER DEFAULT 0 NOT NULL, url_hash INTEGER DEFAULT 0 NOT NULL);
            CREATE TABLE moz_historyvisits (id INTEGER PRIMARY KEY, from_visit INTEGER, place_id INTEGER, visit_date INTEGER, visit_type INTEGER, session INTEGER);
            CREATE TABLE moz_bookmarks (id INTEGER PRIMARY KEY, type INTEGER, fk INTEGER DEFAULT NULL, parent INTEGER, position INTEGER, title LONGVARCHAR,
                keyword_id INTEGER, folder_type TEXT, dateAdded INTEGER, lastModified INTEGER, guid TEXT);
            PRAGMA user_version = 75;
            """);
        var random = new Random(seed);
        Execute(connection, "INSERT INTO moz_bookmarks (id, type, parent, position, title, guid) VALUES (1, 2, 0, 0, '', 'root________'), (2, 2, 1, 0, 'menu', 'menu________')");
        var position = 0;
        foreach (var (host, title, visits) in Sites)
        {
            var bookmarked = host is "github.com" or "www.sparkasse.de" or "www.chefkoch.de";
            var last = now.AddHours(-random.Next(1, 24 * 20));
            var id = Insert(connection, """
                INSERT INTO moz_places (url, title, rev_host, visit_count, frecency, last_visit_date, guid, foreign_count)
                VALUES ($url, $title, $rev, $count, $frecency, $last, $guid, $foreign)
                """,
                ("$url", $"https://{host}/"), ("$title", title), ("$rev", new string(host.Reverse().ToArray()) + "."), ("$count", visits),
                ("$frecency", visits * 100), ("$last", PrTime(last)), ("$guid", Convert.ToHexString(RandomBytes(random, 6))), ("$foreign", bookmarked ? 1 : 0));
            for (var visit = 0; visit < Math.Min(visits, 10); visit++)
            {
                Execute(connection, "INSERT INTO moz_historyvisits (from_visit, place_id, visit_date, visit_type, session) VALUES (0, $place, $date, 1, 0)",
                    ("$place", id), ("$date", PrTime(last.AddDays(-visit * 3))));
            }

            if (bookmarked)
            {
                Execute(connection, "INSERT INTO moz_bookmarks (type, fk, parent, position, title, dateAdded, lastModified, guid) VALUES (1, $fk, 2, $position, $title, $added, $added, $guid)",
                    ("$fk", id), ("$position", position++), ("$title", title), ("$added", PrTime(now.AddDays(-200))), ("$guid", Convert.ToHexString(RandomBytes(random, 6))));
            }
        }
    });

    /// <summary>Microseconds since 1601-01-01 (Chromium's time).</summary>
    public static long ChromiumTime(DateTimeOffset time) => (time.UtcDateTime - new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks / 10;

    /// <summary>Microseconds since 1970-01-01 (Firefox's PRTime).</summary>
    public static long PrTime(DateTimeOffset time) => time.ToUnixTimeMilliseconds() * 1000;

    private static byte[] RandomBytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }

    private static byte[] Build(Action<SqliteConnection> fill)
    {
        var path = Path.Combine(Path.GetTempPath(), $"thixcleaner-demo-{Guid.NewGuid():N}.sqlite");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                connection.Open();
                // a throw-away file: no syncing, the journal in memory (fast without a transaction object on every command)
                Execute(connection, "PRAGMA synchronous = OFF; PRAGMA journal_mode = MEMORY;");
                fill(connection);
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private static long Insert(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        Execute(connection, sql, parameters);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_insert_rowid()";
        return (long)command.ExecuteScalar()!;
    }
}
