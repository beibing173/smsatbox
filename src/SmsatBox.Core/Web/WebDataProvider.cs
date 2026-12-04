using System.Collections.Generic;

namespace SmsatBox.Core.Web;

/// <summary>
/// Web 页面的数据提供者。
///
/// WebServer 不直接碰数据库，通过这个抽象拿数据，
/// 这样 Core 内部的存储细节不会泄漏到 Web 层。
/// </summary>
public sealed class WebDataProvider
{
    public string DeviceName { get; init; } = "SMSATBOX";
    public string? Model { get; init; }
    public string? Carrier { get; init; }
    public int SignalDbm { get; init; } = 99;
    public bool Online { get; init; }
    public bool VoiceAvailable { get; init; }

    public int TotalMessages { get; init; }
    public int UnreadMessages { get; init; }
    public int MissedCalls { get; init; }

    /// <summary>取消息列表。</summary>
    public Func<int, bool, bool, List<WebMessage>> GetMessages { get; init; } =
        (_, _, _) => new List<WebMessage>();

    /// <summary>标记单条已读。</summary>
    public Action<long> MarkRead { get; init; } = _ => { };

    /// <summary>全部标为已读。</summary>
    public Action MarkAllRead { get; init; } = () => { };

    /// <summary>发送短信。</summary>
    public Func<string, string, (bool Ok, string? Error)> SendSms { get; init; } =
        (_, _) => (false, "未实现");
}

/// <summary>Web 页面用的一条消息。</summary>
public sealed class WebMessage
{
    public long Id { get; set; }
    public string Kind { get; set; } = "sms";
    public string Number { get; set; } = "";
    public string? Contact { get; set; }
    public string? Carrier { get; set; }
    public string Content { get; set; } = "";
    public string? Code { get; set; }
    public string? Outcome { get; set; }
    public double? RingSeconds { get; set; }
    public string At { get; set; } = "";
    public bool IsRead { get; set; }
}
