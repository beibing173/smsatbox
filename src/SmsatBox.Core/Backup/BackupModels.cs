namespace SmsatBox.Core.Backup;

/// <summary>
/// 备份清单（manifest.json 的内存映射）。
///
/// ══════════════════════════════════════════════════════════════
///  为什么清单要放在备份里，而不是靠文件名 / 目录名
/// ══════════════════════════════════════════════════════════════
///
/// 备份文件会被用户拷到 U 盘、发微信、丢进网盘，文件名一定会被改。
/// 版本信息如果只存在于文件名里，改名之后就无法判断
/// 「这个备份能不能恢复到当前程序」——这正是数据丢失的经典起点。
///
/// 所以把「格式版本 / schema 版本 / 校验和」全部写进文件内部，
/// 文件本身自描述，不依赖任何外部约定。
///
/// 字段命名用 camelCase（见 <see cref="BackupFormat"/> 的序列化选项），
/// 与备份文件里的 JSON 一一对应。
/// </summary>
public sealed class BackupManifest
{
    /// <summary>
    /// 备份**容器格式**的版本，与数据库 schema 版本无关。
    ///
    /// 以后如果换了压缩方式 / 加密参数 / 目录结构，就把它 +1，
    /// 老程序读到更高的 formatVersion 会明确拒绝，而不是猜着解析。
    /// </summary>
    public int FormatVersion { get; set; }

    /// <summary>创建这份备份的程序版本（如 "3.0.6"），仅用于展示和排查。</summary>
    public string AppVersion { get; set; } = "";

    /// <summary>
    /// 备份时数据库的 schema 版本（SQLite 的 <c>user_version</c>）。
    ///
    /// 恢复时用它做两件事：
    ///   · 比当前代码低 → 允许，恢复后由 Migrations 自动升级
    ///   · 比当前代码高 → 拒绝，因为老程序不认识新字段，硬恢会丢数据
    /// </summary>
    public int SchemaVersion { get; set; }

    /// <summary>设备显示名，多设备用户靠它区分「哪个盒子的备份」。</summary>
    public string DeviceName { get; set; } = "";

    /// <summary>备份创建时间（带时区，跨时区恢复也不会显示错时间）。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>备份时的消息条数，恢复后可与实际条数对比做交叉验证。</summary>
    public int MessageCount { get; set; }

    /// <summary>
    /// database.db 明文的 SHA-256（大写十六进制）。
    ///
    /// 为什么不直接信任 zip 自带的 CRC32：
    ///   CRC32 只有 32 位，且主要防传输错误，不防篡改。
    ///   SHA-256 既能发现位翻转，也能发现「有人改了一个字」。
    /// </summary>
    public string Checksum { get; set; } = "";

    /// <summary>database.db 明文字节数，恢复前可用于预估磁盘空间。</summary>
    public long DatabaseBytes { get; set; }

    /// <summary>是否加密。加密时 database.db 不直接出现在 zip 里，见 <see cref="Encryption"/>。</summary>
    public bool Encrypted { get; set; }

    /// <summary>加密参数（不加密时为 null）。</summary>
    public BackupEncryptionInfo? Encryption { get; set; }

    /// <summary>备份里是否包含 settings.json。</summary>
    public bool SettingsIncluded { get; set; }

    /// <summary>备份里是否包含 logs/ 运行日志。</summary>
    public bool LogsIncluded { get; set; }

    /// <summary>备注（目前留空，方便以后写迁移说明）。</summary>
    public string? Note { get; set; }

    /// <summary>人类可读的一行摘要，日志 / UI 里直接用。</summary>
    public string Describe() =>
        $"{DeviceName} @ {CreatedAt:yyyy-MM-dd HH:mm:ss zzz}，" +
        $"{MessageCount} 条消息，schema v{SchemaVersion}，格式 v{FormatVersion}" +
        (Encrypted ? "，已加密" : "");
}

/// <summary>
/// 加密参数。
///
/// 这些字段**必须放在明文清单里**：解密要先知道 salt / 迭代次数才能派生密钥，
/// 而 salt 和 nonce 本来就不需要保密（保密的是口令和派生出的密钥）。
/// </summary>
public sealed class BackupEncryptionInfo
{
    /// <summary>对称算法名，目前固定 "AES-256-GCM"。</summary>
    public string Algorithm { get; set; } = "";

    /// <summary>口令派生算法名，目前固定 "PBKDF2-HMAC-SHA256"。</summary>
    public string Kdf { get; set; } = "";

    /// <summary>PBKDF2 迭代次数。迭代越多次暴力破解越贵，代价是每次备份/恢复多花几百毫秒。</summary>
    public int Iterations { get; set; }

    /// <summary>PBKDF2 的 salt（十六进制）。每次备份都随机生成，防止彩虹表。</summary>
    public string Salt { get; set; } = "";

    /// <summary>
    /// 分段 nonce 的前缀（十六进制，8 字节）。
    ///
    /// AES-GCM 要求「同一密钥下 nonce 绝不重复」，一旦重复，攻击者
    /// 可以直接还原出明文并伪造任意密文。所以：
    ///   · 前缀每个备份随机生成一次
    ///   · 每段的 nonce = 前缀(8B) + 段序号(4B, 大端)
    /// 这样同一个备份内各段 nonce 必不相同，换个备份前缀也换了。
    /// </summary>
    public string NoncePrefix { get; set; } = "";

    /// <summary>每段明文字节数。分段是为了避免把整个数据库读进内存。</summary>
    public int ChunkSize { get; set; }

    /// <summary>加密前的明文（内层 zip）总字节数。解密时用它算出共有多少段。</summary>
    public long PlaintextLength { get; set; }
}

/// <summary>创建备份的结果。</summary>
/// <param name="Ok">是否成功。</param>
/// <param name="Path">成功时的备份文件绝对路径（可能因补全扩展名而与入参不同）。</param>
/// <param name="Error">失败原因，成功时为 null。</param>
/// <param name="SizeBytes">备份文件字节数，成功时才有意义。</param>
public sealed record BackupResult(bool Ok, string? Path, string? Error, long SizeBytes)
{
    /// <summary>构造一个失败结果。</summary>
    public static BackupResult Fail(string error) => new(false, null, error, 0);

    /// <summary>构造一个成功结果。</summary>
    public static BackupResult Success(string path, long sizeBytes) => new(true, path, null, sizeBytes);
}

/// <summary>备份文件体检结果（不实际恢复）。</summary>
/// <param name="Ok">文件是否可用于恢复。</param>
/// <param name="Manifest">解析出的清单；连清单都读不出来时为 null。</param>
/// <param name="Error">不可用的原因。</param>
public sealed record BackupInfo(bool Ok, BackupManifest? Manifest, string? Error);

/// <summary>恢复结果。</summary>
/// <param name="Ok">是否成功。</param>
/// <param name="Error">失败原因，成功时为 null。</param>
/// <param name="MessagesRestored">恢复后数据库里的消息条数。</param>
/// <param name="SchemaFrom">备份文件的 schema 版本（恢复前的实际版本）。</param>
/// <param name="SchemaTo">恢复并迁移之后的 schema 版本。</param>
public sealed record RestoreResult(bool Ok, string? Error, int MessagesRestored, int SchemaFrom, int SchemaTo)
{
    /// <summary>
    /// 恢复前自动留下的「后悔药」备份路径。
    ///
    /// 独立成属性而不是塞进构造函数，是为了保持任务约定的四参数签名不变，
    /// 同时让调用方能把路径直接告诉用户（这是出事后唯一的救命稻草）。
    /// </summary>
    public string? PreRestoreBackupPath { get; init; }

    /// <summary>
    /// 从备份里还原出来的配置文件路径。
    ///
    /// 刻意**不覆盖**正在使用的 settings.json —— 里面可能有数据库路径、
    /// Web 端口等「当前机器专属」的配置，直接盖掉会让程序起不来。
    /// </summary>
    public string? RestoredSettingsPath { get; init; }

    /// <summary>构造一个失败结果。</summary>
    public static RestoreResult Fail(string error, int schemaFrom = 0, int schemaTo = 0)
        => new(false, error, 0, schemaFrom, schemaTo);
}
