using System.Text;
using System.Text.Json;
using SmsatBox.Core.App;
using SmsatBox.Core.Modem;
using SmsatBox.Core.Storage;

namespace SmsatBox.Reporter;

/// <summary>
/// SMSATBOX 上报端。
///
/// ══════════════════════════════════════════════════════════════
///  定位
/// ══════════════════════════════════════════════════════════════
///
/// 这是最小部署单元：只做一件事 —— 把模组收到的消息推给中心服务端。
///
///   · 不开 Web 端口
///   · 不做本地查询界面
///   · 本地只存一个"上报失败重试队列"，不存消息历史
///
/// 适合：
///   · 树莓派 / 低配设备 7×24 挂着
///   · 多卡多设备场景下，每台只管上报
///   · 中心已经能看图，不需要本地再存一份
///
/// 用法：
///   smsatbox-reporter --server http://1.2.3.4:8080 --token DEVICE_TOKEN
///
/// 或环境变量：
///   SMSATBOX_SERVER_URL, SMSATBOX_DEVICE_TOKEN
/// </summary>
internal static class Program
{
    private static ReporterConfig _cfg = new();
    private static SmsatBoxService? _svc;
    private static readonly CancellationTokenSource Shutdown = new();

    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        _cfg = ReporterConfig.Load(args);

        // 没有给上报地址时：
        //   Windows → 弹配置窗口，用户填完直接跑
        //   其他平台 → 打印用法
        if (string.IsNullOrWhiteSpace(_cfg.ServerUrl))
        {
            var fromWindow = TryShowConfigWindow();

            if (fromWindow is null)
            {
                // 静默模式（开机自启）下没有配置：不报错，安静退出。
                // 否则每次开机都会弹一个黑窗口闪一下，很烦。
                if (_cfg.Silent) return 0;

                Console.WriteLine("✗ 缺少上报地址");
                Console.WriteLine();
                Console.WriteLine("  用法：smsatbox-reporter --server http://1.2.3.4:8080 --token 你的令牌");
                Console.WriteLine("  或者设置环境变量 SMSATBOX_SERVER_URL / SMSATBOX_DEVICE_TOKEN");
                Console.WriteLine();
                return 2;
            }

            _cfg = fromWindow;
            _cfg.Save();
        }

        Banner();

        if (string.IsNullOrWhiteSpace(_cfg.DeviceToken))
        {
            Console.WriteLine("⚠ 没有设备令牌，中心可能拒绝接收");
            Console.WriteLine("  用 --token 或 SMSATBOX_DEVICE_TOKEN 指定");
            Console.WriteLine();
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Log.Info("收到退出信号…");
            Shutdown.Cancel();
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown.Cancel();

        try
        {
            return Run();
        }
        catch (Exception ex)
        {
            Log.Error("启动失败：" + ex.Message);
            return 1;
        }
        finally
        {
            try { _svc?.Dispose(); } catch { }
            Log.Info("已停止");
        }
    }

    /// <summary>
    /// 尝试弹出配置窗口。
    ///
    /// 只在 Windows 上有窗口；其他平台返回 null 走命令行。
    /// </summary>
#if WINDOWS
    private static ReporterConfig? TryShowConfigWindow()
    {
        if (!OperatingSystem.IsWindows()) return null;

        // 静默模式不弹窗（开机自启场景）
        if (_cfg.Silent) return null;

        try
        {
            var result = ConfigWindow.Show(_cfg);

            if (result is not null)
            {
                Console.WriteLine($"配置已保存：{result.ServerUrl}");
            }

            return result;
        }
        catch (Exception ex)
        {
            Console.WriteLine("配置窗口打开失败：" + ex.Message);
            return null;
        }
    }
#else
    /// <summary>非 Windows 平台没有配置窗口。</summary>
    private static ReporterConfig? TryShowConfigWindow() => null;
#endif

    /// <summary>弹出配置窗口。</summary>
    private static int Run()
    {
        // 上报端不存历史，用内存库即可
        // （消息直接推走，本地不留）
        var settings = new AppSettings
        {
            DeviceName = _cfg.DeviceName,
            PortName = _cfg.SerialPort,
            DatabasePath = ":memory:",     // 不落盘
            AutoRecoverVoice = false,
            MinRingSeconds = 2.0,
            StatusHeartbeatSeconds = 0,    // 心跳由下面自己管
            WebEnabled = false,            // 绝不开端口
            AutoReconnect = true
        };

        // 配置上报目标
        settings.Servers = new List<Core.Server.ServerConfig>
        {
            new()
            {
                Kind = Core.Server.ServerKind.SelfHosted,
                Name = "中心",
                Enabled = true,
                Url = _cfg.ServerUrl,
                Token = _cfg.DeviceToken,
                RetryCount = 3
            }
        };

        settings.AutoConnectServers = true;

        _svc = new SmsatBoxService(settings);

        _svc.StatusText += msg => Log.Info("[模组] " + msg);

        _svc.MessageArrived += (_, m) =>
        {
            var who = m.ContactName ?? m.Number;
            var kind = m.Kind switch
            {
                MessageKind.Sms => "短信",
                MessageKind.Call => "来电",
                _ => "系统"
            };

            Log.Info($"↑ 已上报【{kind}】{who}");
        };

        Log.Info($"上报目标：{_cfg.ServerUrl}");

        if (!_svc.Start())
        {
            Log.Warn("模组未连接，进入重试模式");
        }

        Log.Info("运行中，按 Ctrl+C 退出");

        Shutdown.Token.WaitHandle.WaitOne();
        return 0;
    }

    private static void Banner()
    {
        Console.WriteLine();
        Console.WriteLine("  ╔══════════════════════════════════════════════╗");
        Console.WriteLine("  ║   SMSATBOX  Reporter  v3.0                   ║");
        Console.WriteLine("  ║   只上报 · 无界面 · 无端口                     ║");
        Console.WriteLine("  ╚══════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    private static void PrintHelp()
    {
        Banner();
        Console.WriteLine("""
        用法：smsatbox-reporter --server <地址> --token <令牌>

        必填：
          --server <地址>   中心服务端，如 http://1.2.3.4:8080
          --token <令牌>    设备令牌（服务端分配）

        可选：
          --port <设备>     串口，如 /dev/ttyUSB0
          --baud <波特率>   默认 115200
          --name <名字>     设备显示名
          --config <文件>   配置文件
          --debug           调试日志
          --help            显示帮助

        环境变量：
          SMSATBOX_SERVER_URL     上报地址
          SMSATBOX_DEVICE_TOKEN   设备令牌
          SMSATBOX_SERIAL_PORT    串口
          SMSATBOX_DEVICE_NAME    设备名

        示例：
          smsatbox-reporter --server http://1.2.3.4:8080 --token abc123
          smsatbox-reporter --server http://x --token y --port /dev/ttyUSB0

        """);
    }
}

/// <summary>上报端配置。</summary>
internal sealed class ReporterConfig
{
    public string DeviceName { get; set; } = "SMSATBOX";
    public string SerialPort { get; set; } = "";
    public int BaudRate { get; set; } = 115200;
    public string ServerUrl { get; set; } = "";
    public string DeviceToken { get; set; } = "";
    public string LogLevel { get; set; } = "info";

    /// <summary>
    /// 静默模式：不弹配置窗口。
    ///
    /// 开机自启时用（安装包会注册 --silent 参数），
    /// 这样不会每次开机都弹个窗口出来。
    /// </summary>
    public bool Silent { get; set; }

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static ReporterConfig Load(string[] args)
    {
        var cfg = new ReporterConfig();

        // 配置文件
        var cfgPath = GetArg(args, "--config") ?? "reporter.json";
        if (File.Exists(cfgPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<ReporterConfig>(
                    File.ReadAllText(cfgPath), JsonOpt);
                if (loaded is not null) cfg = loaded;
            }
            catch { }
        }

        // 环境变量
        ApplyEnv("SMSATBOX_SERVER_URL", v => cfg.ServerUrl = v);
        ApplyEnv("SMSATBOX_DEVICE_TOKEN", v => cfg.DeviceToken = v);
        ApplyEnv("SMSATBOX_SERIAL_PORT", v => cfg.SerialPort = v);
        ApplyEnv("SMSATBOX_DEVICE_NAME", v => cfg.DeviceName = v);
        ApplyEnv("SMSATBOX_LOG_LEVEL", v => cfg.LogLevel = v);

        // 命令行
        var server = GetArg(args, "--server");
        if (server is not null) cfg.ServerUrl = server;

        var token = GetArg(args, "--token");
        if (token is not null) cfg.DeviceToken = token;

        var port = GetArg(args, "--port");
        if (port is not null) cfg.SerialPort = port;

        var name = GetArg(args, "--name");
        if (name is not null) cfg.DeviceName = name;

        if (args.Contains("--debug")) cfg.LogLevel = "debug";

        // 静默模式：开机自启用，不弹配置窗口
        if (args.Contains("--silent") || args.Contains("--no-window"))
            cfg.Silent = true;

        Log.Level = cfg.LogLevel;

        return cfg;
    }

    private static void ApplyEnv(string name, Action<string> setter)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(v)) setter(v);
    }

    /// <summary>
    /// 保存配置到 reporter.json。
    ///
    /// 存到程序所在目录 —— 上报端常做成随U盘/拷贝即用的绿色程序，
    /// 存到用户目录反而找不到。
    /// </summary>
    public void Save(string? path = null)
    {
        path ??= "reporter.json";

        try
        {
            // 尽量写到 exe 同目录
            var exeDir = AppContext.BaseDirectory;

            if (!string.IsNullOrEmpty(exeDir) && Directory.Exists(exeDir))
                path = Path.Combine(exeDir, path);

            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpt));
            Console.WriteLine($"配置已写入 {path}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("配置保存失败：" + ex.Message);
        }
    }

    private static string? GetArg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>日志。</summary>
internal static class Log
{
    public static string Level { get; set; } = "info";

    private static void Write(string level, string msg, ConsoleColor? color = null)
    {
        if (level == "debug" && Level != "debug") return;

        var old = Console.ForegroundColor;
        if (color.HasValue) Console.ForegroundColor = color.Value;

        Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{level.ToUpperInvariant()}] {msg}");

        if (color.HasValue) Console.ForegroundColor = old;
    }

    public static void Debug(string msg) => Write("debug", msg, ConsoleColor.DarkGray);
    public static void Info(string msg) => Write("info", msg, ConsoleColor.Green);
    public static void Warn(string msg) => Write("warn", msg, ConsoleColor.Yellow);
    public static void Error(string msg) => Write("error", msg, ConsoleColor.Red);
}
