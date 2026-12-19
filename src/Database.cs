using System.Text;
using Microsoft.Data.Sqlite;

namespace BlogReader;

/// <summary>Single-connection SQLite store. All access is serialized with a lock so
/// background feed updates and the UI thread can share it.</summary>
public sealed class Database : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _lock = new();

    public Database(string path)
    {
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL");
        Exec("PRAGMA foreign_keys=ON");
        Exec("""
            CREATE TABLE IF NOT EXISTS folders(
                id INTEGER PRIMARY KEY,
                parent_id INTEGER REFERENCES folders(id) ON DELETE CASCADE,
                name TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS feeds(
                id INTEGER PRIMARY KEY,
                folder_id INTEGER REFERENCES folders(id) ON DELETE CASCADE,
                title TEXT NOT NULL,
                xml_url TEXT NOT NULL UNIQUE,
                html_url TEXT,
                etag TEXT,
                last_modified TEXT,
                last_error TEXT);
            CREATE TABLE IF NOT EXISTS articles(
                id INTEGER PRIMARY KEY,
                feed_id INTEGER NOT NULL REFERENCES feeds(id) ON DELETE CASCADE,
                guid TEXT NOT NULL,
                title TEXT NOT NULL,
                link TEXT NOT NULL,
                author TEXT NOT NULL,
                category TEXT NOT NULL,
                published INTEGER NOT NULL,
                content TEXT NOT NULL,
                is_read INTEGER NOT NULL DEFAULT 0,
                UNIQUE(feed_id, guid));
            CREATE TABLE IF NOT EXISTS rules(
                feed_id INTEGER PRIMARY KEY REFERENCES feeds(id) ON DELETE CASCADE,
                folder TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS settings(
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_articles_published ON articles(published);
            CREATE INDEX IF NOT EXISTS ix_articles_unread ON articles(is_read, feed_id);
            """);
    }

    public void Dispose() => _conn.Dispose();

    private SqliteCommand Cmd(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private int Exec(string sql, params (string, object?)[] args)
    {
        lock (_lock)
        {
            using var cmd = Cmd(sql, args);
            return cmd.ExecuteNonQuery();
        }
    }

    private long Insert(string sql, params (string, object?)[] args)
    {
        lock (_lock)
        {
            using var cmd = Cmd(sql + "; SELECT last_insert_rowid();", args);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static long? Long(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    // ---- settings ----

    public string? GetSetting(string key)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT value FROM settings WHERE key=$k", ("$k", key));
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value) =>
        Exec("INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$k", key), ("$v", value));

    // ---- folders ----

    public List<Folder> GetFolders()
    {
        lock (_lock)
        {
            var list = new List<Folder>();
            using var cmd = Cmd("SELECT id, parent_id, name FROM folders");
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new Folder { Id = r.GetInt64(0), ParentId = Long(r, 1), Name = r.GetString(2) });
            return list;
        }
    }

    public long AddFolder(string name, long? parentId) =>
        Insert("INSERT INTO folders(name, parent_id) VALUES($n, $p)", ("$n", name), ("$p", parentId));

    public void RenameFolder(long id, string name) =>
        Exec("UPDATE folders SET name=$n WHERE id=$id", ("$n", name), ("$id", id));

    public void MoveFolder(long id, long? parentId) =>
        Exec("UPDATE folders SET parent_id=$p WHERE id=$id", ("$p", parentId), ("$id", id));

    /// <summary>Deletes the folder and (via cascade) its sub-folders, feeds and articles.</summary>
    public void DeleteFolder(long id) => Exec("DELETE FROM folders WHERE id=$id", ("$id", id));

    // ---- feeds ----

    public List<Feed> GetFeeds()
    {
        lock (_lock)
        {
            var list = new List<Feed>();
            using var cmd = Cmd("SELECT id, folder_id, title, xml_url, html_url, etag, last_modified, last_error FROM feeds");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Feed
                {
                    Id = r.GetInt64(0), FolderId = Long(r, 1), Title = r.GetString(2), XmlUrl = r.GetString(3),
                    HtmlUrl = Str(r, 4), ETag = Str(r, 5), LastModified = Str(r, 6), LastError = Str(r, 7),
                });
            }
            return list;
        }
    }

    public long AddFeed(string title, string xmlUrl, string? htmlUrl, long? folderId) =>
        Insert("INSERT INTO feeds(title, xml_url, html_url, folder_id) VALUES($t, $x, $h, $f)",
            ("$t", title), ("$x", xmlUrl), ("$h", htmlUrl), ("$f", folderId));

    public void RenameFeed(long id, string title) =>
        Exec("UPDATE feeds SET title=$t WHERE id=$id", ("$t", title), ("$id", id));

    /// <summary>A changed URL also clears the conditional-GET state of the old one.</summary>
    public void UpdateFeed(long id, string title, string xmlUrl, bool urlChanged) =>
        Exec(urlChanged
                ? "UPDATE feeds SET title=$t, xml_url=$x, etag=NULL, last_modified=NULL, last_error=NULL WHERE id=$id"
                : "UPDATE feeds SET title=$t, xml_url=$x WHERE id=$id",
            ("$t", title), ("$x", xmlUrl), ("$id", id));

    public (int Total, int Unread) GetArticleCounts(long feedId)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT COUNT(*), COALESCE(SUM(is_read = 0), 0) FROM articles WHERE feed_id=$id", ("$id", feedId));
            using var r = cmd.ExecuteReader();
            r.Read();
            return (r.GetInt32(0), r.GetInt32(1));
        }
    }

    public void MoveFeed(long id, long? folderId) =>
        Exec("UPDATE feeds SET folder_id=$f WHERE id=$id", ("$f", folderId), ("$id", id));

    public void DeleteFeed(long id) => Exec("DELETE FROM feeds WHERE id=$id", ("$id", id));

    public void SetFeedFetched(long id, string? etag, string? lastModified) =>
        Exec("UPDATE feeds SET etag=$e, last_modified=$m, last_error=NULL WHERE id=$id",
            ("$e", etag), ("$m", lastModified), ("$id", id));

    public void SetFeedError(long id, string? error) =>
        Exec("UPDATE feeds SET last_error=$e WHERE id=$id", ("$e", error), ("$id", id));

    // ---- articles ----

    /// <summary>Stores items not seen before (keyed by feed + guid). Returns the new ones.</summary>
    public List<ParsedItem> InsertArticles(long feedId, IEnumerable<ParsedItem> items)
    {
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO articles(feed_id, guid, title, link, author, category, published, content)
                VALUES($f, $g, $t, $l, $a, $c, $p, $b)
                """;
            var pGuid = cmd.Parameters.Add("$g", SqliteType.Text);
            var pTitle = cmd.Parameters.Add("$t", SqliteType.Text);
            var pLink = cmd.Parameters.Add("$l", SqliteType.Text);
            var pAuthor = cmd.Parameters.Add("$a", SqliteType.Text);
            var pCat = cmd.Parameters.Add("$c", SqliteType.Text);
            var pPub = cmd.Parameters.Add("$p", SqliteType.Integer);
            var pBody = cmd.Parameters.Add("$b", SqliteType.Text);
            cmd.Parameters.AddWithValue("$f", feedId);

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var added = new List<ParsedItem>();
            foreach (var it in items)
            {
                pGuid.Value = it.Guid;
                pTitle.Value = it.Title;
                pLink.Value = it.Link;
                pAuthor.Value = it.Author;
                pCat.Value = it.Category;
                pPub.Value = it.Published?.ToUnixTimeSeconds() ?? now;
                pBody.Value = it.Content;
                if (cmd.ExecuteNonQuery() > 0) added.Add(it);
            }
            tx.Commit();
            return added;
        }
    }

    // ---- rules: save new posts of a feed as html files into a folder ----

    public Dictionary<long, string> GetRules()
    {
        lock (_lock)
        {
            var map = new Dictionary<long, string>();
            using var cmd = Cmd("SELECT feed_id, folder FROM rules");
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetInt64(0)] = r.GetString(1);
            return map;
        }
    }

    public string? GetRuleFolder(long feedId)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT folder FROM rules WHERE feed_id=$id", ("$id", feedId));
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetRule(long feedId, string folder) =>
        Exec("INSERT OR REPLACE INTO rules(feed_id, folder) VALUES($f, $d)", ("$f", feedId), ("$d", folder));

    public void ReplaceRules(IEnumerable<(long FeedId, string Folder)> rules)
    {
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using (var clear = _conn.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM rules";
                clear.ExecuteNonQuery();
            }
            foreach (var (feedId, folder) in rules)
            {
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO rules(feed_id, folder) VALUES($f, $d)";
                cmd.Parameters.AddWithValue("$f", feedId);
                cmd.Parameters.AddWithValue("$d", folder);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<Article> GetArticles(IReadOnlyCollection<long>? feedIds, DateTime? from, DateTime? to,
        bool unreadOnly, string? search, int limit = 5000)
    {
        var list = new List<Article>();
        if (feedIds is { Count: 0 }) return list;

        var sql = new StringBuilder("""
            SELECT a.id, a.feed_id, a.title, a.link, a.author, a.category, a.published, a.is_read, f.title
            FROM articles a JOIN feeds f ON f.id = a.feed_id WHERE 1=1
            """);
        var args = AppendFilter(sql, feedIds, from, to, unreadOnly, search);
        sql.Append(" ORDER BY a.published DESC LIMIT ").Append(limit);

        lock (_lock)
        {
            using var cmd = Cmd(sql.ToString(), args.ToArray());
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Article
                {
                    Id = r.GetInt64(0), FeedId = r.GetInt64(1), Title = r.GetString(2), Link = r.GetString(3),
                    Author = r.GetString(4), Category = r.GetString(5),
                    Published = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(6)).LocalDateTime,
                    IsRead = r.GetInt64(7) != 0, FeedTitle = r.GetString(8),
                });
            }
        }
        return list;
    }

    public string GetContent(long articleId)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT content FROM articles WHERE id=$id", ("$id", articleId));
            return cmd.ExecuteScalar() as string ?? "";
        }
    }

    /// <summary>Appends the " AND ..." conditions that select articles (alias a) and returns their parameters.</summary>
    private static List<(string, object?)> AppendFilter(StringBuilder sql, IReadOnlyCollection<long>? feedIds,
        DateTime? from, DateTime? to, bool unreadOnly, string? search)
    {
        var args = new List<(string, object?)>();
        if (feedIds != null) sql.Append(" AND a.feed_id IN (").AppendJoin(',', feedIds).Append(')');
        if (from != null) { sql.Append(" AND a.published >= $from"); args.Add(("$from", new DateTimeOffset(from.Value).ToUnixTimeSeconds())); }
        if (to != null) { sql.Append(" AND a.published < $to"); args.Add(("$to", new DateTimeOffset(to.Value).ToUnixTimeSeconds())); }
        if (unreadOnly) sql.Append(" AND a.is_read = 0");
        if (!string.IsNullOrWhiteSpace(search))
        {
            sql.Append(" AND (a.title LIKE $q ESCAPE '\\' OR a.content LIKE $q ESCAPE '\\')");
            args.Add(("$q", "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
        }
        return args;
    }

    /// <summary>Marks every article that <see cref="GetArticles"/> would select with the same
    /// filter as read or unread, without its row limit.</summary>
    public void SetRead(IReadOnlyCollection<long>? feedIds, DateTime? from, DateTime? to, bool unreadOnly, string? search, bool read)
    {
        if (feedIds is { Count: 0 }) return;
        var sql = new StringBuilder($"UPDATE articles AS a SET is_read={(read ? 1 : 0)} WHERE a.is_read <> {(read ? 1 : 0)}");
        var args = AppendFilter(sql, feedIds, from, to, unreadOnly, search);
        lock (_lock)
        {
            using var cmd = Cmd(sql.ToString(), args.ToArray());
            cmd.ExecuteNonQuery();
        }
    }

    public void SetRead(IReadOnlyCollection<long> articleIds, bool read)
    {
        if (articleIds.Count == 0) return;
        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            foreach (var chunk in articleIds.Chunk(500))
            {
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE articles SET is_read={(read ? 1 : 0)} WHERE id IN ({string.Join(',', chunk)})";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public Dictionary<long, int> GetUnreadCounts()
    {
        lock (_lock)
        {
            var map = new Dictionary<long, int>();
            using var cmd = Cmd("SELECT feed_id, COUNT(*) FROM articles WHERE is_read=0 GROUP BY feed_id");
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetInt64(0)] = r.GetInt32(1);
            return map;
        }
    }
}
