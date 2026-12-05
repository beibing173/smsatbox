using System.Collections.Generic;

namespace SmsatBox.Core.Modem;

/// <summary>
/// 国内运营商的彩信（MMS）配置数据库。
///
/// ══════════════════════════════════════════════════════════════
///  为什么必须内置这套数据
/// ══════════════════════════════════════════════════════════════
///
/// 彩信的三个参数缺一不可，任何一项错了都发不出去：
///   ① MMSC URL     彩信中心地址
///   ② 代理 IP/端口  走 WAP 网关时必须的
///   ③ 专用 APN      彩信不走上网 APN
///
/// 系统（模组）有时能从 SIM 卡里读到这些（EF_MMS / EF_MMSC 等文件），
/// 但实测和社区反馈都表明：
///   · 很多物联网卡根本没写这些字段
///   · 有些卡写了但格式不标准
///   · 模组不一定解析得出来
///
/// 所以必须有一套兜底数据库：用 SIM 卡的 MCC/MNC 直接查表。
///
/// ══════════════════════════════════════════════════════════════
///  优先级
/// ══════════════════════════════════════════════════════════════
///
///   1. 用户手动配置（最高，覆盖一切）
///   2. 从 SIM 卡读到的（AT+CRSM 读 EF 文件）
///   3. 内置数据库按 MCC/MNC 匹配
///   4. 都没有 → 提示用户手动填写
///
/// 注意：MCC/MNC 匹配用前缀匹配，因为同一个运营商有多个 MNC。
/// </summary>
public static class MmsCarrierDatabase
{
    /// <summary>一套彩信配置。</summary>
    public sealed record MmsProfile(
        string Carrier,
        string MmscUrl,
        string ProxyIp,
        int ProxyPort,
        string Apn,
        string User = "",
        string Password = "",
        /// <summary>运营商建议的彩信体积上限（字节）。</summary>
        int MaxSizeBytes = 300 * 1024)
    {
        public override string ToString()
            => $"{Carrier}  {MmscUrl}  APN={Apn}";
    }

    /// <summary>
    /// MCC/MNC → 彩信配置。
    ///
    /// MNC 用前缀匹配：中国移动有 46000/46002/46004/46007/46008，
    /// 这里只需要写 "4600" 之类的前缀就能全命中。
    /// </summary>
    private static readonly List<(string Prefix, MmsProfile Profile)> Table = new()
    {
        // ---- 中国移动 ----
        // MNC: 00/02/04/07/08
        ("46000", new MmsProfile(
            "中国移动",
            "http://mmsc.monternet.com",
            "10.0.0.172",
            80,
            "cmwap",
            MaxSizeBytes: 100 * 1024)),

        ("46002", new MmsProfile(
            "中国移动",
            "http://mmsc.monternet.com",
            "10.0.0.172",
            80,
            "cmwap",
            MaxSizeBytes: 100 * 1024)),

        ("46004", new MmsProfile(
            "中国移动",
            "http://mmsc.monternet.com",
            "10.0.0.172",
            80,
            "cmwap",
            MaxSizeBytes: 100 * 1024)),

        ("46007", new MmsProfile(
            "中国移动",
            "http://mmsc.monternet.com",
            "10.0.0.172",
            80,
            "cmwap",
            MaxSizeBytes: 100 * 1024)),

        ("46008", new MmsProfile(
            "中国移动",
            "http://mmsc.monternet.com",
            "10.0.0.172",
            80,
            "cmwap",
            MaxSizeBytes: 100 * 1024)),

        // 物联网专用（中移物联）
        ("46004", new MmsProfile(
            "中国移动物联网",
            "http://mmsc.monternet.com",
            "10.0.0.172",
            80,
            "cmiot",
            MaxSizeBytes: 100 * 1024)),

        // ---- 中国联通 ----
        // MNC: 01/06/09
        ("46001", new MmsProfile(
            "中国联通",
            "http://mmsc.myuni.com.cn",
            "10.0.0.172",
            80,
            "3gwap",
            MaxSizeBytes: 100 * 1024)),

        ("46006", new MmsProfile(
            "中国联通",
            "http://mmsc.myuni.com.cn",
            "10.0.0.172",
            80,
            "3gwap",
            MaxSizeBytes: 100 * 1024)),

        ("46009", new MmsProfile(
            "中国联通",
            "http://mmsc.myuni.com.cn",
            "10.0.0.172",
            80,
            "3gwap",
            MaxSizeBytes: 100 * 1024)),

        // ---- 中国电信 ----
        // MNC: 03/05/11/12
        ("46003", new MmsProfile(
            "中国电信",
            "http://mmsc.vnet.mobi",
            "10.0.0.200",
            80,
            "ctwap",
            MaxSizeBytes: 300 * 1024)),

        ("46005", new MmsProfile(
            "中国电信",
            "http://mmsc.vnet.mobi",
            "10.0.0.200",
            80,
            "ctwap",
            MaxSizeBytes: 300 * 1024)),

        ("46011", new MmsProfile(
            "中国电信",
            "http://mmsc.vnet.mobi",
            "10.0.0.200",
            80,
            "ctwap",
            MaxSizeBytes: 300 * 1024)),

        ("46012", new MmsProfile(
            "中国电信",
            "http://mmsc.vnet.mobi",
            "10.0.0.200",
            80,
            "ctwap",
            MaxSizeBytes: 300 * 1024)),

        // ---- 中国广电 ----
        // MNC: 15
        ("46015", new MmsProfile(
            "中国广电",
            "http://mmsc.cbncloud.com",
            "10.0.0.172",
            80,
            "cbnet",
            MaxSizeBytes: 300 * 1024)),
    };

    /// <summary>
    /// 按 IMSI 查彩信配置。
    ///
    /// IMSI 前 5-6 位是 MCC+MNC：
    ///   460 01 xxxxxxx  → MCC=460 MNC=01 → 联通
    /// </summary>
    /// <param name="imsi">完整 IMSI，或至少前 6 位。</param>
    public static MmsProfile? LookupByImsi(string? imsi)
    {
        if (string.IsNullOrWhiteSpace(imsi)) return null;

        var digits = new string(imsi.Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return null;

        // 优先匹配 6 位（MNC 可能是 2 位或 3 位）
        if (digits.Length >= 6)
        {
            var six = digits[..6];
            var hit = Table.FirstOrDefault(x => x.Prefix == six);
            if (hit.Profile is not null) return hit.Profile;
        }

        // 退到 5 位
        var five = digits[..5];
        var hit5 = Table.FirstOrDefault(x => x.Prefix == five);
        return hit5.Profile;
    }

    /// <summary>按 PLMN 查（如 "46001"）。</summary>
    public static MmsProfile? LookupByPlmn(string? plmn)
    {
        if (string.IsNullOrWhiteSpace(plmn)) return null;

        var hit = Table.FirstOrDefault(x => x.Prefix == plmn.Trim());
        return hit.Profile;
    }

    /// <summary>按运营商名称查（容错匹配）。</summary>
    public static MmsProfile? LookupByCarrierName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        var n = name.Trim();

        // 优先级：更具体的关键字先匹配
        if (n.Contains("广电", StringComparison.Ordinal))
            return Table.First(x => x.Profile.Carrier.Contains("广电")).Profile;

        if (n.Contains("电信", StringComparison.Ordinal))
            return Table.First(x => x.Profile.Carrier == "中国电信").Profile;

        if (n.Contains("联通", StringComparison.Ordinal))
            return Table.First(x => x.Profile.Carrier == "中国联通").Profile;

        if (n.Contains("物联", StringComparison.Ordinal) || n.Contains("移动", StringComparison.Ordinal))
            return Table.First(x => x.Profile.Carrier == "中国移动").Profile;

        return null;
    }

    /// <summary>
    /// 按顺序尝试多种匹配方式。
    ///
    /// 这是主要的对外入口 —— 调用方不用关心该用哪个维度查。
    /// </summary>
    /// <param name="imsi">SIM 卡的 IMSI。</param>
    /// <param name="plmn">当前注册的 PLMN。</param>
    /// <param name="carrierName">运营商显示名。</param>
    public static MmsProfile? Resolve(
        string? imsi = null,
        string? plmn = null,
        string? carrierName = null)
        => LookupByImsi(imsi)
           ?? LookupByPlmn(plmn)
           ?? LookupByCarrierName(carrierName);

    /// <summary>
    /// 获取所有内置配置（供 UI 展示「选择运营商」）。
    /// </summary>
    public static IReadOnlyList<MmsProfile> All
    {
        get
        {
            // 去重（同一运营商可能有多条）
            var seen = new HashSet<string>();
            var list = new List<MmsProfile>();

            foreach (var (_, p) in Table)
            {
                if (seen.Add(p.Carrier)) list.Add(p);
            }

            return list;
        }
    }
}
