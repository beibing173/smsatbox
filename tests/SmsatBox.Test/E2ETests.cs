using System.Collections.Generic;
using System.Linq;
using SmsatBox.Core.Atv;
using SmsatBox.Core.Call;
using SmsatBox.Core.Contacts;
using SmsatBox.Core.Modem;
using SmsatBox.Core.Pdu;
using SmsatBox.Core.Storage;

namespace SmsatBox.Test;

/// <summary>
/// 端到端链路测试：用假串口模拟模组，验证「URC 到达 → 解析 → 入库」全程。
///
/// 这一组测试解决的是昨晚遗留的空白：
/// 真实 SIM 卡的短信业务被运营商限制（+CMS ERROR 332），
/// 导致「收短信」这条链路从未被真正跑通验证过。
/// </summary>
internal static class E2ETests
{
    public static void Run(Action<string, bool, string?> check, Action<string> section)
    {
        section("端到端：收短信全链路");
        TestReceiveSms(check);

        section("端到端：长短信拼接");
        TestMultipartSms(check);

        section("端到端：来电判定");
        TestIncomingCall(check);

        section("端到端：AT 交互健壮性");
        TestAtRobustness(check);
    }

    // ------------------------------------------------------------------

    private static void TestReceiveSms(Action<string, bool, string?> check)
    {
        var fake = new FakeModemTransport();
        // SIM 卡里预置一条中文短信
        fake.SimStorage[1] = BuildDeliverPdu("13800138000", "你好，这是一条测试短信", 0x08);

        using var at = new AtChannel(fake);
        var received = new Sink<ModemSms>();

        using var modem = new ModemController(at);
        modem.SmsReceived += (_, e) => received.Add(e.Sms);

        at.Open();
        var ok = modem.Connect(autoRecoverVoice: false);

        check("模组连接成功", ok, modem.State.ToString());

        // 模拟模组推送 +CMTI 提示
        fake.InjectUrc("+CMTI: \"SM\",1");

        // 等后台线程处理完
        WaitUntil(() => received.Count > 0, 4000);

        check("收到短信事件", received.Count == 1, $"实际 {received.Count} 条");

        if (received.Count > 0)
        {
            var sms = received.FirstOrDefault()!;
            check("中文内容正确", sms.Content == "你好，这是一条测试短信", sms.Content);
            check("发送方正确", sms.Number.Contains("13800138000"), sms.Number);
        }

        // 验证读完会删除，避免 SIM 塞满
        check("读后删除短信", fake.Commands.Any(c => c.StartsWith("AT+CMGD=")), null);
    }

    private static void TestMultipartSms(Action<string, bool, string?> check)
    {
        var fake = new FakeModemTransport();

        // 构造 2 段长短信（每段带 UDH）
        var part1 = BuildDeliverPdu("13900139000", "第一部分内容", 0x08, concatRef: 7, total: 2, seq: 1);
        var part2 = BuildDeliverPdu("13900139000", "第二部分内容", 0x08, concatRef: 7, total: 2, seq: 2);

        using var at = new AtChannel(fake);
        var received = new Sink<ModemSms>();

        using var modem = new ModemController(at);
        modem.SmsReceived += (_, e) => received.Add(e.Sms);

        at.Open();

        // 注意：先连接、后放短信。
        // 如果先塞进 SimStorage，Connect() 里的 DrainPendingSms 会在开机时
        // 就把两条读出来拼好 —— 那是正确行为，但会干扰本测试的时序断言。
        modem.Connect(autoRecoverVoice: false);

        // 连接完成后再放进 SIM 存储，模拟「运行期间收到新短信」
        fake.SimStorage[1] = part1;
        fake.SimStorage[2] = part2;

        check("连接时不误报短信", received.Count == 0, $"已有 {received.Count} 条");

        // 两段先后到达
        fake.InjectUrc("+CMTI: \"SM\",1");
        WaitUntil(() => fake.HasCommand("AT+CMGR=1"), 3000);
        Thread.Sleep(300);

        check("第 1 段不触发事件", received.Count == 0, $"已有 {received.Count} 条");

        fake.InjectUrc("+CMTI: \"SM\",2");
        WaitUntil(() => fake.HasCommand("AT+CMGR=2"), 3000);
        Thread.Sleep(500);

        WaitUntil(() => received.Count > 0, 3000);

        check("拼接后触发一次", received.Count == 1, $"实际 {received.Count} 次");

        if (received.Count > 0)
        {
            var sms = received.FirstOrDefault()!;
            check("长短信内容拼接正确",
                sms.Content == "第一部分内容第二部分内容", sms.Content);
        }
    }

    private static void TestIncomingCall(Action<string, bool, string?> check)
    {
        var fake = new FakeModemTransport();

        using var at = new AtChannel(fake);
        using var modem = new ModemController(at);

        var finals = new Sink<CallRecord>();
        modem.CallChanged += (_, e) => { if (e.IsFinal) finals.Add(e.Record); };

        at.Open();
        modem.Connect(autoRecoverVoice: false);

        // 完整来电序列：振铃 → 号码 → 对方挂断
        fake.InjectUrc("RING");
        Thread.Sleep(200);
        fake.InjectUrc("+CLIP: \"+8613800138000\",145");
        Thread.Sleep(1200);                    // 响铃超过 1 秒
        fake.InjectUrc("NO CARRIER");

        WaitUntil(() => finals.Count > 0, 4000);

        check("来电产生最终记录", finals.Count == 1, $"实际 {finals.Count} 条");

        if (finals.Count > 0)
        {
            var call = finals.FirstOrDefault()!;
            check("判定为未接来电", call.Outcome == CallOutcome.Missed, call.Outcome.ToString());
            check("号码提取正确", call.Number.Contains("13800138000"), call.Number);
            check("有振铃时长", call.RingDuration is not null,
                call.RingDuration?.TotalSeconds.ToString("F1"));
        }

        // 第二轮：+CRING 扩展振铃形式
        finals.Clear();
        fake.InjectUrc("+CRING: VOICE");
        Thread.Sleep(200);
        fake.InjectUrc("+CLIP: \"13900139000\",145");
        Thread.Sleep(1200);
        fake.InjectUrc("+CEND: 0");

        WaitUntil(() => finals.Count > 0, 4000);
        check("+CRING/+CEND 也能识别", finals.Count == 1, $"实际 {finals.Count}");
    }

    private static void TestAtRobustness(Action<string, bool, string?> check)
    {
        var fake = new FakeModemTransport();
        using var at = new AtChannel(fake);
        at.Open();

        // 1) 正常命令
        check("普通命令成功", at.Send("AT", 1500).Ok, null);

        // 2) 命令期间插入 URC，不应污染响应
        var task = System.Threading.Tasks.Task.Run(() => at.Send("AT+CSQ", 2000));
        Thread.Sleep(30);
        fake.InjectUrc("+CMTI: \"SM\",5");
        var r = task.Result;

        check("URC 不污染响应", r.Ok && r.Text.Contains("+CSQ"), r.Text);

        // 3) ERROR 要正确识别
        var err = at.Send("ATD10086;", 2000);
        check("识别 ERROR", !err.Ok && err.Error?.Contains("ERROR") == true, err.Error);

        // 4) 回声抑制（模组把命令原样吐回）
        fake.Push("\r\nAT+CGMM\r\n\r\nML307A\r\n\r\nOK\r\n");
        var echo = at.Send("AT+CGMM", 2000);
        check("回声不干扰解析", echo.Ok && echo.Text.Contains("ML307A"), echo.Text);
    }

    // ------------------------------------------------------------------

    private static void WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            bool ok;
            // 条件里可能枚举被后台线程改写的集合，异常时当作「还没满足」继续等
            try { ok = condition(); }
            catch (InvalidOperationException) { ok = false; }

            if (ok) return;
            Thread.Sleep(30);
        }
    }

    /// <summary>
    /// 线程安全的事件收集器。
    ///
    /// ModemController 的事件在 URC 工作线程上触发，
    /// 直接往 List 里塞、同时在测试线程读，会撞 "Collection was modified"。
    /// </summary>
    private sealed class Sink<T>
    {
        private readonly List<T> _items = new();

        public void Add(T item) { lock (_items) _items.Add(item); }

        public int Count { get { lock (_items) return _items.Count; } }

        public List<T> Snapshot() { lock (_items) return new List<T>(_items); }

        public T? FirstOrDefault() { lock (_items) return _items.Count > 0 ? _items[0] : default; }

        public void Clear() { lock (_items) _items.Clear(); }
    }

    /// <summary>
    /// 构造 SMS-DELIVER PDU。
    /// 可选 UDH，用于测试长短信拼接。
    /// </summary>
    private static string BuildDeliverPdu(
        string sender, string text, byte dcs,
        int? concatRef = null, int total = 1, int seq = 1)
    {
        var digits = new string(sender.Where(char.IsDigit).ToArray());
        var bcd = new List<byte>();

        for (var i = 0; i < digits.Length; i += 2)
        {
            var lo = (byte)(digits[i] - '0');
            var hi = i + 1 < digits.Length ? (byte)(digits[i + 1] - '0') : (byte)0x0F;
            bcd.Add((byte)((hi << 4) | lo));
        }

        var hasUdh = concatRef is not null;
        var firstOctet = (byte)(0x04 | (hasUdh ? 0x40 : 0x00));

        var data = new List<byte>
        {
            0x00,                        // SMSC 长度 0
            firstOctet,                  // SMS-DELIVER（有 UDH 时置 UDHI 位）
            (byte)digits.Length,         // 发送方位数
            0x91                         // 国际号码
        };

        data.AddRange(bcd);
        data.Add(0x00);                  // PID
        data.Add(dcs);                   // DCS

        // SCTS 时间戳（7 字节）
        var now = DateTime.Now;
        static byte Sw(int v) => (byte)(((v % 10) << 4) | (v / 10));
        data.Add(Sw(now.Year % 100));
        data.Add(Sw(now.Month));
        data.Add(Sw(now.Day));
        data.Add(Sw(now.Hour));
        data.Add(Sw(now.Minute));
        data.Add(Sw(now.Second));
        data.Add(0x08);

        // 用户数据
        var ud = new List<byte>();

        if (hasUdh)
        {
            ud.Add(0x05);                // UDHL
            ud.Add(0x00);                // IEI：concat
            ud.Add(0x03);                // IEDL
            ud.Add((byte)concatRef!.Value);
            ud.Add((byte)total);
            ud.Add((byte)seq);
        }

        if (dcs == 0x08)
        {
            foreach (var c in text)
            {
                ud.Add((byte)(c >> 8));
                ud.Add((byte)(c & 0xFF));
            }
            data.Add((byte)ud.Count);    // UDL
        }
        else
        {
            var septets = Gsm7Bit.ToSeptets(text);
            var packed = hasUdh
                ? PackWithUdh(ud, septets)
                : Gsm7Bit.Pack(septets);

            var udl = hasUdh
                ? (ud.Count * 8 + 6) / 7 + septets.Count
                : septets.Count;

            data.Add((byte)udl);
            data.AddRange(packed);
            return Convert.ToHexString(data.ToArray()).ToUpperInvariant();
        }

        data.AddRange(ud);
        return Convert.ToHexString(data.ToArray()).ToUpperInvariant();
    }

    /// <summary>UDH + 7bit 正文打包（与 SmsPduCodec 内部实现保持一致）。</summary>
    private static byte[] PackWithUdh(List<byte> udh, List<byte> septets)
    {
        var udhSeptets = (udh.Count * 8 + 6) / 7;
        var totalSeptets = udhSeptets + septets.Count;
        var octets = new byte[(totalSeptets * 7 + 7) / 8];

        var bit = 0;
        foreach (var b in udh)
        {
            for (var k = 0; k < 8; k++, bit++)
            {
                if ((b & (1 << k)) == 0) continue;
                var idx = bit >> 3;
                if (idx < octets.Length) octets[idx] |= (byte)(1 << (bit & 7));
            }
        }

        bit = udhSeptets * 7;
        foreach (var s in septets)
        {
            var v = s & 0x7F;
            for (var k = 0; k < 7; k++, bit++)
            {
                if ((v & (1 << k)) == 0) continue;
                var idx = bit >> 3;
                if (idx < octets.Length) octets[idx] |= (byte)(1 << (bit & 7));
            }
        }

        return octets;
    }
}
