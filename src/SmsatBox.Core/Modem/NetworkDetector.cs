using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Modem;

/// <summary>
/// 四网检测器（移动 / 联通 / 电信 / 广电）：
/// 一次调用拿到「这张卡是谁的 + 周围有哪些网 + 能不能打电话」。
///
/// 实测要点（ML307A + 联通卡验证过）：
///   AT+COPS=?  扫描要 30-60 秒，不能频繁调用，只在用户手动触发时扫。
///   AT+CREG?   stat=6 表示「仅短信」，说明语音域没起来 —— 必须自动复位网络。
/// </summary>
public sealed class NetworkDetector
{
    private readonly Atv.AtChannel _at;

    public NetworkDetector(Atv.AtChannel at) => _at = at;

    /// <summary>
    /// 快速查询（不扫描，1 秒内返回）。
    /// 拿到当前卡、注册状态、信号。
    /// </summary>
    public NetworkScanResult Quick()
    {
        var imsi = _at.Send("AT+CIMI", 2000).ValueOf("+CIMI");

        // IMSI 可能不带 + 前缀返回，取第一行纯数字
        if (string.IsNullOrWhiteSpace(imsi))
        {
            var r = _at.Send("AT+CIMI", 2000);
            imsi = r.Lines.FirstOrDefault(l => l.All(char.IsDigit) && l.Length >= 6);
        }

        var cops = _at.Send("AT+COPS?", 3000);
        var copsVal = cops.ValueOf("+COPS");
        var (plmn, alpha) = ParseCops(copsVal);

        // 注册状态取多个来源里「最好」的一个。
        // 有些固件只更新 +CEREG 而不更新 +CREG，单看一个会误判成未知。
        var regStatus = ReadBestRegistration();

        var csq = _at.Send("AT+CSQ", 2000);
        var signal = ParseCsq(csq.ValueOf("+CSQ"));

        var carrier = CarrierLookup.FromImsi(imsi);
        if (carrier.Code.Length < 5 && plmn.Length >= 5)
            carrier = CarrierInfo.FromPlmn(plmn);

        return new NetworkScanResult
        {
            SimCarrier = carrier,
            CurrentPlmn = plmn,
            Registration = regStatus,
            Signal = signal,
            Networks = plmn.Length >= 5 && regStatus is not (
                    RegistrationStatus.NotRegistered or RegistrationStatus.Unknown)
                ? new[] { new ScannedNetwork(plmn, alpha, carrier.ShortName, 2, true) }
                : Array.Empty<ScannedNetwork>()
        };
    }

    /// <summary>
    /// 从 +CREG / +CGREG / +CEREG 里取表达能力最完整的注册状态。
    ///
    /// 优先级（数字越大越具体）：
    ///   11（CS+PS 都有） > 1（已注册本地） > 5（漫游） > 9/10（单域）
    ///   > 6/7/12（仅短信） > 2（搜网中） > 0（未注册） > 4（未知）
    /// </summary>
    private RegistrationStatus ReadBestRegistration()
    {
        var candidates = new List<RegistrationStatus>();

        foreach (var cmd in new[] { "AT+CREG?", "AT+CGREG?", "AT+CEREG?" })
        {
            var r = _at.Send(cmd, 2000);
            if (!r.Ok) continue;

            var val = r.ValueOf(cmd.StartsWith("AT+CREG") ? "+CREG"
                : cmd.StartsWith("AT+CGREG") ? "+CGREG" : "+CEREG");
            if (val is null) continue;

            var s = ParseCreg(val);
            if (s != RegistrationStatus.Unknown) candidates.Add(s);
        }

        if (candidates.Count == 0) return RegistrationStatus.Unknown;

        return candidates.OrderByDescending(Score).First();
    }

    /// <summary>注册状态的「具体程度」打分，越大越优先。</summary>
    private static int Score(RegistrationStatus s) => s switch
    {
        RegistrationStatus.RegisteredCsPs => 100,
        RegistrationStatus.RegisteredCsPsRoaming => 99,
        RegistrationStatus.RegisteredHome => 90,
        RegistrationStatus.RegisteredRoaming => 89,
        RegistrationStatus.RegisteredCsOnly => 80,
        RegistrationStatus.RegisteredPsOnly => 79,
        RegistrationStatus.RegisteredCsOnlyRoaming => 78,
        RegistrationStatus.RegisteredPsOnlyRoaming => 77,
        RegistrationStatus.SmsOnlyHome => 60,
        RegistrationStatus.SmsOnlyRoaming => 59,
        RegistrationStatus.SmsOnly => 58,
        RegistrationStatus.EmergencyOnly => 40,
        RegistrationStatus.Searching => 20,
        RegistrationStatus.NotRegistered => 10,
        _ => 0
    };

    /// <summary>
    /// 完整扫描（30-60 秒）。会枚举周围所有可见网络。
    /// </summary>
    public NetworkScanResult Scan(int timeoutMs = 90000)
    {
        var quick = Quick();

        var r = _at.Send("AT+COPS=?", timeoutMs);

        var networks = new List<ScannedNetwork>();

        foreach (var line in r.Lines)
        {
            if (!line.StartsWith("+COPS:", StringComparison.OrdinalIgnoreCase)) continue;
            networks.AddRange(ParseNetworkList(line));
        }

        // 把当前网络标出来
        for (var i = 0; i < networks.Count; i++)
        {
            if (networks[i].Plmn == quick.CurrentPlmn && !networks[i].IsCurrent)
                networks[i] = networks[i] with { IsCurrent = true };
        }

        return new NetworkScanResult
        {
            SimCarrier = quick.SimCarrier,
            CurrentPlmn = quick.CurrentPlmn,
            Registration = quick.Registration,
            Signal = quick.Signal,
            Networks = networks
        };
    }

    /// <summary>
    /// 修复「仅短信」状态。
    ///
    /// 实测：模组开机后首次注册可能只拿到 SMS 域，
    /// 表现为 +CREG stat=6，此时拨号直接 ERROR。
    /// 执行一次 CFUN 循环复位网络后 WORKS（隔离测试里 2.6 秒就恢复，
    /// 且拿到 +CREG 1,11 = 语音域已起）。
    ///
    /// 关键细节：
    ///   · CFUN 复位会触发 URC 洪泛（+CPIN READY / +CREG / +CEREG），
    ///     必须在后续命令前排空，否则污染响应解析。
    ///   · 复位后模组短暂不响应，必须用短超时反复探活，
    ///     不能拿一个长超时的 CREG 查询干等。
    /// </summary>
    /// <param name="waitSeconds">复位后等待重注册的秒数。</param>
    public bool RecoverIfSmsOnly(int waitSeconds = 25)
    {
        // 进入前先把串口彻底清干净。
        // 上一步 ReadIdentity() 跑了十几条命令，很可能有 URC 残留，
        // 不清掉的话会和 CFUN 的响应搅在一起。
        _at.Drain(400, 4000);

        var creg = _at.Send("AT+CREG?", 3000);
        var status = ParseCreg(creg.ValueOf("+CREG"));

        Progress?.Invoke($"复位前状态：{status}");

        if (status is not (RegistrationStatus.SmsOnlyHome or RegistrationStatus.SmsOnlyRoaming))
            return false;

        Progress?.Invoke("复位网络（CFUN=0）…");
        var r0 = _at.Send("AT+CFUN=0", 8000);
        Progress?.Invoke($"CFUN=0 返回：{(r0.Ok ? "OK" : "失败 " + r0.Error)}");

        Thread.Sleep(2000);
        _at.Drain(300, 5000);

        Progress?.Invoke("重新启用网络（CFUN=1）…");
        var r1 = _at.Send("AT+CFUN=1", 8000);
        Progress?.Invoke($"CFUN=1 返回：{(r1.Ok ? "OK" : "失败 " + r1.Error)}");

        _at.Drain(500, 8000);

        // ---- 先探活，确认模组真的能收命令 ----
        Progress?.Invoke("等待模组恢复…");

        var alive = false;
        for (var i = 0; i < 15; i++)
        {
            if (_at.Send("AT", 1500).Ok) { alive = true; break; }
            Thread.Sleep(1000);
        }

        if (!alive)
        {
            Progress?.Invoke("模组无响应，复位失败");
            return false;
        }

        // ---- 再等注册状态 ----
        Progress?.Invoke($"等待重新注册（最多 {waitSeconds} 秒）…");

        var deadline = DateTime.UtcNow.AddSeconds(waitSeconds);

        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1500);

            var r = _at.Send("AT+CREG?", 3000);
            var s = ParseCreg(r.ValueOf("+CREG"));

            if (s is RegistrationStatus.RegisteredHome or RegistrationStatus.RegisteredRoaming)
            {
                Progress?.Invoke("网络已恢复，语音可用");
                return true;
            }

            if (s == RegistrationStatus.Searching)
                Progress?.Invoke("仍在搜网…");
        }

        Progress?.Invoke("超时：语音仍不可用");
        return false;
    }

    /// <summary>进度提示（复位网络需要十几秒，必须让上层能显示出来）。</summary>
    public event Action<string>? Progress;

    // ------------------------------------------------------------------ 解析

    private static (string Plmn, string Alpha) ParseCops(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return ("", "");

        // +COPS: 0,2,"46000",7  或  +COPS: 0,0,"CHN-UNICOM",7
        var parts = SplitCsv(value);
        if (parts.Count < 3) return ("", "");

        var third = parts[2].Trim('"');
        return third.All(char.IsDigit) && third.Length >= 5
            ? (third, "")
            : ("", third);
    }

    /// <summary>解析 +COPS=? 的网络列表部分。</summary>
    private static IEnumerable<ScannedNetwork> ParseNetworkList(string line)
    {
        // 形如：(2,"CHN-UNICOM","UNICOM","46001",7),(3,"CHN-CT","CT","46011",7)
        var groups = SplitParentheses(line);
        var result = new List<ScannedNetwork>();

        foreach (var g in groups)
        {
            var parts = SplitCsv(g);
            if (parts.Count < 4) continue;

            if (!int.TryParse(parts[0].Trim(), out var status)) continue;

            var alpha = parts[1].Trim('"');
            var shortName = parts.Count > 2 ? parts[2].Trim('"') : "";
            var plmn = parts[3].Trim('"');

            if (plmn.Length < 5) continue;

            result.Add(new ScannedNetwork(plmn, alpha, shortName, status, status == 2));
        }

        return result;
    }

    private static RegistrationStatus ParseCreg(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return RegistrationStatus.Unknown;

        var parts = SplitCsv(value);
        // +CREG: <n>,<stat>[,<lac>,<ci>]  或  +CREG: <stat>
        var statText = parts.Count >= 2 ? parts[1].Trim() : parts[0].Trim();

        // 3GPP 27.007 里 stat 取值 0..15（11 = 已注册，CS/PS 都可用）
        return int.TryParse(statText, out var stat) && stat is >= 0 and <= 15
            ? (RegistrationStatus)stat
            : RegistrationStatus.Unknown;
    }

    private static SignalQuality ParseCsq(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return SignalQuality.Unknown;
        var parts = SplitCsv(value);
        return int.TryParse(parts[0].Trim(), out var csq)
            ? SignalQuality.FromCsq(csq)
            : SignalQuality.Unknown;
    }

    /// <summary>按逗号切分，忽略引号内的逗号。</summary>
    private static List<string> SplitCsv(string s)
    {
        var result = new List<string>();
        var buf = new System.Text.StringBuilder();
        var inQuotes = false;

        foreach (var c in s)
        {
            if (c == '"') { inQuotes = !inQuotes; buf.Append(c); }
            else if (c == ',' && !inQuotes) { result.Add(buf.ToString()); buf.Clear(); }
            else buf.Append(c);
        }

        if (buf.Length > 0) result.Add(buf.ToString());
        return result;
    }

    /// <summary>从 +COPS=? 那一行里拆出所有 ( ... ) 分组。</summary>
    private static List<string> SplitParentheses(string line)
    {
        var result = new List<string>();
        var depth = 0;
        var buf = new System.Text.StringBuilder();

        foreach (var c in line)
        {
            if (c == '(')
            {
                depth++;
                if (depth == 1) { buf.Clear(); continue; }
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0) { result.Add(buf.ToString()); continue; }
            }

            if (depth >= 1) buf.Append(c);
        }

        return result;
    }
}
