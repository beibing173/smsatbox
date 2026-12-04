using System.Text;
using SmsatBox.Core.Atv;
using SmsatBox.Core.Contacts;
using SmsatBox.Core.Modem;
using SmsatBox.Core.Pdu;
using SmsatBox.Core.Storage;
using SmsatBox.Core.Call;

namespace SmsatBox.Test;

internal static class Program
{
    private static int _pass;
    private static int _fail;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
        Console.WriteLine("║  SMSATBOX 核心库验证                                      ║");
        Console.WriteLine("╚══════════════════════════════════════════════════════════╝");

        TestGsm7Bit();
        TestPduRoundTrip();
        TestMultipart();
        TestPhoneNumber();
        TestContactBook();
        TestBrandLookup();
        TestCodeExtractor();
        TestCallStateMachine();
        TestStorage();
        E2ETests.Run((n, ok, d) => Check(n, ok, d), Section);
        UplinkTests.Run((n, ok, d) => Check(n, ok, d), Section);

        if (!args.Contains("--no-hw")) TestHardware();

        Console.WriteLine();
        Console.WriteLine("══════════════════════════════════════════════════════════");
        Console.WriteLine($"  通过 {_pass}   失败 {_fail}");
        Console.WriteLine("══════════════════════════════════════════════════════════");

        return _fail == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { _pass++; Console.WriteLine($"  ✓ {name}"); }
        else { _fail++; Console.WriteLine($"  ✗ {name}{(detail is null ? "" : "   → " + detail)}"); }
    }

    private static void CheckEqual(string name, string expected, string actual)
        => Check(name, expected == actual, $"期望「{expected}」实际「{actual}」");

    private static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine($"── {title} ──────────────────────────────────");
    }

    // ------------------------------------------------------------------

    private static void TestGsm7Bit()
    {
        Section("GSM 7bit 字符集");

        Check("英文可编码", Gsm7Bit.CanEncode("Hello World"));
        Check("中文不可编码", !Gsm7Bit.CanEncode("你好"));
        Check("€ 号可编码", Gsm7Bit.CanEncode("€100"));

        var text = "Hello, World! 123";
        var septets = Gsm7Bit.ToSeptets(text);
        var packed = Gsm7Bit.Pack(septets);
        var unpacked = Gsm7Bit.Unpack(packed, septets.Count);
        CheckEqual("7bit 往返", text, Gsm7Bit.FromSeptets(unpacked));
    }

    private static void TestPduRoundTrip()
    {
        Section("PDU 编解码");

        var en = SmsPduCodec.Encode("13800138000", "Test message 123");
        Check("英文单条", en.Count == 1, $"产生 {en.Count} 条");
        Check("英文 PDU 非空", en[0].PduHex.Length > 20);

        var zh = SmsPduCodec.Encode("13800138000", "你好世界");
        Check("中文单条", zh.Count == 1);

        // 手工构造一条 DELIVER 验证解码
        // 注意：TOA=0x91 表示国际号码，解码后带 + 前缀是正确的
        var deliver = BuildDeliver("13800138000", "测试中文内容", 0x08);
        var decoded = SmsPduCodec.Decode(deliver);
        CheckEqual("中文解码号码", "+13800138000", decoded.Sender);
        CheckEqual("中文解码内容", "测试中文内容", decoded.Text);

        var deliverEn = BuildDeliver("13900139000", "Hello Test", 0x00);
        var decodedEn = SmsPduCodec.Decode(deliverEn);
        CheckEqual("英文解码内容", "Hello Test", decodedEn.Text);
        CheckEqual("英文解码号码", "+13900139000", decodedEn.Sender);
    }

    private static void TestMultipart()
    {
        Section("长短信分段");

        Check("100 字英文不分段",
            SmsPduCodec.Encode("13800138000", new string('A', 100)).Count == 1);
        Check("200 字英文分 2 段",
            SmsPduCodec.Encode("13800138000", new string('A', 200)).Count == 2);
        Check("100 字中文分 2 段",
            SmsPduCodec.Encode("13800138000", new string('中', 100)).Count == 2);

        var z = SmsPduCodec.Encode("13800138000", new string('中', 100));
        if (z.Count >= 2)
        {
            CheckEqual("第 1 段序号", "1", z[0].Sequence.ToString());
            CheckEqual("第 2 段序号", "2", z[1].Sequence.ToString());
            CheckEqual("总段数", "2", z[0].Total.ToString());
        }
    }

    private static void TestPhoneNumber()
    {
        Section("号码规范化");

        CheckEqual("+86 去除", "13800138000", PhoneNumber.Normalize("+8613800138000"));
        CheckEqual("0086 去除", "13800138000", PhoneNumber.Normalize("008613800138000"));
        CheckEqual("横线", "13800138000", PhoneNumber.Normalize("138-0013-8000"));
        CheckEqual("空格", "13800138000", PhoneNumber.Normalize("138 0013 8000"));

        Check("同号不同写法", PhoneNumber.SameNumber("+8613800138000", "13800138000"));
        Check("不同号不匹配", !PhoneNumber.SameNumber("13800138000", "13900139000"));
        Check("短号不误判", !PhoneNumber.SameNumber("10086", "10010"));
        CheckEqual("脱敏", "138****8000", PhoneNumber.Mask("13800138000"));
    }

    private static void TestContactBook()
    {
        Section("通讯录");

        var book = new ContactBook();
        book.Add(new Contact { Name = "张三", Number = "13800138000", Group = "家人" });
        book.Add(new Contact { Name = "李四", Number = "+8613900139000", Group = "同事" });
        book.Add(new Contact { Name = "客服", Number = "10086" });

        CheckEqual("总数", "3", book.Count.ToString());
        Check("带 +86 匹配", book.Match("+8613800138000")?.Contact.Name == "张三");
        Check("无前缀匹配", book.Match("13800138000")?.Contact.Name == "张三");
        Check("李四匹配", book.Match("13900139000")?.Contact.Name == "李四");
        Check("短号匹配", book.Match("10086")?.Contact.Name == "客服");
        Check("未知号码原样", book.DisplayName("13700137000") == "13700137000");
        Check("未知号码脱敏", book.DisplayName("13700137000", true) == "137****7000");
        Check("按姓名搜索", book.Search("张").Count == 1);

        book.Add(new Contact { Name = "张三改", Number = "13800138000" });
        Check("同号去重", book.Count == 3, $"现在 {book.Count}");
    }

    private static void TestBrandLookup()
    {
        Section("号码品牌识别");

        var cases = new (string N, CarrierBrand E)[]
        {
            ("13800138000", CarrierBrand.Mobile),
            ("+8613800138000", CarrierBrand.Mobile),
            ("15912345678", CarrierBrand.Mobile),
            ("13100001111", CarrierBrand.Unicom),
            ("18612345678", CarrierBrand.Unicom),
            ("13300001111", CarrierBrand.Telecom),
            ("18912345678", CarrierBrand.Telecom),
            ("19200001111", CarrierBrand.Broadnet),
            ("10086", CarrierBrand.Mobile),
            ("10010", CarrierBrand.Unicom),
            ("10000", CarrierBrand.Telecom)
        };

        foreach (var (n, e) in cases)
        {
            var r = NumberBrandLookup.Recognize(n);
            Check($"{n}", r.Brand == e, $"实际 {r.BrandName}");
        }

        Check("138/189 跨网", !NumberBrandLookup.SameNetwork("13800138000", "18912345678"));
        Check("138/139 同网", NumberBrandLookup.SameNetwork("13800138000", "13900139000"));
    }

    private static void TestCodeExtractor()
    {
        Section("验证码提取");

        var cases = new (string Text, string? Expect)[]
        {
            ("【淘宝】验证码123456，5分钟内有效", "123456"),
            ("您的验证码是 8888，请勿泄露", "8888"),
            ("[银行] 动态密码 654321，请勿告知他人", "654321"),
            ("Your verification code is 7890", "7890"),
            ("您的账户余额100元，有效期2026-12-31", null),
            ("订单号 123456789012345 已发货", null)
        };

        foreach (var (text, expect) in cases)
        {
            var got = CodeExtractor.Extract(text);
            Check($"「{Trim(text, 16)}」", got == expect, $"期望 {expect ?? "null"} 实际 {got ?? "null"}");
        }
    }

    private static void TestCallStateMachine()
    {
        Section("来电状态机");

        // 场景 1：响铃 5 秒后对方挂断 → 未接
        var sm = new CallStateMachine(minRingSeconds: 2.0);
        CallOutcome? finalOutcome = null;
        var finalCount = 0;
        sm.Changed += (_, e) => { if (e.IsFinal) { finalOutcome = e.Outcome; finalCount++; } };

        sm.Feed("RING");
        sm.Feed("+CLIP: \"+8613800138000\",145");
        Thread.Sleep(1500);          // 模拟持续响铃
        sm.Feed("NO CARRIER");

        Check("未接判定", finalOutcome == CallOutcome.Missed, $"实际 {finalOutcome}");
        Check("只触发一次最终事件", finalCount == 1, $"实际 {finalCount} 次");

        // 场景 2：立即挂断（<1 秒）→ 对方取消
        var sm2 = new CallStateMachine(minRingSeconds: 2.0);
        CallOutcome? o2 = null;
        sm2.Changed += (_, e) => { if (e.IsFinal) o2 = e.Outcome; };

        sm2.Feed("RING");
        sm2.Feed("+CLIP: \"13800138000\",145");
        sm2.Feed("NO CARRIER");   // 几乎没响
        Check("取消判定", o2 == CallOutcome.Cancelled, $"实际 {o2}");

        // 场景 3：接听
        var sm3 = new CallStateMachine();
        CallOutcome? o3 = null;
        sm3.Changed += (_, e) => { if (e.IsFinal) o3 = e.Outcome; };

        sm3.Feed("RING");
        sm3.Feed("+CLIP: \"13900139000\",145");
        sm3.MarkAnswered();
        sm3.Feed("NO CARRIER");
        Check("接听判定", o3 == CallOutcome.Answered, $"实际 {o3}");

        // 场景 4：拒接
        var sm4 = new CallStateMachine();
        CallOutcome? o4 = null;
        sm4.Changed += (_, e) => { if (e.IsFinal) o4 = e.Outcome; };

        sm4.Feed("RING");
        sm4.Feed("+CLIP: \"13700137000\",145");
        sm4.MarkRejected();
        Check("拒接判定", o4 == CallOutcome.Rejected, $"实际 {o4}");

        // 场景 5：+CRING 扩展振铃
        var sm5 = new CallStateMachine();
        var sawRing = false;
        sm5.Changed += (_, e) => { if (e.Outcome == CallOutcome.Pending) sawRing = true; };
        sm5.Feed("+CRING: VOICE");
        Check("+CRING 可识别", sm5.State == CallState.Ringing, $"状态 {sm5.State}");

        // 场景 6：号码提取
        var sm6 = new CallStateMachine();
        sm6.Feed("RING");
        sm6.Feed("+CLIP: \"+85212345678\",145");
        CheckEqual("国际号码提取", "+85212345678", sm6.Current?.Number ?? "");
        _ = sawRing;
    }

    private static void TestStorage()
    {
        Section("SQLite 存储");

        var tmp = Path.Combine(
            Environment.CurrentDirectory,
            $"smsatbox-test-{Guid.NewGuid():N}.db");

        try
        {
            using var store = new MessageStore(tmp);

            var id1 = store.Insert(new MessageRecord
            {
                Kind = MessageKind.Sms,
                Number = "13800138000",
                Content = "验证码123456",
                Code = "123456",
                OccurredAt = DateTimeOffset.Now,
                DedupKey = "k1"
            });

            Check("插入成功", id1 > 0);

            // 幂等：同 dedupKey 应返回同一个 id
            var id2 = store.Insert(new MessageRecord
            {
                Kind = MessageKind.Sms,
                Number = "13800138000",
                Content = "验证码123456",
                OccurredAt = DateTimeOffset.Now,
                DedupKey = "k1"
            });
            CheckEqual("去重生效", id1.ToString(), id2.ToString());

            store.Insert(new MessageRecord
            {
                Kind = MessageKind.Call,
                Number = "13900139000",
                Content = "未接来电",
                CallOutcome = "Missed",
                RingSeconds = 5,
                OccurredAt = DateTimeOffset.Now,
                DedupKey = "k2"
            });

            var all = store.Query(100, 0);
            CheckEqual("消息总数", "2", all.Count.ToString());

            var calls = store.Query(100, 0, MessageKind.Call);
            CheckEqual("通话筛选", "1", calls.Count.ToString());

            var stats = store.Stats();
            CheckEqual("未读数", "2", stats.Unread.ToString());
            CheckEqual("未接来电数", "1", stats.MissedCall.ToString());

            store.MarkRead(id1);
            var after = store.Stats();
            CheckEqual("标记已读", "1", after.Unread.ToString());

            // 通讯录
            store.SaveContact(new Contact { Name = "测试", Number = "13800138000" });
            var contacts = store.LoadContacts();
            CheckEqual("通讯录保存", "1", contacts.Count.ToString());

            // AT 日志
            store.LogAt("TX", "AT+CSQ");
            store.LogAt("RX", "+CSQ: 20,99");
            Check("AT 日志写入", store.RecentAtLog(10).Count >= 2);
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* 临时文件删不掉无所谓 */ }
        }
    }

    // ------------------------------------------------------------------

    private static void TestHardware()
    {
        Section("硬件实测");

        var ports = PortLocator.Enumerate();
        Console.WriteLine($"  发现 {ports.Count} 个串口");
        foreach (var p in ports.Take(5))
            Console.WriteLine($"    {p.PortName,-6} {p.Description}");

        var atPort = ports.FirstOrDefault(p => p.LooksLikeAtPort) ?? ports.FirstOrDefault();
        if (atPort is null) { Console.WriteLine("  (无串口，跳过)"); return; }

        try
        {
            using var ch = new AtChannel(new SerialPortTransport(atPort.PortName));
            ch.Open();

            Check("AT 握手", ch.Send("AT", 1500).Ok);
            ch.Send("ATE0", 1000);

            var model = ch.Send("AT+CGMM", 2000).Lines
                .FirstOrDefault(l => !l.StartsWith("+") && l != "OK");
            Console.WriteLine($"  型号：{model}");
            Check("读到型号", !string.IsNullOrWhiteSpace(model));

            var det = new NetworkDetector(ch);
            var q = det.Quick();
            Console.WriteLine($"  {q.Summary}");

            Check("识别运营商", q.SimCarrier?.Code.Length >= 5, q.SimCarrier?.Name);
            Check("读到信号", q.Signal.Csq is > 0 and <= 31, $"CSQ={q.Signal.Csq}");
            Check("SIM 就绪", ch.Send("AT+CPIN?", 2000).Text.Contains("READY"));
            Check("短信可用", ch.Send("AT+CMGF?", 2000).Ok);

            Check("+CLIP 可用", ch.Send("AT+CLIP?", 2000).Ok);
            Check("+CLCC 可用", ch.Send("AT+CLCC", 2000).Ok);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (硬件出错：{ex.Message})");
            _fail++;
        }
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    /// <summary>构造一条 SMS-DELIVER PDU 用于解码测试。</summary>
    private static string BuildDeliver(string sender, string text, byte dcs)
    {
        var digits = new string(sender.Where(char.IsDigit).ToArray());
        var bcd = new List<byte>();

        for (var i = 0; i < digits.Length; i += 2)
        {
            var lo = (byte)(digits[i] - '0');
            var hi = i + 1 < digits.Length ? (byte)(digits[i + 1] - '0') : (byte)0x0F;
            bcd.Add((byte)((hi << 4) | lo));
        }

        var data = new List<byte> { 0x00, 0x04, (byte)digits.Length, 0x91 };
        data.AddRange(bcd);
        data.Add(0x00);
        data.Add(dcs);

        var now = DateTime.Now;
        static byte Sw(int v) => (byte)(((v % 10) << 4) | (v / 10));
        data.Add(Sw(now.Year % 100));
        data.Add(Sw(now.Month));
        data.Add(Sw(now.Day));
        data.Add(Sw(now.Hour));
        data.Add(Sw(now.Minute));
        data.Add(Sw(now.Second));
        data.Add(0x08);

        if (dcs == 0x08)
        {
            var ucs2 = new List<byte>();
            foreach (var c in text)
            {
                ucs2.Add((byte)(c >> 8));
                ucs2.Add((byte)(c & 0xFF));
            }
            data.Add((byte)ucs2.Count);
            data.AddRange(ucs2);
        }
        else
        {
            var septets = Gsm7Bit.ToSeptets(text);
            data.Add((byte)septets.Count);
            data.AddRange(Gsm7Bit.Pack(septets));
        }

        return Convert.ToHexString(data.ToArray());
    }
}
