using Microsoft.Data.Sqlite;

namespace SmsatBox.Core.Backup;

/// <summary>
/// 备份 / 恢复用到的 SQLite 底层操作。
///
/// ══════════════════════════════════════════════════════════════
///  为什么不能直接 File.Copy 数据库文件
/// ══════════════════════════════════════════════════════════════
///
/// MessageStore 开的是 WAL 模式，数据实际分散在三个文件里：
///   smsatbox.db      主库（可能落后于最新数据）
///   smsatbox.db-wal  预写日志（**最新的数据在这里**）
///   smsatbox.db-shm  共享内存索引
///
/// 直接复制 .db 会得到「几分钟前的旧数据」，甚至拿到写到一半的坏页。
/// 而且程序正在跑时文件被占用，Windows 上 Copy 会直接抛
/// 「另一个程序正在使用此文件」。
///
/// 正确做法是让 SQLite 自己导出一份一致快照：
///   VACUUM INTO 'xxx.db'
/// SQLite 内部会开一个读事务，保证看到的是某一时刻的完整状态，
/// 同时把结果写成一个**没有 WAL、已经整理过碎片**的普通库文件，
/// 拿到手就能直接用，不需要附带 -wal 文件。
///
/// 备选是 SQLite 的联机备份 API（SqliteConnection.BackupDatabase），
/// 效果等价但要自己管分页循环；如果 VACUUM INTO 因为某些构建选项不可用，
/// 就自动降级到它——两条路都保留，免得用户在该备份的时候备不出来。
/// </summary>
internal static class BackupSqlite
{
    /// <summary>
    /// 用 VACUUM INTO 生成一份一致性快照。
    /// </summary>
    /// <param name="sourceDbPath">源数据库路径。</param>
    /// <param name="destinationPath">快照输出路径（必须不存在）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="BackupFormatException">源库不可用或导出失败。</exception>
    public static async Task<string> SnapshotAsync(
        string sourceDbPath, string destinationPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceDbPath))
            throw new BackupFormatException("数据库路径为空，无法备份");

        // 内存库没有文件可备份。与其生成一个空备份让用户以为备份成功，
        // 不如当场说清楚。
        if (sourceDbPath.Contains(":memory:", StringComparison.OrdinalIgnoreCase))
            throw new BackupFormatException("当前使用的是内存数据库，没有可备份的文件");

        if (!File.Exists(sourceDbPath))
            throw new BackupFormatException($"数据库文件不存在：{sourceDbPath}");

        var dir = Path.GetDirectoryName(destinationPath);

        try
        {
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            throw new BackupFormatException($"无法创建临时目录（{dir}）：{ex.Message}", ex);
        }

        // VACUUM INTO 要求目标文件不存在，先确保干净
        BackupFormat.TryDelete(destinationPath);

        var errors = new List<string>();

        // 第一轮：只读打开。
        //
        // 备份绝不该改动源库，所以优先用只读连接。
        // 但 WAL 库在「程序没在跑、却有未合并的 -wal」时需要做恢复，
        // 只读连接做不了恢复会直接失败——那种情况交给第二轮。
        if (!await TryVacuumAsync(sourceDbPath, destinationPath, SqliteOpenMode.ReadOnly, errors, ct))
        {
            // 第二轮：可读写打开。允许 SQLite 完成 WAL 恢复 / 检查点。
            //
            // 注意这只影响「恢复日志」这一步，VACUUM INTO 本身仍然
            // 只是读源库、写新文件，不会改任何业务数据。
            await TryVacuumAsync(sourceDbPath, destinationPath, SqliteOpenMode.ReadWrite, errors, ct);
        }

        if (!IsUsableFile(destinationPath))
        {
            // 降级路径：SQLite 联机备份 API。
            //
            // 什么时候会走到这儿：VACUUM 被编译选项裁掉、
            // 或源库 file_format 太老。这条路按页复制，
            // 比 VACUUM INTO 更宽容（代价是产物可能含空闲页、文件略大）。
            BackupFormat.TryDelete(destinationPath);

            try
            {
                await BackupApiAsync(sourceDbPath, destinationPath, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                BackupFormat.TryDelete(destinationPath);

                var hint = errors.Count > 0 ? $"（{string.Join("；", errors)}）" : "";
                throw new BackupFormatException($"导出数据库快照失败：{ex.Message}{hint}", ex);
            }
        }

        if (!IsUsableFile(destinationPath))
        {
            BackupFormat.TryDelete(destinationPath);

            var hint = errors.Count > 0 ? $"：{string.Join("；", errors)}" : "";
            throw new BackupFormatException($"导出数据库快照失败，未生成有效文件{hint}");
        }

        return destinationPath;
    }

    /// <summary>目标文件存在且非空就算成功。</summary>
    private static bool IsUsableFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 尝试一次 VACUUM INTO。
    ///
    /// 失败不抛，只把原因记进 <paramref name="errors"/> 并返回 false，
    /// 由调用方决定下一步降级策略。这样最终报错能同时带上每轮的原因，
    /// 用户/维护者不用猜是哪种模式失败。
    /// </summary>
    private static async Task<bool> TryVacuumAsync(
        string sourceDbPath,
        string destinationPath,
        SqliteOpenMode mode,
        List<string> errors,
        CancellationToken ct)
    {
        BackupFormat.TryDelete(destinationPath);

        try
        {
            await VacuumIntoAsync(sourceDbPath, destinationPath, mode, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add($"{mode} 模式 VACUUM 失败：{ex.Message}");
            BackupFormat.TryDelete(destinationPath);
            return false;
        }

        return IsUsableFile(destinationPath);
    }

    /// <summary>
    /// VACUUM INTO 的正确姿势。
    ///
    /// 关键点：目标路径必须用参数绑定，不能字符串拼进 SQL。
    /// 这里虽然是我们自己生成的临时路径，但保持参数化能避免
    /// 路径里出现单引号（比如用户目录是 <c>C:\Users\O'Brien</c>）时语法错误。
    /// VACUUM INTO 支持绑定参数，这是它比老式 VACUUM 好用的地方之一。
    /// </summary>
    private static async Task VacuumIntoAsync(
        string sourceDbPath, string destinationPath, SqliteOpenMode mode, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourceDbPath,
            Mode = mode,
            // 不用连接池：备份是一次性的，池里残留的句柄会让
            // 「恢复时替换数据库文件」那一步被占用而失败。
            Pooling = false
        }.ToString());

        await conn.OpenAsync(ct);

        // 给繁忙的库一点耐心：正在写短信时读事务可能要等锁
        await ExecAsync(conn, "PRAGMA busy_timeout=5000;", ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "VACUUM INTO $target;";
        cmd.Parameters.AddWithValue("$target", destinationPath);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// 联机备份 API 版本。
    ///
    /// BackupDatabase 会自己处理一致性，语义上等价于 VACUUM INTO，
    /// 但产物保留源库的页布局（可能含空闲页，文件略大），
    /// 所以只在 VACUUM INTO 失败时兜底。
    /// </summary>
    private static async Task BackupApiAsync(
        string sourceDbPath, string destinationPath, CancellationToken ct)
    {
        await using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourceDbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());

        await source.OpenAsync(ct);
        await ExecAsync(source, "PRAGMA busy_timeout=5000;", ct);

        await using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());

        await dest.OpenAsync(ct);

        ct.ThrowIfCancellationRequested();

        // BackupDatabase 是同步的（底层是 sqlite3_backup_step 循环），没有异步重载
        source.BackupDatabase(dest);
    }

    // ------------------------------------------------------------------ 只读检查

    /// <summary>
    /// 读某个数据库文件的 schema 版本（SQLite 的 <c>user_version</c>）。
    ///
    /// 用 <see cref="Storage.Migrations.GetVersion"/> 而不是自己写 SQL，
    /// 保证「版本」这个概念全项目只有一个定义。
    /// </summary>
    /// <exception cref="BackupFormatException">文件不是可读的 SQLite 库。</exception>
    public static int ReadSchemaVersion(string dbPath)
    {
        using var conn = OpenReadOnly(dbPath);

        try
        {
            return Storage.Migrations.GetVersion(conn);
        }
        catch (SqliteException ex)
        {
            throw new BackupFormatException(
                $"无法读取数据库版本（文件可能不是 SQLite 数据库）：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// 数一个数据库文件里有多少条消息。
    ///
    /// 表不存在时返回 0 而不是抛异常：空的 / 刚建的库也可能被备份，
    /// 这种情况应该是「0 条消息」而不是「文件损坏」。
    /// </summary>
    public static int CountMessages(string dbPath)
    {
        try
        {
            using var conn = OpenReadOnly(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM messages;";

            var result = cmd.ExecuteScalar();
            return result is null or DBNull ? 0 : Convert.ToInt32(result);
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 完整性与外键检查。
    ///
    /// 恢复前必做：一个「能读出 user_version 但内部页损坏」的库，
    /// 直接覆盖上去等于把用户的数据换成垃圾。宁可拒绝恢复。
    /// </summary>
    /// <returns>null 表示通过，否则是损坏描述。</returns>
    public static string? CheckIntegrity(string dbPath)
    {
        try
        {
            using var conn = OpenReadOnly(dbPath);

            using (var cmd = conn.CreateCommand())
            {
                // quick_check 比 integrity_check 快得多（跳过索引逐行比对），
                // 对「能不能用」这个判断已经足够
                cmd.CommandText = "PRAGMA quick_check;";
                var result = cmd.ExecuteScalar()?.ToString();

                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrWhiteSpace(result) ? "完整性检查未返回结果" : result;
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA foreign_key_check;";
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                    return "存在外键约束冲突";
            }

            return null;
        }
        catch (SqliteException ex)
        {
            return $"无法打开数据库：{ex.Message}";
        }
    }

    private static SqliteConnection OpenReadOnly(string dbPath)
    {
        if (!File.Exists(dbPath))
            throw new BackupFormatException($"数据库文件不存在：{dbPath}");

        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());

        conn.Open();
        return conn;
    }

    private static async Task ExecAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// 把库里所有表的行数统计出来（用于备份后的日志 / 诊断）。
    ///
    /// 只用于展示，所以任何失败都吞掉——诊断信息不值得让备份失败。
    /// </summary>
    public static string Describe(string dbPath)
    {
        try
        {
            using var conn = OpenReadOnly(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT name FROM sqlite_master
                WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
                ORDER BY name;
                """;

            var tables = new List<string>();
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) tables.Add(r.GetString(0));
            }

            return tables.Count == 0 ? "空数据库" : string.Join(", ", tables);
        }
        catch
        {
            return "（无法读取表信息）";
        }
    }
}
