using System.Collections.Generic;

namespace SmsatBox.Core.Modem;

/// <summary>
/// 彩信配置解析器 —— 把三层来源合并成一份最终配置。
///
/// ══════════════════════════════════════════════════════════════
///  优先级（高 → 低）
/// ══════════════════════════════════════════════════════════════
///
///   1. 用户手动配置        ← 最高，覆盖一切。企业卡/虚拟运营商必须靠这个
///   2. SIM 卡读到的         ← AT+CRSM 读 EF_MMSC
///   3. 内置数据库           ← 按 IMSI/PLMN/运营商名匹配
///
/// 每一层都可能只提供部分字段（比如只读到 MMSC，没有代理），
/// 所以这里做**逐字段合并**而不是整份替换。
///
/// ══════════════════════════════════════════════════════════════
///  体积上限的特殊处理
/// ══════════════════════════════════════════════════════════════
///
/// 运营商建议值（内置库提供）只是**默认值**。
/// 用户手动填的优先，且允许超出运营商建议 ——
/// 因为有些企业卡确实放宽了限制。
///
/// 但必须做合法性校验：
///   · 小于 8KB  → 连一张缩略图都装不下，拒绝
///   · 大于 5MB  → 超出模组能力，拒绝
/// </summary>
public sealed class MmsConfigResolver
{
    /// <summary>最小允许的彩信体积（字节）。</summary>
    public const int MinSizeBytes = 8 * 1024;

    /// <summary>最大允许的彩信体积（字节）—— 受模组 AT+MHTTPCONTENT 限制。</summary>
    public const int MaxSizeBytes = 5 * 1024 * 1024;

    /// <summary>默认体积上限（字节）。</summary>
    public const int DefaultSizeBytes = 300 * 1024;

    /// <summary>用户的设置。</summary>
    public sealed class UserOverrides
    {
        public string? MmscUrl { get; set; }
        public string? ProxyIp { get; set; }
        public int? ProxyPort { get; set; }
        public string? Apn { get; set; }
        public string? ApnUser { get; set; }
        public string? ApnPassword { get; set; }

        /// <summary>用户自定义的体积上限（字节）。null 表示用默认。</summary>
        public int? MaxSizeBytes { get; set; }
    }

    /// <summary>解析后的最终配置。</summary>
    public sealed record ResolvedConfig(
        string MmscUrl,
        string ProxyIp,
        int ProxyPort,
        string Apn,
        string ApnUser,
        string ApnPassword,
        int MaxSizeBytes,
        /// <summary>各字段的来源，便于 UI 展示「来自 SIM 卡 / 内置库 / 手动配置」。</summary>
        IReadOnlyDictionary<string, string> Sources)
    {
        public bool IsComplete
            => !string.IsNullOrWhiteSpace(MmscUrl) &&
               !string.IsNullOrWhiteSpace(Apn) &&
               ProxyPort is > 0 and <= 65535;

        public override string ToString()
            => $"MMSC={MmscUrl}  APN={Apn}  {ProxyIp}:{ProxyPort}  上限={MaxSizeBytes / 1024}KB";
    }

    /// <summary>
    /// 解析最终配置。
    /// </summary>
    /// <param name="user">用户手动配置（可为 null）。</param>
    /// <param name="sim">从 SIM 读到的（可为 null）。</param>
    /// <param name="imsi">用于查内置库。</param>
    /// <param name="plmn">用于查内置库。</param>
    /// <param name="carrierName">用于查内置库。</param>
    public static ResolvedConfig Resolve(
        UserOverrides? user,
        MmsCarrierDatabase.MmsProfile? sim,
        string? imsi = null,
        string? plmn = null,
        string? carrierName = null)
    {
        var sources = new Dictionary<string, string>();

        // 内置库兜底
        var builtin = MmsCarrierDatabase.Resolve(imsi, plmn, carrierName);

        // ---- MMSC ----
        var mmsc = Pick(
            user?.MmscUrl, sim?.MmscUrl, builtin?.MmscUrl,
            "MMSC", sources);

        // ---- 代理 IP ----
        var proxyIp = Pick(
            user?.ProxyIp, sim?.ProxyIp, builtin?.ProxyIp,
            "代理IP", sources);

        // ---- 代理端口 ----
        var port = 80;

        if (user?.ProxyPort is > 0 and <= 65535)
        {
            port = user.ProxyPort.Value;
            sources["代理端口"] = "手动配置";
        }
        else if (sim is not null && sim.ProxyPort is > 0 and <= 65535)
        {
            port = sim.ProxyPort;
            sources["代理端口"] = "SIM 卡";
        }
        else if (builtin is not null && builtin.ProxyPort is > 0 and <= 65535)
        {
            port = builtin.ProxyPort;
            sources["代理端口"] = "内置库";
        }
        else
        {
            sources["代理端口"] = "默认值 80";
        }

        // ---- APN ----
        var apn = Pick(
            user?.Apn, sim?.Apn, builtin?.Apn,
            "APN", sources);

        // ---- APN 账号密码 ----
        var apnUser = user?.ApnUser ?? sim?.User ?? builtin?.User ?? "";
        var apnPwd = user?.ApnPassword ?? sim?.Password ?? builtin?.Password ?? "";

        // ---- 体积上限 ----
        var maxSize = ResolveMaxSize(user?.MaxSizeBytes, sim?.MaxSizeBytes, builtin?.MaxSizeBytes, sources);

        return new ResolvedConfig(
            MmscUrl: mmsc ?? "",
            ProxyIp: proxyIp ?? "",
            ProxyPort: port,
            Apn: apn ?? "",
            ApnUser: apnUser,
            ApnPassword: apnPwd,
            MaxSizeBytes: maxSize,
            Sources: sources);
    }

    /// <summary>
    /// 解析体积上限，带范围校验。
    ///
    /// 校验逻辑放在这里而不是 UI，是为了让所有调用方（CLI/Web/UI）
    /// 都用同一套规则，避免某个入口漏校验。
    /// </summary>
    public static int ResolveMaxSize(
        int? userBytes, int? simBytes, int? builtinBytes,
        Dictionary<string, string>? sources = null)
    {
        // 用户填的优先
        if (userBytes is not null)
        {
            var v = userBytes.Value;

            if (v < MinSizeBytes)
            {
                SetIfAbsent(sources, "体积上限", $"手动值 {v} 过小，改用默认 {DefaultSizeBytes / 1024}KB");
                return DefaultSizeBytes;
            }

            if (v > MaxSizeBytes)
            {
                SetIfAbsent(sources, "体积上限", $"手动值 {v / 1024}KB 超出上限，改用 {MaxSizeBytes / 1024}KB");
                return MaxSizeBytes;
            }

            SetIfAbsent(sources, "体积上限", "手动配置");
            return v;
        }

        if (simBytes is > 0)
        {
            SetIfAbsent(sources, "体积上限", "SIM 卡");
            return Math.Clamp(simBytes.Value, MinSizeBytes, MaxSizeBytes);
        }

        if (builtinBytes is > 0)
        {
            SetIfAbsent(sources, "体积上限", "内置库（运营商建议）");
            return Math.Clamp(builtinBytes.Value, MinSizeBytes, MaxSizeBytes);
        }

        SetIfAbsent(sources, "体积上限", "默认值 300KB");
        return DefaultSizeBytes;
    }

    /// <summary>
    /// 校验用户输入的体积文本，供 UI 直接调用。
    /// </summary>
    /// <param name="text">用户输入的 KB 数（如 "300"）。</param>
    /// <returns>成功返回字节数，失败返回错误说明。</returns>
    public static (bool Ok, int Bytes, string? Error) ParseSizeKb(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (false, DefaultSizeBytes, "请输入彩信体积上限（KB）");

        var t = text.Trim();

        // 容忍用户多写了 "KB"
        if (t.EndsWith("KB", StringComparison.OrdinalIgnoreCase))
            t = t[..^2].Trim();
        else if (t.EndsWith("K", StringComparison.OrdinalIgnoreCase))
            t = t[..^1].Trim();

        if (!int.TryParse(t, out var kb))
            return (false, DefaultSizeBytes, "只能填数字，例如 300");

        if (kb <= 0)
            return (false, DefaultSizeBytes, "必须大于 0");

        var bytes = kb * 1024L;

        if (bytes < MinSizeBytes)
            return (false, DefaultSizeBytes, $"太小了，至少要 {MinSizeBytes / 1024} KB");

        if (bytes > MaxSizeBytes)
            return (false, DefaultSizeBytes,
                $"太大了，模组最多支持 {MaxSizeBytes / 1024 / 1024} MB（{MaxSizeBytes / 1024} KB）");

        return (true, (int)bytes, null);
    }

    /// <summary>校验 MMSC URL 格式。</summary>
    public static (bool Ok, string? Error) ValidateMmscUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return (false, "MMSC 地址不能为空");

        var u = url.Trim();

        if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return (false, "地址要以 http:// 或 https:// 开头");

        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri))
            return (false, "地址格式不正确");

        if (string.IsNullOrWhiteSpace(uri.Host))
            return (false, "地址里缺少域名");

        return (true, null);
    }

    /// <summary>校验代理地址。</summary>
    public static (bool Ok, string? Error) ValidateProxy(string? ip, string? portText)
    {
        if (string.IsNullOrWhiteSpace(ip))
            return (false, "代理 IP 不能为空");

        var trimmed = ip.Trim().Trim('[', ']');

        if (!System.Net.IPAddress.TryParse(trimmed, out _))
            return (false, "代理 IP 格式不正确，例如 10.0.0.172");

        if (string.IsNullOrWhiteSpace(portText))
            return (false, "代理端口不能为空");

        if (!int.TryParse(portText.Trim(), out var port))
            return (false, "代理端口只能是数字");

        if (port is <= 0 or > 65535)
            return (false, "代理端口必须在 1-65535 之间");

        return (true, null);
    }

    /// <summary>校验 APN 名称。</summary>
    public static (bool Ok, string? Error) ValidateApn(string? apn)
    {
        if (string.IsNullOrWhiteSpace(apn))
            return (false, "APN 不能为空");

        var a = apn.Trim();

        // APN 会写进 AT+CGDCONT 命令，逗号引号会破坏语法
        if (a.Contains(',') || a.Contains('"'))
            return (false, "APN 不能包含逗号或引号");

        if (a.Length > 100)
            return (false, "APN 太长了");

        return (true, null);
    }

    /// <summary>按优先级取第一个非空值。</summary>
    private static string? Pick(
        string? user, string? sim, string? builtin,
        string field, Dictionary<string, string> sources)
    {
        if (!string.IsNullOrWhiteSpace(user))
        {
            sources[field] = "手动配置";
            return user.Trim();
        }

        if (!string.IsNullOrWhiteSpace(sim))
        {
            sources[field] = "SIM 卡";
            return sim.Trim();
        }

        if (!string.IsNullOrWhiteSpace(builtin))
        {
            sources[field] = "内置库";
            return builtin.Trim();
        }

        sources[field] = "未配置";
        return null;
    }

    private static void SetIfAbsent(Dictionary<string, string> d, string k, string v)
    {
        if (!d.ContainsKey(k)) d[k] = v;
    }
}
