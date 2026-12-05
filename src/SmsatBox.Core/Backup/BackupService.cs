using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using SmsatBox.Core.App;

namespace SmsatBox.Core.Backup;

/// <summary>
/// 备份服务：把数据库 + 配置（+ 可选日志）打包成一个 .smsatbox 文件。
///
/// ══════════════════════════════════════════════════════════════
///  备份流程
/// ══════════════════════════════════════════════════════════════
///
///   1. VACUUM INTO 出一个一致快照（程序正在写短信也没问题）
///   2. 体检快照：integrity_check + 读 schema 版本 + 数消息条数
///   3. 算 SHA-256 写进 manifest
///   4. 打包 zip：
///        不加密 → 直接 zip 进去
///        加密   → 先 zip 到内存/临时文件，再整体分段加密成 payload.enc
///   5. 写到临时文件，成功后再原子改名到目标路径
///
/// 第 5 步的临时文件 + 改名很重要：
/// 如果直接往 outputPath 写，写一半崩了（磁盘满、断电、用户拔 U 盘），
/// 用户手里会只剩一个**坏掉的备份**，而原本的旧备份已经被覆盖了——
/// 这时候用户既没有新备份也没有旧备份。先写 .tmp 再改名，
/// 保证「要么是完整的新备份，要么是完全没动过的旧文件」。
///
/// ══════════════════════════════════════════════════════════════
///  加密为什么不直接用 ZipArchive 的加密
/// ══════════════════════════════════════════════════════════════
///
/// System.IO.Compression 的 ZipArchive **根本不支持加密**（只能读
/// 传统的 ZipCrypto 加密包，不能写）。要加密就得自己实现一层。
/// 所以这里的方案是：内层普通 zip + 整体 AES-256-GCM。
/// 好处是密码学上干净（GCM 是 AEAD，自带完整性认证），
/// 代价是加密备份没法用 7-Zip 直接打开——这一点在给用户的提示里会说明。
/// </summary>
public sealed class BackupService
{
    private readonly string _dbPath;
    private readonly AppSettings _settings;
    private readonly string? _settingsPath;
    private readonly Func<IReadOnlyList<string>>? _logDirectoryProvider;

    /// <summary>
    /// 构造备份服务。
    /// </summary>
    /// <param name="dbPath">要备份的数据库路径。</param>
    /// <param name="settings">当前配置（会序列化进备份）。</param>
    /// <param name="settingsPath">
    /// 配置文件在磁盘上的真实路径。给了就读磁盘上的内容
    /// （磁盘版本可能比内存对象新，比如用户刚在设置页改完），
    /// 没给就序列化内存里的 <paramref name="settings"/>。
    /// </param>
    /// <param name="logDirectoryProvider">
    /// 可选：返回要打包的日志目录 / 文件。备份时逐个遍历，
    /// 目录递归、单文件直接收。返回 null 或空表示没有日志。
    /// </param>
    public BackupService(
        string dbPath,
        AppSettings settings,
        string? settingsPath = null,
        Func<IReadOnlyList<string>>? logDirectoryProvider = null)
    {
        _dbPath = dbPath ?? throw new ArgumentNullException(nameof(dbPath));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settingsPath = settingsPath;
        _logDirectoryProvider = logDirectoryProvider;
    }

    /// <summary>
    /// 从 <see cref="SmsatBoxService"/> 现成的实例构造。
    ///
    /// 上层（WPF / CLI / Web）通常手里只有 Service，不该再去拼各种路径。
    /// 这里一次性把数据库路径、配置路径、默认日志目录都取出来。
    /// </summary>
    public static BackupService ForService(SmsatBoxService service, bool includeLogs = false)
    {
        if (service is null) throw new ArgumentNullException(nameof(service));

        var dbPath = service.Store.DatabasePath;
        var settingsPath = service.SettingsPath;

        Func<IReadOnlyList<string>>? logs = null;

        if (includeLogs)
        {
            // 日志目录与数据库同级的 logs/（约定俗成的位置）。
            // 不存在就返回空列表，备份里就不会有 logs/ 条目。
            logs = () =>
            {
                try
                {
                    var dir = Path.GetDirectoryName(dbPath);
                    if (string.IsNullOrEmpty(dir)) return Array.Empty<string>();

                    var logDir = Path.Combine(dir, "logs");
                    return Directory.Exists(logDir)
                        ? new[] { logDir }
                        : Array.Empty<string>();
                }
                catch
                {
                    return Array.Empty<string>();
                }
            };
        }

        return new BackupService(dbPath, service.Settings, settingsPath, logs);
    }

    /// <summary>当前要备份的数据库路径。</summary>
    public string DatabasePath => _dbPath;

    // ------------------------------------------------------------------ 创建备份

    /// <summary>
    /// 创建备份。
    /// </summary>
    /// <param name="outputPath">
    /// 输出路径。没写扩展名会自动补 <c>.smsatbox</c>；
    /// 目录不存在会自动创建。
    /// </param>
    /// <param name="password">
    /// 口令。为空 = 不加密；非空 = AES-256-GCM 加密（PBKDF2 十万次派生密钥）。
    /// </param>
    /// <param name="includeLogs">是否把运行日志一起打包。</param>
    /// <param name="ct">取消令牌。备份中途取消会把临时文件清掉。</param>
    /// <returns>
    /// 成功 / 失败结果。**这个方法不会抛异常**：
    /// 备份是用户在正常操作里点的按钮，任何失败都以返回值的
    /// <see cref="BackupResult.Error"/> 呈现，上层直接弹提示即可。
    /// </returns>
    public async Task<BackupResult> CreateAsync(
        string outputPath,
        string? password = null,
        bool includeLogs = false,
        CancellationToken ct = default)
    {
        string? workDir = null;
        string? tempOutput = null;

        try
        {
            // ---- 参数校验（在碰磁盘之前做完，快速失败）

            if (string.IsNullOrWhiteSpace(outputPath))
                return BackupResult.Fail("请指定备份文件的保存位置");

            var passwordError = BackupFormat.ValidatePasswordForEncryption(password);
            if (passwordError is not null) return BackupResult.Fail(passwordError);

            var encrypted = !string.IsNullOrEmpty(password);

            var finalPath = Path.GetFullPath(BackupFormat.EnsureExtension(outputPath.Trim()));

            var targetDir = Path.GetDirectoryName(finalPath);
            if (string.IsNullOrEmpty(targetDir))
                return BackupResult.Fail($"无法解析备份路径：{outputPath}");

            try
            {
                Directory.CreateDirectory(targetDir);
            }
            catch (Exception ex)
            {
                return BackupResult.Fail($"无法创建目录（{targetDir}）：{ex.Message}");
            }

            // 目标已存在时先探一下能不能读：
            //
            // 覆盖同名备份是很常见的操作（「另存为」到上次的文件），
            // 本身没有错。但如果那个文件正被别的程序（比如解压工具、
            // 杀毒扫描）占着独占锁，打包到一半才报错就白忙一场，
            // 所以提前给出明确的「请关闭后重试」。
            if (File.Exists(finalPath))
            {
                try
                {
                    using var probe = new FileStream(
                        finalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                catch (Exception ex)
                {
                    return BackupResult.Fail($"目标文件正被占用，请关闭后重试：{ex.Message}");
                }
            }

            // ---- 临时工作目录

            workDir = Path.Combine(
                Path.GetTempPath(), "smsatbox-backup-" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(workDir);
            }
            catch (Exception ex)
            {
                return BackupResult.Fail($"无法创建临时目录：{ex.Message}");
            }

            ct.ThrowIfCancellationRequested();

            // ---- 1. 热备份数据库快照

            var snapshotPath = Path.Combine(workDir, BackupFormat.DatabaseEntry);

            await BackupSqlite.SnapshotAsync(_dbPath, snapshotPath, ct);

            // ---- 2. 体检快照
            //
            // 快照刚生成就体检，比「等用户恢复时才发现坏」好得多。
            // 一份坏的备份比没有备份更危险：用户以为有退路。

            var integrity = BackupSqlite.CheckIntegrity(snapshotPath);
            if (integrity is not null)
                return BackupResult.Fail($"数据库快照未通过完整性检查：{integrity}");

            var schemaVersion = BackupSqlite.ReadSchemaVersion(snapshotPath);
            var messageCount = BackupSqlite.CountMessages(snapshotPath);

            // ---- 3. 校验和

            var checksum = await BackupFormat.ComputeFileSha256Async(snapshotPath, ct);
            var dbBytes = new FileInfo(snapshotPath).Length;

            // ---- 4. 写配置（可选）

            var settingsWritten = await TryWriteSettingsAsync(workDir, ct);

            // ---- 5. 收集日志（可选）

            var logFiles = new List<(string Path, string EntryName)>();
            if (includeLogs) CollectLogs(logFiles);

            // ---- 6. 组装 manifest

            var manifest = new BackupManifest
            {
                FormatVersion = BackupFormat.CurrentFormatVersion,
                AppVersion = ResolveAppVersion(),
                SchemaVersion = schemaVersion,
                DeviceName = string.IsNullOrWhiteSpace(_settings.DeviceName)
                    ? "SMSATBOX"
                    : _settings.DeviceName,
                CreatedAt = DateTimeOffset.Now,
                MessageCount = messageCount,
                Checksum = checksum,
                DatabaseBytes = dbBytes,
                Encrypted = encrypted,
                SettingsIncluded = settingsWritten,
                LogsIncluded = logFiles.Count > 0
            };

            // ---- 7. 打包

            tempOutput = finalPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];

            if (encrypted)
            {
                // 先打成一个普通 zip，再整体加密
                var innerZip = Path.Combine(workDir, "payload.zip");

                WriteZip(innerZip, snapshotPath, settingsWritten ? workDir : null, logFiles, null);

                manifest.Encryption = BackupFormat.CreateEncryptionInfo(
                    password!, new FileInfo(innerZip).Length);

                await WriteEncryptedContainerAsync(tempOutput, manifest, innerZip, password!, ct);
            }
            else
            {
                WriteZip(tempOutput, snapshotPath, settingsWritten ? workDir : null, logFiles, manifest);
            }

            // ---- 8. 原子改名

            ct.ThrowIfCancellationRequested();

            try
            {
                MoveIntoPlace(tempOutput, finalPath);
            }
            catch (Exception ex)
            {
                return BackupResult.Fail($"写入备份文件失败（{finalPath}）：{ex.Message}");
            }

            tempOutput = null;   // 已经改名，不需要再删

            // ---- 9. 回读确认
            //
            // 只做到「写成功」还不够：某些网盘 / 网络盘的写入是延迟的，
            // 或者杀毒软件会在写完后拦截。所以打开一次确认 zip 能被解析。
            // 这一步失败也删掉坏文件，绝不给用户留一个「看起来成功」的空壳。

            var verifyError = VerifyWrittenFile(finalPath);
            if (verifyError is not null)
            {
                BackupFormat.TryDelete(finalPath);
                return BackupResult.Fail($"备份文件回读校验失败：{verifyError}");
            }

            var size = new FileInfo(finalPath).Length;

            return BackupResult.Success(finalPath, size);
        }
        catch (OperationCanceledException)
        {
            return BackupResult.Fail("备份已取消");
        }
        catch (BackupFormatException ex)
        {
            return BackupResult.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            // 最后一道兜底：不让任何未预料的异常穿透到 UI 线程
            return BackupResult.Fail($"备份失败：{ex.Message}");
        }
        finally
        {
            // 临时产物一律清理。tempOutput 为 null 说明它已被改名成正式备份。
            BackupFormat.TryDelete(tempOutput);
            BackupFormat.TryDeleteDirectory(workDir);
        }
    }

    // ------------------------------------------------------------------ 体检

    /// <summary>
    /// 检查备份文件是否可用于恢复（**不解压到正式位置**，也不改动任何现有数据）。
    ///
    /// 用途：
    ///   · 「恢复」对话框选中文件后立刻给出预览（谁的备份、几条消息、什么时候的）
    ///   · 加密备份可以先让用户确认口令对不对，再让他点恢复
    ///   · 备好一堆备份后批量体检，剔除坏的
    /// </summary>
    public Task<BackupInfo> InspectAsync(string backupPath, string? password = null)
        => InspectCoreAsync(backupPath, password, CancellationToken.None);

    /// <summary>带取消令牌的体检。</summary>
    public async Task<BackupInfo> InspectCoreAsync(
        string backupPath,
        string? password,
        CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(backupPath))
                return new BackupInfo(false, null, "请指定要检查的备份文件");

            using var extracted = await BackupPayload.ExtractAsync(
                backupPath, password, verifyChecksum: true, ct);

            var manifest = extracted.Manifest;

            // 期望 schema 与库里实际 user_version 必须一致。
            // 不一致说明这个备份被人手工拼过（比如拿两个库的 zip 拼起来），
            // 可以恢复但结果不可预期，不如直接报出来。
            var actualSchema = BackupSqlite.ReadSchemaVersion(extracted.DatabasePath);
            if (manifest.SchemaVersion > 0 && actualSchema != manifest.SchemaVersion)
            {
                return new BackupInfo(false, manifest,
                    $"备份内部信息不一致：清单说是 schema v{manifest.SchemaVersion}，" +
                    $"数据库实际是 v{actualSchema}");
            }

            // 完整性
            var integrity = BackupSqlite.CheckIntegrity(extracted.DatabasePath);
            if (integrity is not null)
                return new BackupInfo(false, manifest, $"备份里的数据库已损坏：{integrity}");

            // 降级兼容：备份比程序新 → 不能恢复
            if (actualSchema > Storage.Migrations.CurrentVersion)
            {
                return new BackupInfo(false, manifest,
                    $"备份来自更新版本的程序（数据库 v{actualSchema}，" +
                    $"当前程序支持到 v{Storage.Migrations.CurrentVersion}），无法恢复。" +
                    "请升级程序后再试");
            }

            return new BackupInfo(true, manifest, null);
        }
        catch (OperationCanceledException)
        {
            return new BackupInfo(false, null, "检查已取消");
        }
        catch (BackupFormatException ex)
        {
            return new BackupInfo(false, null, ex.Message);
        }
        catch (Exception ex)
        {
            return new BackupInfo(false, null, $"检查备份失败：{ex.Message}");
        }
    }

    // ------------------------------------------------------------------ 打包细节

    /// <summary>
    /// 写一个标准 zip（manifest + database.db + settings.json + logs/）。
    /// </summary>
    /// <param name="zipPath">输出 zip 路径。</param>
    /// <param name="snapshotPath">数据库快照路径。</param>
    /// <param name="settingsDir">settings.json 所在目录（null = 不写配置）。</param>
    /// <param name="logFiles">要收进 logs/ 的文件。</param>
    /// <param name="manifest">
    /// 清单（null = 不写 manifest，只有内层 zip 才会这样）。
    /// </param>
    private static void WriteZip(
        string zipPath,
        string snapshotPath,
        string? settingsDir,
        List<(string Path, string EntryName)> logFiles,
        BackupManifest? manifest)
    {
        using var fs = new FileStream(
            zipPath, FileMode.Create, FileAccess.Write, FileShare.None);

        // leaveOpen: false —— 让 ZipArchive 关闭时把中央目录刷出去
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        // manifest 放第一个：解压工具 / 排障时第一眼就能看到
        if (manifest is not null)
        {
            var entry = zip.CreateEntry(BackupFormat.ManifestEntry, CompressionLevel.Optimal);

            using var stream = entry.Open();
            var bytes = BackupFormat.SerializeManifest(manifest);
            stream.Write(bytes, 0, bytes.Length);
        }

        // 数据库用 Optimal 压缩。SQLite 页面里有不少重复结构，
        // 实测能压到 30%-50%，对要发微信/传网盘的场景很有意义。
        AddFileToZip(zip, snapshotPath, BackupFormat.DatabaseEntry, CompressionLevel.Optimal);

        if (settingsDir is not null)
        {
            var settingsFile = Path.Combine(settingsDir, BackupFormat.SettingsEntry);
            if (File.Exists(settingsFile))
            {
                AddFileToZip(zip, settingsFile, BackupFormat.SettingsEntry,
                    CompressionLevel.Optimal);
            }
        }

        foreach (var (path, entryName) in logFiles)
        {
            // 日志已经压过一次（如果是 .gz），再压收益不大，用最快的档位
            AddFileToZip(zip, path, entryName, CompressionLevel.Fastest);
        }
    }

    /// <summary>
    /// 写加密容器：明文 manifest.json + 加密的 payload.enc。
    ///
    /// manifest 保持明文是<b>刻意</b>的：
    /// 用户插上一个加密备份，程序要能立刻显示「这是 SMSATBOX 在
    /// 2026-12-05 备的、1234 条消息」，而不必先问口令。
    /// salt / nonce 前缀本来就不是机密，放明文没有任何安全性损失。
    /// </summary>
    private static async Task WriteEncryptedContainerAsync(
        string outputPath,
        BackupManifest manifest,
        string innerZipPath,
        string password,
        CancellationToken ct)
    {
        using var fs = new FileStream(
            outputPath, FileMode.Create, FileAccess.Write, FileShare.None);

        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        // manifest 不压缩：它会被读，且很小，压了反而看不出内容
        var manifestEntry = zip.CreateEntry(BackupFormat.ManifestEntry, CompressionLevel.NoCompression);
        using (var s = manifestEntry.Open())
        {
            var bytes = BackupFormat.SerializeManifest(manifest);
            await s.WriteAsync(bytes, ct);
        }

        // payload.enc 已经是密文（高熵），再压缩只会浪费时间，还容易膨胀
        var payloadEntry = zip.CreateEntry(
            BackupFormat.EncryptedPayloadEntry, CompressionLevel.NoCompression);

        await using (var payloadStream = payloadEntry.Open())
        {
            await BackupFormat.EncryptFileAsync(
                innerZipPath, payloadStream, password, manifest.Encryption!, ct);

            await payloadStream.FlushAsync(ct);
        }
    }

    /// <summary>把一个文件作为条目写进 zip。</summary>
    private static void AddFileToZip(
        ZipArchive zip, string filePath, string entryName, CompressionLevel level)
    {
        var entry = zip.CreateEntry(entryName, level);

        // 保留原始修改时间，用户解压后能看出日志的时间线
        try
        {
            entry.LastWriteTime = File.GetLastWriteTime(filePath);
        }
        catch
        {
            // 某些文件系统不支持，忽略
        }

        using var dst = entry.Open();
        using var src = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        src.CopyTo(dst);
    }

    /// <summary>收集要打包的日志文件。</summary>
    private void CollectLogs(List<(string Path, string EntryName)> into)
    {
        if (_logDirectoryProvider is null) return;

        IReadOnlyList<string> roots;

        try
        {
            roots = _logDirectoryProvider() ?? Array.Empty<string>();
        }
        catch
        {
            return;   // 拿不到日志路径就当没有，不能因此中断备份
        }

        foreach (var root in roots)
        {
            try
            {
                if (File.Exists(root))
                {
                    AddLogFile(root, Path.GetFileName(root), into);
                }
                else if (Directory.Exists(root))
                {
                    var dirName = new DirectoryInfo(root).Name;

                    foreach (var file in Directory.EnumerateFiles(
                        root, "*", SearchOption.AllDirectories))
                    {
                        // 相对路径拼进 zip 条目名，保持目录结构
                        var rel = Path.GetRelativePath(root, file)
                            .Replace('\\', '/');

                        AddLogFile(file, $"{BackupFormat.LogsEntryPrefix}{dirName}/{rel}", into);
                    }
                }
            }
            catch
            {
                // 某个日志目录读不了就跳过，其它照收
            }
        }
    }

    private static void AddLogFile(
        string path, string entryName, List<(string Path, string EntryName)> into)
    {
        try
        {
            var info = new FileInfo(path);

            // 跳过空文件：既没信息量，又会让 zip 里多出无意义的条目
            if (!info.Exists || info.Length == 0) return;

            into.Add((path, entryName));
        }
        catch
        {
            // 忽略单个文件的问题
        }
    }

    /// <summary>
    /// 把 settings.json 写进临时目录，返回是否成功。
    ///
    /// 优先读磁盘上的真实文件（那才是「用户当前的配置」），
    /// 读不到就序列化内存里的对象。这一步失败不会中断备份 ——
    /// 配置丢了可以重填，消息丢了没处补。
    /// </summary>
    private async Task<bool> TryWriteSettingsAsync(string workDir, CancellationToken ct)
    {
        var target = Path.Combine(workDir, BackupFormat.SettingsEntry);

        try
        {
            if (!string.IsNullOrWhiteSpace(_settingsPath) && File.Exists(_settingsPath))
            {
                var json = await File.ReadAllTextAsync(_settingsPath, ct);

                // 磁盘文件可能是手工编辑过的坏 JSON，校验一下再收，
                // 免得把一个打不开的配置塞进备份里让用户以为备好了
                try
                {
                    using var doc = JsonDocument.Parse(json);
                }
                catch (JsonException)
                {
                    // 磁盘版本坏了，退回到内存对象
                    var fallback = SerializeSettings();
                    await File.WriteAllTextAsync(target, fallback, ct);
                    return true;
                }

                await File.WriteAllTextAsync(target, json, ct);
                return true;
            }

            var serialized = SerializeSettings();
            await File.WriteAllTextAsync(target, serialized, ct);
            return true;
        }
        catch
        {
            // 配置没写进去也照常备份，只是 manifest 里 SettingsIncluded = false
            BackupFormat.TryDelete(target);
            return false;
        }
    }

    private string SerializeSettings()
        => JsonSerializer.Serialize(_settings, BackupFormat.JsonOptions);

    /// <summary>原子地把临时文件挪到最终位置。</summary>
    private static void MoveIntoPlace(string tempPath, string finalPath)
    {
        // File.Move(overwrite: true) 在 Windows 上是
        // CopyFileEx + DeleteFile 的组合，不是真正的原子替换；
        // 但它至少保证「不会出现半个文件」。对备份来说够用了。
        File.Move(tempPath, finalPath, overwrite: true);
    }

    /// <summary>回读确认：能打开 zip 且 manifest 可解析。</summary>
    private static string? VerifyWrittenFile(string path)
    {
        try
        {
            using var fs = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read);

            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

            var entry = zip.GetEntry(BackupFormat.ManifestEntry);
            if (entry is null) return $"缺少 {BackupFormat.ManifestEntry}";

            using var stream = entry.Open();
            using var ms = new MemoryStream();
            stream.CopyTo(ms);

            BackupFormat.ParseManifest(ms.ToArray());
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// 取程序版本号。
    ///
    /// 用入口程序集的版本；拿不到就退回本程序集的版本；
    /// 再拿不到写 "unknown"——版本号只用于展示和排查，绝不因为它中断备份。
    /// </summary>
    private static string ResolveAppVersion()
    {
        try
        {
            var entry = Assembly.GetEntryAssembly();
            var version = entry?.GetName().Version ?? typeof(BackupService).Assembly.GetName().Version;

            return version is null ? "unknown" : version.ToString(3);
        }
        catch
        {
            return "unknown";
        }
    }
}
