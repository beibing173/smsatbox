using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmsatBox.Core.Backup;

/// <summary>
/// 备份文件格式错误（损坏、版本不兼容、口令错误等）。
///
/// 单独定义异常类型而不是抛 IOException / InvalidDataException，是为了让上层能
/// 一眼区分「备份文件的问题」和「磁盘 / 权限的问题」——
/// 前者应该提示用户「换个备份文件」，后者应该提示「检查磁盘」。
/// </summary>
public sealed class BackupFormatException : Exception
{
    public BackupFormatException(string message) : base(message) { }

    public BackupFormatException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// .smsatbox 备份文件的格式定义与底层读写。
///
/// ══════════════════════════════════════════════════════════════
///  文件结构
/// ══════════════════════════════════════════════════════════════
///
/// 【不加密】（就是普通 zip，用户用 7-Zip 双击就能看内容，这点很重要：
///  一旦用户怀疑备份坏了，能自己解开确认，比任何文档都管用）
///
///   backup.smsatbox
///   ├─ manifest.json     版本 / 设备 / 时间 / schema 版本 / 校验和
///   ├─ database.db       VACUUM INTO 出来的 SQLite 快照
///   ├─ settings.json     配置（可选）
///   └─ logs/             运行日志（可选）
///
/// 【加密】（AES-256-GCM 是整块算法，没法边压缩边加密单个 zip 条目，
///  所以改成两层：内层仍是一个 zip，整体加密后作为单个条目存放）
///
///   backup.smsatbox
///   ├─ manifest.json     明文，含加密参数（salt / nonce 前缀 / 迭代次数）
///   └─ payload.enc       内层 zip 的分段 AES-256-GCM 密文
///        └─（解开后）database.db / settings.json / logs/
///
/// manifest.json 永远明文。这是刻意设计：
/// 要解密必须先读 salt 和迭代次数，而 salt / nonce 本来就不需要保密
/// （需要保密的是口令和派生出的密钥）。这样「看一眼就知道是哪个设备的
/// 什么时间的备份」无需输入口令，用户体验更好。
///
/// ══════════════════════════════════════════════════════════════
///  几个关键取舍
/// ══════════════════════════════════════════════════════════════
///
/// 1) 校验和用 SHA-256 而不是 zip 的 CRC32：
///    CRC32 只有 32 位，主要防传输位翻转，不防「有人改了一个字」。
/// 2) 加密要分段：
///    AES-GCM 单次调用的缓冲由调用方分配；不分段就得把整个库读进内存，
///    一个 2GB 的库直接把进程打死。分段后内存占用恒定为 chunkSize。
/// 3) 每段 nonce = 随机前缀(8B) + 段序号(4B)：
///    GCM 在同一密钥下 nonce 重复是灾难性的（可还原明文 + 伪造密文）。
///    前缀每次备份随机生成，段序号保证同一备份内不重复。
/// 4) 用 nonce 前缀当 AAD：
///    把密文和「这一份备份的头部」绑定起来，改了 manifest 里的前缀就解不开。
/// </summary>
public static class BackupFormat
{
    // ------------------------------------------------------------------ 常量

    /// <summary>当前备份容器格式版本。动了目录结构 / 加密参数就 +1。</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>备份文件扩展名（含点）。</summary>
    public const string FileExtension = ".smsatbox";

    /// <summary>manifest.json 在容器里的路径。</summary>
    public const string ManifestEntry = "manifest.json";

    /// <summary>数据库快照在容器里的路径（未加密时）。</summary>
    public const string DatabaseEntry = "database.db";

    /// <summary>配置在容器里的路径。</summary>
    public const string SettingsEntry = "settings.json";

    /// <summary>日志目录前缀（zip 里统一用正斜杠，跨平台解压不会出错）。</summary>
    public const string LogsEntryPrefix = "logs/";

    /// <summary>加密载荷在容器里的路径（加密时 database.db 藏在这个条目里）。</summary>
    public const string EncryptedPayloadEntry = "payload.enc";

    /// <summary>PBKDF2 迭代次数。按题目要求 100000。</summary>
    public const int DefaultPbkdf2Iterations = 100_000;

    /// <summary>合法迭代次数的下限（太小的备份是伪造的/被降级攻击的）。</summary>
    public const int MinPbkdf2Iterations = 1_000;

    /// <summary>
    /// 合法迭代次数的上限。
    /// 没有这个上限的话，一个恶意备份写 iterations=10^9，
    /// 恢复时就能把程序卡死几十分钟（拒绝服务）。
    /// </summary>
    public const int MaxPbkdf2Iterations = 10_000_000;

    /// <summary>口令最短长度。太短的口令 PBKDF2 也救不回来。</summary>
    public const int MinPasswordLength = 4;

    /// <summary>salt 字节数（16 字节 = 128 位，够用且不超过 PBKDF2 建议上限）。</summary>
    public const int SaltBytes = 16;

    /// <summary>nonce 前缀字节数。</summary>
    public const int NoncePrefixBytes = 8;

    /// <summary>GCM nonce 总长（96 位是 GCM 的推荐值，硬件加速对它最友好）。</summary>
    public const int NonceBytes = 12;

    /// <summary>GCM 认证标签长度。</summary>
    public const int TagBytes = 16;

    /// <summary>派生密钥长度（AES-256 → 32 字节）。</summary>
    public const int KeyBytes = 32;

    /// <summary>每段明文字节数。</summary>
    public const int DefaultChunkSize = 128 * 1024;

    /// <summary>算法名，写进 manifest 供排查（也方便以后换算法）。</summary>
    public const string AlgorithmName = "AES-256-GCM";

    /// <summary>KDF 名。</summary>
    public const string KdfName = "PBKDF2-HMAC-SHA256";

    /// <summary>
    /// JSON 序列化选项。
    ///
    /// · camelCase：与文档 / 其它语言的解析器习惯一致
    /// · WriteIndented：用户可能手工打开看，可读性优先
    /// · UnsafeRelaxedJsonEscaping：设备名常是中文，不转义成 \u4E2D 才看得懂
    /// · WhenWritingNull：不加密时不要出现一堆 "encryption": null
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // ------------------------------------------------------------------ 命名 / 路径

    /// <summary>
    /// 补全扩展名：没写扩展名就加 .smsatbox。
    ///
    /// 用户自己写了 .zip / .bak 就尊重他的选择——强行改名会让
    /// 「我明明存到这儿了」变成找不到的经典事故。
    /// </summary>
    public static string EnsureExtension(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;

        return Path.HasExtension(path) ? path : path + FileExtension;
    }

    /// <summary>建议的备份文件名，形如 <c>SMSATBOX-20261205-140000.smsatbox</c>。</summary>
    public static string SuggestFileName(string? deviceName, DateTimeOffset at)
    {
        // 文件名里不能出现的字符统一换成下划线
        var safe = new string((deviceName ?? "").Trim()
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
            .ToArray());

        if (string.IsNullOrWhiteSpace(safe)) safe = "SMSATBOX";

        return $"{safe}-{at:yyyyMMdd-HHmmss}{FileExtension}";
    }

    /// <summary>把 manifest.json 序列化成字节。</summary>
    public static byte[] SerializeManifest(BackupManifest manifest)
        => JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);

    /// <summary>
    /// 解析 manifest.json。
    ///
    /// 任何解析问题都转成 <see cref="BackupFormatException"/>，
    /// 上层永远拿到一句能直接显示给用户的中文说明，而不是 JsonException 堆栈。
    /// </summary>
    public static BackupManifest ParseManifest(ReadOnlyMemory<byte> json)
    {
        if (json.Length == 0)
            throw new BackupFormatException("manifest.json 为空，备份文件不完整");

        try
        {
            var manifest = JsonSerializer.Deserialize<BackupManifest>(json.Span, JsonOptions);

            if (manifest is null)
                throw new BackupFormatException("manifest.json 解析结果为空，备份文件可能已损坏");

            ValidateManifest(manifest);
            return manifest;
        }
        catch (JsonException ex)
        {
            throw new BackupFormatException($"manifest.json 不是合法的 JSON：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// 校验清单字段的基本合理性。
    ///
    /// 这里挡的是「结构对但内容荒谬」的文件（比如 formatVersion=0、
    /// schemaVersion 为负数）。这种文件如果不挡，后面会以更难懂的方式炸。
    /// </summary>
    public static void ValidateManifest(BackupManifest manifest)
    {
        if (manifest.FormatVersion <= 0)
            throw new BackupFormatException($"备份格式版本非法：{manifest.FormatVersion}");

        if (manifest.FormatVersion > CurrentFormatVersion)
        {
            throw new BackupFormatException(
                $"备份由更新版本的程序创建（格式 v{manifest.FormatVersion}，" +
                $"当前程序最高支持 v{CurrentFormatVersion}），请升级程序后再恢复");
        }

        if (manifest.SchemaVersion < 0)
            throw new BackupFormatException($"备份的数据库版本非法：{manifest.SchemaVersion}");

        if (manifest.Encrypted && manifest.Encryption is null)
            throw new BackupFormatException("清单声称已加密，但缺少加密参数，备份文件可能已损坏");
    }

    /// <summary>
    /// 校验口令是否可用于加密。返回 null 表示通过，否则是给用户看的原因。
    /// </summary>
    public static string? ValidatePasswordForEncryption(string? password)
    {
        if (string.IsNullOrEmpty(password))
            return null;   // 不加密，合法

        if (password.Length < MinPasswordLength)
            return $"口令至少需要 {MinPasswordLength} 个字符";

        return null;
    }

    // ------------------------------------------------------------------ 哈希

    /// <summary>算流的 SHA-256（大写十六进制）。</summary>
    public static async Task<string> ComputeSha256Async(Stream stream, CancellationToken ct = default)
    {
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    /// <summary>算文件的 SHA-256（大写十六进制）。</summary>
    public static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);

        return await ComputeSha256Async(fs, ct);
    }

    /// <summary>
    /// 定时安全地比较两个十六进制校验和。
    ///
    /// 校验和不是机密，但它参与「文件是否被篡改」的判断，
    /// 用固定时间比较是零成本的卫生习惯（CE 要求）。
    /// </summary>
    public static bool ChecksumEquals(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        if (a.Length != b.Length) return false;

        var ba = System.Text.Encoding.ASCII.GetBytes(a.ToUpperInvariant());
        var bb = System.Text.Encoding.ASCII.GetBytes(b.ToUpperInvariant());
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    // ------------------------------------------------------------------ 加密

    /// <summary>
    /// 为一次加密生成随机参数。
    ///
    /// salt 和 nonce 前缀都必须每次随机：salt 固定会让彩虹表有效，
    /// nonce 重复会让 GCM 直接失去安全性。
    /// </summary>
    public static BackupEncryptionInfo CreateEncryptionInfo(string password, long plaintextLength)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("口令不能为空", nameof(password));

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var prefix = RandomNumberGenerator.GetBytes(NoncePrefixBytes);

        return new BackupEncryptionInfo
        {
            Algorithm = AlgorithmName,
            Kdf = KdfName,
            Iterations = DefaultPbkdf2Iterations,
            Salt = Convert.ToHexString(salt),
            NoncePrefix = Convert.ToHexString(prefix),
            ChunkSize = DefaultChunkSize,
            PlaintextLength = plaintextLength
        };
    }

    /// <summary>
    /// 从口令派生 256 位密钥。
    ///
    /// 用 PBKDF2-HMAC-SHA256 而不是直接 SHA256(口令)：
    /// 迭代 10 万次意味着暴力破解每个候选口令都要付出 10 万次哈希的代价。
    /// </summary>
    public static byte[] DeriveKey(string password, byte[] salt, int iterations)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("口令不能为空", nameof(password));
        if (salt is null || salt.Length == 0)
            throw new ArgumentException("salt 不能为空", nameof(salt));

        return Rfc2898DeriveBytes.Pbkdf2(
            password, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);
    }

    /// <summary>
    /// 校验清单里的加密参数是否可用。
    ///
    /// 单独抽出来是因为它同时防两类问题：
    ///   1. 文件损坏（字段长度不对）
    ///   2. 恶意构造（迭代次数 10 亿 → 卡死程序）
    /// </summary>
    public static void ValidateEncryptionInfo(BackupEncryptionInfo info)
    {
        // 算法对不上就直接拒绝，别猜
        if (!string.Equals(info.Algorithm, AlgorithmName, StringComparison.OrdinalIgnoreCase))
            throw new BackupFormatException($"不支持的加密算法：{info.Algorithm}（本程序只支持 {AlgorithmName}）");

        if (info.Iterations < MinPbkdf2Iterations || info.Iterations > MaxPbkdf2Iterations)
        {
            throw new BackupFormatException(
                $"加密迭代次数超出允许范围（{info.Iterations}，允许 " +
                $"{MinPbkdf2Iterations}~{MaxPbkdf2Iterations}），备份文件可能已损坏");
        }

        var salt = DecodeHex(info.Salt, "salt");
        if (salt.Length is < 8 or > 64)
            throw new BackupFormatException($"salt 长度非法：{salt.Length} 字节");

        var prefix = DecodeHex(info.NoncePrefix, "noncePrefix");
        if (prefix.Length != NoncePrefixBytes)
            throw new BackupFormatException($"nonce 前缀长度非法：{prefix.Length} 字节（应为 {NoncePrefixBytes}）");

        if (info.ChunkSize < 1024 || info.ChunkSize > 16 * 1024 * 1024)
            throw new BackupFormatException($"分块大小非法：{info.ChunkSize}");

        if (info.PlaintextLength < 0)
            throw new BackupFormatException($"明文长度非法：{info.PlaintextLength}");
    }

    private static byte[] DecodeHex(string? hex, string field)
    {
        if (string.IsNullOrWhiteSpace(hex))
            throw new BackupFormatException($"加密参数 {field} 缺失");

        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException ex)
        {
            throw new BackupFormatException($"加密参数 {field} 不是合法的十六进制", ex);
        }
    }

    /// <summary>
    /// 把整个文件分段加密后写进输出流。
    ///
    /// 每段格式（大端）：
    ///   [4 字节 段总长] [密文 chunkSize 字节] [认证标签 16 字节]
    ///
    /// 显式写长度而不是靠 chunkSize 反推，是为了让**截断的文件**立刻被发现：
    /// 少了半段就读不出合法的长度前缀，而不是解密出一半垃圾再报错。
    /// </summary>
    public static async Task EncryptFileAsync(
        string plainPath,
        Stream output,
        string password,
        BackupEncryptionInfo info,
        CancellationToken ct = default)
    {
        ValidateEncryptionInfo(info);

        var salt = DecodeHex(info.Salt, "salt");
        var prefix = DecodeHex(info.NoncePrefix, "noncePrefix");
        var key = DeriveKey(password, salt, info.Iterations);

        try
        {
            await using var input = new FileStream(
                plainPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 81920, useAsync: true);

            using var gcm = new AesGcm(key, TagBytes);

            var plain = new byte[info.ChunkSize];
            var cipher = new byte[info.ChunkSize];
            var tag = new byte[TagBytes];
            var nonce = new byte[NonceBytes];
            var lengthPrefix = new byte[4];

            prefix.CopyTo(nonce, 0);

            uint index = 0;
            int read;

            while ((read = await input.ReadAsync(plain.AsMemory(0, info.ChunkSize), ct)) > 0)
            {
                ct.ThrowIfCancellationRequested();

                // 段序号写进 nonce 后 4 字节，保证同一密钥下永不重复
                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixBytes), index);

                // AAD 用 nonce 前缀：密文与「这份备份的头部」绑定
                gcm.Encrypt(
                    nonce,
                    plain.AsSpan(0, read),
                    cipher.AsSpan(0, read),
                    tag,
                    prefix);

                BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, read + TagBytes);
                await output.WriteAsync(lengthPrefix, ct);
                await output.WriteAsync(cipher.AsMemory(0, read), ct);
                await output.WriteAsync(tag, ct);

                // 段序号溢出（2^32 段）在现实中不可能，但真到了必须报错而不是静默重复
                if (index == uint.MaxValue)
                    throw new BackupFormatException("备份过大，超出加密分段上限");

                index++;
            }

            await output.FlushAsync(ct);
        }
        catch (CryptographicException ex)
        {
            throw new BackupFormatException($"加密失败：{ex.Message}", ex);
        }
        finally
        {
            // 派生出的密钥用完立刻清零，减少它躺在内存里被 dump 的时间窗
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// 把加密流解密还原成文件。
    ///
    /// 注意异常区分：
    ///   · 认证失败（AuthenticationTagMismatchException）→ 口令错或文件被改
    ///   · 其它 CryptographicException → 算法层面问题
    /// 前者要让用户看到「口令不正确」，而不是「密码学异常」。
    /// </summary>
    public static async Task DecryptToFileAsync(
        Stream input,
        string outputPath,
        string password,
        BackupEncryptionInfo info,
        CancellationToken ct = default)
    {
        ValidateEncryptionInfo(info);

        if (string.IsNullOrEmpty(password))
            throw new BackupFormatException("该备份已加密，需要输入口令");

        var salt = DecodeHex(info.Salt, "salt");
        var prefix = DecodeHex(info.NoncePrefix, "noncePrefix");
        var key = DeriveKey(password, salt, info.Iterations);

        try
        {
            using var gcm = new AesGcm(key, TagBytes);

            var cipher = new byte[info.ChunkSize + TagBytes];
            var plain = new byte[info.ChunkSize];
            var tag = new byte[TagBytes];
            var nonce = new byte[NonceBytes];
            var lengthPrefix = new byte[4];

            prefix.CopyTo(nonce, 0);

            await using var output = new FileStream(
                outputPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);

            uint index = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var got = await ReadFullyAsync(input, lengthPrefix, ct);
                if (got == 0) break;   // 正常读完

                if (got != lengthPrefix.Length)
                    throw new BackupFormatException("加密数据被截断（长度前缀不完整），备份文件已损坏");

                var payloadLength = BinaryPrimitives.ReadInt32BigEndian(lengthPrefix);

                if (payloadLength <= TagBytes || payloadLength > cipher.Length)
                    throw new BackupFormatException($"加密数据块长度非法（{payloadLength}），备份文件已损坏");

                var cipherLength = payloadLength - TagBytes;

                var got2 = await ReadFullyAsync(input, cipher.AsMemory(0, payloadLength), ct);
                if (got2 != payloadLength)
                    throw new BackupFormatException("加密数据被截断，备份文件已损坏");

                cipher.AsSpan(cipherLength, TagBytes).CopyTo(tag);

                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixBytes), index);

                gcm.Decrypt(
                    nonce,
                    cipher.AsSpan(0, cipherLength),
                    tag,
                    plain.AsSpan(0, cipherLength),
                    prefix);

                await output.WriteAsync(plain.AsMemory(0, cipherLength), ct);

                index++;
            }

            await output.FlushAsync(ct);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            TryDelete(outputPath);
            throw new BackupFormatException("口令不正确，或备份文件已被修改（认证标签不匹配）", ex);
        }
        catch (CryptographicException ex)
        {
            TryDelete(outputPath);
            throw new BackupFormatException($"解密失败：{ex.Message}", ex);
        }
        catch
        {
            TryDelete(outputPath);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// 读满指定长度，返回实际读到的字节数（到流末尾会小于请求长度）。
    ///
    /// Stream.ReadAsync 允许返回比请求更少的字节（尤其网络 / 管道流），
    /// 用它直接判断「读没读完」会得到随机结果，所以必须自己补齐。
    /// </summary>
    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken ct)
        => await ReadFullyAsync(stream, buffer.AsMemory(), ct);

    private static async Task<int> ReadFullyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;

        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer[total..], ct);
            if (n == 0) break;
            total += n;
        }

        return total;
    }

    /// <summary>尽力删除临时文件（失败无所谓，下次启动可以清）。</summary>
    internal static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;

        try { if (File.Exists(path)) File.Delete(path); } catch { /* 被占用就留着 */ }
    }

    /// <summary>尽力删除临时目录。</summary>
    internal static void TryDeleteDirectory(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;

        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* 同上 */ }
    }
}

/// <summary>
/// 备份载荷的读取器：把 .smsatbox 拆开，交出可以直接使用的 database.db。
///
/// 为什么要有这一层：
///   备份的「体检」（Inspect）和「恢复」（Restore）需要完全相同的
///   拆包 + 校验流程。如果各写一份，迟早出现「体检说好、恢复却失败」。
///   所以校验逻辑只存在这里一份，两个入口都调用它。
/// </summary>
internal static class BackupPayload
{
    /// <summary>拆包结果。</summary>
    internal sealed class Extracted : IDisposable
    {
        /// <summary>解出来的数据库文件路径（在临时目录里）。</summary>
        public string DatabasePath { get; init; } = "";

        /// <summary>解出来的配置文件路径（备份里没有则为 null）。</summary>
        public string? SettingsPath { get; init; }

        /// <summary>清单。</summary>
        public BackupManifest Manifest { get; init; } = new();

        /// <summary>临时工作目录，Dispose 时删掉。</summary>
        public string WorkDirectory { get; init; } = "";

        public void Dispose() => BackupFormat.TryDeleteDirectory(WorkDirectory);
    }

    /// <summary>
    /// 打开备份文件，解出 database.db（并按需校验）。
    ///
    /// 所有失败都抛 <see cref="BackupFormatException"/>，消息直接可展示给用户。
    /// </summary>
    /// <param name="backupPath">备份文件路径。</param>
    /// <param name="password">口令（加密备份必填）。</param>
    /// <param name="verifyChecksum">是否校验 SHA-256。</param>
    /// <param name="ct">取消令牌。</param>
    internal static async Task<Extracted> ExtractAsync(
        string backupPath,
        string? password,
        bool verifyChecksum,
        CancellationToken ct = default)
    {
        // ---- 1. 文件本身的存在性 / 大小

        if (string.IsNullOrWhiteSpace(backupPath))
            throw new BackupFormatException("备份文件路径为空");

        if (!File.Exists(backupPath))
            throw new BackupFormatException($"备份文件不存在：{backupPath}");

        var fileInfo = new FileInfo(backupPath);
        if (fileInfo.Length == 0)
            throw new BackupFormatException("备份文件是 0 字节，可能拷贝过程中断了");

        // ---- 2. 开 zip（坏文件在这一步就会抛 InvalidDataException）
        //
        // 用 FileShare.Read 而不是 None：用户可能同时用别的程序在看这个文件。

        var workDir = Path.Combine(
            Path.GetTempPath(),
            "smsatbox-restore-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(workDir);
        }
        catch (Exception ex)
        {
            BackupFormat.TryDeleteDirectory(workDir);
            throw new BackupFormatException($"无法创建临时目录（{workDir}）：{ex.Message}", ex);
        }

        try
        {
            return await ExtractIntoAsync(backupPath, password, verifyChecksum, workDir, ct);
        }
        catch
        {
            // 任何失败都不留垃圾目录
            BackupFormat.TryDeleteDirectory(workDir);
            throw;
        }
    }

    /// <summary>
    /// 真正的拆包逻辑。
    ///
    /// 与 <see cref="ExtractAsync"/> 分开，是为了让「成功返回」和
    /// 「失败清临时目录」两条路径互不干扰：只有一处 return，
    /// 也就不会出现「某个分支忘了清理」。
    /// </summary>
    private static async Task<Extracted> ExtractIntoAsync(
        string backupPath,
        string? password,
        bool verifyChecksum,
        string workDir,
        CancellationToken ct)
    {
        await using var fs = new FileStream(
            backupPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);

        ZipArchive zip;

        try
        {
            zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw new BackupFormatException(
                "这不是一个有效的 .smsatbox 备份文件（zip 结构损坏）", ex);
        }

        using (zip)
        {
            // ---- 3. 清单

            var manifestEntry = zip.GetEntry(BackupFormat.ManifestEntry)
                ?? throw new BackupFormatException(
                    $"备份里找不到 {BackupFormat.ManifestEntry}，不是有效的备份文件");

            var manifestBytes = await ReadEntryAsync(manifestEntry, 4 * 1024 * 1024, ct);
            var manifest = BackupFormat.ParseManifest(manifestBytes);

            // ---- 4. 解出 database.db

            string dbPath;
            string? settingsPath;

            if (manifest.Encrypted)
            {
                if (string.IsNullOrEmpty(password))
                    throw new BackupFormatException("该备份已加密，请提供口令");

                var encInfo = manifest.Encryption!;
                BackupFormat.ValidateEncryptionInfo(encInfo);

                var payloadEntry = zip.GetEntry(BackupFormat.EncryptedPayloadEntry)
                    ?? throw new BackupFormatException(
                        $"已加密的备份里找不到 {BackupFormat.EncryptedPayloadEntry}，文件可能已损坏");

                // 先解密成「内层 zip」临时文件，再当普通 zip 打开。
                // 之所以不直接边解密边解压：zip 需要随机访问中央目录，
                // 流式解压得自己实现 zip 解析，不值得。
                var innerZipPath = Path.Combine(workDir, "payload.zip");

                await using (var src = payloadEntry.Open())
                {
                    await BackupFormat.DecryptToFileAsync(src, innerZipPath, password, encInfo, ct);
                }

                var inner = await ExtractFromInnerZipAsync(innerZipPath, workDir, ct);
                dbPath = inner.DatabasePath;
                settingsPath = inner.SettingsPath;
            }
            else
            {
                dbPath = await ExtractDatabaseFromZipAsync(zip, workDir, ct);
                settingsPath = await ExtractSettingsFromZipAsync(zip, workDir, ct);
            }

            // ---- 5. 校验和
            //
            // 校验和为空一律视为坏文件：本程序产生的备份一定带校验和，
            // 没有就说明它来自别处或被人工改过，不能当作可信备份。

            if (verifyChecksum)
            {
                if (string.IsNullOrWhiteSpace(manifest.Checksum))
                    throw new BackupFormatException("清单里没有校验和，无法确认备份完整性");

                var actual = await BackupFormat.ComputeFileSha256Async(dbPath, ct);

                if (!BackupFormat.ChecksumEquals(actual, manifest.Checksum))
                {
                    throw new BackupFormatException(
                        "数据库校验和不匹配，备份文件已损坏或被修改" +
                        $"（期望 {Short(manifest.Checksum)}，实际 {Short(actual)}）");
                }

                // 字节数对不上也是损坏的强信号（校验和已经过了，这里只当补充体检）
                var actualBytes = new FileInfo(dbPath).Length;
                if (manifest.DatabaseBytes > 0 && manifest.DatabaseBytes != actualBytes)
                {
                    throw new BackupFormatException(
                        $"数据库大小与清单不符（清单 {manifest.DatabaseBytes} 字节，" +
                        $"实际 {actualBytes} 字节），备份文件可能已损坏");
                }
            }

            return new Extracted
            {
                DatabasePath = dbPath,
                SettingsPath = settingsPath,
                Manifest = manifest,
                WorkDirectory = workDir
            };
        }
    }

    /// <summary>从容器 zip 里解出 database.db。</summary>
    private static async Task<string> ExtractDatabaseFromZipAsync(
        ZipArchive zip, string workDir, CancellationToken ct)
    {
        var entry = zip.GetEntry(BackupFormat.DatabaseEntry)
            ?? throw new BackupFormatException(
                $"备份里找不到 {BackupFormat.DatabaseEntry}，备份文件不完整");

        var target = Path.Combine(workDir, BackupFormat.DatabaseEntry);
        await ExtractEntryAsync(entry, target, ct);
        return target;
    }

    /// <summary>从容器 zip 里解出 settings.json（可能没有）。</summary>
    private static async Task<string?> ExtractSettingsFromZipAsync(
        ZipArchive zip, string workDir, CancellationToken ct)
    {
        var entry = zip.GetEntry(BackupFormat.SettingsEntry);
        if (entry is null) return null;

        var target = Path.Combine(workDir, BackupFormat.SettingsEntry);
        await ExtractEntryAsync(entry, target, ct);
        return target;
    }

    /// <summary>
    /// 从**内层** zip（解密后的 payload）里解出 database.db 与 settings.json。
    ///
    /// 内层 zip 的条目名是我们写进去的固定名字，解压目标路径也由固定名字拼出来，
    /// 不取 <c>entry.FullName</c>——所以即使有人构造了 <c>../../x</c> 这种条目名，
    /// 也写不到临时目录外面去（zip slip）。
    ///
    /// 用元组返回而不是 out 参数：async 方法不允许 out / ref 参数。
    /// </summary>
    private static async Task<(string DatabasePath, string? SettingsPath)> ExtractFromInnerZipAsync(
        string innerZipPath, string workDir, CancellationToken ct)
    {
        await using var fs = new FileStream(
            innerZipPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);

        ZipArchive inner;

        try
        {
            inner = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw new BackupFormatException("解密后的内容不是有效的压缩包（口令可能不正确）", ex);
        }

        using (inner)
        {
            var dbEntry = inner.GetEntry(BackupFormat.DatabaseEntry)
                ?? throw new BackupFormatException(
                    $"解密后的备份里找不到 {BackupFormat.DatabaseEntry}，文件可能已损坏");

            var dbTarget = Path.Combine(workDir, BackupFormat.DatabaseEntry);
            await ExtractEntryAsync(dbEntry, dbTarget, ct);

            string? settingsTarget = null;

            var sEntry = inner.GetEntry(BackupFormat.SettingsEntry);
            if (sEntry is not null)
            {
                settingsTarget = Path.Combine(workDir, BackupFormat.SettingsEntry);
                await ExtractEntryAsync(sEntry, settingsTarget, ct);
            }

            return (dbTarget, settingsTarget);
        }
    }

    /// <summary>
    /// 把一个条目写到磁盘。
    ///
    /// 目标路径由**我们自己的固定文件名**拼出来，不取 entry.FullName，
    /// 这样即使有人构造了 ../../windows/system32/xx 这种条目名也写不到外面去。
    /// </summary>
    private static async Task ExtractEntryAsync(ZipArchiveEntry entry, string targetPath, CancellationToken ct)
    {
        try
        {
            await using var input = entry.Open();
            await using var output = new FileStream(
                targetPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);

            await input.CopyToAsync(output, 81920, ct);
            await output.FlushAsync(ct);
        }
        catch (InvalidDataException ex)
        {
            throw new BackupFormatException(
                $"解压 {entry.FullName} 失败（压缩数据损坏）：{ex.Message}", ex);
        }
    }

    /// <summary>把条目读进内存，并限制最大长度防止「zip 炸弹」把内存吃光。</summary>
    private static async Task<byte[]> ReadEntryAsync(ZipArchiveEntry entry, int maxBytes, CancellationToken ct)
    {
        if (entry.Length > maxBytes)
            throw new BackupFormatException($"{entry.FullName} 异常过大（{entry.Length} 字节），拒绝解析");

        var buffer = new byte[entry.Length];

        await using var input = entry.Open();
        var read = await ReadFullyAsync(input, buffer, ct);

        if (read != buffer.Length)
            throw new BackupFormatException($"{entry.FullName} 被截断，备份文件已损坏");

        return buffer;
    }

    private static async Task<int> ReadFullyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;

        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer[total..], ct);
            if (n == 0) break;
            total += n;
        }

        return total;
    }

    private static string Short(string? hex)
        => string.IsNullOrEmpty(hex) ? "(空)" : (hex.Length <= 12 ? hex : hex[..12] + "…");
}
