using System.Collections.Generic;
using System.Text;

namespace SmsatBox.Core.Pdu;

/// <summary>短信字符编码。</summary>
public enum SmsCoding
{
    /// <summary>GSM 7 位默认字母表。</summary>
    Gsm7 = 0,
    /// <summary>UCS2（中文 / emoji 走这个）。</summary>
    Ucs2 = 1,
    /// <summary>未知。</summary>
    Unknown = 2
}

/// <summary>一页已编码的 PDU。</summary>
/// <param name="PduHex">完整 PDU 十六进制（含 SMSC 部分）。</param>
/// <param name="TpduLength">TPDU 字节数，供 AT+CMGS=&lt;len&gt; 使用。</param>
/// <param name="Sequence">本页序号（1 起）。</param>
/// <param name="Total">总页数。</param>
public sealed record PduPart(string PduHex, int TpduLength, int Sequence, int Total);

/// <summary>解出来的一条短信。</summary>
public sealed class IncomingSms
{
    public string Sender { get; init; } = "";
    public string Text { get; init; } = "";
    public string? ServiceCenter { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public SmsCoding Coding { get; init; } = SmsCoding.Gsm7;

    /// <summary>长短信参考号；非长短信为 null。</summary>
    public int? ConcatReference { get; init; }
    public int? ConcatTotal { get; init; }
    public int? ConcatSequence { get; init; }

    public string RawHex { get; init; } = "";

    /// <summary>是否属于长短信的分片。</summary>
    public bool IsMultipart => ConcatReference is not null && (ConcatTotal ?? 1) > 1;
}

/// <summary>
/// 短信 PDU 编解码（3GPP TS 23.040）。
///
/// 相比旧 ESP32 版新增的关键能力：
///   · 长短信 UDH 分段与重组（旧版完全没有，超 70 字会变成几条独立消息）
///   · 编码自动选择：纯 GSM 字符走 7bit（160 字/条），含中文走 UCS2（70 字/条）
///   · 状态报告解码
/// </summary>
public static class SmsPduCodec
{
    /// <summary>UCS2 单条最大字符数（140 字节 / 2）。</summary>
    public const int MaxUcs2Chars = 70;

    /// <summary>GSM 7bit 单条最大 septet 数。</summary>
    public const int MaxGsm7Septets = 160;

    /// <summary>带 UDH 时 UCS2 每段字符数（(140-6)/2 = 67）。</summary>
    public const int MaxUcs2CharsWithUdh = 67;

    /// <summary>带 UDH 时 7bit 每段 septet 数（160 - 7 = 153）。</summary>
    public const int MaxGsm7SeptetsWithUdh = 153;

    // ================================================================== 编码

    /// <summary>
    /// 把一条短信编码成一页或多页 PDU。长短信会自动分段。
    /// </summary>
    /// <param name="target">目标号码，可带 +。</param>
    /// <param name="text">正文。</param>
    /// <param name="smsc">短信中心号码；空则让网络用 SIM 卡内置的。</param>
    /// <param name="concatRef">长短信参考号 0-255。</param>
    public static List<PduPart> Encode(string target, string text, string? smsc = null, byte concatRef = 0)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("短信内容不能为空", nameof(text));

        return Gsm7Bit.CanEncode(text)
            ? EncodeGsm7(target, text, smsc, concatRef)
            : EncodeUcs2(target, text, smsc, concatRef);
    }

    private static List<PduPart> EncodeUcs2(string target, string text, string? smsc, byte concatRef)
    {
        var units = text.ToCharArray();

        // 先按「不分段」算，若超长再按分段容量重算
        var total = units.Length <= MaxUcs2Chars
            ? 1
            : (units.Length + MaxUcs2CharsWithUdh - 1) / MaxUcs2CharsWithUdh;

        var chunk = total == 1 ? MaxUcs2Chars : MaxUcs2CharsWithUdh;
        total = (units.Length + chunk - 1) / chunk;

        var smscPart = BuildSmsc(smsc);
        var parts = new List<PduPart>(total);

        for (var i = 0; i < total; i++)
        {
            var start = i * chunk;
            var len = Math.Min(chunk, units.Length - start);

            var ud = new List<byte>();
            if (total > 1)
                ud.AddRange(BuildUdh(concatRef, (byte)total, (byte)(i + 1)));

            for (var k = 0; k < len; k++)
            {
                var c = units[start + k];
                ud.Add((byte)(c >> 8));
                ud.Add((byte)(c & 0xFF));
            }

            var tpdu = BuildSubmitTpdu(target, dcs: 0x08, ud, udl: ud.Count);
            var full = Concat(smscPart, tpdu);

            parts.Add(new PduPart(Convert.ToHexString(full), tpdu.Length, i + 1, total));
        }

        return parts;
    }

    private static List<PduPart> EncodeGsm7(string target, string text, string? smsc, byte concatRef)
    {
        var septets = Gsm7Bit.ToSeptets(text);

        var total = septets.Count <= MaxGsm7Septets
            ? 1
            : (septets.Count + MaxGsm7SeptetsWithUdh - 1) / MaxGsm7SeptetsWithUdh;

        var chunk = total == 1 ? MaxGsm7Septets : MaxGsm7SeptetsWithUdh;
        total = (septets.Count + chunk - 1) / chunk;

        var smscPart = BuildSmsc(smsc);
        var parts = new List<PduPart>(total);

        for (var i = 0; i < total; i++)
        {
            var start = i * chunk;
            var len = Math.Min(chunk, septets.Count - start);
            var slice = septets.GetRange(start, len);

            int udl;
            var ud = new List<byte>();

            if (total > 1)
            {
                var udh = BuildUdh(concatRef, (byte)total, (byte)(i + 1));
                ud.AddRange(PackWithUdh(udh, slice));

                // UDL 以 septet 计：UDH 占整数个 septet，再加正文
                udl = UdhSeptets(udh.Count) + slice.Count;
            }
            else
            {
                ud.AddRange(Gsm7Bit.Pack(slice));
                udl = slice.Count;
            }

            var tpdu = BuildSubmitTpdu(target, dcs: 0x00, ud, udl);
            var full = Concat(smscPart, tpdu);

            parts.Add(new PduPart(Convert.ToHexString(full), tpdu.Length, i + 1, total));
        }

        return parts;
    }

    /// <summary>UDH 字节数换算成占用的 septet 数（向上取整）。</summary>
    private static int UdhSeptets(int udhByteCount) => (udhByteCount * 8 + 6) / 7;

    /// <summary>
    /// 7bit 正文与 UDH 一起打包。
    ///
    /// 规则：UDH 原样按比特写在最前面（它本身不做 7bit 编码），
    /// 之后补齐到整 septet 边界，正文 septet 从下一 septet 开始排。
    /// </summary>
    private static byte[] PackWithUdh(List<byte> udh, List<byte> septets)
    {
        var udhSeptets = UdhSeptets(udh.Count);
        var totalSeptets = udhSeptets + septets.Count;
        var octets = new byte[(totalSeptets * 7 + 7) / 8];

        // 1) UDH 原始比特，从 bit 0 开始
        var bit = 0;
        foreach (var b in udh)
        {
            for (var k = 0; k < 8; k++, bit++)
            {
                if ((b & (1 << k)) == 0) continue;
                var idx = bit >> 3;
                if (idx < octets.Length) octets[idx] |= (byte)(1 << (bit & 7));
            }
        }

        // 2) 正文从 UDH 占用后的 septet 边界开始
        bit = udhSeptets * 7;
        foreach (var s in septets)
        {
            var v = s & 0x7F;
            for (var k = 0; k < 7; k++, bit++)
            {
                if ((v & (1 << k)) == 0) continue;
                var idx = bit >> 3;
                if (idx < octets.Length) octets[idx] |= (byte)(1 << (bit & 7));
            }
        }

        return octets;
    }

    /// <summary>6 字节 UDH：UDHL + IEI(00) + IEDL(03) + 参考号 + 总条数 + 本条序号。</summary>
    private static List<byte> BuildUdh(byte reference, byte total, byte sequence) => new()
    {
        0x05, 0x00, 0x03, reference, total, sequence
    };

    /// <summary>构造 SMS-SUBMIT 的 TPDU（不含 SMSC）。</summary>
    private static byte[] BuildSubmitTpdu(string target, byte dcs, List<byte> ud, int udl)
    {
        var digits = new string(target.Where(char.IsDigit).ToArray());
        if (digits.Length == 0)
            throw new ArgumentException("号码无效", nameof(target));

        var isInternational = target.TrimStart().StartsWith('+') || digits.Length > 11;

        var bytes = new List<byte>
        {
            0x01,                   // SMS-SUBMIT，VPF=0（无有效期字段）
            0x00,                   // Message Reference，0=模组自动分配
            (byte)digits.Length     // 目标号码位数
        };

        bytes.Add(isInternational ? (byte)0x91 : (byte)0x81);
        bytes.AddRange(EncodeBcd(digits));

        bytes.Add(0x00);            // PID：普通点对点
        bytes.Add(dcs);             // DCS
        bytes.Add((byte)udl);       // UDL
        bytes.AddRange(ud);

        return bytes.ToArray();
    }

    /// <summary>SMSC 部分；号码为空返回单字节 0x00（用 SIM 内置）。</summary>
    private static byte[] BuildSmsc(string? smsc)
    {
        if (string.IsNullOrWhiteSpace(smsc)) return new byte[] { 0x00 };

        var digits = new string(smsc.Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return new byte[] { 0x00 };

        var bcd = EncodeBcd(digits);
        var result = new byte[1 + 1 + bcd.Length];
        result[0] = (byte)(1 + bcd.Length);   // 长度 = TOA + BCD
        result[1] = 0x91;                      // 国际号码
        Array.Copy(bcd, 0, result, 2, bcd.Length);
        return result;
    }

    /// <summary>号码 → 半字节交换 BCD，奇数位补 F。</summary>
    private static byte[] EncodeBcd(string digits)
    {
        var count = (digits.Length + 1) / 2;
        var result = new byte[count];

        for (var i = 0; i < count; i++)
        {
            var loIdx = i * 2;
            var hiIdx = i * 2 + 1;

            var lo = loIdx < digits.Length ? (byte)(digits[loIdx] - '0') : (byte)0x0F;
            var hi = hiIdx < digits.Length ? (byte)(digits[hiIdx] - '0') : (byte)0x0F;

            result[i] = (byte)((hi << 4) | lo);
        }

        return result;
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        Array.Copy(a, 0, r, 0, a.Length);
        Array.Copy(b, 0, r, a.Length, b.Length);
        return r;
    }

    // ================================================================== 解码

    /// <summary>解码一条 PDU 十六进制串。</summary>
    public static IncomingSms Decode(string pduHex)
    {
        var hex = new string(pduHex.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length % 2 != 0) hex = hex[..^1];

        var data = Convert.FromHexString(hex);
        var pos = 0;

        // ---- SMSC ----
        var smscLen = data[pos++];
        string? smsc = null;
        if (smscLen > 0)
        {
            smsc = DecodeAddress(data, ref pos, smscLen - 1, out _);
        }

        var first = data[pos++];
        var mti = first & 0x03;

        return mti switch
        {
            0x00 => DecodeDeliver(data, pos, smsc, first),
            0x02 => DecodeStatusReport(data, pos, smsc),
            _ => throw new NotSupportedException($"暂不支持的报文类型 MTI=0x{mti:X2}")
        };
    }

    private static IncomingSms DecodeDeliver(byte[] data, int pos, string? smsc, byte first)
    {
        var sender = DecodeAddress(data, ref pos, -1, out _);

        pos++;                 // PID
        var dcs = data[pos++];

        var scts = DecodeTimestamp(data, pos);
        pos += 7;

        var udl = data[pos++];
        var coding = DetermineCoding(dcs);

        // ---- UDH ----
        var hasUdh = (first & 0x40) != 0;
        var udhl = 0;
        int? concatRef = null, concatTotal = null, concatSeq = null;

        if (hasUdh && pos < data.Length)
        {
            udhl = data[pos];
            if (udhl > 0) ParseUdh(data, pos, ref concatRef, ref concatTotal, ref concatSeq);
        }

        string text;

        if (coding == SmsCoding.Ucs2)
        {
            // pos 指向 UD 的第一个字节（即 UDHL 或数据本身）
            // 无 UDH 时直接是数据；有 UDH 时先跳过 UDHL 字节 + UDH 内容
            var start = udhl > 0 ? pos + 1 + udhl : pos;
            var byteLen = udhl > 0 ? udl - udhl : udl;

            var sb = new StringBuilder();
            var end = Math.Min(data.Length, start + byteLen);

            for (var i = start; i + 1 < end; i += 2)
                sb.Append((char)((data[i] << 8) | data[i + 1]));

            text = sb.ToString();
        }
        else
        {
            var udhByteTotal = udhl > 0 ? 1 + udhl : 0;
            var skipSeptets = udhByteTotal > 0 ? UdhSeptets(udhByteTotal) : 0;
            var textSeptets = Math.Max(0, udl - skipSeptets);

            var start = pos;
            var available = Math.Max(0, data.Length - start);
            var all = Gsm7Bit.Unpack(new ReadOnlySpan<byte>(data, start, available), skipSeptets + textSeptets);

            var payload = new byte[textSeptets];
            var srcStart = Math.Min(skipSeptets, all.Length);
            var copy = Math.Min(textSeptets, all.Length - srcStart);
            if (copy > 0) Array.Copy(all, srcStart, payload, 0, copy);

            text = Gsm7Bit.FromSeptets(payload);
        }

        return new IncomingSms
        {
            Sender = sender,
            Text = text,
            ServiceCenter = smsc,
            Timestamp = scts,
            Coding = coding,
            ConcatReference = concatRef,
            ConcatTotal = concatTotal,
            ConcatSequence = concatSeq,
            RawHex = Convert.ToHexString(data)
        };
    }

    private static IncomingSms DecodeStatusReport(byte[] data, int pos, string? smsc)
    {
        var mr = data[pos++];
        var recipient = DecodeAddress(data, ref pos, -1, out _);

        var scts = DecodeTimestamp(data, pos);
        pos += 7;

        var deliverTime = DecodeTimestamp(data, pos);
        pos += 7;

        var status = pos < data.Length ? data[pos] : (byte)0;

        return new IncomingSms
        {
            Sender = recipient,
            Text = $"[状态报告] 消息号={mr} 状态=0x{status:X2} 送达={deliverTime:yyyy-MM-dd HH:mm:ss}",
            ServiceCenter = smsc,
            Timestamp = scts,
            Coding = SmsCoding.Gsm7,
            RawHex = Convert.ToHexString(data)
        };
    }

    /// <summary>解析 UDH 里的长短信信息单元。pos 指向 UDHL 字节。</summary>
    private static void ParseUdh(byte[] data, int pos,
        ref int? reference, ref int? total, ref int? seq)
    {
        var udhl = data[pos];
        var i = pos + 1;
        var end = Math.Min(pos + 1 + udhl, data.Length);

        while (i + 1 < end)
        {
            var iei = data[i];
            var iedl = data[i + 1];
            var p = i + 2;

            if (p + iedl > end) break;

            if (iei == 0x00 && iedl == 3)
            {
                reference = data[p];
                total = data[p + 1];
                seq = data[p + 2];
            }
            else if (iei == 0x08 && iedl == 4)
            {
                reference = (data[p] << 8) | data[p + 1];
                total = data[p + 2];
                seq = data[p + 3];
            }

            i = p + iedl;
        }
    }

    /// <summary>
    /// 解出号码。
    /// fixedLen &gt;= 0 用于 SMSC（长度由外部给出）；-1 用于 TP-DA / TP-OA（长度字节在前）。
    /// </summary>
    private static string DecodeAddress(byte[] data, ref int pos, int fixedLen, out int digitCount)
    {
        int bcdLen;
        byte toa;

        if (fixedLen >= 0)
        {
            // SMSC：长度由 external 给出，此时 toa 是第一个字节
            toa = pos < data.Length ? data[pos] : (byte)0x91;
            pos++;
            bcdLen = Math.Min(fixedLen, Math.Max(0, data.Length - pos));
            digitCount = fixedLen * 2;
        }
        else
        {
            var addrLen = pos < data.Length ? data[pos] : 0;
            pos++;
            toa = pos < data.Length ? data[pos] : (byte)0x91;
            pos++;
            bcdLen = (addrLen + 1) / 2;
            digitCount = addrLen;
            bcdLen = Math.Min(bcdLen, Math.Max(0, data.Length - pos));
        }

        var bcd = new byte[bcdLen];
        Array.Copy(data, pos, bcd, 0, bcdLen);
        pos += bcdLen;

        var digits = BcdToDigits(bcd, digitCount);

        // TOA 高 4 位 = 0x1 表示国际号码（E.164），需要补 +
        var isIntl = (toa & 0x70) == 0x10;
        return isIntl && digits.Length > 0 ? "+" + digits : digits;
    }

    /// <summary>BCD → 数字串，跳过 F 填充。</summary>
    private static string BcdToDigits(byte[] bcd, int maxDigits)
    {
        var sb = new StringBuilder();
        foreach (var b in bcd)
        {
            var lo = b & 0x0F;
            var hi = (b >> 4) & 0x0F;

            if (lo <= 9) sb.Append((char)('0' + lo));
            if (hi <= 9) sb.Append((char)('0' + hi));
        }

        var s = sb.ToString();
        return s.Length > maxDigits && maxDigits > 0 ? s[..maxDigits] : s;
    }

    /// <summary>解 7 字节 SCTS 时间戳（半字节交换，时区以 15 分钟为单位）。</summary>
    private static DateTimeOffset DecodeTimestamp(byte[] data, int pos)
    {
        try
        {
            if (pos + 6 >= data.Length) return DateTimeOffset.Now;

            static int Swapped(byte b) => (b & 0x0F) * 10 + (b >> 4);

            var year = Swapped(data[pos]);
            var month = Swapped(data[pos + 1]);
            var day = Swapped(data[pos + 2]);
            var hour = Swapped(data[pos + 3]);
            var minute = Swapped(data[pos + 4]);
            var second = Swapped(data[pos + 5]);

            var tz = Swapped(data[pos + 6]);
            // 时区是有符号的，按 4 位补码处理
            if (tz >= 96) tz -= 128;
            var tzMinutes = tz * 15;

            var fullYear = year >= 90 ? 1900 + year : 2000 + year;
            if (month is < 1 or > 12 || day is < 1 or > 31) return DateTimeOffset.Now;

            var local = new DateTime(fullYear, month, day,
                Math.Clamp(hour, 0, 23), Math.Clamp(minute, 0, 59), Math.Clamp(second, 0, 59),
                DateTimeKind.Unspecified);

            // 时区差值限制在 ±14 小时，超出的当作无时区
            if (tzMinutes is < -14 * 60 or > 14 * 60) tzMinutes = 0;
            return new DateTimeOffset(local, TimeSpan.FromMinutes(tzMinutes));
        }
        catch
        {
            return DateTimeOffset.Now;
        }
    }

    /// <summary>
    /// 根据 DCS 判断编码方式。
    ///
    /// DCS 的位含义（3GPP 23.038）：
    ///   位 7-6 = 00 时，是「通用数据编码」，其中位 3-2 定义字符集：
    ///     00 = GSM 7bit（默认字母表）
    ///     01 = 8bit 数据
    ///     10 = UCS2
    ///     11 = 保留
    ///   所以 0x08 = 0000 1000，位 3-2 = 10 → UCS2。
    ///
    /// 之前按 (dcs >> 4) 判分组是错的：0x08 >> 4 == 0，会被误判成 Gsm7。
    /// </summary>
    private static SmsCoding DetermineCoding(byte dcs)
    {
        // 位 7-6 = 00：通用数据编码
        if ((dcs & 0xC0) == 0x00)
        {
            var charset = (dcs >> 2) & 0x03;
            return charset switch
            {
                0 => SmsCoding.Gsm7,   // 默认字母表
                1 => SmsCoding.Gsm7,   // 8bit 数据，当 7bit 处理（少见）
                2 => SmsCoding.Ucs2,   // UCS2
                _ => SmsCoding.Gsm7
            };
        }

        // 位 7-6 = 11：由消息类别决定，国内不常见，按 7bit 兜底
        // 位 7-6 = 10：预留
        return SmsCoding.Gsm7;
    }
}
