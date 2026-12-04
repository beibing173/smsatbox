using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Modem;

/// <summary>短信到达事件。</summary>
public sealed class SmsReceivedEventArgs : EventArgs
{
    public SmsReceivedEventArgs(ModemSms sms) => Sms = sms;
    public ModemSms Sms { get; }
}

/// <summary>状态变化事件。</summary>
public sealed class ModemStatusEventArgs : EventArgs
{
    public ModemStatusEventArgs(ModemSnapshot snapshot, string message)
    {
        Snapshot = snapshot;
        Message = message;
    }

    public ModemSnapshot Snapshot { get; }
    public string Message { get; }
}

/// <summary>一条从模组读出来的短信。</summary>
public sealed class ModemSms
{
    public string Number { get; init; } = "";
    public string Content { get; init; } = "";
    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.Now;
    public string? RawPdu { get; init; }

    /// <summary>SIM 卡存储索引，用于 +CMGD 删除。</summary>
    public int StorageIndex { get; init; }

    /// <summary>长短信信息。</summary>
    public int? ConcatRef { get; init; }
    public int? ConcatTotal { get; init; }
    public int? ConcatSeq { get; init; }

    public bool IsPart => ConcatRef is not null && (ConcatTotal ?? 1) > 1;
}
