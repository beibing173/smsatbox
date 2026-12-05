using System.Collections.Generic;

namespace SmsatBox.Core.Modem;

/// <summary>
/// 运营商网络选择与锁定。
///
/// ══════════════════════════════════════════════════════════════
///  背景
/// ══════════════════════════════════════════════════════════════
///
/// 现有 NetworkDetector 只能「扫描」和「查询当前」，
/// 用户看到扫到的网络列表但没法锁定。
///
/// 这个类补上锁定能力：
///   AT+COPS=1,2,"46001"   手动锁定到指定 PLMN
///   AT+COPS=0             恢复自动选择
///
/// 注意 AT+COPS=? 全扫描要 30-90 秒，不能频繁调用 ——
/// 只在用户手动点「搜索网络」时执行。
///
/// PLMN 格式：MCC + MNC
///   中国移动  46000 / 46002 / 46004 / 46007 / 46008
///   中国联通  46001 / 46006 / 46009
///   中国电信  46003 / 46005 / 46011 / 46012
///   中国广电  46015
/// </summary>
public sealed class NetworkSelector
{
    private readonly Atv.AtChannel _at;

    public NetworkSelector(Atv.AtChannel at) => _at = at;

    /// <summary>
    /// 手动锁定到指定 PLMN。
    /// </summary>
    /// <param name="plmn">5-6 位数字，如 46001。</param>
    public (bool Ok, string? Error) LockTo(string plmn)
    {
        if (string.IsNullOrWhiteSpace(plmn))
            return (false, "PLMN 不能为空");

        if (plmn.Length is not (5 or 6) || !plmn.All(char.IsDigit))
            return (false, "PLMN 必须是 5 或 6 位数字，如 46001");

        // AT+COPS=1,2,"<PLMN>"
        //   1 = 手动选择
        //   2 = 按数字格式指定
        var r = _at.Send($"AT+COPS=1,2,\"{plmn}\"", 120000);

        return r.Ok
            ? (true, null)
            : (false, r.Error ?? "锁定失败，可能是该网络不可用或无权限");
    }

    /// <summary>
    /// 恢复自动选择运营商。
    /// </summary>
    public (bool Ok, string? Error) SetAutomatic()
    {
        // AT+COPS=0 = 自动选择
        var r = _at.Send("AT+COPS=0", 120000);

        return r.Ok
            ? (true, null)
            : (false, r.Error ?? "切换自动模式失败");
    }

    /// <summary>
    /// 读取当前的运营商选择模式。
    /// </summary>
    public CopsStatus ReadStatus()
    {
        var r = _at.Send("AT+COPS?", 3000);

        if (!r.Ok || r.Lines.Count == 0)
            return new CopsStatus();

        foreach (var line in r.Lines)
        {
            // 格式：+COPS: <mode>,<format>,"<oper>",<act>
            if (!line.StartsWith("+COPS:", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = line["+COPS:".Length..].Split(',');

            return new CopsStatus
            {
                Mode = parts.Length > 0 && int.TryParse(parts[0].Trim(), out var m) ? m : 0,
                Format = parts.Length > 1 && int.TryParse(parts[1].Trim(), out var f) ? f : 0,
                Operator = parts.Length > 2 ? parts[2].Trim().Trim('"') : "",
                AccessTechnology = parts.Length > 3 && int.TryParse(parts[3].Trim(), out var a) ? a : 0
            };
        }

        return new CopsStatus();
    }

    /// <summary>
    /// 扫描可用网络。
    ///
    /// 耗时长（30-90 秒），只在用户主动触发时调用。
    /// </summary>
    public List<ScannedNetwork> Scan(int timeoutMs = 90000)
    {
        var list = new List<ScannedNetwork>();

        var r = _at.Send("AT+COPS=?", timeoutMs);
        if (!r.Ok) return list;

        foreach (var line in r.Lines)
        {
            // 格式：(<stat>,<long_alphanum>,<short_alphanum>,<numeric>,[<act>])
            if (!line.Contains("(") || !line.Contains(")")) continue;

            foreach (var item in SplitParenItems(line))
            {
                var net = ParseScannedItem(item);
                if (net is not null) list.Add(net);
            }
        }

        return list;
    }

    /// <summary>把 "(0,\"CHINA MOBILE\",\"CMCC\",\"46000\",7)" 拆成多个 item。</summary>
    private static List<string> SplitParenItems(string line)
    {
        var result = new List<string>();
        var depth = 0;
        var cur = new System.Text.StringBuilder();

        foreach (var ch in line)
        {
            if (ch == '(')
            {
                depth++;
                if (depth == 1) { cur.Clear(); continue; }
            }
            else if (ch == ')')
            {
                depth--;
                if (depth == 0) { result.Add(cur.ToString()); continue; }
            }

            if (depth >= 1) cur.Append(ch);
        }

        return result;
    }

    private static ScannedNetwork? ParseScannedItem(string item)
    {
        var parts = item.Split(',');

        if (parts.Length < 4) return null;

        if (!int.TryParse(parts[0].Trim(), out var stat)) return null;

        var longName = parts[1].Trim().Trim('"');
        var shortName = parts[2].Trim().Trim('"');
        var numeric = parts[3].Trim().Trim('"');

        int act = 0;
        if (parts.Length > 4)
            int.TryParse(parts[4].Trim(), out act);

        // 复用 NetworkScanResult.cs 里已有的 ScannedNetwork record
        // 参数顺序：Plmn, AlphaName, ShortName, Status, IsCurrent
        _ = act;   // 现有 record 不含接入技术，先丢弃
        return new ScannedNetwork(
            Plmn: numeric,
            AlphaName: longName,
            ShortName: string.IsNullOrEmpty(shortName) ? longName : shortName,
            Status: stat,
            IsCurrent: stat == 2);
    }
}

/// <summary>AT+COPS? 的当前状态。</summary>
public sealed class CopsStatus
{
    /// <summary>选择模式：0=自动 1=手动 4=手动/自动。</summary>
    public int Mode { get; set; }

    public int Format { get; set; }

    /// <summary>当前运营商名称或 PLMN。</summary>
    public string Operator { get; set; } = "";

    /// <summary>接入技术：7=LTE 等。</summary>
    public int AccessTechnology { get; set; }

    public bool IsAutomatic => Mode == 0;
}
