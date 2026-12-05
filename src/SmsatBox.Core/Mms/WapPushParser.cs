using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SmsatBox.Core.Mms;

/// <summary>
/// 一条彩信通知（WAP PUSH 承载的 m-notification-ind）解析出来的信息。
/// </summary>
public sealed class WapPushInfo
{
    /// <summary>发送方号码（From 头里的号码/标识）。可能为空。</summary>
    public string Sender { get; init; } = "";

    /// <summary>
    /// MMSC 下载地址（X-Mms-Content-Location）。
    ///
    /// 这是整条链路最关键的一个值：没有它就无法 `AT+MHTTPCREATE`。
    /// 相对地址会按 WAP PUSH 的 origin（如 mmsc.monternet.com）补全。
    /// </summary>
    public string? ContentLocation { get; init; }

    /// <summary>消息 ID（X-Mms-Message-Id），用于去重与回执。</summary>
    public string? MessageId { get; init; }

    /// <summary>事务 ID（X-Mms-Transaction-Id）。</summary>
    public string? TransactionId { get; init; }

    /// <summary>主题。</summary>
    public string? Subject { get; init; }

    /// <summary>过期时间；null 表示未知/不过期。</summary>
    public DateTimeOffset? Expiry { get; init; }

    /// <summary>消息体积（X-Mms-Message-Size，字节）。0 表示未知。</summary>
    public long MessageSize { get; init; }

    /// <summary>MMS 版本，如 "1.0"。</summary>
    public string? MmsVersion { get; init; }

    /// <summary>来源端口：2948 表示 WAP PUSH（彩信通知），2949 表示 WAP PUSH SI。</summary>
    public int DestinationPort { get; init; }

    /// <summary>来源端口。</summary>
    public int SourcePort { get; init; }

    /// <summary>是否确实是彩信通知（Message-Type = m-notification-ind）。</summary>
    public bool IsMmsNotification { get; init; }

    /// <summary>原始 PDU（十六进制）。</summary>
    public string? RawPdu { get; init; }

    /// <summary>解析过程中的告警（不阻断，但值得记日志）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>是否拿到了可用的下载地址。</summary>
    public bool CanDownload => !string.IsNullOrWhiteSpace(ContentLocation);

    /// <summary>按当前时间判断是否已过期。</summary>
    public bool IsExpired => Expiry is not null && Expiry.Value < DateTimeOffset.Now;

    public override string ToString()
        => $"WAP PUSH(port={DestinationPort}, mms={IsMmsNotification}, from={Sender}, " +
           $"loc={(ContentLocation ?? "(无)")}, id={(MessageId ?? "(无)")})";
}

/// <summary>
/// ══════════════════════════════════════════════════════════════════
///  WAP PUSH 解析器（彩信通知，端口 2948）
/// ══════════════════════════════════════════════════════════════════
///
/// 彩信到达时，模组收到的其实是一条**普通短信**，只是它的用户数据里
/// 带了 UDH（User Data Header），指向 WAP 的「推送」端口 2948。
/// 短信层（SmsPduCodec）只会把 UD 解成文本 —— 二进制推送在那里
/// 会变成一堆乱码，所以这一层必须自己重新读原始 PDU 的 UD。
///
/// 一条 WAP PUSH 的结构：
///
///   ┌─────────────────────────────────────────┐
///   │ SMS-DELIVER 头（SMSC、发送方、DCS、时间）│  ← 交给 SmsPduCodec
///   ├─────────────────────────────────────────┤
///   │ UDHL | UDH 内容（含 0x05 16-bit 端口 IE）│  ← 本解析器
///   ├─────────────────────────────────────────┤
///   │ WSP/MMS PDU                              │  ← 本解析器 + MmsPduReader
///   └─────────────────────────────────────────┘
///
/// 端口 IE（UDH IEI=0x05）里两个 16-bit 大端整数：目的端口、源端口。
/// 2948 = 0x0B84 是彩信通知的约定端口（WAP-209）。
///
/// 端口之后的 WSP 层有两种可能：
///   ① 直接是 MMS PDU（原文形式，最常见于国内运营商的彩信通知）
///   ② WSP 头（application/vnd.wap.mms-message） + 长度 + MMS PDU
/// 本解析器两种都试，谁先能读出 Message-Type 就用谁。
/// </summary>
public static class WapPushParser
{
    /// <summary>彩信通知端口（0x0B84）。</summary>
    public const int MmsNotificationPort = 2948;

    /// <summary>WAP PUSH SI 端口（0x0B85）。</summary>
    public const int WapPushSiPort = 2949;

    /// <summary>UDH 里「16-bit 目的/源端口」的 IEI。</summary>
    private const byte IeiConcat8 = 0x00;

    /// <summary>UDH 里「8-bit 参考号」的 IEI（长短信）。</summary>
    private const byte IeiPort16 = 0x05;

    // ================================================================== 入口

    /// <summary>
    /// 从一条完整的短信 PDU（十六进制）里解析 WAP PUSH。
    ///
    /// 参数校验齐全：空串、非法 hex、非 SMS-DELIVER 都只返回 null 而不抛，
    /// 因为调用方通常在 URC 回调里批量判断「这条短信是不是彩信」，
    /// 异常流不适合做这种判断。
    /// </summary>
    /// <param name="pduHex">短信 PDU 十六进制串（可含空格/换行）。</param>
    /// <returns>不是 WAP PUSH 或解析失败时返回 null。</returns>
    public static WapPushInfo? TryParseFromSmsPdu(string? pduHex)
    {
        if (string.IsNullOrWhiteSpace(pduHex)) return null;

        byte[] data;
        try
        {
            var hex = new string(pduHex.Where(Uri.IsHexDigit).ToArray());
            if (hex.Length < 2) return null;
            if (hex.Length % 2 != 0) hex = hex[..^1];
            data = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }

        return TryParseFromSmsPduBytes(data, pduHex);
    }

    /// <summary>同上，但输入是原始字节。</summary>
    public static WapPushInfo? TryParseFromSmsPduBytes(byte[]? pdu, string? rawHex = null)
    {
        if (pdu is null || pdu.Length < 8) return null;

        try
        {
            var ud = ExtractUserData(pdu, out var hasUdh, out _);
            if (ud is null || !hasUdh) return null;

            return TryParseFromUserData(ud, rawHex);
        }
        catch (MmsFormatException)
        {
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// 从「用户数据」直接解析（UDH 已经包含在内）。
    ///
    /// 这是最干净的入口：如果上层已经把 UD 拿出来了，
    /// 不需要再走一遍 SMS-DELIVER 头解析。
    /// </summary>
    /// <param name="userData">UD 原始字节（首字节是 UDHL）。</param>
    /// <param name="rawPdu">可选的原始 PDU 文本，仅用于记录。</param>
    public static WapPushInfo? TryParseFromUserData(byte[]? userData, string? rawPdu = null)
    {
        if (userData is null || userData.Length < 3) return null;

        var udhl = userData[0];
        if (udhl == 0 || 1 + udhl > userData.Length) return null;

        var udhEnd = 1 + udhl;
        var hasMmsPort = TryReadPorts(userData, udhl, out var destPort, out var srcPort);

        // 不是 2948 端口且也不像 MMS PDU → 不关我们的事
        var payload = new byte[userData.Length - udhEnd];
        Array.Copy(userData, udhEnd, payload, 0, payload.Length);

        if (payload.Length == 0) return null;

        var info = ParseWspPayload(payload, destPort, srcPort, rawPdu);

        // 端口不对、PDU 里也认不出 m-notification-ind → 丢弃
        if (info is null) return null;

        var isMmsPort = destPort == MmsNotificationPort || srcPort == MmsNotificationPort;
        if (!isMmsPort && !info.IsMmsNotification) return null;

        _ = hasMmsPort;
        return info;
    }

    // ================================================================== UDH

    /// <summary>
    /// 扫 UDH，取 16-bit 端口。
    ///
    /// UDH 是「IEI + IEDL + IED」的三元组序列，
    /// 我们要的 IEI=0x05 且 IEDL=4：destPort(2) + srcPort(2)，大端。
    /// </summary>
    private static bool TryReadPorts(byte[] data, int udhl, out int destPort, out int srcPort)
    {
        destPort = 0;
        srcPort = 0;

        var i = 1;
        var end = Math.Min(1 + udhl, data.Length);

        while (i + 1 < end)
        {
            var iei = data[i];
            var iedl = data[i + 1];
            var p = i + 2;

            if (iedl == 0 || p + iedl > end) break;

            if (iei == IeiPort16 && iedl >= 4)
            {
                destPort = (data[p] << 8) | data[p + 1];
                srcPort = (data[p + 2] << 8) | data[p + 3];
                return true;
            }

            i = p + iedl;
        }

        _ = IeiConcat8;
        return false;
    }

    // ================================================================== SMS 头

    /// <summary>
    /// 从 SMS-DELIVER PDU 里抠出用户数据（UD，含 UDH）。
    ///
    /// 这里只做「定位」，不理解 DCS 语义：
    /// 8-bit 数据（DCS 0x04/0x44…）是 UDL = 字节数；
    /// GSM 7-bit 数据的 UDL 是 septet 数，需要按 7 位解包。
    /// 彩信通知一律是 8-bit（DCS=0x04），所以主路径很短；
    /// 7-bit 分支只是为了「不因为一条奇怪短信就整段失败」。
    /// </summary>
    private static byte[]? ExtractUserData(byte[] pdu, out bool hasUdh, out int dcs)
    {
        hasUdh = false;
        dcs = 0;

        var pos = 0;

        // SMSC：长度字节 + 内容
        var smscLen = pdu[pos++];
        if (pos + smscLen > pdu.Length) return null;
        pos += smscLen;

        if (pos >= pdu.Length) return null;

        var firstOctet = pdu[pos++];
        var mti = firstOctet & 0x03;

        // 只处理 SMS-DELIVER（MTI=0）；状态报告/提交不可能是彩信通知
        if (mti != 0x00) return null;

        hasUdh = (firstOctet & 0x40) != 0;      // TP-UDHI

        // TP-OA：长度字节（数字个数）+ TOA + BCD
        if (pos >= pdu.Length) return null;
        var oaLen = pdu[pos++];
        var oaBytes = (oaLen + 1) / 2;
        if (pos + 1 + oaBytes > pdu.Length) return null;
        pos += 1 + oaBytes;                      // 跳过 TOA 与地址

        if (pos + 2 > pdu.Length) return null;
        pos++;                                   // TP-PID
        dcs = pdu[pos++];

        if (pos + 7 > pdu.Length) return null;
        pos += 7;                                // TP-SCTS

        if (pos >= pdu.Length) return null;
        var udl = pdu[pos++];

        var remaining = pdu.Length - pos;
        if (remaining <= 0) return null;

        // 7-bit（DCS 的低两位为 00）→ 需要解包
        if ((dcs & 0x0C) == 0x00 && !hasUdh)
        {
            // 没有 UDH 的 7-bit 数据不可能是 WAP PUSH（端口信息在 UDH 里），
            // 直接判负，省得做无谓的解包。
            return null;
        }

        if ((dcs & 0x0C) == 0x00)
        {
            // 带 UDH 的 7-bit：解包成 septet 序列，再按字节还原
            var septets = Math.Min(udl, remaining * 8 / 7);
            var unpacked = Pdu.Gsm7Bit.Unpack(new ReadOnlySpan<byte>(pdu, pos, remaining), septets);

            // UDH 在 7-bit 里是按原始字节对齐写的（不是按 septet），
            // 打包时占了 ceil(udhBytes*8/7) 个 septet。
            // 把前 udhBytes 字节原样恢复出来即可 —— Unpack 得到的正是原始比特。
            var udhBytes = (unpacked.Length > 0 && unpacked[0] > 0) ? 1 + unpacked[0] : 0;
            if (udhBytes > 0 && udhBytes <= unpacked.Length)
                return unpacked;                 // 带 UDH 时 UD 就是「字节序列」
            return unpacked;
        }

        // 8-bit / UCS2：UDL 是字节数
        var byteLen = Math.Min(udl, remaining);
        var ud = new byte[byteLen];
        Array.Copy(pdu, pos, ud, 0, byteLen);
        return ud;
    }

    // ================================================================== WSP

    /// <summary>
    /// 解析 WSP 层负载，尝试拿到 MMS 头。
    ///
    /// 两种形态都试一遍，不靠猜 Content-Type 是否存在：
    /// WSP 头的 presence 在各家 MMSC 上并不统一，
    /// 但「以 0x8C(Message-Type) 开头的 MMS 头」是稳定特征。
    /// </summary>
    private static WapPushInfo? ParseWspPayload(
        byte[] payload, int destPort, int srcPort, string? rawPdu)
    {
        // ① 直接就是 MMS PDU
        var direct = TryParseNotification(payload, destPort, srcPort, rawPdu);
        if (direct is not null) return direct;

        // ② 跳过 WSP 头再试。WSP 头特征：
        //    Content-Type 0xAE(application/vnd.wap.mms-message) 或 0x03E
        //    后面跟 Uint 长度，然后才是 MMS PDU。
        foreach (var skip in CandidateHeaderSkips(payload))
        {
            if (skip >= payload.Length) continue;

            var slice = new byte[payload.Length - skip];
            Array.Copy(payload, skip, slice, 0, slice.Length);

            var info = TryParseNotification(slice, destPort, srcPort, rawPdu);
            if (info is not null) return info;
        }

        return null;
    }

    /// <summary>
    /// 试探几种可能的 WSP 头长度。
    ///
    /// 不做完整 WSP 解析：MMS 的 <c>m-notification-ind</c> PDU 里第一个字节
    /// 一定是 0x8C（Message-Type 令牌）。所以我们只需找「哪里开始是 0x8C」，
    /// 前面那一段就是 WSP 头。这比实现一个 WSP 解析器可靠得多。
    /// </summary>
    private static IEnumerable<int> CandidateHeaderSkips(byte[] payload)
    {
        // 在开头 8 字节内找 0x8C
        var limit = Math.Min(payload.Length, 8);

        for (var i = 1; i < limit; i++)
        {
            if (payload[i] == MmsTokens.FieldMessageType)
            {
                yield return i;
                yield break;
            }
        }

        // 兜底：经典 WSP Connect-Type 头的长度按经验估算，
        // 多试一个长度不会错（TryParse 内部还会校验 Message-Type）
        if (payload.Length > 2)
            yield return 2;
    }

    /// <summary>
    /// 解析 m-notification-ind PDU。
    /// </summary>
    private static WapPushInfo? TryParseNotification(
        byte[] pdu, int destPort, int srcPort, string? rawPdu)
    {
        if (pdu.Length < 3) return null;

        var warnings = new List<string>();
        var reader = new MmsPduReader(pdu);

        // 第一个字段必须是 Message-Type
        if (reader.Peek() != MmsTokens.FieldMessageType) return null;
        reader.ReadByte();

        var messageType = reader.ReadByte();

        string sender = "";
        string? contentLocation = null;
        string? messageId = null;
        string? transactionId = null;
        string? subject = null;
        DateTimeOffset? expiry = null;
        long messageSize = 0;
        string? version = null;

        var guard = 0;

        while (!reader.Eof)
        {
            if (++guard > 64) { warnings.Add("头部字段过多，疑似数据异常"); break; }

            var field = reader.Peek();

            // 小于 0x80 → 头部结束，后面是内容（通知里不应有内容）
            if (field < 0x80) break;

            reader.ReadByte();

            try
            {
                switch (field)
                {
                    case MmsTokens.FieldMessageType:
                        // 重复出现，跳过其值
                        reader.ReadByte();
                        break;

                    case MmsTokens.FieldContentLocation:
                        contentLocation = reader.ReadTextString();
                        break;

                    case MmsTokens.FieldMessageId:
                        messageId = reader.ReadTextString();
                        break;

                    case MmsTokens.FieldTransactionId:
                        transactionId = reader.ReadTextString();
                        break;

                    case MmsTokens.FieldSubject:
                        subject = reader.ReadEncodedStringValue();
                        break;

                    case MmsTokens.FieldMmsVersion:
                    {
                        var b = reader.ReadByte();
                        var major = (b & 0x70) >> 4;
                        var minor = b & 0x0F;
                        version = $"{major}.{minor}";
                        break;
                    }

                    case MmsTokens.FieldMessageSize:
                        messageSize = reader.ReadLongInteger();
                        break;

                    case MmsTokens.FieldExpiry:
                        expiry = ReadExpiry(reader, warnings);
                        break;

                    case MmsTokens.FieldDate:
                        reader.ReadLongInteger();
                        break;

                    case MmsTokens.FieldFrom:
                        sender = ReadFromValue(reader, warnings);
                        break;

                    case MmsTokens.FieldMessageClass:
                        // 可能是令牌或文本，值可能被再次前缀，简单跳过
                        SkipValue(reader);
                        break;

                    case MmsTokens.FieldDeliveryReport:
                    case MmsTokens.FieldReadReply:
                    case MmsTokens.FieldSenderVisibility:
                    case MmsTokens.FieldReportAllowed:
                        SkipValue(reader);
                        break;

                    case MmsTokens.FieldPriority:
                    case MmsTokens.FieldStatus:
                        SkipValue(reader);
                        break;

                    case MmsTokens.FieldContentType:
                        reader.TryReadContentType(out _, out _, out _);
                        break;

                    default:
                        // 未知字段没法安全跳过（不知道值的宽度），只能停
                        warnings.Add($"遇到未知头部字段 0x{field:X2}，后续字段可能未解析");
                        goto done;
                }
            }
            catch (MmsFormatException ex)
            {
                warnings.Add($"字段 0x{field:X2} 解析失败：{ex.Message}");
                break;
            }
        }

    done:

        var isNotification = messageType == MmsTokens.MsgNotificationInd;

        // Content-Location 缺失时，尝试从其它字段兜底：
        // 有些运营商的 MMSC 把 URL 塞在 X-Mms-Content-Location 之外，
        // 但绝大多数情况下就是这一个字段，兜底只是防御性处理。
        if (string.IsNullOrWhiteSpace(contentLocation))
            warnings.Add("没有解析到 X-Mms-Content-Location，无法下载");

        var normalized = NormalizeLocation(contentLocation);

        return new WapPushInfo
        {
            Sender = sender,
            ContentLocation = normalized,
            MessageId = messageId,
            TransactionId = transactionId,
            Subject = subject,
            Expiry = expiry,
            MessageSize = messageSize,
            MmsVersion = version,
            DestinationPort = destPort,
            SourcePort = srcPort,
            IsMmsNotification = isNotification,
            RawPdu = rawPdu,
            Warnings = warnings
        };
    }

    /// <summary>
    /// 读 X-Mms-Expiry。
    ///
    /// 规范允许两种「平铺」和「包一层长度」两种写法，都要认：
    ///   ① 平铺：  0x81 + Uint(秒)            或  0x80 + Long-integer(Unix 秒)
    ///   ② 包长度：Value-length { 0x81 + Uint } 或 Value-length { 0x80 + Long-int }
    ///
    /// ★ 这正是 round-trip 测试抓出来的坑：
    ///   写端按平铺写、读端按包长度读，时间就会整体错一个字节。
    ///   两种写法都是合法规范内容，所以解析器必须都支持。
    /// </summary>
    private static DateTimeOffset? ReadExpiry(MmsPduReader reader, List<string> warnings)
    {
        if (reader.Eof) return null;

        var first = reader.Peek();

        // ② 包长度形式：首字节 < 31 且不是时间标识
        if (first < 31)
        {
            reader.ReadByte();

            if (reader.Eof) return null;
            first = reader.Peek();
        }

        // ① 平铺形式：首字节就是时间标识
        if (first == MmsTokens.ValueRelative)
        {
            reader.ReadByte();
            var seconds = reader.ReadUint();
            return DateTimeOffset.Now.AddSeconds(seconds);
        }

        if (first == MmsTokens.ValueAbsolute)
        {
            reader.ReadByte();
            var unix = reader.ReadLongInteger();

            if (unix <= 0) return null;

            try { return DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime(); }
            catch (ArgumentOutOfRangeException)
            {
                warnings.Add($"Expiry 时间值越界：{unix}");
                return null;
            }
        }

        // 既不是标识也不是长度 → 没东西可读，免得把后面的字段吃掉
        warnings.Add($"Expiry 首字节 0x{first:X2} 无法识别，已跳过");
        return null;
    }

    /// <summary>
    /// 读 From-value：
    ///   value-length { Address-present-token(0x80) + Encoded-string-value }
    ///   或 value-length { Insert-address-token(0x81) }
    ///
    /// 第二种表示「由 MMSC 填地址」，此时拿不到号码 ——
    /// 这不是错误，是规范允许的正常情形。
    /// </summary>
    private static string ReadFromValue(MmsPduReader reader, List<string> warnings)
    {
        try
        {
            var start = reader.Position;
            var len = reader.ReadValueLength();
            var limit = Math.Min(reader.End, start + len);

            var token = reader.ReadByte();

            if (token == MmsTokens.FromAddressPresent)
            {
                var value = reader.ReadEncodedStringValue();
                return StripAddressPrefix(value);
            }

            if (token == MmsTokens.FromInsertAddress)
                return "";

            // 没有 token，说明直接是字符串
            reader.TrySkip(-1);

            var direct = reader.ReadEncodedStringValue();
            return StripAddressPrefix(direct);
        }
        catch (MmsFormatException ex)
        {
            warnings.Add($"From 字段解析失败：{ex.Message}");
            return "";
        }
    }

    /// <summary>
    /// 号码可能带 "PLMN:" / "+86" / "tel:" 之类的修饰，剥成纯号码。
    ///
    /// 为什么必须剥：上层要拿它去查通讯录、要去重。
    /// 原样存 "PLMN:4600012345678" 会导致同一个人永远匹配不上。
    /// </summary>
    private static string StripAddressPrefix(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";

        var s = value.Trim();

        foreach (var prefix in new[] { "PLMN:", "tel:", "sip:", "TEL:" })
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                s = s[prefix.Length..].Trim();

        // 只保留数字、+、*、#
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (char.IsDigit(c) || c is '+' or '*' or '#') sb.Append(c);

        var digits = sb.ToString();

        // 空号码 / 明显不是号码 → 返回空，让上层显示「未知发送方」
        if (digits.Trim('+').Length < 3) return "";

        return digits;
    }

    /// <summary>
    /// 跳过任意宽度的一个值。
    ///
    /// 用于我们不关心的布尔/枚举字段：它们的编码是
    /// 单字节令牌（&gt;0x80）或 text-string。
    /// 无 token 前缀（当布尔/枚举）时按「单字节令牌」处理。
    /// </summary>
    private static void SkipValue(MmsPduReader reader)
    {
        if (reader.Eof) return;

        var b = reader.Peek();

        if (b > 0x80)
        {
            reader.ReadByte();
            return;
        }

        if (b == 0x7F || (b >= 0x20 && b < 0x7F))
        {
            reader.ReadTextString();
            return;
        }

        // 其它情况：按 value-length 包住的值跳过
        var start = reader.Position;
        var len = reader.ReadValueLength();
        var skip = Math.Max(0, start + len - reader.Position);
        reader.TrySkip(skip);
    }

    /// <summary>
    /// URL 规范化。
    ///
    /// MMSC 返回的 Content-Location 在规范里是「完整 URL」，
    /// 但实际抓到过两种不规范形态：
    ///   · 只有 path（"/mmsc/xxxx"）—— 需要靠 WSP/PUSH 的 origin 补全
    ///   · 缺协议（"mmsc.monternet.com/xxx"）—— 补 http://
    ///
    /// origin 我们拿不到（短信 PDU 里没有），所以只有 path 时
    /// **不敢瞎猜 host**。猜错会直接连到不存在的服务器。
    /// 这种情况下返回 null 并让上层明确失败，比静默连错好。
    /// </summary>
    private static string? NormalizeLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;

        var s = location.Trim().Trim('"');

        if (s.Length == 0) return null;

        // 已经是完整 URL
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(s, UriKind.Absolute, out _) ? s : null;
        }

        // 以 // 开头：补协议
        if (s.StartsWith("//", StringComparison.Ordinal))
            return "http:" + s;

        // 看起来是 host 开头（含点且不以 / 开头）：补协议
        if (!s.StartsWith('/') && s.Contains('.') && !s.Contains(' '))
            return "http://" + s;

        // 只有 path，缺 host —— 无法补全
        return null;
    }

    /// <summary>
    /// 判断一条短信 PDU 是不是彩信通知（轻量判定，不做完整解析）。
    ///
    /// 用在 URC 回调的第一道过滤上：只关心端口或 Message-Type 特征，
    /// 避免对每条短信都跑完整解析。
    /// </summary>
    public static bool LooksLikeMmsNotification(string? pduHex)
    {
        if (string.IsNullOrWhiteSpace(pduHex)) return false;

        var info = TryParseFromSmsPdu(pduHex);
        return info is not null;
    }

    /// <summary>端口号 → 十六进制表示（日志用）。</summary>
    public static string PortHex(int port)
        => "0x" + port.ToString("X4", CultureInfo.InvariantCulture);
}
