using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SmsatBox.Core.Modem;

/// <summary>
/// 从 SIM 卡读取彩信配置（系统下发路径）。
///
/// ══════════════════════════════════════════════════════════════
///  为什么要读 SIM 卡
/// ══════════════════════════════════════════════════════════════
///
/// 运营商在 SIM 卡里写了彩信配置，标准位置是：
///   EF_MMSC    3GPP 31.102: 0x6FC1  彩信中心地址
///   EF_MMS      3GPP 31.102: 0x6FC2  彩信配置
///
/// 读取方式：
///   AT+CRSM=<命令>,<文件ID>,<P1>,<P2>,<P3>,<数据>
///     176 = READ BINARY
///     178 = READ RECORD
///
/// 实测：ML307A 支持 AT+CRSM（之前探测 eSIM 时验证过）。
///
/// ══════════════════════════════════════════════════════════════
///  现实情况
/// ══════════════════════════════════════════════════════════════
///
/// 实测和社区反馈表明，很多卡读不到这些字段：
///   · 物联网卡通常没有 EF_MMSC
///   · 部分卡的字段是空的
///   · 格式不统一（有的带 http://，有的不带）
///
/// 所以这个类只是「优先尝试」，失败后必须走内置数据库兜底。
/// </summary>
public sealed class MmsSimReader
{
    private readonly Atv.AtChannel _at;

    public MmsSimReader(Atv.AtChannel at) => _at = at;

    /// <summary>
    /// 尝试从 SIM 卡读取彩信配置。
    /// </summary>
    /// <returns>读到的配置；读不到返回 null。</returns>
    public MmsCarrierDatabase.MmsProfile? TryRead(string? carrierName = null)
    {
        var mmsc = ReadMmscUrl();

        if (string.IsNullOrWhiteSpace(mmsc))
            return null;

        // 只读到 MMSC 也算部分成功 —— 代理和 APN 再查表补
        var fallback = MmsCarrierDatabase.LookupByCarrierName(carrierName);

        return new MmsCarrierDatabase.MmsProfile(
            Carrier: fallback?.Carrier ?? "SIM 卡",
            MmscUrl: NormalizeUrl(mmsc),
            ProxyIp: fallback?.ProxyIp ?? "10.0.0.172",
            ProxyPort: fallback?.ProxyPort ?? 80,
            Apn: fallback?.Apn ?? "cmwap",
            MaxSizeBytes: fallback?.MaxSizeBytes ?? 300 * 1024);
    }

    /// <summary>
    /// 读 EF_MMSC（0x6FC1）里的彩信中心地址。
    ///
    /// 文件内容是 TLV 编码：
    ///   EF_MMSC 的每条记录是一个 0x80 tag + length + URL 字节串
    /// </summary>
    private string? ReadMmscUrl()
    {
        // 先看文件多大
        var info = _at.Send("AT+CRSM=192,28609,0,0,15", 3000);   // 0x6FC1 = 28609
        if (!info.Ok) return null;

        // 尝试读记录
        for (var rec = 1; rec <= 3; rec++)
        {
            var r = _at.Send($"AT+CRSM=178,28609,{rec},4,0", 3000);
            if (!r.Ok) continue;

            var hex = ExtractCrSmData(r);
            if (string.IsNullOrEmpty(hex)) continue;

            var url = ParseMmscFromTlv(hex);
            if (!string.IsNullOrWhiteSpace(url)) return url;
        }

        // 有些卡把 MMSC 放在透明文件里，用 READ BINARY 读
        var bin = _at.Send("AT+CRSM=176,28609,0,0,0", 3000);
        if (bin.Ok)
        {
            var hex = ExtractCrSmData(bin);
            if (!string.IsNullOrEmpty(hex))
            {
                var url = ParseMmscFromTlv(hex);
                if (!string.IsNullOrWhiteSpace(url)) return url;
            }
        }

        return null;
    }

    /// <summary>
    /// 从 AT+CRSM 响应里提取数据部分。
    ///
    /// 响应格式：
    ///   +CRSM: <sw1>,<sw2>[,"<response>"]
    ///   0x90 0x00 = 成功
    /// </summary>
    private static string? ExtractCrSmData(Atv.AtResult r)
    {
        foreach (var line in r.Lines)
        {
            if (!line.StartsWith("+CRSM:", StringComparison.OrdinalIgnoreCase)) continue;

            // 找引号里的内容
            var m = Regex.Match(line, "\"([0-9A-Fa-f]+)\"");
            if (m.Success) return m.Groups[1].Value;
        }

        return null;
    }

    /// <summary>
    /// 从 TLV 里解析 URL。
    ///
    /// 可能的格式：
    ///   80 <len> <url bytes>          单条 TLV
    ///   已知 tag 直接跟 ASCII URL
    ///   整段就是 ASCII URL
    /// </summary>
    private static string? ParseMmscFromTlv(string hex)
    {
        var bytes = HexToBytes(hex);
        if (bytes.Length == 0) return null;

        // 方式 1：扫描 ASCII 可见字符，找 http:// 开头
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        var idx = text.IndexOf("http", StringComparison.OrdinalIgnoreCase);

        if (idx >= 0)
        {
            var end = idx;
            while (end < text.Length && text[end] > 0x20 && text[end] < 0x7F) end++;
            return text[idx..end];
        }

        // 方式 2：TLV 结构 0x80 tag
        for (var i = 0; i < bytes.Length - 2; i++)
        {
            if (bytes[i] != 0x80) continue;

            var len = bytes[i + 1];
            if (len < 8 || i + 2 + len > bytes.Length) continue;

            var candidate = System.Text.Encoding.ASCII.GetString(bytes, i + 2, len).Trim('\0');

            if (candidate.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    /// <summary>补全 URL 协议头。</summary>
    private static string NormalizeUrl(string url)
    {
        url = url.Trim().Trim('"');

        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return url;

        return "http://" + url;
    }

    private static byte[] HexToBytes(string hex)
    {
        if (hex.Length % 2 != 0) return Array.Empty<byte>();

        var result = new byte[hex.Length / 2];

        for (var i = 0; i < result.Length; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber,
                    null, out var b))
                return Array.Empty<byte>();

            result[i] = b;
        }

        return result;
    }
}
