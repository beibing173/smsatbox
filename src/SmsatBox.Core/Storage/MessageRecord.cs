using System.Collections.Generic;

namespace SmsatBox.Core.Storage;

/// <summary>消息类型。</summary>
public enum MessageKind
{
    /// <summary>短信。</summary>
    Sms = 0,
    /// <summary>来电（含未接）。</summary>
    Call = 1,
    /// <summary>系统事件（上线、换卡、错误）。</summary>
    System = 2
}

/// <summary>一条已归档的消息（短信 / 通话 / 系统事件）。</summary>
public sealed class MessageRecord
{
    public long Id { get; set; }

    public MessageKind Kind { get; set; } = MessageKind.Sms;

    /// <summary>对方号码。</summary>
    public string Number { get; set; } = "";

    /// <summary>通讯录匹配到的名字。</summary>
    public string? ContactName { get; set; }

    /// <summary>号码归属运营商（移动/联通/电信/广电）。</summary>
    public string? CarrierBrand { get; set; }

    /// <summary>正文。通话类型存结局描述。</summary>
    public string Content { get; set; } = "";

    /// <summary>短信里的验证码（自动提取）。</summary>
    public string? Code { get; set; }

    /// <summary>事件发生时间。</summary>
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.Now;

    /// <summary>是否已读。</summary>
    public bool IsRead { get; set; }

    /// <summary>长短信的参考号，用于把分片拼起来。</summary>
    public int? ConcatRef { get; set; }

    /// <summary>原始 PDU 或 AT 记录。</summary>
    public string? Raw { get; set; }

    /// <summary>通话结局（仅 Kind=Call 有意义）。</summary>
    public string? CallOutcome { get; set; }

    /// <summary>振铃时长秒（仅 Kind=Call）。</summary>
    public double? RingSeconds { get; set; }

    /// <summary>去重键：模组可能重复上报同一条，用它做幂等。</summary>
    public string? DedupKey { get; set; }

    public override string ToString()
    {
        var who = ContactName ?? Number;
        return $"[{OccurredAt:MM-dd HH:mm}] {Kind} {who}: {Truncate(Content, 30)}";
    }

    private static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";
}

/// <summary>消息统计。</summary>
public sealed record MessageStats(
    int Total,
    int Unread,
    int TodaySms,
    int TodayCall,
    int MissedCall);
