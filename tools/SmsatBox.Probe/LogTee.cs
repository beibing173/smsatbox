using System.Text;

namespace SmsatBox.Probe;

/// <summary>
/// 把控制台输出同时写进日志文件。
///
/// 运行时自动：
///   1. 在 exe 同级建 logs\yyyyMMdd\ 目录
///   2. 开一个 {HHmmss}-{命令}.log
///   3. 每行前面打上时间戳写进文件（控制台保持原样，不加时间戳）
///   4. 同时维护一个 logs\latest.log，每次运行覆盖，方便直接看最近一次
/// </summary>
internal sealed class LogTee : TextWriter
{
    private readonly TextWriter _console;
    private readonly StreamWriter _file;
    private readonly StreamWriter _latest;
    private readonly object _gate = new();

    public override Encoding Encoding => Encoding.UTF8;

    /// <summary>本次日志的完整路径，供结束时打印。</summary>
    public string LogPath { get; }

    private LogTee(TextWriter console, StreamWriter file, StreamWriter latest, string logPath)
    {
        _console = console;
        _file = file;
        _latest = latest;
        LogPath = logPath;
    }

    /// <summary>
    /// 安装日志记录。必须在任何输出之前调用。
    /// </summary>
    /// <param name="command">子命令名，用来区分文件名。</param>
    public static LogTee Install(string command)
    {
        var exeDir = AppContext.BaseDirectory;

        // exe 可能在只读位置（比如 Program Files），退回临时目录
        string root;
        try
        {
            root = Path.Combine(exeDir, "logs");
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(Path.GetTempPath(), "SMSATBOX-logs");
            Directory.CreateDirectory(root);
        }

        var dayDir = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd"));
        Directory.CreateDirectory(dayDir);

        var safeCmd = string.Join("_", command.Split(Path.GetInvalidFileNameChars()));
        var name = $"{DateTime.Now:HHmmss}-{safeCmd}.log";
        var full = Path.Combine(dayDir, name);

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var file = new StreamWriter(full, append: false, utf8) { AutoFlush = true };
        var latest = new StreamWriter(Path.Combine(root, "latest.log"), append: false, utf8) { AutoFlush = true };

        var tee = new LogTee(Console.Out, file, latest, full);
        Console.SetOut(tee);

        // 出错也记下来，不然崩溃时日志里什么都看不到
        var errTee = new LogTee(Console.Error, file, latest, full);
        Console.SetError(errTee);

        return tee;
    }

    public override void Write(char value)
    {
        lock (_gate)
        {
            _console.Write(value);
            _file.Write(value);
            _latest.Write(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null) return;
        lock (_gate)
        {
            _console.Write(value);
            _file.Write(value);
            _latest.Write(value);
        }
    }

    public override void WriteLine(string? value)
    {
        lock (_gate)
        {
            _console.WriteLine(value);

            // 文件里带时间戳，方便事后定位时序问题（来电、短信到达时间）
            var stamp = DateTime.Now.ToString("HH:mm:ss.fff");
            _file.WriteLine($"[{stamp}] {value}");
            _latest.WriteLine($"[{stamp}] {value}");
        }
    }

    public override void WriteLine()
    {
        lock (_gate)
        {
            _console.WriteLine();
            _file.WriteLine();
            _latest.WriteLine();
        }
    }

    public override void Flush()
    {
        lock (_gate)
        {
            _console.Flush();
            _file.Flush();
            _latest.Flush();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                try { _file.Dispose(); } catch { }
                try { _latest.Dispose(); } catch { }
            }
        }
        base.Dispose(disposing);
    }

    /// <summary>恢复标准输出并关闭文件（退出前调用，确保日志落盘）。</summary>
    public void Uninstall()
    {
        Flush();
        Console.SetOut(_console);
        Dispose();
    }
}
