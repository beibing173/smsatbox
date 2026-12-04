using System.Text.Json;

namespace SmsatBox.Daemon;

/// <summary>
/// Daemon 配置。
///
/// 支持三种来源（优先级从高到低）：
///   1. 命令行参数
///   2. 环境变量
///   3. 配置文件 daemon.json
///
/// Docker 部署时主要用环境变量，裸机部署用配置文件。
/// </summary>
public sealed class DaemonConfig
{
    /// <summary>设备显示名。</summary>
    public string DeviceName { get; set; } = "SMSATBOX";

    // ---- 串口 ----

    /// <summary>串口设备路径。Linux 通常是 /dev/ttyUSB0 或 /dev/ttyACM0。</summary>
    public string SerialPort { get; set; } = "";

    /// <summary>波特率。</summary>
    public int BaudRate { get; set; } = 115200;

    /// <summary>是否自动探测串口。</summary>
    public bool AutoDetectPort { get; set; } = true;

    // ---- 数据库 ----

    /// <summary>SQLite 路径。</summary>
    public string DatabasePath { get; set; } = "";

    // ---- Web 服务 ----

    /// <summary>是否启用 Web 服务。Linux/Docker 默认开。</summary>
    public bool WebEnabled { get; set; } = true;

    /// <summary>监听端口。</summary>
    public int WebPort { get; set; } = 8899;

    /// <summary>监听地址。0.0.0.0 = 对外，127.0.0.1 = 仅本机。</summary>
    public string WebBind { get; set; } = "0.0.0.0";

    /// <summary>访问口令。空则不校验（不建议）。</summary>
    public string WebAccessCode { get; set; } = "";

    // ---- 上报中心 ----

    /// <summary>中心服务端地址，如 http://1.2.3.4:8080。空则不启用。</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>设备令牌（服务端分配）。</summary>
    public string DeviceToken { get; set; } = "";

    /// <summary>是否只上报（不提供 Web、不存本地消息）。</summary>
    public bool ReportOnly { get; set; }

    // ---- 行为 ----

    /// <summary>自动修复「仅短信」状态。</summary>
    public bool AutoRecoverVoice { get; set; }

    /// <summary>判定未接来电的最短振铃秒数。</summary>
    public double MinRingSeconds { get; set; } = 2.0;

    /// <summary>状态心跳间隔（秒），0 关闭。</summary>
    public int HeartbeatSeconds { get; set; } = 300;

    /// <summary>日志级别：debug / info / warn / error。</summary>
    public string LogLevel { get; set; } = "info";

    // ------------------------------------------------------------------ 加载

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 从命令行 + 环境变量 + 配置文件加载。
    /// </summary>
    public static DaemonConfig Load(string[] args)
    {
        var cfg = new DaemonConfig();

        // 1) 配置文件
        var cfgPath = GetArg(args, "--config")
                      ?? Environment.GetEnvironmentVariable("SMSATBOX_CONFIG")
                      ?? "daemon.json";

        if (File.Exists(cfgPath))
        {
            try
            {
                var json = File.ReadAllText(cfgPath);
                var loaded = JsonSerializer.Deserialize<DaemonConfig>(json, JsonOpt);
                if (loaded is not null) cfg = loaded;
            }
            catch
            {
                // 配置坏了就用默认值
            }
        }

        // 2) 环境变量（Docker 主要用这个）
        cfg.ApplyEnv("SMSATBOX_DEVICE_NAME", v => cfg.DeviceName = v);
        cfg.ApplyEnv("SMSATBOX_SERIAL_PORT", v => cfg.SerialPort = v);
        cfg.ApplyEnv("SMSATBOX_BAUD_RATE", v => cfg.BaudRate = int.Parse(v));
        cfg.ApplyEnv("SMSATBOX_DB_PATH", v => cfg.DatabasePath = v);
        cfg.ApplyEnv("SMSATBOX_WEB_ENABLED", v => cfg.WebEnabled = ParseBool(v));
        cfg.ApplyEnv("SMSATBOX_WEB_PORT", v => cfg.WebPort = int.Parse(v));
        cfg.ApplyEnv("SMSATBOX_WEB_BIND", v => cfg.WebBind = v);
        cfg.ApplyEnv("SMSATBOX_WEB_CODE", v => cfg.WebAccessCode = v);
        cfg.ApplyEnv("SMSATBOX_SERVER_URL", v => cfg.ServerUrl = v);
        cfg.ApplyEnv("SMSATBOX_DEVICE_TOKEN", v => cfg.DeviceToken = v);
        cfg.ApplyEnv("SMSATBOX_REPORT_ONLY", v => cfg.ReportOnly = ParseBool(v));
        cfg.ApplyEnv("SMSATBOX_LOG_LEVEL", v => cfg.LogLevel = v);
        cfg.ApplyEnv("SMSATBOX_HEARTBEAT", v => cfg.HeartbeatSeconds = int.Parse(v));

        // 3) 命令行（优先级最高）
        var port = GetArg(args, "--port");
        if (port is not null) cfg.SerialPort = port;

        var baud = GetArg(args, "--baud");
        if (baud is not null && int.TryParse(baud, out var b)) cfg.BaudRate = b;

        var webPort = GetArg(args, "--web-port");
        if (webPort is not null && int.TryParse(webPort, out var wp)) cfg.WebPort = wp;

        var server = GetArg(args, "--server");
        if (server is not null) cfg.ServerUrl = server;

        var token = GetArg(args, "--token");
        if (token is not null) cfg.DeviceToken = token;

        if (args.Contains("--report-only")) cfg.ReportOnly = true;
        if (args.Contains("--no-web")) cfg.WebEnabled = false;
        if (args.Contains("--debug")) cfg.LogLevel = "debug";

        // 默认值补全
        if (string.IsNullOrWhiteSpace(cfg.DatabasePath))
            cfg.DatabasePath = ResolveDatabasePath();

        if (cfg.ReportOnly) cfg.WebEnabled = false;

        return cfg;
    }

    /// <summary>
    /// 选一个真正可写的数据库位置。
    ///
    /// 按优先级尝试，遇到权限问题自动降级 ——
    /// 容器里通常是 /data，裸机是 ~/.local/share，受限环境退回当前目录。
    /// </summary>
    private static string ResolveDatabasePath()
    {
        var candidates = new List<string>();

        // 1) Docker 常用挂载点
        candidates.Add("/data/smsatbox.db");

        // 2) XDG 标准位置（Linux）
        var home = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrEmpty(home))
            candidates.Add(Path.Combine(home, ".local", "share", "smsatbox", "smsatbox.db"));

        // 3) 用户数据目录（Windows / 其他）
        try
        {
            candidates.Add(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SMSATBOX", "daemon.db"));
        }
        catch { }

        // 4) 兜底：当前工作目录
        candidates.Add(Path.Combine(Environment.CurrentDirectory, "smsatbox.db"));

        foreach (var path in candidates)
        {
            if (IsWritable(path)) return path;
        }

        // 都不可写就用内存库（至少能跑）
        return ":memory:";
    }

    /// <summary>测试路径能否建目录并写文件。</summary>
    private static bool IsWritable(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir)) return false;

            Directory.CreateDirectory(dir);

            var probe = Path.Combine(dir, $".wtest-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ApplyEnv(string name, Action<string> setter)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v)) return;

        try { setter(v); }
        catch { /* 格式不对就忽略这一项 */ }
    }

    private static bool ParseBool(string v)
        => v is "1" or "true" or "TRUE" or "yes" or "on";

    private static string? GetArg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>保存配置到文件。</summary>
    public void Save(string path = "daemon.json")
    {
        try { File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpt)); }
        catch { /* 保存失败不影响运行 */ }
    }

    /// <summary>生成一份带注释的示例配置。</summary>
    public static string SampleJson => """
    {
      "DeviceName": "SMSATBOX",
      "SerialPort": "/dev/ttyUSB0",
      "BaudRate": 115200,
      "AutoDetectPort": true,
      "DatabasePath": "/data/smsatbox.db",

      "WebEnabled": true,
      "WebPort": 8899,
      "WebBind": "0.0.0.0",
      "WebAccessCode": "改成你的口令",

      "ServerUrl": "",
      "DeviceToken": "",
      "ReportOnly": false,

      "AutoRecoverVoice": false,
      "MinRingSeconds": 2.0,
      "HeartbeatSeconds": 300,
      "LogLevel": "info"
    }
    """;
}
