using Microsoft.Data.Sqlite;

namespace SmsatBox.Core.Storage;

/// <summary>
/// 数据库迁移框架。
///
/// ══════════════════════════════════════════════════════════════
///  为什么需要这个
/// ══════════════════════════════════════════════════════════════
///
/// 之前 MessageStore 只有 CREATE TABLE IF NOT EXISTS：
///   · 表不存在 → 建表
///   · 表已存在 → 什么也不做
///
/// 问题是：要加字段（比如多卡槽的 slot_id）时，
/// 老用户的表结构还是旧的，新代码一查就报 "no such column"。
///
/// 这个框架用 SQLite 内置的 user_version 记录 schema 版本，
/// 每次启动检查版本，自动按顺序执行缺失的迁移。
///
/// 设计要点：
///   · 迁移只增不减，每个版本一个方法
///   · 每个迁移在事务里执行，失败自动回滚
///   · 版本号只升不降
///   · 迁移必须幂等（重复执行不出错）
/// </summary>
public static class Migrations
{
    /// <summary>
    /// 当前代码期望的 schema 版本。
    /// 每次加迁移就 +1。
    /// </summary>
    public const int CurrentVersion = 3;

    /// <summary>
    /// 执行所有待应用的迁移。
    /// </summary>
    /// <returns>应用前版本 → 应用后版本</returns>
    public static (int From, int To) Apply(SqliteConnection conn)
    {
        var from = GetVersion(conn);

        if (from >= CurrentVersion)
            return (from, from);

        for (var v = from + 1; v <= CurrentVersion; v++)
        {
            using var tx = conn.BeginTransaction();

            try
            {
                ApplyOne(conn, tx, v);
                SetVersion(conn, tx, v);
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch { }
                throw;
            }
        }

        return (from, CurrentVersion);
    }

    /// <summary>读当前 schema 版本。</summary>
    public static int GetVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var result = cmd.ExecuteScalar();

        return result is null or DBNull ? 0 : Convert.ToInt32(result);
    }

    private static void SetVersion(SqliteConnection conn, SqliteTransaction tx, int version)
    {
        // PRAGMA 不支持参数化，但 version 是我们自己的常量，不存在注入
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA user_version = {version};";
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 按版本号执行对应的迁移。
    ///
    /// 每个迁移只做一件事，且必须能用 IF NOT EXISTS 之类的写法重复执行。
    /// </summary>
    private static void ApplyOne(SqliteConnection conn, SqliteTransaction tx, int version)
    {
        switch (version)
        {
            case 1:
                V1_Baseline(conn, tx);
                break;

            case 2:
                V2_AddSlotId(conn, tx);
                break;

            case 3:
                V3_AddMessageStatus(conn, tx);
                break;

            default:
                throw new InvalidOperationException($"未知的迁移版本 {version}");
        }
    }

    // ------------------------------------------------------------------ 各版本迁移

    /// <summary>
    /// v1：建立基线。
    ///
    /// 对全新数据库：创建所有初始表。
    /// 对已经很老的数据库（user_version=0 且表已存在）：
    /// 用 IF NOT EXISTS 不会有副作用。
    ///
    /// ⚠ 这里的列必须与 MessageStore.Insert 的 INSERT 语句完全对应。
    ///   之前漏了 concat_ref / raw，导致任何真实插入都报 no such column。
    /// </summary>
    private static void V1_Baseline(SqliteConnection conn, SqliteTransaction tx)
    {
        Exec(conn, tx, """
            CREATE TABLE IF NOT EXISTS messages (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                kind             INTEGER NOT NULL DEFAULT 0,
                number           TEXT    NOT NULL DEFAULT '',
                contact_name     TEXT    NULL,
                carrier          TEXT    NULL,
                content          TEXT    NOT NULL DEFAULT '',
                code             TEXT    NULL,
                call_outcome     TEXT    NULL,
                ring_seconds     REAL    NULL,
                occurred_at      TEXT    NOT NULL,
                is_read          INTEGER NOT NULL DEFAULT 0,
                dedup_key        TEXT    NULL,
                concat_ref       INTEGER NULL,
                raw              TEXT    NULL,
                slot_id          INTEGER NOT NULL DEFAULT 0,
                send_status      INTEGER NOT NULL DEFAULT 0,
                retry_count      INTEGER NOT NULL DEFAULT 0,
                last_error       TEXT    NULL,
                attachments_json TEXT    NULL,
                has_rich_media   INTEGER NOT NULL DEFAULT 0
            );
            """);

        Exec(conn, tx, """
            CREATE TABLE IF NOT EXISTS contacts (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                name       TEXT NOT NULL DEFAULT '',
                number     TEXT NOT NULL,
                grp        TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            """);

        Exec(conn, tx, """
            CREATE TABLE IF NOT EXISTS at_log (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                at        TEXT NOT NULL,
                direction TEXT NOT NULL,
                ts        TEXT NOT NULL
            );
            """);

        Exec(conn, tx, "CREATE UNIQUE INDEX IF NOT EXISTS idx_messages_dedup ON messages(dedup_key) WHERE dedup_key IS NOT NULL;");
        Exec(conn, tx, "CREATE INDEX IF NOT EXISTS idx_messages_time ON messages(occurred_at DESC);");
        Exec(conn, tx, "CREATE INDEX IF NOT EXISTS idx_messages_kind ON messages(kind, occurred_at DESC);");
        Exec(conn, tx, "CREATE UNIQUE INDEX IF NOT EXISTS idx_contacts_number ON contacts(number);");
    }

    /// <summary>
    /// v2：补上 v1 遗漏的列（对已经建过表的老库）。
    ///
    /// v1 初版漏了 concat_ref 和 raw，导致真实插入失败。
    /// 对全新库 v1 已经建全了，这里用 AddColumnIfMissing 幂等处理，
    /// 对已有库则是补列。
    /// </summary>
    private static void V2_AddSlotId(SqliteConnection conn, SqliteTransaction tx)
    {
        // 老库补列（新库已存在，AddColumnIfMissing 会跳过）
        AddColumnIfMissing(conn, tx, "messages", "concat_ref", "INTEGER NULL");
        AddColumnIfMissing(conn, tx, "messages", "raw", "TEXT NULL");

        // 多卡槽
        AddColumnIfMissing(conn, tx, "messages", "slot_id", "INTEGER NOT NULL DEFAULT 0");

        Exec(conn, tx, "CREATE INDEX IF NOT EXISTS idx_messages_slot ON messages(slot_id);");
    }

    /// <summary>
    /// v3：加消息发送状态机与 MMS 字段。
    ///
    /// send_status:  0=不是外发消息  1=排队  2=发送中  3=成功  4=失败  5=已送达
    /// retry_count:  重试次数，用于失败重试
    /// last_error:   最后一次错误信息，展示给用户
    /// </summary>
    private static void V3_AddMessageStatus(SqliteConnection conn, SqliteTransaction tx)
    {
        AddColumnIfMissing(conn, tx, "messages", "send_status", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(conn, tx, "messages", "retry_count", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(conn, tx, "messages", "last_error", "TEXT NULL");
        AddColumnIfMissing(conn, tx, "messages", "attachments_json", "TEXT NULL");
        AddColumnIfMissing(conn, tx, "messages", "has_rich_media", "INTEGER NOT NULL DEFAULT 0");
    }

    // ------------------------------------------------------------------ 工具

    private static void Exec(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 加字段，已存在则跳过。
    ///
    /// SQLite 不支持 ADD COLUMN IF NOT EXISTS，
    /// 所以先查 PRAGMA table_info 看列在不在。
    /// </summary>
    private static void AddColumnIfMissing(
        SqliteConnection conn, SqliteTransaction tx,
        string table, string column, string definition)
    {
        using var check = conn.CreateCommand();
        check.Transaction = tx;
        check.CommandText = $"PRAGMA table_info({table});";

        using var reader = check.ExecuteReader();

        while (reader.Read())
        {
            // table_info 的第 2 列是列名
            if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase))
                return;   // 已存在
        }

        reader.Close();

        Exec(conn, tx, $"ALTER TABLE {table} ADD COLUMN {column} {definition};");
    }
}
