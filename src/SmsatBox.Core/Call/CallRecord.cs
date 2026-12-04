namespace SmsatBox.Core.Call;

/// <summary>来电状态。</summary>
public enum CallState
{
    /// <summary>空闲。</summary>
    Idle = 0,
    /// <summary>正在振铃（收到 RING / +CRING，尚未得到号码）。</summary>
    Ringing,
    /// <summary>振铃中且已知号码。</summary>
    RingingWithNumber,
    /// <summary>已接听。</summary>
    Answered,
    /// <summary>已结束。</summary>
    Ended
}

/// <summary>一次来电的结局。</summary>
public enum CallOutcome
{
    /// <summary>还在响，未定。</summary>
    Pending = 0,
    /// <summary>未接（响了但没人接，对方挂断或超时）。</summary>
    Missed,
    /// <summary>已接听。</summary>
    Answered,
    /// <summary>拒接 / 主动挂断。</summary>
    Rejected,
    /// <summary>对方取消呼叫（响铃很短就挂）。</summary>
    Cancelled
}

/// <summary>一通来电的完整记录。</summary>
public sealed class CallRecord
{
    /// <summary>内部自增编号。</summary>
    public long Id { get; set; }

    /// <summary>来电号码（原始形式）。</summary>
    public string Number { get; set; } = "";

    /// <summary>号码对应的联系人名（匹配到才有）。</summary>
    public string? ContactName { get; set; }

    /// <summary>号码归属运营商，例如「移动」。</summary>
    public string? CarrierBrand { get; set; }

    /// <summary>开始振铃时间。</summary>
    public DateTimeOffset RingAt { get; set; } = DateTimeOffset.Now;

    /// <summary>结束时间。</summary>
    public DateTimeOffset? EndAt { get; set; }

    /// <summary>结局。</summary>
    public CallOutcome Outcome { get; set; } = CallOutcome.Pending;

    /// <summary>振铃时长。</summary>
    public TimeSpan? RingDuration => EndAt is null ? null : EndAt - RingAt;

    /// <summary>是否已被用户查看。</summary>
    public bool Seen { get; set; }

    /// <summary>原始 AT 交互记录，便于排查。</summary>
    public string? RawTrace { get; set; }

    public override string ToString()
        => $"{Number}{(ContactName is null ? "" : $"({ContactName})")} "
           + $"{Outcome} ring={RingDuration?.TotalSeconds:F1}s";
}

/// <summary>来电事件（供上层订阅）。</summary>
public sealed class CallEventArgs : EventArgs
{
    public CallEventArgs(CallRecord record, CallOutcome outcome, bool isFinal)
    {
        Record = record;
        Outcome = outcome;
        IsFinal = isFinal;
    }

    public CallRecord Record { get; }

    /// <summary>当前判定结果。</summary>
    public CallOutcome Outcome { get; }

    /// <summary>是否为最终判定（true 表示这通电话已结束，不会再变）。</summary>
    public bool IsFinal { get; }
}
