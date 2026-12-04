using System.Text;
using SmsatBox.Core.App;
using SmsatBox.Core.Contacts;
using SmsatBox.Core.Modem;
using SmsatBox.Core.Storage;

namespace SmsatBox.Cli;

/// <summary>
/// SMSATBOX 命令行主程序。
///
/// 设计原则：不用 WPF，纯控制台 —— 单文件 EXE 体积小、启动快、
/// 在没装运行时的机器上也能直接双击运行。
///
/// 常驻模式下会：
///   · 连上模组
///   · 收到短信 / 未接来电时打印并写库
///   · 自动重连
/// </summary>
internal static class Program
{
    private static SmsatBoxService? _svc;
    private static volatile bool _running = true;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.Title = "SMSATBOX";

        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine("程序异常：");
            Console.WriteLine(ex);
            Console.WriteLine();
            Console.WriteLine("按任意键退出…");
            try { Console.ReadKey(true); } catch { /* 非交互环境 */ }
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";

        return cmd switch
        {
            "run" or "" => RunService(args),
            "list" => CmdList(),
            "stats" => CmdStats(),
            "scan" => CmdScan(),
            "info" => CmdInfo(),
            "send" => CmdSend(args),
            "contacts" => CmdContacts(),
            "export" => CmdExport(args),
            "voice-fix" => CmdVoiceFix(),
            "help" or "-h" or "--help" => CmdHelp(),
            _ => Unknown(cmd)
        };
    }

    // ------------------------------------------------------------------ 命令

    private static int RunService(string[] args)
    {
        Banner();

        var settings = SmsatBoxService.LoadSettings();

        // 支持 --port COM3
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "--port") settings.PortName = args[i + 1];

        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "--webhook") settings.WebhookUrl = args[i + 1];

        Console.WriteLine("  正在启动…");
        Console.WriteLine();

        _svc = new SmsatBoxService(settings);

        _svc.StatusText += msg =>
        {
            Log($"  · {msg}");
        };

        _svc.MessageArrived += (_, m) => PrintMessage(m);
        _svc.MissedCall += (_, m) =>
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine();
            Console.WriteLine($"  ⚠ 未接来电：{m.ContactName ?? m.Number}");
            Console.WriteLine();
            Console.ResetColor();
        };

        _svc.Ready += () =>
        {
            var snap = _svc.Snapshot;
            if (snap is null) return;

            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("  ✓ 模组就绪");
            Console.ResetColor();
            Console.WriteLine($"    型号：{snap.Model}");
            Console.WriteLine($"    运营商：{snap.Carrier}");
            Console.WriteLine($"    信号：{snap.Signal.Dbm} dBm");
            Console.WriteLine($"    注册：{NetworkScanResult.RegistrationText(snap.Registration)}");
            Console.WriteLine($"    语音：{(snap.CanMakeVoiceCall ? "可用" : "不可用（仅短信）")}");
            Console.WriteLine();
            Console.WriteLine("  等待短信 / 来电…（Ctrl+C 退出）");
            Console.WriteLine();
        };

        var ok = _svc.Start();

        if (!ok)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine();
            Console.WriteLine("  ⚠ 模组未连接，进入重试模式（每 15 秒试一次）");
            Console.ResetColor();
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            _running = false;
        };

        while (_running) Thread.Sleep(200);

        Console.WriteLine();
        Console.WriteLine("  正在退出…");
        _svc.Dispose();
        Console.WriteLine("  已退出。");
        return 0;
    }

    private static int CmdInfo()
    {
        Banner();

        using var svc = new SmsatBoxService(new AppSettings());

        var statusMessages = new List<string>();
        svc.StatusText += m => { statusMessages.Add(m); Console.WriteLine($"  · {m}"); };

        if (!svc.Start())
        {
            Console.WriteLine();
            Console.WriteLine("  无法连接模组。");
            foreach (var m in statusMessages) Console.WriteLine($"    {m}");
            return 1;
        }

        var snap = svc.Snapshot;
        if (snap is null) return 1;

        Console.WriteLine();
        Console.WriteLine("════════ 模组信息 ════════");
        Console.WriteLine($"  型号       {snap.Model}");
        Console.WriteLine($"  厂商       {snap.Manufacturer}");
        Console.WriteLine($"  固件       {snap.FirmwareVersion}");
        Console.WriteLine($"  IMEI       {snap.Imei}");
        Console.WriteLine($"  IMSI       {snap.Imsi}");
        Console.WriteLine($"  ICCID      {snap.Iccid}");
        Console.WriteLine($"  eID        {snap.Eid ?? "(无)"}");
        Console.WriteLine($"  运营商     {snap.Carrier}");
        Console.WriteLine($"  本机号码   {snap.PhoneNumber ?? "(未写入)"}");
        Console.WriteLine($"  短信中心   {snap.ServiceCenter}");
        Console.WriteLine($"  信号       {snap.Signal.Dbm} dBm ({snap.Signal.Level}/4)");
        Console.WriteLine($"  注册状态   {NetworkScanResult.RegistrationText(snap.Registration)}");
        Console.WriteLine($"  语音电话   {(snap.CanMakeVoiceCall ? "✓ 可用" : "✗ 不可用")}");
        Console.WriteLine($"  发送短信   {(snap.CanSendSms ? "✓ 可用" : "✗ 不可用")}");

        var stats = svc.GetStats();
        Console.WriteLine();
        Console.WriteLine("════════ 数据库 ════════");
        Console.WriteLine($"  路径       {svc.Store.DatabasePath}");
        Console.WriteLine($"  总消息     {stats.Total}");
        Console.WriteLine($"  未读       {stats.Unread}");
        Console.WriteLine($"  未接来电   {stats.MissedCall}");
        Console.WriteLine($"  联系人     {svc.Contacts.Count}");

        return 0;
    }

    private static int CmdList()
    {
        using var svc = new SmsatBoxService(new AppSettings());

        var messages = svc.GetMessages(30);

        if (messages.Count == 0)
        {
            Console.WriteLine("  还没有任何消息。");
            return 0;
        }

        Console.WriteLine();
        Console.WriteLine("  时间              类型  发件人                内容");
        Console.WriteLine("  ─────────────────────────────────────────────────────────────");

        foreach (var m in messages)
        {
            var kind = m.Kind switch
            {
                MessageKind.Sms => "短信",
                MessageKind.Call => "来电",
                _ => "系统"
            };

            var who = m.ContactName ?? m.Number;
            if (who.Length > 20) who = who[..20] + "…";

            var content = m.Content.Replace('\n', ' ');
            if (content.Length > 32) content = content[..32] + "…";

            var mark = m.IsRead ? "  " : "● ";
            var brand = m.CarrierBrand is null ? "" : $"[{m.CarrierBrand}]";

            Console.WriteLine($"  {mark}{m.OccurredAt:MM-dd HH:mm}  {kind}  {who,-20} {brand}{content}");
        }

        Console.WriteLine();
        return 0;
    }

    private static int CmdStats()
    {
        using var svc = new SmsatBoxService(new AppSettings());
        var s = svc.GetStats();

        Console.WriteLine();
        Console.WriteLine($"  总消息     {s.Total}");
        Console.WriteLine($"  未读       {s.Unread}");
        Console.WriteLine($"  今日短信   {s.TodaySms}");
        Console.WriteLine($"  今日来电   {s.TodayCall}");
        Console.WriteLine($"  未接来电   {s.MissedCall}");
        Console.WriteLine();
        return 0;
    }

    private static int CmdScan()
    {
        Banner();
        Console.WriteLine("  四网扫描中（移动/联通/电信/广电），约需 30-90 秒…");
        Console.WriteLine();

        using var svc = new SmsatBoxService(new AppSettings());
        if (!svc.Start()) { Console.WriteLine("  无法连接模组。"); return 1; }

        var result = svc.ScanNetworks();
        if (result is null) { Console.WriteLine("  扫描失败。"); return 1; }

        Console.WriteLine($"  当前卡：{result.SimCarrier?.Name}");
        Console.WriteLine($"  注册：  {NetworkScanResult.RegistrationText(result.Registration)}");
        Console.WriteLine($"  信号：  {result.Signal.Dbm} dBm");
        Console.WriteLine();
        Console.WriteLine("  可见网络：");

        foreach (var n in result.Networks)
        {
            var cur = n.IsCurrent ? " ← 当前" : "";
            Console.WriteLine($"    {n.Plmn}  {n.CarrierName,-8} {n.StatusText}{cur}");
        }

        Console.WriteLine();
        Console.WriteLine("  四网可见性：");
        Console.WriteLine($"    移动 {(result.MobileVisible ? "✓" : "✗")}    "
                        + $"联通 {(result.UnicomVisible ? "✓" : "✗")}    "
                        + $"电信 {(result.TelecomVisible ? "✓" : "✗")}    "
                        + $"广电 {(result.BroadnetVisible ? "✓" : "✗")}");
        Console.WriteLine($"    共可见 {result.VisibleCount} 家运营商");

        return 0;
    }

    /// <summary>
    /// 尝试启用语音（CFUN 复位）。
    ///
    /// 背景：模组开机后首次注册有时只拿到短信域（+CREG stat=6），
    /// 此时拨号直接 ERROR。复位一次网络通常能恢复。
    ///
    /// 但如果卡本身在运营商侧就没开语音（物联网卡常见），
    /// 复位多少次都没用 —— 这不是 bug，是业务限制。
    /// </summary>
    private static int CmdVoiceFix()
    {
        Banner();

        var settings = SmsatBoxService.LoadSettings();
        settings.AutoRecoverVoice = false;   // 这里手动触发，不让启动流程自动跑

        using var svc = new SmsatBoxService(settings);

        svc.StatusText += m => Console.WriteLine($"  · {m}");

        Console.WriteLine("  正在连接…");
        if (!svc.Start())
        {
            Console.WriteLine("  无法连接模组。");
            return 1;
        }

        var before = svc.Snapshot;
        Console.WriteLine();
        Console.WriteLine($"  当前注册状态：{NetworkScanResult.RegistrationText(before?.Registration ?? RegistrationStatus.Unknown)}");

        if (before?.CanMakeVoiceCall == true)
        {
            Console.WriteLine();
            Console.WriteLine("  ✓ 语音已经可用，无需复位。");
            return 0;
        }

        Console.WriteLine();
        Console.WriteLine("  开始复位网络…");
        Console.WriteLine();

        var modem = svc.Modem;
        if (modem is null) { Console.WriteLine("  模组未就绪。"); return 1; }

        var ok = modem.Detector.RecoverIfSmsOnly(30);

        Console.WriteLine();
        if (ok)
        {
            Console.WriteLine("  ✓ 语音已恢复，现在可以打电话了。");
            var after = svc.Refresh();
            Console.WriteLine($"    注册状态：{NetworkScanResult.RegistrationText(after?.Registration ?? RegistrationStatus.Unknown)}");
            return 0;
        }

        Console.WriteLine("  ✗ 复位后语音仍不可用。");
        Console.WriteLine();
        Console.WriteLine("  常见原因：");
        Console.WriteLine("    · 这张卡是物联网卡，运营商侧未开通语音业务");
        Console.WriteLine("    · 当地没有 VoLTE 覆盖");
        Console.WriteLine("    · 卡欠费或被限制");
        Console.WriteLine();
        Console.WriteLine("  短信功能不受影响，可以正常收发。");
        return 1;
    }

    private static int CmdSend(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("  用法：SMSATBOX send <号码> <内容>");
            return 2;
        }

        var number = args[1];
        var content = string.Join(" ", args.Skip(2));

        using var svc = new SmsatBoxService(new AppSettings());
        if (!svc.Start()) { Console.WriteLine("  无法连接模组。"); return 1; }

        Console.Write($"  正在发送到 {number} …");
        var ok = svc.SendSms(number, content, out var err);

        if (ok) { Console.WriteLine(" 成功"); return 0; }

        Console.WriteLine($" 失败：{err}");
        return 1;
    }

    private static int CmdContacts()
    {
        using var svc = new SmsatBoxService(new AppSettings());

        var list = svc.Contacts.All;
        if (list.Count == 0)
        {
            Console.WriteLine("  通讯录是空的。");
            return 0;
        }

        Console.WriteLine();
        foreach (var c in list)
        {
            var brand = NumberBrandLookup.Recognize(c.Number);
            var tag = brand.Matched ? $"[{brand.ShortName}]" : "";
            Console.WriteLine($"  {c.Id,-4} {c.Name,-12} {c.Number,-16} {tag} {c.Group}");
        }
        Console.WriteLine();
        return 0;
    }

    private static int CmdExport(string[] args)
    {
        var path = args.Length > 1
            ? args[1]
            : Path.Combine(Environment.CurrentDirectory,
                $"smsatbox-export-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

        using var svc = new SmsatBoxService(new AppSettings());
        var messages = svc.GetMessages(100000);

        var sb = new StringBuilder();
        sb.AppendLine("时间,类型,号码,联系人,运营商,内容,验证码,通话结局");

        foreach (var m in messages)
        {
            sb.AppendLine(string.Join(",",
                Csv(m.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss")),
                Csv(m.Kind.ToString()),
                Csv(m.Number),
                Csv(m.ContactName ?? ""),
                Csv(m.CarrierBrand ?? ""),
                Csv(m.Content),
                Csv(m.Code ?? ""),
                Csv(m.CallOutcome ?? "")));
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        Console.WriteLine($"  已导出 {messages.Count} 条到：{path}");
        return 0;
    }

    private static string Csv(string s)
        => s.Contains(',') || s.Contains('"') || s.Contains('\n')
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;

    private static int CmdHelp()
    {
        Banner();
        Console.WriteLine("""
          用法：SMSATBOX [命令] [参数]

            run                启动服务，常驻监听短信与来电（默认）
            info               显示模组详细信息与数据库统计
            list               列出最近 30 条消息
            stats              显示统计数字
            scan               四网扫描（移动/联通/电信/广电）
            send <号码> <内容>  发送短信
            contacts           列出通讯录
            export [文件]      导出全部消息为 CSV
            help               显示本帮助

          可选参数：
            --port COM3        指定串口（默认自动探测）
            --webhook URL      配置上行推送地址

          示例：
            SMSATBOX run
            SMSATBOX send 13800138000 你好
            SMSATBOX scan

          """);
        return 0;
    }

    private static int Unknown(string cmd)
    {
        Console.WriteLine($"  未知命令：{cmd}");
        Console.WriteLine("  运行 SMSATBOX help 查看用法。");
        return 2;
    }

    // ------------------------------------------------------------------ 输出

    private static void Banner()
    {
        Console.WriteLine();
        Console.WriteLine("  ╔══════════════════════════════════════════════╗");
        Console.WriteLine("  ║   SMSATBOX  v2.0                             ║");
        Console.WriteLine("  ║   短信 / 未接来电  ·  ML307A-DSLN            ║");
        Console.WriteLine("  ╚══════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    private static void Log(string msg)
    {
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} {msg}");
        Console.ResetColor();
    }

    private static void PrintMessage(MessageRecord m)
    {
        Console.WriteLine();
        Console.ForegroundColor = m.Kind == MessageKind.Call
            ? ConsoleColor.Magenta
            : ConsoleColor.Cyan;

        var kind = m.Kind switch
        {
            MessageKind.Sms => "新短信",
            MessageKind.Call => "来电",
            _ => "系统"
        };

        Console.WriteLine($"  ┌─ {kind}  {m.OccurredAt:MM-dd HH:mm:ss} ─────────────");
        Console.ResetColor();

        var who = m.ContactName is null
            ? m.Number
            : $"{m.ContactName} ({m.Number})";

        Console.WriteLine($"  │ 来自：{who}");

        if (m.CarrierBrand is not null)
            Console.WriteLine($"  │ 运营商：{m.CarrierBrand}");

        foreach (var line in m.Content.Split('\n'))
            Console.WriteLine($"  │ {line}");

        if (m.Code is not null)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"  │ 验证码：{m.Code}   ← 可直接复制");
            Console.ResetColor();
        }

        Console.WriteLine("  └────────────────────────────────────────");
        Console.WriteLine();
    }
}
