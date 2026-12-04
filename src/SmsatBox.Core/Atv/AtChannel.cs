using System.Collections.Concurrent;
using System.Collections.Generic;

namespace SmsatBox.Core.Atv;

/// <summary>AT 通道状态。</summary>
public enum AtChannelState
{
    Closed = 0,
    Opening,
    Open,
    Faulted
}

/// <summary>
/// 串口 AT 通道。
///
/// ══════════════════════════════════════════════════════════════════
///  重要设计约束：URC 回调里绝对不能直接调 Send()
/// ══════════════════════════════════════════════════════════════════
///
/// 读线程发现 URC 后会在它自己的栈上触发 UnsolicitedLine 事件。
/// 如果订阅者（例如 ModemController 收到 +CMTI 就去 AT+CMGR 读短信）
/// 在事件里同步调 Send()，Send() 会等「响应行」—— 而响应行只能由
/// 读线程处理，读线程此时正卡在事件回调里，于是永久死锁。
///
/// 实测踩过这个坑：+CMTI 能收到，AT+CMGR 却一条也发不出去。
///
/// 解法：URC 不进读线程直接派发，而是丢进队列，
/// 由独立的 URC 工作线程串行处理。读线程立刻返回继续泵串口。
/// </summary>
public sealed class AtChannel : IDisposable
{
    private const int MaxLineLength = 16 * 1024;

    private readonly ISerialTransport _transport;
    private readonly object _gate = new();
    private readonly object _sendGate = new();
    private readonly System.Text.StringBuilder _lineBuf = new();

    private readonly List<string> _collected = new();
    private string? _pendingCommand;
    private bool _sawTerminal;
    private bool _sawPrompt;
    private string? _errorCode;
    private DateTime _terminalAt;

    private CancellationTokenSource? _cts;
    private Thread? _reader;
    private Thread? _urcWorker;
    private bool _disposed;

    /// <summary>URC 队列：读线程只入队，工作线程负责派发。</summary>
    private readonly BlockingCollection<string> _urcQueue = new(new ConcurrentQueue<string>(), 512);

    public AtChannel(ISerialTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public AtChannelState State { get; private set; } = AtChannelState.Closed;

    /// <summary>收到任意原始行（含响应与 URC）。注意：在读线程上触发，勿做耗时操作。</summary>
    public event Action<string>? RawLine;

    /// <summary>
    /// 收到 URC。在独立的 URC 工作线程上触发，
    /// 这里可以安全地调用 <see cref="Send"/>。
    /// </summary>
    public event Action<string>? UnsolicitedLine;

    public event Action? PromptReceived;
    public event Action<Exception>? Faulted;

    public string PortName => _transport.PortName;

    // ------------------------------------------------------------------ 生命周期

    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (State == AtChannelState.Open) return;
            State = AtChannelState.Opening;
        }

        _transport.Open();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _reader = new Thread(() => ReaderLoop(token))
        {
            IsBackground = true,
            Name = $"at-reader-{PortName}"
        };
        _reader.Start();

        _urcWorker = new Thread(() => UrcLoop(token))
        {
            IsBackground = true,
            Name = $"at-urc-{PortName}"
        };
        _urcWorker.Start();

        lock (_gate) State = AtChannelState.Open;
    }

    public void Close()
    {
        try { _cts?.Cancel(); } catch { /* 已释放 */ }
        try { _urcQueue.CompleteAdding(); } catch { /* 已完成 */ }
        try { _transport.Close(); } catch { /* 已关闭 */ }

        lock (_gate) State = AtChannelState.Closed;
    }

    // ------------------------------------------------------------------ 发送

    public AtResult Send(string command, int timeoutMs = 3000, int settleMs = 60)
    {
        // 串行化：同一时刻只允许一条命令在飞
        lock (_sendGate)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();

            lock (_gate) BeginCommand(command);

            Write(command + "\r");
            WaitTerminal(sw, timeoutMs, settleMs);

            return Finish();
        }
    }

    public AtResult SendInteractive(
        string command,
        string payload,
        int promptTimeoutMs = 8000,
        int resultTimeoutMs = 60000,
        bool appendCtrlZ = true)
    {
        lock (_sendGate)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();

            lock (_gate) BeginCommand(command);

            Write(command + "\r");

            var gotPrompt = false;
            var promptDeadline = sw.ElapsedMilliseconds + promptTimeoutMs;

            while (sw.ElapsedMilliseconds < promptDeadline)
            {
                lock (_gate)
                {
                    if (_sawPrompt) { gotPrompt = true; break; }
                    if (_sawTerminal) break;
                }
                Thread.Sleep(5);
            }

            if (!gotPrompt)
            {
                var failed = Finish();
                return failed.Ok
                    ? failed
                    : new AtResult
                    {
                        Ok = false,
                        Lines = failed.Lines,
                        Error = failed.Error ?? "未收到 '>' 提示符",
                        Elapsed = failed.Elapsed
                    };
            }

            lock (_gate)
            {
                _sawTerminal = false;
                _sawPrompt = false;
                _errorCode = null;
                _terminalAt = DateTime.MinValue;
            }

            Write(appendCtrlZ ? payload + "\u001A" : payload);
            WaitTerminal(sw, resultTimeoutMs, 60);

            return Finish();
        }
    }

    public void Write(string data)
    {
        try
        {
            _transport.Write(data);
        }
        catch (Exception ex)
        {
            lock (_gate) State = AtChannelState.Faulted;
            Faulted?.Invoke(ex);
            throw new AtException($"写串口失败（{PortName}）：{ex.Message}", ex);
        }
    }

    /// <summary>排空串口积压数据。</summary>
    public void Drain(int quietMs = 300, int maxWaitMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var lastSeen = sw.ElapsedMilliseconds;

        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            bool busy;
            lock (_gate) busy = _lineBuf.Length > 0 || _pendingCommand is not null;

            if (busy) lastSeen = sw.ElapsedMilliseconds;
            else if (sw.ElapsedMilliseconds - lastSeen >= quietMs) return;

            Thread.Sleep(20);
        }
    }

    // ------------------------------------------------------------------ 内部

    private void BeginCommand(string command)
    {
        _collected.Clear();
        _pendingCommand = command;
        _sawTerminal = false;
        _sawPrompt = false;
        _errorCode = null;
        _terminalAt = DateTime.MinValue;
        _lineBuf.Clear();
    }

    private void WaitTerminal(System.Diagnostics.Stopwatch sw, int timeoutMs, int settleMs)
    {
        var deadline = sw.ElapsedMilliseconds + timeoutMs;

        while (sw.ElapsedMilliseconds < deadline)
        {
            lock (_gate)
            {
                if (_sawTerminal &&
                    (DateTime.UtcNow - _terminalAt).TotalMilliseconds >= settleMs)
                    return;
            }
            Thread.Sleep(5);
        }
    }

    private AtResult Finish()
    {
        lock (_gate)
        {
            _pendingCommand = null;

            var ok = (_sawPrompt || _sawTerminal) && _errorCode is null;
            if (_sawPrompt) ok = true;

            return new AtResult
            {
                Ok = ok,
                Lines = _collected.ToArray(),
                Error = _errorCode
            };
        }
    }

    private void ReaderLoop(CancellationToken token)
    {
        var buffer = new byte[1024];

        while (!token.IsCancellationRequested)
        {
            try
            {
                var n = _transport.Read(buffer, 0, buffer.Length);
                for (var i = 0; i < n; i++) Consume((char)buffer[i]);
            }
            catch (TimeoutException)
            {
                // 空闲读超时，正常
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;

                lock (_gate) State = AtChannelState.Faulted;
                Faulted?.Invoke(ex);
                return;
            }
        }
    }

    /// <summary>URC 工作线程：串行派发，允许订阅者安全地收发命令。</summary>
    private void UrcLoop(CancellationToken token)
    {
        try
        {
            foreach (var line in _urcQueue.GetConsumingEnumerable(token))
            {
                try
                {
                    UnsolicitedLine?.Invoke(line);
                }
                catch (Exception ex)
                {
                    // 单个 URC 处理出错不能拖垮整条通道
                    Faulted?.Invoke(ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出
        }
        catch
        {
            // 队列已关闭
        }
    }

    private void Consume(char c)
    {
        if (c == '>')
        {
            lock (_gate)
            {
                _sawPrompt = true;
                _lineBuf.Clear();
            }
            PromptReceived?.Invoke();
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

            if (line.Length > 0) HandleLine(line);
            return;
        }

        if (c == '\r') return;

        lock (_gate)
        {
            if (_lineBuf.Length < MaxLineLength) _lineBuf.Append(c);
            else _lineBuf.Clear();
        }
    }

    /// <summary>
    /// 纯 URC 前缀（与命令响应不会混淆的那些）。
    ///
    /// ★ 不能把 +CREG / +CGREG / +CEREG / +CLCC / +CPIN / +CUSD / +CIREG 放进来：
    ///   它们同时是对应查询命令的响应前缀（AT+CREG? → +CREG: ...），
    ///   放进来会导致查询拿不到数据 —— 实测踩过。
    /// </summary>
    private static readonly string[] UrcPrefixes =
    {
        "+CMTI",      // 新短信提示
        "+CMT:",      // 直接下发的短信正文
        "+CDS",       // 状态报告
        "RING",       // 来电振铃
        "+CRING",     // 扩展振铃
        "+CLIP",      // 来电号码
        "+CEND",      // 通话结束（厂商扩展）
        "+MIPCDN",    // 来电（部分固件）
        "RDY",        // 开机完成
        "+CIEV",      // 指示器事件
        "SMS DONE",
        "PB DONE"
    };

    private static bool LooksLikeUrc(string line)
    {
        foreach (var p in UrcPrefixes)
            if (line.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>既是 URC 又可能是命令终态的行。</summary>
    private static bool IsDualMeaning(string line)
        => line is "NO CARRIER" or "BUSY" or "NO ANSWER";

    private void HandleLine(string line)
    {
        RawLine?.Invoke(line);

        var isUrc = LooksLikeUrc(line);
        var dispatchUrc = false;

        lock (_gate)
        {
            var inCommand = _pendingCommand is not null;

            if (inCommand && string.Equals(line, _pendingCommand, StringComparison.Ordinal))
                return;   // 回声

            if (inCommand)
            {
                if (!isUrc)
                {
                    if (line == "OK")
                    {
                        _sawTerminal = true;
                        _terminalAt = DateTime.UtcNow;
                        return;
                    }

                    if (line is "ERROR" ||
                        line.StartsWith("+CME ERROR", StringComparison.Ordinal) ||
                        line.StartsWith("+CMS ERROR", StringComparison.Ordinal))
                    {
                        _sawTerminal = true;
                        _terminalAt = DateTime.UtcNow;
                        _errorCode = line;
                        _collected.Add(line);
                        return;
                    }

                    _collected.Add(line);
                    return;
                }

                // 歧义行：既当终态，也当 URC
                if (IsDualMeaning(line))
                {
                    _sawTerminal = true;
                    _terminalAt = DateTime.UtcNow;
                    _errorCode = line;
                    _collected.Add(line);
                    dispatchUrc = true;
                }
                else
                {
                    dispatchUrc = true;
                }
            }
            else
            {
                dispatchUrc = true;
            }
        }

        if (dispatchUrc && !_urcQueue.IsAddingCompleted)
        {
            // 入队即返回，绝不在读线程里跑订阅者代码
            if (!_urcQueue.TryAdd(line))
            {
                // 队列满说明订阅者处理不过来，丢弃最旧的由 BlockingCollection 语义处理
                try { _urcQueue.TryTake(out _); } catch { /* 已关闭 */ }
                try { _urcQueue.TryAdd(line); } catch { /* 已关闭 */ }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Close();

        try { _reader?.Join(1000); } catch { /* 已退出 */ }
        try { _urcWorker?.Join(1000); } catch { /* 已退出 */ }

        _cts?.Dispose();
        _urcQueue.Dispose();
        _transport.Dispose();
    }
}
