using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace SmsatBox.Core.Storage;

/// <summary>
/// SQLite 存储层。
///
/// 设计要点：
///   · 单文件、免安装、零配置 —— 直接放 %APPDATA%\SMSATBOX\smsatbox.db
///   · DedupKey 唯一索引做幂等：模组重连后可能把同一条短信再推一遍
///   · 长短信分片用 ConcatRef 记录，拼接逻辑在 MessageStore 上层
/// </summary>
public sealed class MessageStore : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _gate = new();

    public MessageStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _conn = new SqliteConnection($"Data Source={dbPath}");
        _conn.Open();

        Migrate();
    }

    public string DatabasePath => _conn.DataSource;

    private void Migrate()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;

                CREATE TABLE IF NOT EXISTS messages (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    kind         INTEGER NOT NULL,
                    number       TEXT    NOT NULL DEFAULT '',
                    contact_name TEXT,
                    carrier      TEXT,
                    content      TEXT    NOT NULL DEFAULT '',
                    code         TEXT,
                    occurred_at  TEXT    NOT NULL,
                    is_read      INTEGER NOT NULL DEFAULT 0,
                    concat_ref   INTEGER,
                    raw          TEXT,
                    call_outcome TEXT,
                    ring_seconds REAL,
                    dedup_key    TEXT
                );

                CREATE UNIQUE INDEX IF NOT EXISTS idx_messages_dedup
                    ON messages(dedup_key) WHERE dedup_key IS NOT NULL;

                CREATE INDEX IF NOT EXISTS idx_messages_time
                    ON messages(occurred_at DESC);

                CREATE INDEX IF NOT EXISTS idx_messages_kind
                    ON messages(kind, occurred_at DESC);

                CREATE TABLE IF NOT EXISTS contacts (
                    id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    name       TEXT NOT NULL DEFAULT '',
                    number     TEXT NOT NULL,
                    grp        TEXT,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE UNIQUE INDEX IF NOT EXISTS idx_contacts_number
                    ON contacts(number);

                CREATE TABLE IF NOT EXISTS at_log (
                    id   INTEGER PRIMARY KEY AUTOINCREMENT,
                    at   TEXT NOT NULL,
                    direction TEXT NOT NULL,
                    ts   TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------ 写入

    /// <summary>
    /// 插入一条消息。若 DedupKey 已存在则忽略并返回已有的 Id。
    /// </summary>
    /// <returns>新插入或已存在的记录 Id。</returns>
    public long Insert(MessageRecord m)
    {
        lock (_gate)
        {
            if (m.DedupKey is not null)
            {
                var existing = FindByDedupKey(m.DedupKey);
                if (existing > 0) return existing;
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO messages
                    (kind, number, contact_name, carrier, content, code,
                     occurred_at, is_read, concat_ref, raw, call_outcome,
                     ring_seconds, dedup_key)
                VALUES
                    ($kind, $number, $contact, $carrier, $content, $code,
                     $at, $read, $concat, $raw, $outcome, $ring, $dedup);
                SELECT last_insert_rowid();
                """;

            cmd.Parameters.AddWithValue("$kind", (int)m.Kind);
            cmd.Parameters.AddWithValue("$number", m.Number);
            cmd.Parameters.AddWithValue("$contact", (object?)m.ContactName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$carrier", (object?)m.CarrierBrand ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$content", m.Content);
            cmd.Parameters.AddWithValue("$code", (object?)m.Code ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", m.OccurredAt.ToString("O"));
            cmd.Parameters.AddWithValue("$read", m.IsRead ? 1 : 0);
            cmd.Parameters.AddWithValue("$concat", (object?)m.ConcatRef ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$raw", (object?)m.Raw ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$outcome", (object?)m.CallOutcome ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ring", (object?)m.RingSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dedup", (object?)m.DedupKey ?? DBNull.Value);

            var id = Convert.ToInt64(cmd.ExecuteScalar());
            m.Id = id;
            return id;
        }
    }

    private long FindByDedupKey(string key)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM messages WHERE dedup_key = $k LIMIT 1;";
        cmd.Parameters.AddWithValue("$k", key);
        var r = cmd.ExecuteScalar();
        return r is null ? 0 : Convert.ToInt64(r);
    }

    // ------------------------------------------------------------------ 查询

    /// <summary>分页查询消息。</summary>
    public List<MessageRecord> Query(
        int limit = 100,
        int offset = 0,
        MessageKind? kind = null,
        bool unreadOnly = false)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();

            var where = new List<string>();
            if (kind is not null) { where.Add("kind = $kind"); cmd.Parameters.AddWithValue("$kind", (int)kind.Value); }
            if (unreadOnly) where.Add("is_read = 0");

            var clause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

            cmd.CommandText = $"""
                SELECT id, kind, number, contact_name, carrier, content, code,
                       occurred_at, is_read, concat_ref, raw, call_outcome,
                       ring_seconds, dedup_key
                FROM messages
                {clause}
                ORDER BY occurred_at DESC, id DESC
                LIMIT $limit OFFSET $offset;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.Parameters.AddWithValue("$offset", offset);

            return ReadAll(cmd);
        }
    }

    public MessageRecord? GetById(long id)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, kind, number, contact_name, carrier, content, code,
                       occurred_at, is_read, concat_ref, raw, call_outcome,
                       ring_seconds, dedup_key
                FROM messages WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            return ReadAll(cmd).FirstOrDefault();
        }
    }

    public void MarkRead(long id, bool read = true)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET is_read = $r WHERE id = $id;";
            cmd.Parameters.AddWithValue("$r", read ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void MarkAllRead()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET is_read = 1 WHERE is_read = 0;";
            cmd.ExecuteNonQuery();
        }
    }

    public int Delete(long id)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM messages WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>统计信息。</summary>
    public MessageStats Stats()
    {
        lock (_gate)
        {
            var today = DateTimeOffset.Now.Date;

            var total = Scalar("SELECT COUNT(*) FROM messages;");
            var unread = Scalar("SELECT COUNT(*) FROM messages WHERE is_read = 0;");
            var todaySms = Scalar(
                "SELECT COUNT(*) FROM messages WHERE kind = 0 AND occurred_at >= $t;",
                ("$t", today.ToString("O")));
            var todayCall = Scalar(
                "SELECT COUNT(*) FROM messages WHERE kind = 1 AND occurred_at >= $t;",
                ("$t", today.ToString("O")));
            var missed = Scalar(
                "SELECT COUNT(*) FROM messages WHERE kind = 1 AND call_outcome = 'Missed';");

            return new MessageStats(
                (int)total, (int)unread, (int)todaySms, (int)todayCall, (int)missed);
        }
    }

    // ------------------------------------------------------------------ 通话记录

    /// <summary>
    /// 查询通话记录。
    /// </summary>
    /// <param name="missedOnly">只看未接。</param>
    /// <param name="unreadOnly">只看未读。</param>
    /// <param name="since">起始时间（可空）。</param>
    public List<MessageRecord> QueryCalls(
        int limit = 200,
        bool missedOnly = false,
        bool unreadOnly = false,
        DateTimeOffset? since = null)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();

            var where = new List<string> { "kind = 1" };

            if (missedOnly) where.Add("call_outcome = 'Missed'");
            if (unreadOnly) where.Add("is_read = 0");
            if (since is not null)
            {
                where.Add("occurred_at >= $since");
                cmd.Parameters.AddWithValue("$since", since.Value.ToString("O"));
            }

            cmd.CommandText = $"""
                SELECT id, kind, number, contact_name, carrier, content, code,
                       occurred_at, is_read, concat_ref, raw, call_outcome,
                       ring_seconds, dedup_key
                FROM messages
                WHERE {string.Join(" AND ", where)}
                ORDER BY occurred_at DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);

            return ReadAll(cmd);
        }
    }

    /// <summary>未接来电计数。</summary>
    public int MissedCallCount(bool unreadOnly = false)
    {
        lock (_gate)
        {
            var sql = unreadOnly
                ? "SELECT COUNT(*) FROM messages WHERE kind = 1 AND call_outcome = 'Missed' AND is_read = 0;"
                : "SELECT COUNT(*) FROM messages WHERE kind = 1 AND call_outcome = 'Missed';";
            return (int)Scalar(sql);
        }
    }

    /// <summary>清空所有通话记录。</summary>
    public int ClearCalls()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM messages WHERE kind = 1;";
            return cmd.ExecuteNonQuery();
        }
    }

    private long Scalar(string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var r = cmd.ExecuteScalar();
        return r is null or DBNull ? 0 : Convert.ToInt64(r);
    }

    // ------------------------------------------------------------------ 通讯录

    public List<Contacts.Contact> LoadContacts()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, number, grp, created_at, updated_at FROM contacts ORDER BY name;";

            var list = new List<Contacts.Contact>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Contacts.Contact
                {
                    Id = r.GetInt32(0),
                    Name = r.GetString(1),
                    Number = r.GetString(2),
                    Group = r.IsDBNull(3) ? null : r.GetString(3),
                    CreatedAt = ParseTime(r.GetString(4)),
                    UpdatedAt = ParseTime(r.GetString(5))
                });
            }
            return list;
        }
    }

    public void SaveContact(Contacts.Contact c)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO contacts (name, number, grp, created_at, updated_at)
                VALUES ($n, $num, $g, $c, $u)
                ON CONFLICT(number) DO UPDATE SET
                    name = excluded.name,
                    grp  = excluded.grp,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$n", c.Name);
            cmd.Parameters.AddWithValue("$num", c.Number);
            cmd.Parameters.AddWithValue("$g", (object?)c.Group ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$c", c.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$u", DateTimeOffset.Now.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteContact(long id)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM contacts WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------ AT 日志

    /// <summary>记录一行 AT 交互（默认只保留最近 5000 行）。</summary>
    public void LogAt(string direction, string text)
    {
        try
        {
            lock (_gate)
            {
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = "INSERT INTO at_log (at, direction, ts) VALUES ($a, $d, $t);";
                cmd.Parameters.AddWithValue("$a", text);
                cmd.Parameters.AddWithValue("$d", direction);
                cmd.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O"));
                cmd.ExecuteNonQuery();
            }
        }
        catch
        {
            // 日志失败不能影响主流程
        }
    }

    public List<(string Dir, string Text, DateTimeOffset At)> RecentAtLog(int limit = 200)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT direction, at, ts FROM at_log ORDER BY id DESC LIMIT $l;";
            cmd.Parameters.AddWithValue("$l", limit);

            var list = new List<(string, string, DateTimeOffset)>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add((r.GetString(0), r.GetString(1), ParseTime(r.GetString(2))));
            return list;
        }
    }

    /// <summary>清理旧的 AT 日志。</summary>
    public int TrimAtLog(int keep = 5000)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM at_log WHERE id NOT IN (
                    SELECT id FROM at_log ORDER BY id DESC LIMIT $k
                );
                """;
            cmd.Parameters.AddWithValue("$k", keep);
            return cmd.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------ 辅助

    private static List<MessageRecord> ReadAll(SqliteCommand cmd)
    {
        var list = new List<MessageRecord>();
        using var r = cmd.ExecuteReader();

        while (r.Read())
        {
            list.Add(new MessageRecord
            {
                Id = r.GetInt64(0),
                Kind = (MessageKind)r.GetInt32(1),
                Number = r.GetString(2),
                ContactName = r.IsDBNull(3) ? null : r.GetString(3),
                CarrierBrand = r.IsDBNull(4) ? null : r.GetString(4),
                Content = r.GetString(5),
                Code = r.IsDBNull(6) ? null : r.GetString(6),
                OccurredAt = ParseTime(r.GetString(7)),
                IsRead = r.GetInt32(8) != 0,
                ConcatRef = r.IsDBNull(9) ? null : r.GetInt32(9),
                Raw = r.IsDBNull(10) ? null : r.GetString(10),
                CallOutcome = r.IsDBNull(11) ? null : r.GetString(11),
                RingSeconds = r.IsDBNull(12) ? null : r.GetDouble(12),
                DedupKey = r.IsDBNull(13) ? null : r.GetString(13)
            });
        }

        return list;
    }

    private static DateTimeOffset ParseTime(string s)
        => DateTimeOffset.TryParse(s, out var t) ? t : DateTimeOffset.Now;

    public void Dispose()
    {
        lock (_gate)
        {
            try { _conn.Close(); } catch { /* 已关闭 */ }
            _conn.Dispose();
        }
    }
}
