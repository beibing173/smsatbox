using System.Text;

namespace SmsatBox.Probe;

/// <summary>
/// 真机功能验证：确认这张卡「到底能干什么」。
///
/// 背景：AT+CREG? 返回 stat=6，按 3GPP 27.007 定义是
///   「registered for SMS only, home network」 —— 只能收发短信，无语音。
/// 本工具把这件事测实：能不能发短信、能不能收短信、来电 URC 长什么样。
/// </summary>
internal static class Verify
{
    public static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var port = args.Length > 1 ? args[1] : AutoFindPort();
        if (port is null)
        {
            Console.WriteLine("✗ 找不到模组串口，请指定：verify COM3");
            return 2;
        }

        var target = args.Length > 2 ? args[2] : null;

        using var at = new AtChannel(port, 115200);
        at.RawLine += l => Console.WriteLine($"   ← {l}");
        at.Open();
        at.Send("AT", 1000);
        at.Send("ATE0", 800);

        Header("1. 这张卡的网络注册真实状态");

        var creg = at.Send("AT+CREG?", 3000);
        var cregLine = creg.LineStartingWith("+CREG:") ?? "(无)";
        Console.WriteLine($"   {cregLine}");
        Console.WriteLine($"   解读：{DescribeReg(cregLine)}");

        var cgreg = at.Send("AT+CGREG?", 3000);
        var cgregLine = cgreg.LineStartingWith("+CGREG:");
        if (cgregLine is not null) Console.WriteLine($"   {cgregLine}");

        var cereg = at.Send("AT+CEREG?", 3000);
        var ceregLine = cereg.LineStartingWith("+CEREG:");
        if (ceregLine is not null) Console.WriteLine($"   {ceregLine}   ← 4G 注册状态");

        var cops = at.Send("AT+COPS?", 3000);
        Console.WriteLine($"   {cops.LineStartingWith("+COPS:") ?? "(无)"}   ← 运营商");

        var csq = at.Send("AT+CSQ", 2000);
        Console.WriteLine($"   {csq.LineStartingWith("+CSQ:") ?? "(无)"}   ← 信号");

        var cpin = at.Send("AT+CPIN?", 2000);
        Console.WriteLine($"   {cpin.LineStartingWith("+CPIN:") ?? "(无)"}   ← SIM");

        var cnum = at.Send("AT+CNUM", 3000);
        var cnumLine = cnum.LineStartingWith("+CNUM:");
        Console.WriteLine($"   {cnumLine ?? "(卡里没写本机号码)"}   ← 本机号码");

        Header("2. 短信能力配置");

        // 文本模式 + GSM 字符集，中文走 PDU
        at.Send("AT+CMGF=1", 3000);
        at.Send("AT+CSCS=\"GSM\"", 2000);
        // 2,1,0,0,0 = 新短信用 +CMTI 提示（后面自己 +CMGR 取）
        var cnmi = at.Send("AT+CNMI=2,1,0,0,0", 3000);
        Console.WriteLine($"   CNMI 配置：{(cnmi.Ok ? "✓" : "✗")}");
        // 来电显示（虽然卡可能不支持语音，先开着）
        var clip = at.Send("AT+CLIP=1", 3000);
        Console.WriteLine($"   CLIP 配置：{(clip.Ok ? "✓" : "✗")}");
        var crc = at.Send("AT+CRC=1", 3000);
        Console.WriteLine($"   CRC  配置：{(crc.Ok ? "✓" : "✗")}");

        var cpms = at.Send("AT+CPMS?", 2000);
        Console.WriteLine($"   {cpms.LineStartingWith("+CPMS:") ?? "(无)"}   ← 短信存储");

        Header("3. 发一条真实短信");

        if (target is null)
        {
            Console.WriteLine("   没有指定测试号码，跳过发送。");
            Console.WriteLine("   要测发送，运行：verify COM3 13800138000");
        }
        else
        {
            var body = "SMSATBOX 测试 " + DateTime.Now.ToString("HH:mm:ss");
            Console.WriteLine($"   发送到 {target}：{body}");

            var r = at.SendInteractive($"AT+CMGS=\"{target}\"", body, 8000, 40000);
            if (r.Ok)
                Console.WriteLine($"   ✓ 发送成功  {r.LineStartingWith("+CMGS:")}");
            else
                Console.WriteLine($"   ✗ 发送失败  {r.ErrorCode ?? "(超时)"}");
        }

        Header("4. 监听 120 秒（收短信 / 来电）");
        Console.WriteLine("   现在请你：");
        Console.WriteLine("     a) 用手机给这张卡发一条短信（先发短的，再发一条超 70 字的）");
        Console.WriteLine("     b) 试着打这个号码（预期打不通，但要看模组怎么报）");
        Console.WriteLine();

        var urc = new List<string>();
        at.UnsolicitedLine += line =>
        {
            urc.Add(line);
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"   ★ URC  {line}");
            Console.ResetColor();

            // +CMTI: "SM",<index> → 立刻取出来
            if (line.StartsWith("+CMTI"))
            {
                var comma = line.LastIndexOf(',');
                if (comma >= 0 && int.TryParse(line[(comma + 1)..].Trim(), out var idx))
                    DumpSms(at, idx);
            }
        };

        var end = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < end) Thread.Sleep(200);

        Header("5. 结果");
        if (urc.Count == 0)
        {
            Console.WriteLine("   没有捕获到任何 URC。");
            Console.WriteLine("   → 说明短信根本没到模组：卡未开通短信，或被运营商拦。");
        }
        else
        {
            Console.WriteLine("   捕获到的 URC（去重）：");
            foreach (var u in urc.Distinct()) Console.WriteLine($"     {u}");
        }

        return 0;
    }

    /// <summary>把 +CMGR 的原始内容打出来，看清编码与发送方。</summary>
    private static void DumpSms(AtChannel at, int index)
    {
        var r = at.Send($"AT+CMGR={index}", 5000);
        Console.WriteLine("      ┌─ +CMGR 原始内容 ─────────────");
        foreach (var l in r.Lines) Console.WriteLine($"      │ {l}");
        Console.WriteLine("      └──────────────────────────────");

        // 无论解没解开都删掉，避免 SIM 塞满
        at.Send($"AT+CMGD={index}", 3000);
    }

    /// <summary>把 +CREG 的 stat 翻成人话。</summary>
    private static string DescribeReg(string line)
    {
        var idx = line.LastIndexOf(',');
        if (idx < 0) return "无法解析";

        var tail = line[(idx + 1)..].Trim();
        // 可能是纯 stat，也可能是 "stat,lac,ci"
        var statText = tail.Split(',')[0].Trim();
        if (!int.TryParse(statText, out var stat)) return "无法解析";

        return stat switch
        {
            0 => "未注册，且没在搜网",
            1 => "已注册（本地网）✅ 语音+短信都可用",
            2 => "未注册，正在搜网",
            3 => "注册被拒 ❌",
            4 => "未知",
            5 => "已注册（漫游）✅ 语音+短信都可用",
            6 => "⚠ 仅注册了短信（SMS only）—— 这张卡不能打电话",
            7 => "⚠ 仅注册了短信（漫游）—— 这张卡不能打电话",
            _ => $"未见过的状态码 {stat}"
        };
    }

    private static string? AutoFindPort()
    {
        foreach (var p in PortDiscovery.Enumerate())
        {
            if (!p.IsUsb) continue;
            try
            {
                using var probe = new AtChannel(p.PortName, 115200);
                probe.Open();
                var r = probe.Send("AT", 1200);
                if (r.Ok) return p.PortName;
            }
            catch { }
        }
        return null;
    }

    private static void Header(string s)
    {
        Console.WriteLine();
        Console.WriteLine("──────────────────────────────────────────────");
        Console.WriteLine(" " + s);
        Console.WriteLine("──────────────────────────────────────────────");
    }
}
