using SmsatBox.Core.Atv;

namespace SmsatBox.Core.Modem;

/// <summary>
/// SIM 状态解析器。
///
/// ══════════════════════════════════════════════════════════════
///  为什么需要单独的解析器
/// ══════════════════════════════════════════════════════════════
///
/// 原来只写了一句：
///     var simReady = _at.Send("AT+CPIN?", 1500).Text.Contains("READY");
///
/// 问题是：false 的时候可能是「没插卡」「需要 PIN」「卡坏了」……
/// 用户看到「未就绪」完全不知道该怎么办。
///
/// 这个解析器把 AT+CPIN? 的所有已知返回映射成明确的枚举，
/// UI 就能给出具体提示。
///
/// 实测确认的 ML307A 返回（见 docs/阶段0-硬件探测报告.md）：
///   +CPIN: READY        卡正常
///   +CPIN: SIM PIN      需要 PIN
///   +CPIN: SIM PUK      需要 PUK
///   +CME ERROR: 10      没插卡
///   +CME ERROR: 13      卡故障
///   +CME ERROR: 14      卡忙
///   +CME ERROR: 15      卡错误
/// </summary>
public static class SimStateParser
{
    /// <summary>
    /// 从 AT+CPIN? 的响应里解析出 SIM 状态。
    /// </summary>
    public static SimState Parse(AtResult result)
    {
        var text = result.Text ?? "";

        // ---- 正常路径 ----
        if (text.Contains("+CPIN: READY", StringComparison.OrdinalIgnoreCase))
            return SimState.Ready;

        if (text.Contains("SIM PIN", StringComparison.OrdinalIgnoreCase))
            return SimState.PinRequired;

        if (text.Contains("SIM PUK", StringComparison.OrdinalIgnoreCase))
            return SimState.PukRequired;

        // ---- 错误码路径 ----
        var code = ExtractCmeCode(text);

        return code switch
        {
            10 => SimState.NotInserted,   // SIM not inserted
            13 => SimState.Failed,        // SIM failure
            14 => SimState.Busy,          // SIM busy
            15 => SimState.Failed,        // SIM wrong
            _ => SimState.Unknown
        };
    }

    /// <summary>
    /// 从文本里提取 +CME ERROR: 后面的数字码。
    /// 找不到返回 null。
    /// </summary>
    private static int? ExtractCmeCode(string text)
    {
        const string marker = "+CME ERROR:";

        var i = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;

        var rest = text[(i + marker.Length)..].TrimStart();

        var digits = new System.Text.StringBuilder();
        foreach (var ch in rest)
        {
            if (char.IsDigit(ch)) digits.Append(ch);
            else break;
        }

        return digits.Length > 0 && int.TryParse(digits.ToString(), out var n) ? n : null;
    }

    /// <summary>
    /// 把 SIM 状态转成给用户看的建议操作。
    /// </summary>
    public static string SuggestAction(SimState state) => state switch
    {
        SimState.Ready => "",
        SimState.NoSim => "请插入 SIM 卡",
        SimState.NotInserted => "请检查 SIM 卡是否正确插入",
        SimState.PinRequired => "请在手机上输入 SIM 卡 PIN 码解锁",
        SimState.PukRequired => "SIM 卡已锁定，需要用 PUK 码解锁（请勿随意尝试，错误次数过多会永久锁定）",
        SimState.Busy => "SIM 卡正在初始化，请稍候",
        SimState.Failed => "SIM 卡读取失败，请重新插拔或更换卡片",
        _ => ""
    };
}
