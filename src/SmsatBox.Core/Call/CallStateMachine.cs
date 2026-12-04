using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Call;

/// <summary>
/// 来电状态机 —— 决定「未接来电」到底是不是未接。
///
/// 这是旧 ESP32 版最严重的 bug：
///   modem.cpp 的 parseClip() 只要收到 +CLIP 就立刻上报「未接来电」，
///   完全没有 RING / CEND / NO CARRIER / CLCC 的概念。
///   结果：对方刚响一声就挂，或者我们明明接了，都会被记成「未接来电」。
///
/// 本状态机基于实测到的真实 URC 序列设计：
///
///   来电：  RING（每次振铃都来一遍，约 5 秒一次）
///           +CRING: VOICE（开了 AT+CRC=1 后的扩展形式，替代 RING）
///           +CLIP: "+8613800138000",145 （开了 AT+CLIP=1，随首个 RING 到）
///
///   结束：  NO CARRIER / CEND / BUSY / NO ANSWER
///
///   判定：  · 收到 +CLIP 且响铃 >= minRingSeconds → Missed（未接）
///           · 响铃 < minRingSeconds 就挂断       → Cancelled（对方取消）
///           · 期间执行过接听命令                  → Answered
///           · 主动挂断                            → Rejected
/// </summary>
public sealed class CallStateMachine
{
    /// <summary>判定「未接」所需的最短振铃时长。太短说明对方立刻挂了。</summary>
    private readonly double _minRingSeconds;

    /// <summary>振铃超时：超过这个时长还没结束，视为已停止（防止状态卡死）。</summary>
    private readonly double _ringTimeoutSeconds;

    private readonly object _gate = new();

    private CallState _state = CallState.Idle;
    private CallRecord? _current;
    private bool _weAnswered;
    private bool _weRejected;
    private DateTimeOffset _lastRingAt;
    private readonly List<string> _trace = new();

    public CallStateMachine(double minRingSeconds = 2.0, double ringTimeoutSeconds = 120)
    {
        _minRingSeconds = minRingSeconds;
        _ringTimeoutSeconds = ringTimeoutSeconds;
    }

    /// <summary>当前状态。</summary>
    public CallState State { get { lock (_gate) return _state; } }

    /// <summary>正在进行的通话（没有则为 null）。</summary>
    public CallRecord? Current { get { lock (_gate) return _current; } }

    /// <summary>状态或判定发生变化。</summary>
    public event EventHandler<CallEventArgs>? Changed;

    /// <summary>
    /// 喂入一行 URC。返回 true 表示这行被本状态机消费了。
    /// 调用方应把未消费的行交给其他处理器。
    /// </summary>
    public bool Feed(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;

        // ---- 振铃 ----
        if (line.Equals("RING", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("+CRING", StringComparison.OrdinalIgnoreCase))
        {
            OnRing(line);
            return true;
        }

        // ---- 来电号码 ----
        if (line.StartsWith("+CLIP", StringComparison.OrdinalIgnoreCase))
        {
            OnClip(line);
            return true;
        }

        // ---- 通话结束 ----
        if (line.Equals("NO CARRIER", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("+CEND", StringComparison.OrdinalIgnoreCase))
        {
            OnEnded(line);
            return true;
        }

        // ---- 其他终止原因 ----
        if (line.Equals("BUSY", StringComparison.OrdinalIgnoreCase))
        {
            OnEnded(line, forcedOutcome: CallOutcome.Cancelled);
            return true;
        }

        if (line.Equals("NO ANSWER", StringComparison.OrdinalIgnoreCase))
        {
            OnEnded(line, forcedOutcome: CallOutcome.Missed);
            return true;
        }

        return false;
    }

    /// <summary>记录我们主动接听了（调用 ATA 后必须调这个）。</summary>
    public void MarkAnswered()
    {
        lock (_gate)
        {
            if (_state is CallState.Idle or CallState.Ended) return;

            _weAnswered = true;
            _state = CallState.Answered;

            if (_current is not null)
            {
                _current.Outcome = CallOutcome.Answered;
                _current.EndAt = DateTimeOffset.Now;
                _current.RawTrace = string.Join("\n", _trace);
            }
        }

        Emit(false);
    }

    /// <summary>记录我们主动挂断了（调用 ATH / AT+CHUP 后必须调这个）。</summary>
    public void MarkRejected()
    {
        lock (_gate)
        {
            if (_state is CallState.Idle or CallState.Ended) return;

            _weRejected = true;

            if (_current is not null)
            {
                _current.Outcome = _weAnswered ? CallOutcome.Answered : CallOutcome.Rejected;
                _current.EndAt = DateTimeOffset.Now;
                _current.RawTrace = string.Join("\n", _trace);
            }

            _state = CallState.Ended;
        }

        Emit(true);
    }

    /// <summary>
    /// 定时调用（建议每秒一次）。
    /// 处理振铃超时，防止「电话早挂了但没收到终止 URC」导致状态永久卡住。
    /// </summary>
    public void Tick()
    {
        CallRecord? stuck = null;

        lock (_gate)
        {
            if (_state is CallState.Idle or CallState.Ended) return;
            if (_current is null) return;

            if ((DateTimeOffset.Now - _lastRingAt).TotalSeconds > _ringTimeoutSeconds)
            {
                _current.Outcome = _weAnswered ? CallOutcome.Answered : CallOutcome.Missed;
                _current.EndAt = _lastRingAt;
                _current.RawTrace = string.Join("\n", _trace);
                _state = CallState.Ended;
                stuck = _current;
            }
        }

        if (stuck is not null) Emit(true);
    }

    /// <summary>强制复位（例如模组重启后）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _state = CallState.Idle;
            _current = null;
            _weAnswered = false;
            _weRejected = false;
            _trace.Clear();
        }
    }

    // ------------------------------------------------------------------ 内部

    private void OnRing(string line)
    {
        lock (_gate)
        {
            _trace.Add($"[{DateTimeOffset.Now:HH:mm:ss.fff}] {line}");
            _lastRingAt = DateTimeOffset.Now;

            if (_state is CallState.Idle or CallState.Ended)
            {
                // 新来电
                _current = new CallRecord
                {
                    Number = "",
                    RingAt = DateTimeOffset.Now,
                    Outcome = CallOutcome.Pending
                };
                _weAnswered = false;
                _weRejected = false;
                _state = CallState.Ringing;
            }
            else if (_state == CallState.RingingWithNumber)
            {
                // 持续振铃，保持状态
            }
            else
            {
                _state = _current?.Number.Length > 0 ? CallState.RingingWithNumber : CallState.Ringing;
            }
        }

        Emit(false);
    }

    private void OnClip(string line)
    {
        var number = ExtractNumber(line);

        lock (_gate)
        {
            _trace.Add($"[{DateTimeOffset.Now:HH:mm:ss.fff}] {line}");

            // 有 +CLIP 但之前没有 RING，也要开一条记录
            _current ??= new CallRecord
            {
                Number = "",
                RingAt = _lastRingAt == default ? DateTimeOffset.Now : _lastRingAt,
                Outcome = CallOutcome.Pending
            };

            if (!string.IsNullOrWhiteSpace(number))
            {
                _current.Number = number;
                _state = _state == CallState.Answered ? _state : CallState.RingingWithNumber;
            }
            else
            {
                _state = CallState.Ringing;
            }
        }

        Emit(false);
    }

    private void OnEnded(string line, CallOutcome? forcedOutcome = null)
    {
        CallRecord? finished = null;
        var final = false;

        lock (_gate)
        {
            _trace.Add($"[{DateTimeOffset.Now:HH:mm:ss.fff}] {line}");

            if (_current is null)
            {
                _state = CallState.Idle;
                return;
            }

            if (_current.EndAt is null)
                _current.EndAt = DateTimeOffset.Now;

            var seconds = _current.RingDuration?.TotalSeconds ?? 0;

            _current.Outcome = forcedOutcome ?? DetermineOutcome(seconds);
            _current.RawTrace = string.Join("\n", _trace);

            _state = CallState.Ended;
            finished = _current;
            final = true;
        }

        if (finished is not null && final) Emit(true, finished);
    }

    /// <summary>根据振铃时长与我们的动作判定结局。</summary>
    private CallOutcome DetermineOutcome(double ringSeconds)
    {
        if (_weAnswered) return CallOutcome.Answered;
        if (_weRejected) return CallOutcome.Rejected;

        // 没有号码，多半是骚扰或网络异常，按未接处理
        var hasNumber = !string.IsNullOrWhiteSpace(_current?.Number);

        // 「对方取消」只适用于：确实拿到了号码，且响铃短到不可能被听到
        // 阈值取 1 秒 —— 低于这个值的多数是网络探测或误呼。
        // 注意不能用可配置的 _minRingSeconds 当取消阈值，
        // 否则用户把它调大到 5 秒时，响 3 秒就挂的来电会被误记成「取消」而非「未接」。
        const double cancelThresholdSeconds = 1.0;

        if (hasNumber && ringSeconds < cancelThresholdSeconds)
            return CallOutcome.Cancelled;

        return CallOutcome.Missed;
    }

    private void Emit(bool isFinal, CallRecord? record = null)
    {
        CallRecord? snapshot;
        CallOutcome outcome;
        CallState state;

        lock (_gate)
        {
            snapshot = record ?? _current;
            outcome = snapshot?.Outcome ?? CallOutcome.Pending;
            state = _state;
        }

        if (snapshot is null) return;

        // 复制一份，避免订阅方拿到可变对象后被我方修改
        var copy = new CallRecord
        {
            Id = snapshot.Id,
            Number = snapshot.Number,
            ContactName = snapshot.ContactName,
            CarrierBrand = snapshot.CarrierBrand,
            RingAt = snapshot.RingAt,
            EndAt = snapshot.EndAt,
            Outcome = outcome,
            Seen = snapshot.Seen,
            RawTrace = snapshot.RawTrace
        };

        _ = state;
        Changed?.Invoke(this, new CallEventArgs(copy, outcome, isFinal));
    }

    /// <summary>从 "+CLIP: \"+8613800138000\",145" 里取号码。</summary>
    private static string ExtractNumber(string line)
    {
        var q1 = line.IndexOf('"');
        if (q1 < 0) return "";

        var q2 = line.IndexOf('"', q1 + 1);
        if (q2 < 0) return "";

        return line[(q1 + 1)..q2].Trim();
    }
}
