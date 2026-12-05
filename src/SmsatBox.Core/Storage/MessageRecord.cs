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
    System = 2,

    /// <summary>彩信（MMS）。</summary>
    Mms = 3
}

/// <summary>
/// 发送状态机。
///
/// 只对外发消息（自己发的短信/彩信）有意义。
/// 接收方向永远是 0（None）。
/// </summary>
public enum SendStatus
{
    /// <summary>不是外发消息，或没有状态概念。</summary>
    None = 0,

    /// <summary>已排队，等待发送。</summary>
    Queued = 1,

    /// <summary>正在发送（已提交 AT+CMGS，等确认）。</summary>
    Sending = 2,

    /// <summary>已成功发出（收到 +CMGS 确认）。</summary>
    Sent = 3,

    /// <summary>发送失败，可重试。</summary>
    Failed = 4,

    /// <summary>已送达（收到状态报告 +CDS）。</summary>
    Delivered = 5,

    /// <summary>下载中（仅 MMS 接收，正在从 MMSC 拉取）。</summary>
    Downloading = 6,

    /// <summary>下载失败（仅 MMS 接收）。</summary>
    DownloadFailed = 7
}

/// <summary>
/// 一条已归档的消息（短信 / 彩信 / 通话 / 系统事件）。
/// </summary>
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

    // ------------------------------------------------------------------ 多卡槽

    /// <summary>
    /// 这条消息来自哪个卡槽。
    ///
    /// 0 = 卡槽 1（单卡设备的全部消息都是 0）。
    /// 多卡设备按 AT 层返回的卡槽号填。
    /// </summary>
    public int SlotId { get; set; }

    /// <summary>
    /// 卡槽显示名（如「工作号」「私人号」）。
    ///
    /// 不存数据库，从 AppSettings.SlotNames 查出来填充。
    /// </summary>
    public string? SlotName { get; set; }

    /// <summary>卡槽的显示文本：优先用自定义名，否则「卡槽 N」。</summary>
    public string SlotLabel => !string.IsNullOrWhiteSpace(SlotName)
        ? SlotName!
        : $"卡槽 {SlotId + 1}";

    // ------------------------------------------------------------------ 发送状态

    /// <summary>发送状态（仅外发消息有意义）。</summary>
    public SendStatus SendStatus { get; set; } = SendStatus.None;

    /// <summary>已重试次数。</summary>
    public int RetryCount { get; set; }

    /// <summary>最后一次失败原因。</summary>
    public string? LastError { get; set; }

    /// <summary>是否可重试。</summary>
    public bool CanRetry => SendStatus == SendStatus.Failed && RetryCount < 3;

    // ------------------------------------------------------------------ MMS

    /// <summary>
    /// MMS 附件列表（仅 Kind=Mms）。
    ///
    /// 存 JSON 序列化后的元数据，实际文件存磁盘。
    /// </summary>
    public string? AttachmentsJson { get; set; }

    /// <summary>MMS 是否含非图片附件（音视频），UI 需提示。</summary>
    public bool HasRichMedia { get; set; }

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

/// <summary>MMS 附件元数据。</summary>
public sealed class MmsAttachment
{
    /// <summary>MIME 类型，如 image/jpeg、audio/amr。</summary>
    public string ContentType { get; set; } = "";

    /// <summary>原始文件名（可能为空）。</summary>
    public string? FileName { get; set; }

    /// <summary>本地保存路径（相对数据目录）。</summary>
    public string? LocalPath { get; set; }

    /// <summary>字节数。</summary>
    public long Size { get; set; }

    /// <summary>
    /// 附件类别：text / image / audio / video / other。
    /// UI 按这个决定怎么渲染。
    /// </summary>
    public string Category => ContentType switch
    {
        var t when t.StartsWith("text/", StringComparison.OrdinalIgnoreCase) => "text",
        var t when t.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "image",
        var t when t.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "audio",
        var t when t.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "video",
        _ => "other"
    };
}
