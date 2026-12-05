using System.Collections.Generic;

namespace SmsatBox.Core.Mms;

/// <summary>
/// WAP-209 / OMA MMS-ENC 用到的头部字段令牌与取值表。
///
/// ══════════════════════════════════════════════════════════════════
///  为什么需要这张表：MMS 在空口上不是文本协议
/// ══════════════════════════════════════════════════════════════════
///
/// 彩信通知（WAP PUSH）和彩信正文（m-retrieve-conf / m-send-req）在
/// 空口上都是二进制编码：每个头部字段只有 1 个字节的令牌，
/// 例如 <c>0x83</c> 就代表 <c>X-Mms-Content-Location</c>。
///
/// 这些编号定义在 WAP-209（MMS 1.0）与 OMA MMS-ENC（1.1 以后）的
/// Table 25 里，和 HTTP 头名字没有可推导关系，只能查表。
/// 官方手册 ML307A 侧只给了 HTTP 栈，不含 MMS 编解码，
/// 所以这张表是本目录下所有解析/组装的唯一依据。
///
/// 注意：字段令牌一律是「0x80 | 编号」，即最高位置 1，
/// 所以它们和「值」（短整数、文本串）不会混淆 —— 解析时靠这一点
/// 判断「我读到的是头部字段还是值」。
/// </summary>
internal static class MmsTokens
{
    // ------------------------------------------------------------------ 头部字段

    /// <summary>Bcc（暗送）。</summary>
    public const byte FieldBcc = 0x81;

    /// <summary>Cc（抄送）。</summary>
    public const byte FieldCc = 0x82;

    /// <summary>X-Mms-Content-Location：彩信正文的下载地址。WAP PUSH 里最关键的一个字段。</summary>
    public const byte FieldContentLocation = 0x83;

    /// <summary>Content-Type。</summary>
    public const byte FieldContentType = 0x84;

    /// <summary>Date（Unix 秒）。</summary>
    public const byte FieldDate = 0x85;

    /// <summary>X-Mms-Delivery-Report。</summary>
    public const byte FieldDeliveryReport = 0x86;

    /// <summary>X-Mms-Delivery-Time。</summary>
    public const byte FieldDeliveryTime = 0x87;

    /// <summary>X-Mms-Expiry：过期时间（通知里用来决定「还能不能下载」）。</summary>
    public const byte FieldExpiry = 0x88;

    /// <summary>From。</summary>
    public const byte FieldFrom = 0x89;

    /// <summary>X-Mms-Message-Class（Personal / Advertisement / …）。</summary>
    public const byte FieldMessageClass = 0x8A;

    /// <summary>X-Mms-Message-Id。</summary>
    public const byte FieldMessageId = 0x8B;

    /// <summary>X-Mms-Message-Type（第一条头部，决定这个 PDU 是什么）。</summary>
    public const byte FieldMessageType = 0x8C;

    /// <summary>X-Mms-MMS-Version。</summary>
    public const byte FieldMmsVersion = 0x8D;

    /// <summary>X-Mms-Message-Size。</summary>
    public const byte FieldMessageSize = 0x8E;

    /// <summary>X-Mms-Priority。</summary>
    public const byte FieldPriority = 0x8F;

    /// <summary>X-Mms-Read-Reply。</summary>
    public const byte FieldReadReply = 0x90;

    /// <summary>X-Mms-Report-Allowed。</summary>
    public const byte FieldReportAllowed = 0x91;

    /// <summary>X-Mms-Response-Status（m-send-conf 里的结果码）。</summary>
    public const byte FieldResponseStatus = 0x92;

    /// <summary>X-Mms-Response-Text。</summary>
    public const byte FieldResponseText = 0x93;

    /// <summary>X-Mms-Sender-Visibility。</summary>
    public const byte FieldSenderVisibility = 0x94;

    /// <summary>X-Mms-Status。</summary>
    public const byte FieldStatus = 0x95;

    /// <summary>Subject。</summary>
    public const byte FieldSubject = 0x96;

    /// <summary>To。</summary>
    public const byte FieldTo = 0x97;

    /// <summary>X-Mms-Transaction-Id。</summary>
    public const byte FieldTransactionId = 0x98;

    /// <summary>Content-ID（只出现在 multipart 的各 part 头部里）。</summary>
    public const byte FieldContentId = 0xC0;

    /// <summary>Content-Disposition（只出现在 part 头部里）。</summary>
    public const byte FieldContentDisposition = 0xC5;

    // ------------------------------------------------------------------ From 值

    /// <summary>From-value 里的「地址已给出」标记。</summary>
    public const byte FromAddressPresent = 0x80;

    /// <summary>From-value 里的「让 MMSC 插入地址」标记（收到它说明拿不到号码）。</summary>
    public const byte FromInsertAddress = 0x81;

    // ------------------------------------------------------------------ Message-Type

    /// <summary>m-send-req：上行发送（我们发给 MMSC 的）。</summary>
    public const byte MsgSendReq = 0x80;

    /// <summary>m-send-conf：上行发送的应答。</summary>
    public const byte MsgSendConf = 0x81;

    /// <summary>m-notification-ind：彩信通知（WAP PUSH 里承载的就是它）。</summary>
    public const byte MsgNotificationInd = 0x82;

    /// <summary>m-notifyresp-ind。</summary>
    public const byte MsgNotifyRespInd = 0x83;

    /// <summary>m-retrieve-conf：下行下载到的彩信正文。</summary>
    public const byte MsgRetrieveConf = 0x84;

    /// <summary>m-acknowledge-ind。</summary>
    public const byte MsgAcknowledgeInd = 0x85;

    /// <summary>m-delivery-ind。</summary>
    public const byte MsgDeliveryInd = 0x86;

    // ------------------------------------------------------------------ 常用取值

    /// <summary>Yes（布尔值）。</summary>
    public const byte ValueYes = 0x80;

    /// <summary>No（布尔值）。</summary>
    public const byte ValueNo = 0x81;

    /// <summary>Normal 优先级。</summary>
    public const byte ValuePriorityNormal = 0x81;

    /// <summary>Message-Class = Personal。</summary>
    public const byte ValueClassPersonal = 0x80;

    /// <summary>Date 值的「绝对时间」标记。</summary>
    public const byte ValueAbsolute = 0x80;

    /// <summary>Date 值的「相对时间（秒）」标记。</summary>
    public const byte ValueRelative = 0x81;

    /// <summary>m-send-conf 的 Response-Status = Ok。</summary>
    public const byte ResponseStatusOk = 0x80;

    // ------------------------------------------------------------------ 参数名

    /// <summary>参数名 Start（multipart/related 的根 part，通常是 SMIL）。</summary>
    public const byte ParamStart = 0x89;

    /// <summary>参数名 Type（根 part 的 MIME 类型）。</summary>
    public const byte ParamType = 0x8A;

    /// <summary>参数名 Name（part 的原始文件名）。</summary>
    public const byte ParamName = 0x85;

    // ------------------------------------------------------------------ 字符集

    /// <summary>UTF-8 的 MIBEnum（106）按 WSP 规则加 0x80。</summary>
    public const byte CharsetUtf8 = 0xEA;

    /// <summary>US-ASCII 的 MIBEnum（3）加 0x80。</summary>
    public const byte CharsetAscii = 0x83;

    /// <summary>ISO-8859-1 的 MIBEnum（4）加 0x80。</summary>
    public const byte CharsetLatin1 = 0x84;

    // ------------------------------------------------------------------ Content-Type 表

    /// <summary>multipart/related 在 WSP 里的 well-known 编号（短整数形式为 0xB3）。</summary>
    public const byte CtMultipartRelated = 0x33;

    /// <summary>well-known 媒体类型编号 → MIME 字符串。</summary>
    private static readonly Dictionary<int, string> WellKnownContentTypes = new()
    {
        [0x00] = "*/*",
        [0x01] = "text/*",
        [0x02] = "text/html",
        [0x03] = "text/plain",
        [0x04] = "text/x-hdml",
        [0x05] = "text/x-ttml",
        [0x06] = "text/x-vCalendar",
        [0x07] = "text/x-vCard",
        [0x08] = "text/vnd.wap.wml",
        [0x09] = "text/vnd.wap.wmlscript",
        [0x0A] = "text/vnd.wap.wta-event",
        [0x0B] = "multipart/*",
        [0x0C] = "multipart/mixed",
        [0x0D] = "multipart/form-data",
        [0x0E] = "multipart/byteranges",
        [0x0F] = "multipart/alternative",
        [0x10] = "application/*",
        [0x11] = "application/java-vm",
        [0x12] = "application/x-www-form-urlencoded",
        [0x13] = "application/x-hdmlc",
        [0x14] = "application/vnd.wap.wmlc",
        [0x15] = "application/vnd.wap.wmlscriptc",
        [0x16] = "application/vnd.wap.wta-eventc",
        [0x17] = "application/vnd.wap.uaprof",
        [0x18] = "application/vnd.wap.wtls-ca-certificate",
        [0x19] = "application/vnd.wap.wtls-user-certificate",
        [0x1A] = "application/x-x509-ca-cert",
        [0x1B] = "application/x-x509-user-cert",
        [0x1C] = "image/*",
        [0x1D] = "image/gif",
        [0x1E] = "image/jpeg",
        [0x1F] = "image/tiff",
        [0x20] = "image/png",
        [0x21] = "image/vnd.wap.wbmp",
        [0x22] = "application/vnd.wap.multipart.*",
        [0x23] = "application/vnd.wap.multipart.mixed",
        [0x24] = "application/vnd.wap.multipart.form-data",
        [0x25] = "application/vnd.wap.multipart.byteranges",
        [0x26] = "application/vnd.wap.multipart.alternative",
        [0x27] = "application/xml",
        [0x28] = "text/xml",
        [0x29] = "application/vnd.wap.wbxml",
        [0x2D] = "text/vnd.wap.si",
        [0x2E] = "application/vnd.wap.sic",
        [0x2F] = "text/vnd.wap.sl",
        [0x30] = "application/vnd.wap.slc",
        [0x3B] = "application/xhtml+xml",
        [0x3C] = "application/wml+xml",
        [0x3D] = "text/css",
        [0x3E] = "application/vnd.wap.mms-message",
        [0x33] = "application/vnd.wap.multipart.related",
        [0x34] = "application/vnd.wap.sia",
        [0x35] = "text/vnd.wap.connectivity-xml",
        [0x36] = "application/vnd.wap.connectivity-wbxml",
    };

    /// <summary>
    /// well-known 编号 → MIME 类型。
    ///
    /// ★ 表里有缺口（0x2A~0x2C、0x31~0x32、0x37 之后的大量 OMA 扩展）：
    ///   这些编号在不同厂家固件里含义会变，硬猜会给出错误的 MIME 类型，
    ///   反而让上层按错类型渲染。拿不到就返回 null，
    ///   由调用方用「内容嗅探」兜底（见 <see cref="MimeParser"/>）。
    /// </summary>
    public static string? MapContentType(int wellKnown) =>
        WellKnownContentTypes.TryGetValue(wellKnown, out var s) ? s : null;

    /// <summary>MIME 类型 → well-known 编号；只收录确定无歧义的几个。</summary>
    public static int? MapMimeToWellKnown(string mime)
    {
        var m = NormalizeMime(mime);
        return m switch
        {
            "text/plain" => 0x03,
            "text/html" => 0x02,
            "image/gif" => 0x1D,
            "image/jpeg" => 0x1E,
            "image/jpg" => 0x1E,
            "image/png" => 0x20,
            "image/vnd.wap.wbmp" => 0x21,
            "multipart/mixed" => 0x0C,
            "application/vnd.wap.multipart.related" => 0x33,
            "application/vnd.wap.multipart.mixed" => 0x23,
            "application/vnd.wap.mms-message" => 0x3E,
            _ => null
        };
    }

    /// <summary>去掉参数、转小写，得到裸的媒体类型。</summary>
    public static string NormalizeMime(string mime)
    {
        if (string.IsNullOrWhiteSpace(mime)) return "application/octet-stream";
        var semi = mime.IndexOf(';');
        var bare = (semi < 0 ? mime : mime[..semi]).Trim().ToLowerInvariant();
        return bare.Length == 0 ? "application/octet-stream" : bare;
    }

    /// <summary>字符集编号 → .NET 编码名。认不出的返回 null。</summary>
    public static string? MapCharset(int mibEnum) => mibEnum switch
    {
        0x83 => "us-ascii",
        0x84 => "iso-8859-1",
        0x85 => "iso-8859-2",
        0x86 => "iso-8859-3",
        0x87 => "iso-8859-4",
        0xEA => "utf-8",     // 106 = UTF-8
        0x6A => "utf-8",
        _ => null
    };
}
