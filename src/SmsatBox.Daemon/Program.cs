using System.Text;
using SmsatBox.Core.App;
using SmsatBox.Core.Storage;
using SmsatBox.Core.Web;

namespace SmsatBox.Daemon;

/// <summary>
/// SMSATBOX 守护进程。
///
/// 三种用法：
///   1. 完整模式（默认）：直连模组 + Web 服务 + 可选上报中心
///   2. 只上报模式（--report-only）：只上报，不开 Web
///   3. 中央服务端模式：不用本体（那是 server/ 的 FastAPI）
///
/// 设计目标：
///   · Linux / Docker 上能跑
///   · 掉线自动重连
///   · 优雅退出（SIGTERM 时保存数据）
/// </summary>
internal static class Program
{
    private static SmsatBoxService? _svc;
    private static DaemonConfig _cfg = new();
    private static readonly CancellationTokenSource Shutdown = new();

    private static int Main(string[] args)
    {
        // 控制台编码。
        // Linux 默认 UTF-8 没问题；Windows 控制台默认 GBK，
        // 不设会中文乱码。设了失败也不影响（有些环境不支持）。
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        try { Console.InputEncoding = Encoding.UTF8; } catch { }

        // --help
        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        // --sample-config
        if (args.Contains("--sample-config"))
        {
            Console.WriteLine(DaemonConfig.SampleJson);
            return 0;
        }

        _cfg = DaemonConfig.Load(args);

        Banner();

        Log.Level = _cfg.LogLevel;

        // 优雅退出
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Log.Info("收到退出信号，正在停止…");
            Shutdown.Cancel();
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown.Cancel();

        try
        {
            return Run();
        }
        catch (Exception ex)
        {
            Log.Error("启动失败：" + ex);
            return 1;
        }
        finally
        {
            Cleanup();
        }
    }

    private static int Run()
    {
        // ---- 1. 数据库 ----
        Log.Info($"数据库：{_cfg.DatabasePath}");

        var settings = SmsatBoxService.LoadSettings();
        settings.DeviceName = _cfg.DeviceName;
        settings.DatabasePath = _cfg.DatabasePath;
        settings.PortName = _cfg.SerialPort;
        settings.AutoRecoverVoice = _cfg.AutoRecoverVoice;
        settings.MinRingSeconds = _cfg.MinRingSeconds;
        settings.StatusHeartbeatSeconds = _cfg.HeartbeatSeconds;

        // Web 配置交给 service 统一管理，Daemon 和 Windows 端共用一套逻辑
        settings.WebEnabled = _cfg.WebEnabled;
        settings.WebPort = _cfg.WebPort;
        settings.WebBind = _cfg.WebBind;
        settings.WebAccessCode = _cfg.WebAccessCode;

        _svc = new SmsatBoxService(settings);

        // ---- 2. Web 服务 ----
        if (_cfg.WebEnabled)
        {
            StartWeb();
        }
        else
        {
            Log.Info("Web 服务：已禁用");
        }

        // ---- 3. 连接模组 ----
        Log.Info("正在连接模组…");

        _svc.StatusText += msg => Log.Info("[模组] " + msg);
        _svc.MessageArrived += (_, m) => Log.Message(m);
        _svc.MissedCall += (_, m) => Log.Warn($"未接来电：{m.ContactName ?? m.Number}");

        var ok = _svc.Start();

        if (!ok)
        {
            Log.Warn("模组未连接，进入重试模式");
        }

        // ---- 4. 上报中心（可选）----
        if (!string.IsNullOrWhiteSpace(_cfg.ServerUrl))
        {
            Log.Info($"上报中心：{_cfg.ServerUrl}");
            // 上报逻辑由 SmsatBoxService 内部的 ServerHub 处理
        }

        // ---- 5. 等待退出 ----
        Log.Info("运行中，按 Ctrl+C 退出");

        Shutdown.Token.WaitHandle.WaitOne();

        return 0;
    }

    /// <summary>启动内置 Web 服务。</summary>
    private static void StartWeb()
    {
        if (_svc is null) return;

        if (!_svc.StartWeb(out var err))
        {
            Log.Error("Web 服务启动失败：" + err);
            return;
        }

        var url = _svc.WebUrl ?? "";

        if (string.IsNullOrEmpty(_cfg.WebAccessCode))
        {
            Log.Warn("Web 已启动但未设访问口令，局域网内任何人都能访问！");
            Log.Warn("建议设置环境变量 SMSATBOX_WEB_CODE 或配置里的 WebAccessCode");
        }

        Log.Info($"Web 服务：{url}");
        Log.Info($"  手机访问：{url}");
    }

    private static void Cleanup()
    {
        try { _svc?.Dispose(); } catch { }
        Log.Info("已停止");
    }

    private static void Banner()
    {
        Console.WriteLine();
        Console.WriteLine("  ╔══════════════════════════════════════════════╗");
        Console.WriteLine("  ║   SMSATBOX  Daemon  v3.0                     ║");
        Console.WriteLine("  ║   短信 / 未接来电  ·  ML307A                 ║");
        Console.WriteLine("  ╚══════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    private static void PrintHelp()
    {
        Banner();
        Console.WriteLine("""
        用法：smsatbox [选项]

        连接：
          --port <设备>        串口，如 /dev/ttyUSB0
          --baud <波特率>      默认 115200

        服务：
          --web-port <端口>    Web 监听端口，默认 8899
          --no-web             不启动 Web 服务
          --server <地址>      上报到中心服务端
          --token <令牌>       设备令牌

        模式：
          --report-only        只上报，不开 Web

        其他：
          --config <文件>      配置文件，默认 daemon.json
          --sample-config      打印示例配置
          --debug              调试日志
          --help               显示帮助

        环境变量（Docker 用）：
          SMSATBOX_SERIAL_PORT    串口
          SMSATBOX_WEB_PORT       Web 端口
          SMSATBOX_WEB_CODE       访问口令
          SMSATBOX_SERVER_URL     上报地址
          SMSATBOX_DEVICE_TOKEN   设备令牌
          SMSATBOX_REPORT_ONLY    只上报（1/0）
          SMSATBOX_LOG_LEVEL      日志级别

        示例：
          smsatbox                                   完整模式
          smsatbox --web-port 8080                   改端口
          smsatbox --report-only --server http://x   只上报
          smsatbox --sample-config > daemon.json     生成配置

        """);
    }
}

/// <summary>简单日志。</summary>
internal static class Log
{
    public static string Level { get; set; } = "info";

    private static bool Allow(string level) => level switch
    {
        "debug" => Level == "debug",
        _ => true
    };

    private static void Write(string level, string msg, ConsoleColor? color = null)
    {
        if (!Allow(level)) return;

        var old = Console.ForegroundColor;
        if (color.HasValue) Console.ForegroundColor = color.Value;

        Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{level.ToUpperInvariant()}] {msg}");

        if (color.HasValue) Console.ForegroundColor = old;
    }

    public static void Debug(string msg) => Write("debug", msg, ConsoleColor.DarkGray);
    public static void Info(string msg) => Write("info", msg);
    public static void Warn(string msg) => Write("warn", msg, ConsoleColor.Yellow);
    public static void Error(string msg) => Write("error", msg, ConsoleColor.Red);

    public static void Message(MessageRecord m)
    {
        var who = m.ContactName ?? m.Number;
        var kind = m.Kind switch
        {
            MessageKind.Sms => "短信",
            MessageKind.Call => "来电",
            _ => "系统"
        };

        Write("info", $"【{kind}】{who}：{Truncate(m.Content, 60)}", ConsoleColor.Cyan);
    }

    private static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";
}
