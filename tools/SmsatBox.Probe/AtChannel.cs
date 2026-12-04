using System.IO.Ports;
using System.Text;

namespace SmsatBox.Probe;

/// <summary>一次 AT 交互的结果。</summary>
internal sealed record AtResponse(
    bool Ok,
    IReadOnlyList<string> Lines,
    string? ErrorCode,
    TimeSpan Elapsed)
{
    /// <summary>把有效响应行拼成一个字符串，方便做子串匹配。</summary>
    public string Text => string.Join("\n", Lines);

    /// <summary>找出以某个前缀开头的响应行，例如 "+CSQ:"。</summary>
    public string? LineStartingWith(string prefix)
        => Lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    public override string ToString()
        => (Ok ? "OK" : "FAIL") + (ErrorCode is null ? "" : " [" + ErrorCode + "]")
           + " :: " + (Lines.Count == 0 ? "(无数据)" : Text.Replace("\r", "").Replace("\n", " | "));
}

/// <summary>
/// 串口上的 AT 通道。
///
/// 设计要点（都是 ESP32 版本踩过的坑，这里一次解决）：
///   1. 单后台读线程持续泵串口 —— URC 随时可能插进来，不能只在发命令时读。
///   2. 行缓冲按 \n 切分，行内去 \r；缓冲超长直接丢弃并记一次溢出，防止内存膨胀。
///   3. '>' 提示符没有换行符 —— 看到 '>' 立即作为「就绪待输入」事件抛出，
///      否则 AT+CMGS 永远等不到 \n 而超时。
///   4. 回声抑制：发命令时把命令原文记下，收到完全相同的行直接丢掉。
///   5. 结束判定不看「收到 OK 就立刻返回」，而是收到终态后再静默 N 毫秒，
///      把同一批里迟到/分行的响应收全（+CREG 这类响应经常分两行到）。
/// </summary>
internal sealed class AtChannel : IDisposable
{
    private const int MaxLineLength = 8192;

    private readonly SerialPort _port;
    private readonly object _gate = new();
    private readonly StringBuilder _lineBuf = new();

    private readonly List<string> _collected = new();
    private string? _expected;
    private string? _echoOf;
    private bool _sawTerminal;
    private string? _errorCode;
    private bool _sawPrompt;
    private DateTime _terminalAt;
    private CancellationTokenSource? _cts;
    private Thread? _reader;

    public AtChannel(string portName, int baud)
    {
        _port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = 500,
            WriteTimeout = 3000,
            DtrEnable = true,
            RtsEnable = true,
            NewLine = "\r\n",
            Encoding = Encoding.UTF8,
        };
    }

    /// <summary>每收到一行原始数据（含 URC）时触发，用于日志与调试。</summary>
    public event Action<string>? RawLine;

    /// <summary>收到 URC（非命令响应）时触发。</summary>
    public event Action<string>? UnsolicitedLine;

    public bool IsOpen => _port.IsOpen;

    public void Open()
    {
        _port.Open();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _reader = new Thread(() => ReaderLoop(token))
        {
            IsBackground = true,
            Name = "at-reader",
        };
        _reader.Start();
    }

    /// <summary>
    /// 发送一条 AT 命令并等待终态。
    /// </summary>
    /// <param name="command">不带结尾换行的命令原文，例如 "AT+CSQ"。</param>
    /// <param name="timeoutMs">超时毫秒。</param>
    /// <param name="settleMs">看到终态后继续收集的静默窗口。</param>
    public AtResponse Send(string command, int timeoutMs = 3000, int settleMs = 60)
    {
        lock (_gate)
        {
            _collected.Clear();
            _expected = command;
            _echoOf = command;
            _sawTerminal = false;
            _sawPrompt = false;
            _errorCode = null;
            _terminalAt = DateTime.MinValue;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();

        Write(command + "\r");

        var deadline = sw.ElapsedMilliseconds + timeoutMs;
        while (sw.ElapsedMilliseconds < deadline)
        {
            bool done;
            lock (_gate)
            {
                done = _sawTerminal
                       && (DateTime.UtcNow - _terminalAt).TotalMilliseconds >= settleMs;
            }

            if (done) break;
            Thread.Sleep(5);
        }

        lock (_gate)
        {
            _expected = null;
            _echoOf = null;

            var lines = _collected.ToArray();
            var ok = _sawTerminal && _errorCode is null;

            // 特殊情况：等 '>' 提示（CMGS/CMGW）。此时没有 OK，但交互是成功的。
            if (_sawPrompt)
                ok = true;

            return new AtResponse(ok, lines, _errorCode, sw.Elapsed);
        }
    }

    /// <summary>
    /// 交互式命令：发命令 → 等 '>' → 写入正文 → Ctrl-Z → 等终态。
    /// AT+CMGS 专用（文本模式与 PDU 模式都走这条）。
    /// </summary>
    public AtResponse SendInteractive(string command, string payload,
                                      int promptTimeoutMs = 8000,
                                      int resultTimeoutMs = 40000,
                                      bool appendCtrlZ = true)
    {
        lock (_gate)
        {
            _collected.Clear();
            _expected = command;
            _echoOf = command;
            _sawTerminal = false;
            _sawPrompt = false;
            _errorCode = null;
            _terminalAt = DateTime.MinValue;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Write(command + "\r");

        // 阶段一：等 '>' 或直接失败
        var promptDeadline = sw.ElapsedMilliseconds + promptTimeoutMs;
        var gotPrompt = false;
        while (sw.ElapsedMilliseconds < promptDeadline)
        {
            lock (_gate)
            {
                if (_sawPrompt) { gotPrompt = true; break; }
                if (_sawTerminal) break;      // 直接报错了，不必等 '>'
            }
            Thread.Sleep(5);
        }

        if (!gotPrompt)
        {
            var fail = Drain();
            return fail with { Ok = false, ErrorCode = fail.ErrorCode ?? "NO-PROMPT" };
        }

        // 阶段二：写正文 + Ctrl-Z
        lock (_gate)
        {
            _sawTerminal = false;
            _errorCode = null;
            _sawPrompt = false;
        }

        Write(appendCtrlZ ? payload + "\u001A" : payload);

        // 阶段三：等 +CMGS / OK / ERROR
        var resultDeadline = sw.ElapsedMilliseconds + resultTimeoutMs;
        while (sw.ElapsedMilliseconds < resultDeadline)
        {
            bool done;
            lock (_gate)
            {
                done = _sawTerminal
                       && (DateTime.UtcNow - _terminalAt).TotalMilliseconds >= 60;
            }
            if (done) break;
            Thread.Sleep(5);
        }

        return Drain();
    }

    private AtResponse Drain()
    {
        lock (_gate)
        {
            _expected = null;
            _echoOf = null;
            return new AtResponse(
                _sawTerminal && _errorCode is null,
                _collected.ToArray(),
                _errorCode,
                TimeSpan.Zero);
        }
    }

    private void Write(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        _port.Write(bytes, 0, bytes.Length);
    }

    private void ReaderLoop(CancellationToken token)
    {
        var buf = new byte[512];

        while (!token.IsCancellationRequested)
        {
            try
            {
                var n = _port.Read(buf, 0, buf.Length);
                for (var i = 0; i < n; i++)
                    Consume((char)buf[i]);
            }
            catch (TimeoutException)
            {
                // 正常的读超时，继续
            }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                Thread.Sleep(20);
            }
        }
    }

    private void Consume(char c)
    {
        // '>' 提示符不带换行，必须单独处理
        if (c == '>')
        {
            lock (_gate)
            {
                _sawPrompt = true;
                _lineBuf.Clear();
            }
            return;
        }

        if (c == '\n')
        {
            string line;
            lock (_gate)
            {
                line = _lineBuf.ToString().Trim('\r', ' ', '\t');
                _lineBuf.Clear();
            }

            if (line.Length > 0)
                HandleLine(line);
            return;
        }

        if (c == '\r') return;

        lock (_gate)
        {
            if (_lineBuf.Length < MaxLineLength) _lineBuf.Append(c);
            else _lineBuf.Clear();   // 溢出丢弃整行，避免无界增长
        }
    }

    private void HandleLine(string line)
    {
        RawLine?.Invoke(line);

        lock (_gate)
        {
            var inCommand = _expected is not null;

            // 回声：模组把我们刚发的命令原样吐回来
            if (inCommand && _echoOf is not null &&
                string.Equals(line, _echoOf, StringComparison.Ordinal))
            {
                return;
            }

            if (inCommand)
            {
                // 终态判定
                if (line == "OK")
                {
                    _sawTerminal = true;
                    _terminalAt = DateTime.UtcNow;
                    return;
                }

                if (line == "ERROR" || line.StartsWith("+CME ERROR") || line.StartsWith("+CMS ERROR"))
                {
                    _sawTerminal = true;
                    _terminalAt = DateTime.UtcNow;
                    _errorCode = line;
                    _collected.Add(line);
                    return;
                }

                // 不是终态 → 只是响应数据行，收下
                _collected.Add(line);
                return;
            }
        }

        // 不在命令等待窗口内 → 这是 URC，交给上层
        UnsolicitedLine?.Invoke(line);
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { if (_port.IsOpen) _port.Close(); } catch { }
        try { _port.Dispose(); } catch { }
        _cts?.Dispose();
    }
}
