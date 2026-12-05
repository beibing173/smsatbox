using SmsatBox.Core.App;
using SmsatBox.Core.Storage;

namespace SmsatBox.Core.Backup;

/// <summary>
/// 恢复服务：把 .smsatbox 备份还原到当前数据库位置。
///
/// ══════════════════════════════════════════════════════════════
///  恢复是这个功能里最危险的动作
/// ══════════════════════════════════════════════════════════════
///
/// 备份出错只是「这次没备成」，恢复出错是「用户的数据真的没了」。
/// 所以这里的每一步都按「假设下一步会失败」来设计：
///
///   1. 先体检备份（不完整体检，不碰任何现有文件）
///   2. 校验 schema 兼容性（比程序新的备份坚决拒绝）
///   3. **把当前数据库先备份一份**（哪怕用户没要求）
///   4. 解出来的库先放临时文件，做完整性与条数核对
///   5. 真正落盘前，把现库挪到 .pre-restore 而不是直接删除
///   6. 落盘后立刻打开跑迁移，确认能正常读
///   7. 任何一步失败都把原库还原回去
///
/// 第 5 步为什么用「挪走」而不是「删除」：
/// 删除是不可逆的；挪走之后哪怕第 7 步的还原逻辑本身有 bug，
/// 用户还能自己去数据目录把 .pre-restore 文件改回来手动救。
/// 这是最后一道人情味防线，成本几乎为零。
///
/// ══════════════════════════════════════════════════════════════
///  在运行中的程序里恢复，必须先释放文件句柄
/// ══════════════════════════════════════════════════════════════
///
/// 这一点是实测出来的坑，不是理论担忧：
///
/// Windows 上数据库文件被打开时，即使允许 FileShare.ReadWrite，
/// **也不能删除或改名**。而正常运行时 SmsatBoxService 里的
/// MessageStore 是长连接，文件一直开着 —— 于是「把旧库挪走」必然
/// 抛「另一个程序正在使用此文件」。
///
/// 更隐蔽的是：Microsoft.Data.Sqlite 默认开连接池，
/// MessageStore.Dispose() 只是把连接**还回池里**，文件句柄没关。
/// 所以光在 UI 里 Dispose 一下照样失败。
///
/// 因此恢复流程要求上层挂 <see cref="PrepareForReplace"/> 释放连接，
/// 并且自己调用 SqliteConnection.ClearAllPools() 真正关掉句柄 ——
/// 不能让上层去背这个知识，忘了就是「按钮永远失败」。
///
/// 最省事的用法：
///   var rs = RestoreService.ForService(service);   // 钩子已接好
///   var r = await rs.RestoreAsync(backupPath);     // 成功后重建 Service
///
///
/// ══════════════════════════════════════════════════════════════
///  关于自动迁移
/// ══════════════════════════════════════════════════════════════
///
/// 老备份（schema v1/v2）恢复到新程序（v3）时不需要特殊处理：
/// 只要用 MessageStore 打开它，构造函数就会跑 Migrations.Apply，
/// 自动把表结构补齐。所以这里不手工执行迁移，而是「打开一次」，
/// 让唯一的迁移入口（Migrations）去做它该做的事。
///
/// 反方向（备份比程序新）必须拒绝：
/// 老代码不认识新字段，硬恢进去轻则字段被丢弃，重则一查就崩，
/// 而且没有任何提示——这是最糟的结果，所以要用 manifest 里的
/// schemaVersion 提前挡住。
/// </summary>
public sealed class RestoreService
{
    private readonly AppSettings _settings;

    /// <summary>
    /// 构造恢复服务。
    /// </summary>
    /// <param name="settings">
    /// 当前配置。用于确定「恢复到哪里」的默认路径
    /// （<see cref="RestoreAsync"/> 没显式给 currentDbPath 时用）。
    /// </param>
    public RestoreService(AppSettings? settings = null)
    {
        _settings = settings ?? new AppSettings();
    }

    // ------------------------------------------------------------------ 换库钩子

    /// <summary>
    /// 换库前调用：让调用方先把数据库连接关掉。
    ///
    /// ══════════════════════════════════════════════════════════════
    ///  为什么必须有这个钩子
    /// ══════════════════════════════════════════════════════════════
    ///
    /// 正常运行时程序一直握着数据库连接（SmsatBoxService 里的
    /// MessageStore 是长连接）。Windows 上文件被打开时，即使允许
    /// 共享读写，也**不能删除或改名**，于是「把旧库挪走」这一步会
    /// 直接抛「另一个程序正在使用此文件」。
    ///
    /// 结果就是：功能写好了，但用户在程序里点「恢复」永远失败。
    /// 这不是能靠重试解决的问题，必须由上层配合：
    ///
    ///   var rs = RestoreService.ForService(service);
    ///   rs.PrepareForReplace = () =>
    ///   {
    ///       service.Store.Dispose();   // 释放文件句柄
    ///       return Task.CompletedTask;
    ///   };
    ///   rs.AfterRestore = () => { /* 重新 new MessageStore / 重启服务 */ };
    ///
    /// 钩子抛异常时恢复会中止，且**不会动任何现有文件**，
    /// 所以上层可以安全地「先关连接，失败了再打开」。
    /// </summary>
    public Func<CancellationToken, Task>? PrepareForReplace { get; set; }

    /// <summary>
    /// 恢复完成后调用，让调用方重新打开数据库 / 重启服务。
    ///
    /// 这个钩子的异常**不会**导致回滚（数据已经好了），
    /// 只会写进结果的 <see cref="RestoreResult.Error"/> 作为警告，
    /// 因为「重启服务失败」和「数据恢复失败」完全是两件事。
    /// </summary>
    public Func<CancellationToken, Task>? AfterRestore { get; set; }

    /// <summary>
    /// 从 <see cref="SmsatBoxService"/> 构造，自动接好换库钩子。
    ///
    /// 这里直接把 <see cref="PrepareForReplace"/> 和
    /// <see cref="AfterRestore"/> 挂上，是因为只有 Service 知道自己
    /// 握着数据库连接。让调用方每次手工接这两个钩子，
    /// 迟早有人在某个入口忘了，然后表现为「这个按钮报文件被占用」。
    ///
    /// Service 的数据库是**字段持有、无法重开**的（MessageStore 在构造函数里
    /// 创建），所以换库后真正的用法是：恢复完由上层重建 Service。
    /// <see cref="AfterRestore"/> 留空，把「要不要重启进程/重建 Service」
    /// 交给上层决定 —— 那是 UI 层的事，Core 不该替它做主。
    /// </summary>
    public static RestoreService ForService(SmsatBoxService service)
    {
        if (service is null) throw new ArgumentNullException(nameof(service));

        // 复制当前配置，但把数据库路径固定成实际在用的那个 ——
        // RestoreAsync 省略 currentDbPath 时要靠它定位
        var settings = service.Settings;
        var dbPath = service.Store.DatabasePath;

        var copy = new AppSettings
        {
            DeviceName = settings.DeviceName,
            DatabasePath = dbPath
        };

        var restore = new RestoreService(copy);

        // 换库前必须关掉长连接，否则文件被占用、改名失败
        restore.PrepareForReplace = _ =>
        {
            service.Store.Dispose();
            return Task.CompletedTask;
        };

        return restore;
    }

    // ------------------------------------------------------------------ 主流程

    /// <summary>
    /// 把备份恢复到指定数据库路径。
    ///
    /// **这个方法不会抛异常**：所有失败都以
    /// <see cref="RestoreResult.Error"/> 返回，且失败时保证原数据库完好。
    /// </summary>
    /// <param name="backupPath">备份文件路径。</param>
    /// <param name="password">口令（加密备份必填）。</param>
    /// <param name="currentDbPath">
    /// 要恢复到的数据库路径。为空则用配置里的 DatabasePath；
    /// 仍为空则用 <see cref="AppSettings.DefaultDatabasePath"/>。
    /// </param>
    /// <param name="ct">取消令牌。</param>
    public async Task<RestoreResult> RestoreAsync(
        string backupPath,
        string? password = null,
        string? currentDbPath = null,
        CancellationToken ct = default)
    {
        var targetDbPath = "";
        string? preBackupPath = null;
        string? restoredSettings = null;

        // 这些状态用于「失败时回滚」
        var dbReplaced = false;
        var parkedPath = "";

        try
        {
            // ---- 参数校验

            if (string.IsNullOrWhiteSpace(backupPath))
                return RestoreResult.Fail("请指定要恢复的备份文件");

            var resolvedBackup = Path.GetFullPath(backupPath.Trim());

            if (!File.Exists(resolvedBackup))
                return RestoreResult.Fail($"备份文件不存在：{resolvedBackup}");

            targetDbPath = ResolveTargetDbPath(currentDbPath);

            if (string.IsNullOrWhiteSpace(targetDbPath))
                return RestoreResult.Fail("无法确定要恢复到哪个数据库位置");

            // 内存库没有文件可写，直接说清楚
            if (targetDbPath.Contains(":memory:", StringComparison.OrdinalIgnoreCase))
                return RestoreResult.Fail("当前使用的是内存数据库，无法恢复（没有可写入的文件）");

            ct.ThrowIfCancellationRequested();

            // ---- 1. 体检 + 拆包（不碰任何现有文件）

            BackupPayload.Extracted extracted;

            try
            {
                extracted = await BackupPayload.ExtractAsync(
                    resolvedBackup, password, verifyChecksum: true, ct);
            }
            catch (BackupFormatException ex)
            {
                return RestoreResult.Fail($"备份文件不可用：{ex.Message}");
            }

            using var _ = extracted;

            var manifest = extracted.Manifest;
            var sourceDb = extracted.DatabasePath;

            // ---- 2. 版本兼容性

            var backupSchema = BackupSqlite.ReadSchemaVersion(sourceDb);
            var codeSchema = Migrations.CurrentVersion;

            if (manifest.SchemaVersion > 0 && backupSchema != manifest.SchemaVersion)
            {
                return RestoreResult.Fail(
                    $"备份内部信息不一致：清单记录 schema v{manifest.SchemaVersion}，" +
                    $"数据库实际 v{backupSchema}，无法确认这是同一份备份",
                    backupSchema, codeSchema);
            }

            if (backupSchema > codeSchema)
            {
                return RestoreResult.Fail(
                    $"备份来自更新版本的程序（数据库 v{backupSchema}，" +
                    $"当前程序最高支持 v{codeSchema}）。降级恢复会导致新字段丢失，" +
                    "请先升级程序再恢复。",
                    backupSchema, codeSchema);
            }

            // ---- 3. 校验备份里的库本身是好的
            //
            // 顺序很重要：先确认「备进来的东西是好的」，再去动现库。
            // 反过来就会出现「原库已挪走、新库是坏的」这种最坏局面。

            var integrity = BackupSqlite.CheckIntegrity(sourceDb);
            if (integrity is not null)
            {
                return RestoreResult.Fail(
                    $"备份里的数据库已损坏，拒绝恢复：{integrity}",
                    backupSchema, codeSchema);
            }

            var expectedCount = BackupSqlite.CountMessages(sourceDb);

            if (manifest.MessageCount > 0 && expectedCount != manifest.MessageCount)
            {
                return RestoreResult.Fail(
                    $"备份里的消息条数与清单不符（清单 {manifest.MessageCount}，" +
                    $"实际 {expectedCount}），备份文件可能已损坏",
                    backupSchema, codeSchema);
            }

            ct.ThrowIfCancellationRequested();

            // ---- 4. 先备份当前数据库（后悔药）

            var targetDir = Path.GetDirectoryName(targetDbPath);
            if (!string.IsNullOrEmpty(targetDir))
            {
                try
                {
                    Directory.CreateDirectory(targetDir);
                }
                catch (Exception ex)
                {
                    return RestoreResult.Fail($"无法创建目标目录（{targetDir}）：{ex.Message}");
                }
            }

            if (File.Exists(targetDbPath))
            {
                var preResult = await BackupCurrentAsync(targetDbPath, targetDir, password, ct);

                if (!preResult.Ok)
                {
                    // 这一步失败必须中止。
                    //
                    // 「先备份当前库」是恢复流程的安全基石；
                    // 如果连它都做不成（磁盘满 / 目录不可写），
                    // 那接下来的写入同样可能失败在更糟的时刻。
                    return RestoreResult.Fail(
                        $"恢复前无法备份当前数据库，已中止（原数据未改动）：{preResult.Error}",
                        backupSchema, codeSchema);
                }

                preBackupPath = preResult.Path;
            }

            ct.ThrowIfCancellationRequested();

            // ---- 5. 把新库放到位

            // 关键：SQLite 的 -wal / -shm 旁路文件属于旧库。
            // 换库时如果留着它们，SQLite 会认为 WAL 里的页属于新文件，
            // 结果是把旧数据「重放」进新库，直接损坏。
            // 所以替换前必须把三个文件当一组处理。

            var stagedPath = targetDbPath + ".restoring";

            try
            {
                BackupFormat.TryDelete(stagedPath);

                File.Copy(sourceDb, stagedPath, overwrite: true);
            }
            catch (Exception ex)
            {
                BackupFormat.TryDelete(stagedPath);
                return RestoreResult.Fail(
                    $"无法把备份写入目标位置（{targetDbPath}）：{ex.Message}",
                    backupSchema, codeSchema);
            }

            // 先给现库挪个位置（不删！），失败了还能拿回来
            if (File.Exists(targetDbPath))
            {
                // 换库前必须先让上层释放文件句柄，
                // 否则 Windows 上 File.Move 会因「文件正被使用」失败。
                //
                // 钩子失败要中止，但此时**还没有动过任何现有文件**，
                // 所以原数据 100% 完好 —— 上层可以放心地「先关连接，
                // 发现失败再打开」。
                if (PrepareForReplace is not null)
                {
                    try
                    {
                        await PrepareForReplace(ct);
                    }
                    catch (Exception ex)
                    {
                        BackupFormat.TryDelete(stagedPath);

                        return RestoreResult.Fail(
                            $"无法准备替换数据库（原数据未改动）：{ex.Message}",
                            backupSchema, codeSchema);
                    }
                }

                // 清 SQLite 连接池 —— 这一步不能省，也不能指望上层做。
                //
                // Microsoft.Data.Sqlite 默认开启连接池：上层调用
                // MessageStore.Dispose() 时，Close() 只是把连接**放回池里**，
                // 底层文件句柄并没有真正关闭。于是文件依然被锁，
                // File.Move 照样抛「另一个程序正在使用此文件」。
                //
                // 换句话说：只挂 PrepareForReplace 而不清池，钩子等于白挂。
                // 这里由恢复流程自己负责清理，上层只要「别再用那个连接」就行，
                // 不必知道连接池的存在。
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

                parkedPath = targetDbPath + ".pre-restore-" + DateTime.Now.ToString("yyyyMMddHHmmss");

                try
                {
                    ParkExisting(targetDbPath, parkedPath);
                }
                catch (Exception ex)
                {
                    BackupFormat.TryDelete(stagedPath);
                    return RestoreResult.Fail(
                        $"当前数据库正被占用，无法替换（请先关闭正在使用它的程序）：{ex.Message}",
                        backupSchema, codeSchema);
                }
            }
            else if (PrepareForReplace is not null)
            {
                // 目标位置还没有库，文件层面不需要释放什么，
                // 但上层手里可能握着一个指向「空库」的连接，还是通知一声
                try
                {
                    await PrepareForReplace(ct);
                }
                catch
                {
                    // 没有旧文件要保护，失败也无所谓，继续
                }
            }

            // 挪走旧库之后、新库就位之前如果崩溃，用户手里只剩 .pre-restore。
            // 这是可恢复的状态（文件还在），可以接受。

            try
            {
                File.Move(stagedPath, targetDbPath, overwrite: true);
                dbReplaced = true;
            }
            catch (Exception ex)
            {
                // 立刻把旧库放回去
                var rollbackError = TryRestoreParked(parkedPath, targetDbPath);
                BackupFormat.TryDelete(stagedPath);

                return RestoreResult.Fail(
                    $"写入数据库失败：{ex.Message}" + (rollbackError is null ? "，原数据已还原" : $"，且还原失败：{rollbackError}"),
                    backupSchema, codeSchema);
            }

            // 旁路文件是旧库的，必须清掉
            CleanupSidecars(targetDbPath);

            ct.ThrowIfCancellationRequested();

            // ---- 6. 打开一次，让 Migrations 自动升级
            //
            // 为什么要在这里做而不是留给下次启动：
            // 恢复后如果程序直接崩了，用户看到的是「恢复失败」；
            // 但真实情况可能是「库已经换好了，只是迁移没跑」。
            // 现在做，能在返回结果里给出准确的最终 schema 版本。

            int finalSchema;

            try
            {
                finalSchema = MigrateRestored(targetDbPath);
            }
            catch (Exception ex)
            {
                // 迁移失败 → 回滚到原库。
                //
                // 这里绝不留下「半迁移」的库：Migrations 每个版本都在
                // 事务里执行，但整个迁移链路不是原子的，
                // 所以整体退回原库更干净。
                var rollbackError = RollbackToParked(parkedPath, targetDbPath);

                return RestoreResult.Fail(
                    $"恢复后初始化数据库失败（原数据已还原）：{ex.Message}" +
                    (rollbackError is null ? "" : $"；还原也失败了：{rollbackError}"),
                    backupSchema, codeSchema);
            }

            // 把迁移结果合并回主文件，顺手去掉 -wal / -shm。
            //
            // 这一步必须在 MigrateRestored 之后：迁移的数据此刻还躺在 WAL 里，
            // 先 checkpoint 再删文件，顺序错了就等于回滚掉迁移。
            FinalizeDatabaseFile(targetDbPath);

            // ---- 7. 还原配置（不覆盖当前配置）

            if (extracted.SettingsPath is not null)
            {
                restoredSettings = TryRestoreSettings(extracted.SettingsPath, targetDbPath);
            }

            // ---- 8. 成功

            var finalCount = BackupSqlite.CountMessages(targetDbPath);

            // 旧库的备份文件保留 —— 它是这次恢复的后悔药，成功也留着，
            // 让用户自己决定什么时候删。放在返回值里告诉他路径。
            CleanupParked(parkedPath, preBackupPath);

            // 通知上层重新打开数据库 / 重启服务。
            //
            // 这一步的失败不算恢复失败：数据已经完好落盘了。
            // 但也不能默默吞掉 —— 上层如果没能重建连接，
            // 用户看到的是「恢复成功了却查不到数据」，需要一个解释。
            string? afterWarning = null;

            if (AfterRestore is not null)
            {
                try
                {
                    await AfterRestore(ct);
                }
                catch (Exception ex)
                {
                    afterWarning = $"数据已恢复，但重新初始化失败，请重启程序：{ex.Message}";
                }
            }

            return new RestoreResult(afterWarning is null, afterWarning, finalCount, backupSchema, finalSchema)
            {
                PreRestoreBackupPath = preBackupPath,
                RestoredSettingsPath = restoredSettings
            };
        }
        catch (OperationCanceledException)
        {
            // 取消发生在哪一步，决定了要不要回滚
            if (dbReplaced)
            {
                var rollbackError = RollbackToParked(parkedPath, targetDbPath);
                return RestoreResult.Fail(
                    "恢复已取消，已还原原数据库" +
                    (rollbackError is null ? "" : $"（还原失败：{rollbackError}，请检查 {parkedPath}）"));
            }

            return RestoreResult.Fail("恢复已取消，原数据未改动");
        }
        catch (BackupFormatException ex)
        {
            return RestoreResult.Fail($"备份文件不可用：{ex.Message}");
        }
        catch (Exception ex)
        {
            // 兜底：如果已经换库了，尽力回滚
            if (dbReplaced)
            {
                var rollbackError = RollbackToParked(parkedPath, targetDbPath);
                return RestoreResult.Fail(
                    $"恢复失败：{ex.Message}" +
                    (rollbackError is null ? "，原数据已还原" : $"，且还原失败：{rollbackError}"));
            }

            return RestoreResult.Fail($"恢复失败（原数据未改动）：{ex.Message}");
        }
    }

    // ------------------------------------------------------------------ 辅助

    /// <summary>
    /// 决定恢复到哪个数据库文件。
    ///
    /// 优先级：显式参数 → 配置里的 DatabasePath → 默认路径。
    /// </summary>
    private string ResolveTargetDbPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath.Trim());

        if (!string.IsNullOrWhiteSpace(_settings.DatabasePath))
            return Path.GetFullPath(_settings.DatabasePath.Trim());

        return AppSettings.DefaultDatabasePath;
    }

    /// <summary>
    /// 恢复前备份当前数据库。
    ///
    /// 刻意**沿用用户的口令**：
    /// 如果用户在用加密备份，说明他介意数据被别人看到；
    /// 这时给当前库留一份明文备份，等于绕过他自己的安全策略。
    /// 反之用户没设口令，留一份明文也符合预期。
    /// </summary>
    private async Task<BackupResult> BackupCurrentAsync(
        string currentDbPath, string? targetDir, string? password, CancellationToken ct)
    {
        var dir = string.IsNullOrEmpty(targetDir)
            ? Path.GetDirectoryName(currentDbPath) ?? Environment.CurrentDirectory
            : targetDir;

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(dir, $"pre-restore-{stamp}{BackupFormat.FileExtension}");

        try
        {
            var service = new BackupService(currentDbPath, _settings);

            // 用同一个口令（没有就不加密）
            return await service.CreateAsync(path, password, includeLogs: false, ct);
        }
        catch (Exception ex)
        {
            return BackupResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 把现有数据库（连同 -wal / -shm）挪到旁边。
    ///
    /// 三个文件必须**一起**挪：只挪 .db 而把 -wal 留在原地，
    /// 下次任何程序打开都会尝试把 WAL 重放进新库，造成损坏。
    /// </summary>
    private static void ParkExisting(string dbPath, string parkedPath)
    {
        // 主文件先挪 —— 它是判断「恢复有没有改成」的关键
        File.Move(dbPath, parkedPath, overwrite: true);

        // 旁路文件能挪就挪，挪不动就删（它们对新库毫无价值）
        MoveOrDelete(dbPath + "-wal", parkedPath + "-wal");
        MoveOrDelete(dbPath + "-shm", parkedPath + "-shm");
        MoveOrDelete(dbPath + "-journal", parkedPath + "-journal");
    }

    private static void MoveOrDelete(string from, string to)
    {
        try
        {
            if (File.Exists(from)) File.Move(from, to, overwrite: true);
        }
        catch
        {
            // 挪不动就删掉：WAL 属于旧库，留着反而会污染新库
            BackupFormat.TryDelete(from);
        }
    }

    /// <summary>清掉目标位置的旁路文件（换库之后它们属于旧库）。</summary>
    private static void CleanupSidecars(string dbPath)
    {
        BackupFormat.TryDelete(dbPath + "-wal");
        BackupFormat.TryDelete(dbPath + "-shm");
        BackupFormat.TryDelete(dbPath + "-journal");
    }

    /// <summary>
    /// 用 MessageStore 打开恢复后的库，触发 Migrations 自动升级。
    /// </summary>
    /// <returns>迁移后最终的 schema 版本。</returns>
    private static int MigrateRestored(string dbPath)
    {
        int version;

        // 用块作用域确保连接在统计版本前就已经释放 ——
        // 马上要把这个文件交还给正常业务流程，
        // 连接池里的残留句柄会导致后面打开失败或文件被占用。
        using (var store = new MessageStore(dbPath))
        {
            version = store.SchemaVersion;
        }

        // MessageStore.Dispose 只关连接，池里可能还有句柄
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        return version;
    }

    /// <summary>
    /// 恢复收尾：把 WAL 合并回主文件，让结果只剩一个 .db 文件。
    ///
    /// ══════════════════════════════════════════════════════════════
    ///  为什么必须 checkpoint 而不能直接删 -wal
    /// ══════════════════════════════════════════════════════════════
    ///
    /// Migrations 的每个版本都在事务里提交，而 WAL 模式下「提交」意味着
    /// 数据先落在 -wal 里，主库文件可能还没更新。
    /// 这时候如果直接把 -wal 删掉 —— **迁移的结果就没了**，
    /// 库退回旧版本结构，用户看到的是「恢复成功但程序报 no such column」。
    ///
    /// 所以顺序必须是：
    ///   1. wal_checkpoint(TRUNCATE) 把 WAL 内容写回主库并清空
    ///   2. journal_mode=DELETE 正规地摘掉 WAL 机制
    ///   3. 此时 -wal / -shm 已无数据，删掉是安全的
    ///
    /// 这么做还有一个好处：恢复完用户手里是一个「干净的单文件」，
    /// 以后要拷走、要再备份都很直观，不会出现「拷了 .db 却丢了最新数据」
    /// 这个 SQLite 用户最常踩的坑。
    /// </summary>
    private static void FinalizeDatabaseFile(string dbPath)
    {
        try
        {
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
                    Pooling = false
                }.ToString()))
            {
                conn.Open();

                using (var cmd = conn.CreateCommand())
                {
                    // TRUNCATE：合并全部 WAL 帧并把 -wal 截断为 0
                    cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = conn.CreateCommand())
                {
                    // 摘掉 WAL：SQLite 会删掉 -wal / -shm。
                    // 值本身不重要，下次 MessageStore 打开会重新设成 WAL。
                    cmd.CommandText = "PRAGMA journal_mode=DELETE;";
                    cmd.ExecuteScalar();
                }
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        catch
        {
            // 收尾是「锦上添花」，失败不能影响恢复本身的结果。
            // 最坏情况：留着 -wal / -shm，功能完全正常，只是文件多了两个。
        }

        // 兜底：正常情况下上一步已经删掉了，这里再确认一次
        BackupFormat.TryDelete(dbPath + "-wal");
        BackupFormat.TryDelete(dbPath + "-shm");
    }

    /// <summary>把挪走的旧库放回原位。</summary>
    private static string? TryRestoreParked(string parkedPath, string dbPath)
    {
        if (string.IsNullOrEmpty(parkedPath) || !File.Exists(parkedPath)) return null;

        try
        {
            // 先清掉可能已经写进去的新文件
            BackupFormat.TryDelete(dbPath);
            CleanupSidecars(dbPath);

            File.Move(parkedPath, dbPath, overwrite: true);

            // 旁路文件也还回去
            if (File.Exists(parkedPath + "-wal"))
                File.Move(parkedPath + "-wal", dbPath + "-wal", overwrite: true);
            if (File.Exists(parkedPath + "-shm"))
                File.Move(parkedPath + "-shm", dbPath + "-shm", overwrite: true);

            return null;
        }
        catch (Exception ex)
        {
            // 还原失败必须把 .pre-restore 的路径告诉调用方 ——
            // 那是用户唯一能自己救回来的东西
            return $"{ex.Message}（原库仍在：{parkedPath}）";
        }
    }

    /// <summary>
    /// 回滚：把挪走的旧库换回来。
    ///
    /// 与 <see cref="TryRestoreParked"/> 分开是因为语义不同：
    /// 这个用于「已经换库了，要退回去」，需要先删掉新库，
    /// 并在失败时保留 .pre-restore 给用户手工救。
    /// </summary>
    private static string? RollbackToParked(string parkedPath, string dbPath)
    {
        if (string.IsNullOrEmpty(parkedPath) || !File.Exists(parkedPath))
        {
            // 没有旧库可回 —— 说明恢复前本来就没有数据库文件，
            // 这种情况下「回滚」等于把新库删掉，回到「没有数据」的原始状态
            BackupFormat.TryDelete(dbPath);
            CleanupSidecars(dbPath);
            return null;
        }

        return TryRestoreParked(parkedPath, dbPath);
    }

    /// <summary>
    /// 恢复成功后清理临时文件。
    ///
    /// 保留 <paramref name="preBackupPath"/>（那是给用户的后悔药），
    /// 删掉 <paramref name="parkedPath"/>（内容与它重复，且扩展名不友好）。
    /// </summary>
    private static void CleanupParked(string parkedPath, string? preBackupPath)
    {
        if (string.IsNullOrEmpty(parkedPath)) return;

        // 如果后悔药备份没成功生成，就**保留** .pre-restore，别把唯一副本删了
        if (string.IsNullOrWhiteSpace(preBackupPath))
        {
            try
            {
                // 至少把扩展名改得像个数据库，方便用户自己打开
                if (File.Exists(parkedPath) &&
                    Path.GetExtension(parkedPath).Contains("pre-restore"))
                {
                    // 保持原样，路径已在返回值里说明
                }
            }
            catch
            {
                // 忽略
            }

            return;
        }

        BackupFormat.TryDelete(parkedPath);
        BackupFormat.TryDelete(parkedPath + "-wal");
        BackupFormat.TryDelete(parkedPath + "-shm");
        BackupFormat.TryDelete(parkedPath + "-journal");
    }

    /// <summary>
    /// 把备份里的配置还原出来。
    ///
    /// 刻意**不覆盖**正在使用的 settings.json：
    /// 备份里的配置带着「那台机器」的数据库路径、Web 端口、串口名，
    /// 直接盖过来轻则端口冲突，重则数据库指向别的文件，程序看起来像丢了数据。
    ///
    /// 折中做法：存成 settings.restored.json，让用户自己对比着要哪几项。
    /// </summary>
    /// <returns>写出的文件路径；失败返回 null。</returns>
    private static string? TryRestoreSettings(string extractedSettingsPath, string targetDbPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(targetDbPath);
            if (string.IsNullOrEmpty(dir)) return null;

            // 加时间戳，连续恢复多次不会互相覆盖
            var dest = Path.Combine(
                dir, $"settings.restored-{DateTime.Now:yyyyMMdd-HHmmss}.json");

            File.Copy(extractedSettingsPath, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return null;
        }
    }
}
