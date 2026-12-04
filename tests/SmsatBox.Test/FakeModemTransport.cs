using System.Collections.Generic;
using System.Text;

namespace SmsatBox.Test;

/// <summary>
/// 假串口：模拟一台 ML307A 模组。
///
/// 用途：让「收短信 / 来电判定 / 长短信拼接 / 去重」这些链路
/// 能脱离真实 SIM 卡做端到端验证。
///
/// 真实硬件上短信业务被运营商限制时（+CMS ERROR 332），
/// 唯一能验证代码是否正确的手段就是它。
/// </summary>
internal sealed class FakeModemTransport : SmsatBox.Core.Atv.ISerialTransport
{
    private readonly Queue<byte> _out = new();
    private readonly object _gate = new();

    /// <summary>
    /// 记录收到的命令。
    ///
    /// 注意线程安全：这个列表会被读线程（AtChannel）写入，
    /// 同时被测试线程枚举（断言「有没有发 AT+CMGR」）。
    /// 不加锁枚举会抛 "Collection was modified"。
    /// 所有读写都必须走 <see cref="Commands"/> 的快照属性。
    /// </summary>
    private readonly List<string> _commands = new();

    private readonly object _cmdGate = new();

    /// <summary>命令快照（安全枚举用）。</summary>
    public List<string> Commands
    {
        get { lock (_cmdGate) return new List<string>(_commands); }
    }

    /// <summary>某前缀的命令计数。</summary>
    public int CountCommands(string prefix)
    {
        lock (_cmdGate) return _commands.Count(c => c.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>是否存在某条命令。</summary>
    public bool HasCommand(string exact)
    {
        lock (_cmdGate) return _commands.Contains(exact);
    }

    /// <summary>SIM 卡里待读的短信：索引 → PDU。</summary>
    public Dictionary<int, string> SimStorage { get; } = new();

    /// <summary>当前 PDU 模式（CMGF=0）还是文本模式。</summary>
    public bool PduMode { get; private set; }

    public string PortName => "FAKE";
    public bool IsOpen { get; private set; }

    public void Open() => IsOpen = true;
    public void Close() => IsOpen = false;
    public void Dispose() => IsOpen = false;

    /// <summary>把一段文本塞进「模组 → 主机」方向。</summary>
    public void Push(string data)
    {
        lock (_gate)
        {
            foreach (var b in Encoding.Latin1.GetBytes(data)) _out.Enqueue(b);
        }
    }

    /// <summary>从外部注入一条 URC（模拟短信到达 / 来电振铃）。</summary>
    public void InjectUrc(string line) => Push("\r\n" + line + "\r\n");

    public void Write(string data)
    {
        var cmd = data.TrimEnd('\r', '\n');

        // 交互式正文（不含 AT 前缀）直接当数据吞掉
        if (!cmd.StartsWith("AT", StringComparison.OrdinalIgnoreCase))
        {
            if (cmd.Contains('\u001A'))
                Push("\r\n+CMGS: 42\r\n\r\nOK\r\n");
            return;
        }

        lock (_cmdGate) _commands.Add(cmd);

        var reply = BuildReply(cmd);
        if (reply is not null) Push(reply);
    }

    private string? BuildReply(string cmd)
    {
        var c = cmd.ToUpperInvariant();

        // ---- 基础 ----
        if (c == "AT") return "\r\nOK\r\n";
        if (c == "ATE0") return "\r\nOK\r\n";
        if (c.StartsWith("AT+CMEE")) return "\r\nOK\r\n";

        // ---- 短信模式 ----
        if (c == "AT+CMGF?") return $"\r\n+CMGF: {(PduMode ? 0 : 1)}\r\n\r\nOK\r\n";
        if (c == "AT+CMGF=0") { PduMode = true; return "\r\nOK\r\n"; }
        if (c == "AT+CMGF=1") { PduMode = false; return "\r\nOK\r\n"; }

        // ---- URC 配置 ----
        if (c.StartsWith("AT+CNMI")) return "\r\nOK\r\n";
        if (c.StartsWith("AT+CLIP=")) return "\r\nOK\r\n";
        if (c.StartsWith("AT+CRC=")) return "\r\nOK\r\n";
        if (c.StartsWith("AT+CPMS=")) return "\r\nOK\r\n";

        // ---- 身份 ----
        if (c == "AT+CGMM") return "\r\nML307A\r\n\r\nOK\r\n";
        if (c == "AT+CGMI") return "\r\nCMCC\r\n\r\nOK\r\n";
        if (c == "AT+CGMR") return "\r\nML307A-DSLN-MTSH1S00\r\n\r\nOK\r\n";
        if (c == "AT+GSN") return "\r\n20209M0023561M112367\r\n\r\nOK\r\n";
        if (c == "AT+CIMI") return "\r\n460088136801060\r\n\r\nOK\r\n";
        if (c == "AT+MCCID") return "\r\n+MCCID: 89860811022480031060\r\n\r\nOK\r\n";
        if (c == "AT+MEID?") return "\r\n+MEID: 022403FFFFF483701677\r\n\r\nOK\r\n";
        if (c == "AT+CPIN?") return "\r\n+CPIN: READY\r\n\r\nOK\r\n";
        if (c == "AT+CSCA?") return "\r\n+CSCA: \"+8613800100569\",145\r\n\r\nOK\r\n";
        if (c == "AT+CNUM") return "\r\nOK\r\n";

        // ---- 网络 ----
        if (c == "AT+CSQ") return "\r\n+CSQ: 25,99\r\n\r\nOK\r\n";
        if (c == "AT+CREG?") return "\r\n+CREG: 1,6\r\n\r\nOK\r\n";
        if (c == "AT+CEREG?") return "\r\n+CEREG: 2,1,\"32DB\",\"0A45B6C5\",7\r\n\r\nOK\r\n";
        if (c == "AT+COPS?") return "\r\n+COPS: 0,2,\"46000\",7\r\n\r\nOK\r\n";
        if (c.StartsWith("AT+COPS=")) return "\r\nOK\r\n";

        // ---- 存储 ----
        if (c == "AT+CPMS?")
        {
            var used = SimStorage.Count;
            return $"\r\n+CPMS: \"SM\",{used},50,\"SM\",{used},50,\"SM\",{used},50\r\n\r\nOK\r\n";
        }

        // ---- 读短信 ----
        if (c.StartsWith("AT+CMGR="))
        {
            var idxText = c["AT+CMGR=".Length..].Trim();
            if (!int.TryParse(idxText, out var idx) || !SimStorage.TryGetValue(idx, out var pdu))
                return "\r\n+CME ERROR: 21\r\n";

            // +CMGR 的 stat 字段：0=UNREAD 1=READ
            return $"\r\n+CMGR: 0,,{pdu.Length / 2 - 1}\r\n{pdu}\r\n\r\nOK\r\n";
        }

        if (c.StartsWith("AT+CMGD=")) return "\r\nOK\r\n";

        if (c.StartsWith("AT+CMGL="))
        {
            var sb = new StringBuilder();
            foreach (var kv in SimStorage)
                sb.Append($"\r\n+CMGL: {kv.Key},0,,{kv.Value.Length / 2 - 1}\r\n{kv.Value}");
            sb.Append("\r\n\r\nOK\r\n");
            return sb.ToString();
        }

        // ---- 发送 ----
        if (c.StartsWith("AT+CMGS=")) return "\r\n> ";
        if (c.StartsWith("AT+CMGS ")) return "\r\n> ";

        // ---- 通话 ----
        if (c == "AT+CLCC") return "\r\nOK\r\n";
        if (c == "ATA") return "\r\nOK\r\n";
        if (c == "AT+CHUP" || c == "ATH") return "\r\nOK\r\n";
        if (c.StartsWith("ATD")) return "\r\nERROR\r\n";

        return "\r\nOK\r\n";
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        Thread.Sleep(10);

        lock (_gate)
        {
            if (_out.Count == 0) throw new TimeoutException();
            var n = Math.Min(count, _out.Count);
            for (var i = 0; i < n; i++) buffer[offset + i] = _out.Dequeue();
            return n;
        }
    }
}
