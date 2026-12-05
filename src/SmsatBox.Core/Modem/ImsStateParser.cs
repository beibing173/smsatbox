using SmsatBox.Core.Atv;

namespace SmsatBox.Core.Modem;

/// <summary>
/// IMS 状态解析器。
///
/// ══════════════════════════════════════════════════════════════
///  为什么需要这个
/// ══════════════════════════════════════════════════════════════
///
/// 用户看到「已连接」但不知道能不能打 VoLTE 电话、能不能走 IMS 发短信。
/// 实测 ML307A 支持 AT+CIREG，能查到详细的 IMS 状态。
///
/// 3GPP TS 27.007 定义的响应格式：
///   +CIREG: <n>,<reg_info>[,<ext_info>]
///
/// 实测返回：+CIREG: 1,1,15
///   n        = 1   IMS 上报已启用
///   reg_info = 1   IMS 已注册
///   ext_info = 15  0b1111，VoLTE 和 SMS over IMS 都可用
///
/// ══════════════════════════════════════════════════════════════
///  重要说明
/// ══════════════════════════════════════════════════════════════
///
/// 模组没有「开关 IMS」的 AT 命令，这是底层自动协商的。
/// 所以这个解析器只能**查询**，不能控制。
///
/// 用户如果看到「IMS 未注册」，能做的只有：
///   · 检查信号是否足够
///   · 确认运营商是否开了 VoLTE
///   · 换一张卡试试
/// 这些都超出软件能控制的范围。
/// </summary>
public static class ImsStateParser
{
    /// <summary>解析结果。</summary>
    public readonly record struct ImsStatus(
        bool Supported,
        bool Registered,
        int ExtInfo,
        string Raw)
    {
        public bool VolteAvailable => Registered && (ExtInfo & 0x1) != 0;
        public bool SmsOverImsAvailable => Registered && (ExtInfo & 0x2) != 0;
    }

    /// <summary>
    /// 从 AT+CIREG? 的响应解析 IMS 状态。
    /// </summary>
    public static ImsStatus Parse(AtResult result)
    {
        if (!result.Ok)
            return new ImsStatus(false, false, 0, "");

        foreach (var line in result.Lines)
        {
            if (!line.StartsWith("+CIREG:", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = line["+CIREG:".Length..].Split(',', StringSplitOptions.TrimEntries);

            if (parts.Length < 2) continue;

            // <n> 不需要，我们只关心 <reg_info> 和 <ext_info>
            if (!int.TryParse(parts[1], out var regInfo)) continue;

            var ext = 0;
            if (parts.Length >= 3) int.TryParse(parts[2], out ext);

            return new ImsStatus(
                Supported: true,
                Registered: regInfo == 1,
                ExtInfo: ext,
                Raw: line.Trim());
        }

        // 返回 OK 但没有 +CIREG 行 —— 模组支持命令但不支持 IMS
        return new ImsStatus(true, false, 0, "");
    }

    /// <summary>
    /// 查询 IMS 状态。
    /// </summary>
    public static ImsStatus Query(AtChannel at)
        => Parse(at.Send("AT+CIREG?", 2000));

    /// <summary>
    /// 给用户看的 IMS 状态说明。
    /// </summary>
    public static string Describe(ImsStatus st)
    {
        if (!st.Supported)
            return "模组不支持 IMS 查询";

        if (!st.Registered)
            return "IMS 未注册（可能是运营商未开通 VoLTE，或信号不足）";

        var parts = new List<string> { "IMS 已注册" };

        if (st.VolteAvailable) parts.Add("VoLTE 可用");
        if (st.SmsOverImsAvailable) parts.Add("SMS over IMS 可用");

        return string.Join(" · ", parts);
    }
}
