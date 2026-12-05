using System.Collections.Generic;

namespace SmsatBox.Core.Modem;

/// <summary>
/// APN 配置管理。
///
/// ══════════════════════════════════════════════════════════════
///  背景
/// ══════════════════════════════════════════════════════════════
///
/// 模组出厂时从运营商自动获取 APN，通常够用。
/// 但有些场景必须手动配：
///   · 物联网卡需要专用 APN（如 cmiot、unim2m）
///   · 换了 MVNO 卡，自动下发的不对
///   · 彩信需要独立的 APN（连 MMSC 用）
///
/// 实测确认 ML307A 支持 AT+CGDCONT 读写（见阶段0报告）：
///   AT+CGDCONT?  → +CGDCONT: 1,"IPV4V6","3gnet.MNC001.MCC460.GPRS",,0,0,,,,
///   AT+CGDCONT=1,"IP","你的APN"
///
/// 注意：CGDCONT 的 cid 有区分：
///   cid=1  一般是互联网 APN
///   cid=8  通常是 IMS APN（VoLTE 用）
///   彩信通常要单独的 cid（如 cid=3）
/// </summary>
public sealed class ApnManager
{
    private readonly Atv.AtChannel _at;

    public ApnManager(Atv.AtChannel at) => _at = at;

    /// <summary>读取当前所有 PDP 上下文配置。</summary>
    public List<ApnContext> ReadAll()
    {
        var list = new List<ApnContext>();

        var r = _at.Send("AT+CGDCONT?", 2500);
        if (!r.Ok) return list;

        foreach (var line in r.Lines)
        {
            var ctx = ParseCgdcontLine(line);
            if (ctx is not null) list.Add(ctx);
        }

        return list;
    }

    /// <summary>
    /// 写入自定义 APN。
    /// </summary>
    /// <param name="cid">PDP 上下文 ID，常用 1。</param>
    /// <param name="apn">接入点名称，如 cmnet / 3gnet / cmiot。</param>
    /// <param name="username">鉴权用户名，多数情况为空。</param>
    /// <param name="password">鉴权密码，多数情况为空。</param>
    public (bool Ok, string? Error) Set(int cid, string apn,
        string? username = null, string? password = null)
    {
        if (cid < 1 || cid > 16) return (false, "cid 必须在 1-16 之间");

        if (string.IsNullOrWhiteSpace(apn)) return (false, "APN 不能为空");

        // APN 里有逗号或引号会破坏 AT 命令语法
        if (apn.Contains(',') || apn.Contains('"'))
            return (false, "APN 不能包含逗号或引号");

        var cmd = string.IsNullOrEmpty(username)
            ? $"AT+CGDCONT={cid},\"IP\",\"{apn}\""
            : $"AT+CGDCONT={cid},\"IP\",\"{apn}\",\"{username}\",\"{password}\"";

        var r = _at.Send(cmd, 3000);

        return r.Ok
            ? (true, null)
            : (false, r.Error ?? "写入失败");
    }

    /// <summary>
    /// 激活 / 去激活指定 PDP 上下文。
    ///
    /// 改完 APN 后需要重新激活才生效。
    /// </summary>
    public bool SetActive(int cid, bool active)
    {
        var r = _at.Send($"AT+CGACT={(active ? 1 : 0)},{cid}", 5000);
        return r.Ok;
    }

    /// <summary>查询 PDP 激活状态。</summary>
    public List<(int Cid, bool Active)> ReadActive()
    {
        var list = new List<(int, bool)>();

        var r = _at.Send("AT+CGACT?", 2500);
        if (!r.Ok) return list;

        foreach (var line in r.Lines)
        {
            // 格式：+CGACT: <cid>,<state>
            if (!line.StartsWith("+CGACT:", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = line["+CGACT:".Length..].Split(',');
            if (parts.Length < 2) continue;

            if (int.TryParse(parts[0].Trim(), out var cid) &&
                int.TryParse(parts[1].Trim(), out var st))
                list.Add((cid, st != 0));
        }

        return list;
    }

    /// <summary>
    /// 解析一行 +CGDCONT 响应。
    ///
    /// 格式：+CGDCONT: <cid>,"<PDP_type>","<APN>",["<addr>",[d_comp,[h_comp]]]
    /// 例：  +CGDCONT: 1,"IPV4V6","3gnet.MNC001.MCC460.GPRS",,0,0,,,,
    /// </summary>
    private static ApnContext? ParseCgdcontLine(string line)
    {
        if (!line.StartsWith("+CGDCONT:", StringComparison.OrdinalIgnoreCase))
            return null;

        var rest = line["+CGDCONT:".Length..];
        var fields = SplitRespectingQuotes(rest);

        if (fields.Count < 3) return null;

        if (!int.TryParse(fields[0].Trim(), out var cid)) return null;

        return new ApnContext
        {
            Cid = cid,
            PdpType = Unquote(fields[1]),
            Apn = Unquote(fields[2])
        };
    }

    /// <summary>
    /// 按逗号分割，但不切分引号内的逗号。
    /// </summary>
    private static List<string> SplitRespectingQuotes(string s)
    {
        var result = new List<string>();
        var cur = new System.Text.StringBuilder();
        var inQuote = false;

        foreach (var ch in s)
        {
            if (ch == '"') { inQuote = !inQuote; cur.Append(ch); continue; }

            if (ch == ',' && !inQuote)
            {
                result.Add(cur.ToString());
                cur.Clear();
                continue;
            }

            cur.Append(ch);
        }

        result.Add(cur.ToString());
        return result;
    }

    private static string Unquote(string s) => s.Trim().Trim('"');
}

/// <summary>一个 PDP 上下文配置。</summary>
public sealed class ApnContext
{
    /// <summary>上下文 ID（1-16）。</summary>
    public int Cid { get; set; }

    /// <summary>PDP 类型：IP / IPV6 / IPV4V6。</summary>
    public string PdpType { get; set; } = "";

    /// <summary>接入点名。</summary>
    public string Apn { get; set; } = "";

    public override string ToString() => $"cid={Cid}  {PdpType}  {Apn}";
}
