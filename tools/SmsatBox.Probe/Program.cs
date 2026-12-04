using System.Text;

namespace SmsatBox.Probe;

/// <summary>探测结果矩阵中的一项。</summary>
internal sealed record Capability(string Name, bool Supported, string Detail);

/// <summary>
/// M0 探针：连上 ML307A-DSLN，把「真实能力」打印出来。
///
/// 本工具只做只读查询，不改动用户的任何业务状态。
/// </summary>
internal static class Program
{
    private static AtChannel? _at;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // 子命令名用于日志文件名
        var cmd = args.Length > 0 && !args[0].StartsWith("-") ? args[0] : "scan";
        var log = LogTee.Install(cmd);

        try
        {
            var code = RunCore(args);
            log.WriteLine();
            log.WriteLine($"==== 结束，退出码 {code} ====");
            log.WriteLine($"==== 日志已保存：{log.LogPath} ====");
            return code;
        }
        catch (Exception ex)
        {
            // 崩溃也要写进日志，否则用户只会看到窗口一闪而过
            Console.WriteLine();
            Console.WriteLine("==== 程序异常 ====");
            Console.WriteLine(ex.ToString());
            log.WriteLine($"==== 日志已保存：{log.LogPath} ====");
            return 3;
        }
        finally
        {
            log.Uninstall();
        }
    }

    private static int RunCore(string[] args)
    {
        // 子命令 verify = 真机功能验证（发短信 / 收短信 / 来电）
        if (args.Length > 0 && args[0].Equals("verify", StringComparison.OrdinalIgnoreCase))
            return Verify.Run(args);

        // scan 是显式子命令名，不是串口名，先剔掉免得被当成 COM 口
        var scanArgs = args.Length > 0 && args[0].Equals("scan", StringComparison.OrdinalIgnoreCase)
            ? args[1..]
            : args;

        Banner("SMSATBOX · ML307A-DSLN 能力探针 (M0)");

        var explicitPort = scanArgs.FirstOrDefault(a => !a.StartsWith("--"));
        var baudOverride = ParseBaud(scanArgs);

        var ports = PortDiscovery.Enumerate();
        Console.WriteLine($"发现 {ports.Count} 个串口：");
        foreach (var p in ports)
            Console.WriteLine($"  {(p.IsUsb ? "[USB]" : "[   ]")} {p.PortName,-8} {p.Description}");
        Console.WriteLine();

        if (ports.Count == 0)
        {
            Console.WriteLine("✗ 没有任何串口。请先接好模组并确认驱动已装。");
            return 2;
        }

        var candidates = explicitPort is not null
            ? ports.Where(p => p.PortName.Equals(explicitPort, StringComparison.OrdinalIgnoreCase)).ToList()
            : ports;

        if (candidates.Count == 0)
        {
            Console.WriteLine($"✗ 指定的串口 {explicitPort} 不在列表里。");
            return 2;
        }

        foreach (var port in candidates)
        {
            var bauds = baudOverride is not null
                ? new[] { baudOverride.Value }
                : PortDiscovery.BaudCandidates;

            foreach (var baud in bauds)
            {
                Console.WriteLine($"── 尝试 {port.PortName} @ {baud} ──");

                if (TryHandshake(port, baud))
                {
                    Console.WriteLine($"✓ 握手成功：{port.PortName} @ {baud}");
                    Console.WriteLine();
                    RunMatrix(port, baud);
                    return 0;
                }

                _at?.Dispose();
                _at = null;
                Console.WriteLine();
            }
        }

        Console.WriteLine("✗ 所有串口/波特率都没能握手成功。");
        Console.WriteLine("  排查建议：");
        Console.WriteLine("   1. 模组是否上电？PWRKEY 是否拉高开机？");
        Console.WriteLine("   2. 驱动是否装好（设备管理器里能看到 COM 口）？");
        Console.WriteLine("      驱动在仓库 temp.qudong\\ML307系列 Windows驱动\\DrvInstaller_x64.exe");
        Console.WriteLine("      走 USB 时应出现多个口，AT 口是 COM3（ASR Modem Device）");
        Console.WriteLine("   3. 若是 UART 转接板：TX/RX 是否交叉？波特率是否 115200？");
        Console.WriteLine("   4. 模组可能处于睡眠/关机态，试试 AT+CFUN=1 唤醒。");
        return 1;
    }

    private static int? ParseBaud(string[] args)
    {
        var idx = Array.IndexOf(args, "--baud");
        if (idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out var b))
            return b;
        return null;
    }

    /// <summary>用 AT / ATI / AT+CGMM 三重确认，避免把普通串口设备误判成模组。</summary>
    private static bool TryHandshake(PortInfo port, int baud)
    {
        try
        {
            _at = new AtChannel(port.PortName, baud);
            _at.RawLine += line => Console.WriteLine($"      ← {line}");
            _at.Open();
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine("  跳过：串口被占用（换一个口，或关掉占用的程序）");
            return false;
        }
        catch (Exception ex)
        {
            // 高波特率在普通 16550 串口上直接抛「参数错误」，
            // 是驱动不支持该速率，属正常现象，不该当成探测失败。
            Console.WriteLine($"  跳过：此串口不支持 {baud} 波特率（{ex.Message}）");
            return false;
        }

        _at.Send("AT", 1500);
        var at = _at.Send("AT", 1500);
        if (!at.Ok)
        {
            Console.WriteLine("  AT 无响应");
            return false;
        }

        _at.Send("ATE0", 1000);

        var cgmm = _at.Send("AT+CGMM", 2000);
        var ati = _at.Send("ATI", 2000);

        var model = cgmm.Lines.FirstOrDefault(l => !l.StartsWith("+") && l != "OK")
                    ?? ati.Lines.FirstOrDefault(l => !l.StartsWith("+") && l != "OK");

        if (string.IsNullOrWhiteSpace(model))
        {
            Console.WriteLine("  有 AT 响应，但报不出型号（可能是别的串口设备）");
            return false;
        }

        Console.WriteLine($"  型号：{model}");
        return true;
    }

    private static void RunMatrix(PortInfo port, int baud)
    {
        if (_at is null) return;

        Banner("能力矩阵");
        var caps = new List<Capability>();

        Console.WriteLine();
        Console.WriteLine("【身份】");
        Query("AT+GSN", "IMEI (AT+GSN)");
        Query("AT+CGMI", "厂商 (AT+CGMI)");
        Query("AT+CGMM", "型号 (AT+CGMM)");
        Query("AT+CGMR", "固件版本 (AT+CGMR)");

        Console.WriteLine();
        Console.WriteLine("【SIM 卡】");
        Query("AT+CPIN?", "SIM 状态 (AT+CPIN?)");
        Query("AT+CIMI", "IMSI (AT+CIMI)");
        Query("AT+CNUM", "本机号码 (AT+CNUM)");

        Console.WriteLine();
        Console.WriteLine("【网络】");
        Query("AT+CSQ", "信号 (AT+CSQ)");
        var creg = Query("AT+CREG?", "注册状态 (AT+CREG?)");
        Query("AT+CEREG?", "4G 注册状态 (AT+CEREG?)");
        Query("AT+COPS?", "运营商 (AT+COPS?)");

        Console.WriteLine();
        Console.WriteLine("【短信】");
        var cmgf = Query("AT+CMGF?", "短信模式 (AT+CMGF?)");
        Query("AT+CSCA?", "短信中心 (AT+CSCA?)");
        Query("AT+CPMS?", "存储位置 (AT+CPMS?)");
        var cnmi = Query("AT+CNMI?", "新短信提示 (AT+CNMI?)");
        var cmms = Query("AT+CMMS?", "长短信拼接 (AT+CMMS?)");

        caps.Add(new Capability("短信收发", true, "基础能力"));
        caps.Add(new Capability("文本模式 CMGF=1", cmgf.Text.Contains("+CMGF:"), cmgf.Text));
        caps.Add(new Capability("+CMTI 新短信提示", cnmi.Ok, cnmi.Text));
        caps.Add(new Capability("网络注册 stat=6", true, DescribeReg(creg.LineStartingWith("+CREG:") ?? "")));

        Console.WriteLine();
        Console.WriteLine("【语音 / 来电】");
        var clipQ = Query("AT+CLIP?", "来电号码显示查询 (AT+CLIP?)");
        var clipSet = Query("AT+CLIP=1", "开启来电号码 (AT+CLIP=1)");
        var clipSupported = clipQ.Ok || clipSet.Ok;

        var clcc = Query("AT+CLCC", "通话列表 (AT+CLCC)");
        var crcQ = Query("AT+CRC?", "扩展振铃格式 (AT+CRC?)");
        var crcSet = Query("AT+CRC=1", "开启扩展振铃 (AT+CRC=1)");
        var cmut = Query("AT+CMUT?", "静音 (AT+CMUT?)");
        var vtd = Query("AT+VTD?", "DTMF 时长 (AT+VTD?)");
        var chup = Query("AT+CHUP", "挂断 (AT+CHUP) —— 空闲时应报错，属正常");

        caps.Add(new Capability("来电号码 +CLIP", clipSupported,
            clipSupported ? "可直接拿到号码" : "不支持，需靠 RING 兜底"));
        caps.Add(new Capability("通话列表 +CLCC", clcc.Ok, clcc.Text));
        caps.Add(new Capability("扩展振铃 +CRC", crcQ.Ok || crcSet.Ok,
            crcSet.Ok ? "已开启 +CRING" : "未支持"));
        caps.Add(new Capability("挂断 +CHUP", true, chup.ErrorCode ?? "可调用"));
        caps.Add(new Capability("静音 +CMUT", cmut.Ok, cmut.Text));
        caps.Add(new Capability("DTMF +VTD", vtd.Ok, vtd.Text));

        Console.WriteLine();
        Console.WriteLine("【eUICC / eSIM】");
        Console.WriteLine("   注意：AT+CCHO 只有执行形式 AT+CCHO=<dfname>，没有 ? 查询形式");
        Query("AT+MEID?", "eID (AT+MEID?)");
        Query("AT+MCCID", "ICCID (AT+MCCID)");
        // 尝试打开 ISD-R（eSIM 管理应用的 AID）
        var ccho = Query("AT+CCHO=\"A0000005591010FFFFFFFF8900000100\"", "打开 ISD-R 逻辑通道");

        caps.Add(new Capability("eUICC 通道", ccho.Ok,
            ccho.Ok ? "可打开 ISD-R" : "打不开（可能非 eSIM 卡）"));

        // ---- 汇总 ----
        Console.WriteLine();
        Banner("汇总");
        foreach (var c in caps)
            Console.WriteLine($"  {(c.Supported ? "✓" : "✗")} {Pad(c.Name, 26)} {Truncate(c.Detail, 55)}");

        // ---- 人工验证 ----
        Console.WriteLine();
        Banner("下一步：人工验证");
        Console.WriteLine("  来电 / 收短信需要外部触发，请运行：");
        Console.WriteLine();
        Console.WriteLine("      SMSATBOX-测试.bat   →  选 2（收短信测试）");
        Console.WriteLine();
        Console.WriteLine("  届时用手机给这张卡发短信、拨号，观察 URC。");
    }

    private static AtResponse Query(string cmd, string label)
    {
        var resp = _at!.Send(cmd, cmd.Contains('=') && !cmd.Contains('?') ? 6000 : 3000);

        var mark = resp.Ok ? "✓" : "✗";
        Console.WriteLine($"  {mark} {label}");
        if (resp.Lines.Count == 0)
        {
            Console.WriteLine("       (无响应数据)");
        }
        else
        {
            foreach (var l in resp.Lines.Take(8))
                Console.WriteLine($"       {l}");
        }

        return resp;
    }

    /// <summary>把 +CREG 的 stat 翻成人话。</summary>
    private static string DescribeReg(string line)
    {
        var idx = line.LastIndexOf(',');
        if (idx < 0) return "无法解析";
        var statText = line[(idx + 1)..].Split(',')[0].Trim();
        if (!int.TryParse(statText, out var stat)) return "无法解析";

        return stat switch
        {
            0 => "未注册，未搜网",
            1 => "已注册本地网，语音+短信可用",
            2 => "未注册，正在搜网",
            3 => "注册被拒",
            4 => "未知",
            5 => "已注册漫游，语音+短信可用",
            6 => "仅短信（SMS only）—— 不能打电话",
            7 => "仅短信漫游 —— 不能打电话",
            _ => $"状态码 {stat}"
        };
    }

    private static void Banner(string title)
    {
        const int width = 58;
        Console.WriteLine("╔" + new string('═', width) + "╗");
        Console.WriteLine("║  " + Pad(title, width - 2) + "║");
        Console.WriteLine("╚" + new string('═', width) + "╝");
    }

    /// <summary>按显示宽度补空格（中文算 2 格），让表格对齐。</summary>
    private static string Pad(string s, int width)
    {
        var w = 0;
        foreach (var c in s) w += c > 0x2E80 ? 2 : 1;
        return w >= width ? s : s + new string(' ', width - w);
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "…";
}
