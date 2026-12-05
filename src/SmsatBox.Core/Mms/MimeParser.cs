using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SmsatBox.Core.Storage;

namespace SmsatBox.Core.Mms;

/// <summary>
/// 从彩信里解析出来的一个 part。
/// </summary>
public sealed class MmsPart
{
    /// <summary>MIME 类型（小写、无参数），如 image/jpeg。</summary>
    public string ContentType { get; init; } = "application/octet-stream";

    /// <summary>Content-Transfer-Encoding（base64 / quoted-printable / 8bit / binary）。</summary>
    public string? TransferEncoding { get; init; }

    /// <summary>Content-ID（形如 &lt;abc@mms&gt;，带尖括号）。SMIL 用它引用本 part。</summary>
    public string? ContentId { get; init; }

    /// <summary>Content-Location（原始文件名 / SMIL 里的 src）。</summary>
    public string? ContentLocation { get; init; }

    /// <summary>举名（Content-Type 的 name 参数或 Content-Disposition 的 filename）。</summary>
    public string? FileName { get; init; }

    /// <summary>原始文件名（同上，UI 展示用；与 FileName 同源）。</summary>
    public string? Name => FileName;

    /// <summary>Content-Disposition（inline / attachment）。</summary>
    public string? Disposition { get; init; }

    /// <summary>字符集（text 类有意义）。</summary>
    public string? Charset { get; init; }

    /// <summary>解码后的原始字节。</summary>
    public byte[] Data { get; init; } = Array.Empty<byte>();

    /// <summary>字节数。</summary>
    public long Size => Data.Length;

    /// <summary>part 类别：text / image / audio / video / other。</summary>
    public string Category => ContentType switch
    {
        var t when t.StartsWith("text/", StringComparison.OrdinalIgnoreCase) => "text",
        var t when t.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "image",
        var t when t.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "audio",
        var t when t.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "video",
        _ => "other"
    };

    /// <summary>是不是 SMIL 布局文件。</summary>
    public bool IsSmil => ContentType.Equals("application/smil", StringComparison.OrdinalIgnoreCase)
                       || ContentType.Equals("application/smil+xml", StringComparison.OrdinalIgnoreCase)
                       || ContentType.Equals("text/smil", StringComparison.OrdinalIgnoreCase)
                       || (ContentLocation?.EndsWith(".smil", StringComparison.OrdinalIgnoreCase) ?? false)
                       || (FileName?.EndsWith(".smil", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// 按字符集把文本 part 解成字符串。
    ///
    /// 依次尝试：声明的字符集 → UTF-8（严格）→ GB18030（国内运营商常见）→ Latin1。
    /// 为什么不直接用 UTF-8：国内 MMSC 的 text/plain 常有
    /// 不声明字符集的 GBK 内容，硬按 UTF-8 解会得到 U+FFFD。
    /// </summary>
    public string GetText()
    {
        if (Data.Length == 0) return "";

        if (!string.IsNullOrWhiteSpace(Charset))
        {
            var declared = TryDecode(Data, Charset!);
            if (declared is not null) return declared;
        }

        // BOM 优先
        if (Data.Length >= 3 && Data[0] == 0xEF && Data[1] == 0xBB && Data[2] == 0xBF)
            return Encoding.UTF8.GetString(Data, 3, Data.Length - 3);
        if (Data.Length >= 2 && Data[0] == 0xFF && Data[1] == 0xFE)
            return Encoding.Unicode.GetString(Data, 2, Data.Length - 2);
        if (Data.Length >= 2 && Data[0] == 0xFE && Data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(Data, 2, Data.Length - 2);

        var utf8 = TryDecodeStrict(Data, Encoding.UTF8);
        if (utf8 is not null) return utf8;

        var gb = TryDecode(Data, "gb18030");
        if (gb is not null) return gb;

        return Encoding.Latin1.GetString(Data);
    }

    private static string? TryDecode(byte[] data, string encodingName)
    {
        try
        {
            return Encoding.GetEncoding(encodingName).GetString(data);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 严格 UTF-8 解码：遇到非法序列返回 null。
    ///
    /// 这是判断「这段字节到底是不是 UTF-8」的唯一可靠方法：
    /// 宽松解码会把非法字节静默换成 U+FFFD，我们就没有办法再判断了。
    /// </summary>
    private static string? TryDecodeStrict(byte[] data, Encoding encoding)
    {
        try
        {
            var strict = (Encoding)encoding.Clone();
            strict.DecoderFallback = DecoderFallback.ExceptionFallback;
            return strict.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public override string ToString()
        => $"{ContentType} ({Size} B) loc={ContentLocation ?? "-"} cid={ContentId ?? "-"}";
}

/// <summary>SMIL 里一个区域的布局。</summary>
public sealed class SmilRegion
{
    /// <summary>区域 id，与 smil:text/img 的 region 属性对应。</summary>
    public string Id { get; init; } = "";

    /// <summary>左上角 X（像素或百分比原样保留）。</summary>
    public string? Left { get; init; }

    /// <summary>左上角 Y。</summary>
    public string? Top { get; init; }

    /// <summary>宽。</summary>
    public string? Width { get; init; }

    /// <summary>高。</summary>
    public string? Height { get; init; }

    public override string ToString() => $"{Id}@{Left},{Top} {Width}x{Height}";
}

/// <summary>SMIL 里的一条显示指令。</summary>
public sealed class SmilSlideItem
{
    /// <summary>元素类型：text / img / video / audio / ref。</summary>
    public string Kind { get; init; } = "ref";

    /// <summary>引用的 part（src / 文本内容）。text 类是正文，其它是 Content-Location 或 Content-ID。</summary>
    public string Src { get; init; } = "";

    /// <summary>区域 id。</summary>
    public string? Region { get; init; }

    /// <summary>持续秒数；null 表示未声明。</summary>
    public double? DurationSeconds { get; init; }

    public override string ToString() => $"{Kind}({Src})@{Region}";
}

/// <summary>一个「幻灯片」——同一屏同时显示的一组 part。</summary>
public sealed class SmilSlide
{
    /// <summary>本屏的元素。</summary>
    public IReadOnlyList<SmilSlideItem> Items { get; init; } = Array.Empty<SmilSlideItem>();

    /// <summary>本屏持续秒数（取最长元素）。</summary>
    public double? DurationSeconds { get; init; }

    public override string ToString()
        => $"slide[{string.Join("+", Items.Select(i => i.Kind + ":" + i.Src))}] {DurationSeconds}s";
}

/// <summary>解析后的 SMIL 布局。</summary>
public sealed class SmilLayout
{
    /// <summary>区域定义。</summary>
    public IReadOnlyList<SmilRegion> Regions { get; init; } = Array.Empty<SmilRegion>();

    /// <summary>分屏序列（按播放顺序）。</summary>
    public IReadOnlyList<SmilSlide> Slides { get; init; } = Array.Empty<SmilSlide>();

    /// <summary>是否解析成功（空布局也算「没有布局」，不是错误）。</summary>
    public bool HasContent => Slides.Count > 0 || Regions.Count > 0;

    public override string ToString()
        => $"SMIL: {Slides.Count} 屏, {Regions.Count} 区域";
}

/// <summary>整条彩信的解析结果。</summary>
public sealed class MmsMessage
{
    /// <summary>发送方号码。</summary>
    public string? Sender { get; init; }

    /// <summary>主题。</summary>
    public string? Subject { get; init; }

    /// <summary>消息 ID。</summary>
    public string? MessageId { get; init; }

    /// <summary>收件人（发送方向才有意义）。</summary>
    public IReadOnlyList<string> To { get; init; } = Array.Empty<string>();

    /// <summary>时间。</summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>所有 part（含 SMIL）。</summary>
    public IReadOnlyList<MmsPart> Parts { get; init; } = Array.Empty<MmsPart>();

    /// <summary>SMIL 布局；没有则为 null。</summary>
    public SmilLayout? Layout { get; init; }

    /// <summary>整条彩信的 MIME 类型（顶层）。</summary>
    public string RootContentType { get; init; } = "";

    /// <summary>解析告警。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>文本部分（SMIL 除外）。</summary>
    public IEnumerable<MmsPart> TextParts
        => Parts.Where(p => p.Category == "text" && !p.IsSmil);

    /// <summary>图片部分。</summary>
    public IEnumerable<MmsPart> ImageParts => Parts.Where(p => p.Category == "image");

    /// <summary>音频部分。</summary>
    public IEnumerable<MmsPart> AudioParts => Parts.Where(p => p.Category == "audio");

    /// <summary>视频部分。</summary>
    public IEnumerable<MmsPart> VideoParts => Parts.Where(p => p.Category == "video");

    /// <summary>是否含音视频（UI 需要提示「这是富媒体彩信」）。</summary>
    public bool HasRichMedia => AudioParts.Any() || VideoParts.Any();

    /// <summary>
    /// 拼出「纯文本摘要」：所有 text part 用换行连接。
    ///
    /// 用来填 MessageRecord.Content。即使没有 SMIL 也能给用户看到内容。
    /// </summary>
    public string BuildTextSummary()
    {
        var sb = new StringBuilder();
        foreach (var p in TextParts)
        {
            var t = p.GetText().Trim();
            if (t.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(t);
        }
        return sb.ToString();
    }

    public override string ToString()
        => $"MMS from={Sender} parts={Parts.Count} {RootContentType}";
}

/// <summary>
/// ══════════════════════════════════════════════════════════════════
///  MIME multipart 解析器（彩信下行正文）
/// ══════════════════════════════════════════════════════════════════
///
/// MMSC 返回的彩信正文有两种截然不同的外层格式，必须都支持：
///
///   ① 标准 MIME multipart（text 形态）
///      形如：
///        Content-Type: multipart/related; boundary="abc"; start="<smil>"
///        --abc
///        Content-Type: application/smil
///        ...
///      MMSC 走 HTTP/1.1 时常见这种（尤其是运营商网关做了转换）。
///
///   ② WAP 二进制 multipart（二进制形态）
///      也就是 application/vnd.wap.multipart.related，
///      结构是「part 数 + 每 part 的 header 长度/数据长度 + MMS 头 + 裸数据」，
///      没有 boundary 概念。手机直连 WAP 网关时一定是这种。
///
/// 解析时先按 ② 试（结构更确定，标志性强：前 2 个字节就是 Uint 形式的 part 数），
/// 不成再按 ① 试。
///
/// 为什么顺序不能反过来：① 的 boundary 是任意的，
/// 一段碰巧包含 "--" 的二进制数据也可能被误判为边界；
/// 而 ② 的可选校验（part 数与整体长度自洽）几乎不会误判。
/// </summary>
public static class MimeParser
{
    /// <summary>单个 part 的数据上限，防止畸形头导致 grep 到超大长度。</summary>
    public const int MaxPartBytes = 16 * 1024 * 1024;

    /// <summary>一条彩信允许的最大 part 数。</summary>
    public const int MaxParts = 64;

    // ================================================================== 入口

    /// <summary>
    /// 解析彩信正文。
    /// </summary>
    /// <param name="body">HTTP 响应体原始字节。</param>
    /// <param name="contentType">HTTP 响应的 Content-Type（用于取 boundary / start）。可为 null。</param>
    /// <returns>解析结果；永远不返回 null（失败时 Parts 为空并带 Warnings）。</returns>
    public static MmsMessage Parse(byte[]? body, string? contentType = null)
    {
        var warnings = new List<string>();

        if (body is null || body.Length == 0)
        {
            warnings.Add("响应体为空");
            return new MmsMessage { Warnings = warnings };
        }

        try
        {
            // ① WAP 二进制 multipart
            if (TryParseWapMultipart(body, warnings, out var wap))
            {
                wap = AttachSmil(wap, out var smil);
                return WithLayout(wap, smil, warnings);
            }

            // ② 标准 MIME multipart
            var boundary = ExtractBoundary(contentType) ?? ExtractBoundaryFromBody(body);

            if (boundary is not null)
            {
                var standard = ParseStandardMime(body, boundary, warnings);
                if (standard.Parts.Count > 0 || standard.Warnings.Count == 0)
                {
                    var withSmil = AttachSmil(standard, out var smil2);
                    return WithLayout(withSmil, smil2, warnings);
                }
            }

            // ③ 单 part（Content-Type 直接是 image/jpeg 等）
            var single = ParseSinglePart(body, contentType, warnings);
            return single;
        }
        catch (Exception ex) when (ex is MmsFormatException or ArgumentOutOfRangeException
                                       or IndexOutOfRangeException)
        {
            warnings.Add($"解析异常：{ex.Message}");
            return new MmsMessage { Warnings = warnings };
        }
    }

    private static MmsMessage WithLayout(MmsMessage msg, SmilLayout? layout, List<string> extraWarnings)
    {
        // ★ 必须无条件重建对象（而不是「没告警就返回 msg」）：
        //   Layout 是 init-only 属性，只能通过新对象设置。
        //   早期版本在无告警时直接返回 msg，导致解析出来的 SMIL 布局
        //   被静默丢弃 —— 测试里表现就是「布局 0 屏」。
        var all = msg.Warnings.Concat(extraWarnings).Distinct().ToList();

        return new MmsMessage
        {
            Sender = msg.Sender,
            Subject = msg.Subject,
            MessageId = msg.MessageId,
            To = msg.To,
            Date = msg.Date,
            Parts = msg.Parts,
            Layout = layout ?? msg.Layout,
            RootContentType = msg.RootContentType,
            Warnings = all
        };
    }

    // ================================================================== WAP 二进制 multipart

    /// <summary>
    /// 解析 application/vnd.wap.multipart.related（WAP-209 6.5）。
    ///
    /// 结构：&lt;n&gt; { &lt;headerLen&gt; &lt;dataLen&gt; &lt;header&gt; &lt;data&gt; } * n
    /// 其中 n / headerLen / dataLen 都是 WSP Uint。
    /// </summary>
    private static bool TryParseWapMultipart(byte[] body, List<string> warnings, out MmsMessage msg)
    {
        msg = new MmsMessage();

        if (body.Length < 3) return false;

        var reader = new MmsPduReader(body);

        // part 数：数量本身必须是合理的
        if (!reader.TryReadUint(out var count)) return false;
        if (count <= 0 || count > MaxParts) return false;

        var parts = new List<MmsPart>(count);

        for (var i = 0; i < count; i++)
        {
            if (!reader.TryReadUint(out var headerLen)) return Bail(out msg);
            if (!reader.TryReadUint(out var dataLen)) return Bail(out msg);

            if (headerLen < 0 || headerLen > reader.Remaining) return Bail(out msg);
            if (dataLen < 0 || dataLen > reader.Remaining - headerLen) return Bail(out msg);
            if (dataLen > MaxPartBytes) return Bail(out msg);

            var partStart = reader.Position;

            // part 头：Content-Type + 若干字段（Content-ID / Content-Location / ...）
            if (!reader.TryReadContentType(out var mime, out _, out var ctCharset))
                return Bail(out msg);

            string? contentId = null;
            string? contentLocation = null;
            string? transferEncoding = null;
            string? fileName = null;
            string? disposition = null;
            var charset = ctCharset is null ? null : MmsTokens.MapCharset(ctCharset.Value);

            while (!reader.Eof && reader.Position < partStart + headerLen)
            {
                var field = reader.Peek();
                if (field < 0x80) break;

                reader.ReadByte();

                try
                {
                    switch (field)
                    {
                        case MmsTokens.FieldContentType:
                            reader.TryReadContentType(out mime, out _, out var cs);
                            charset = MmsTokens.MapCharset(cs ?? 0) ?? charset;
                            break;

                        case MmsTokens.FieldContentId:
                            contentId = reader.ReadTextString();
                            break;

                        case MmsTokens.FieldContentLocation:
                            contentLocation = reader.ReadTextString();
                            break;

                        case MmsTokens.FieldContentDisposition:
                        {
                            var v = reader.ReadValueLength();
                            if (v > 0) reader.ReadByte();        // inline / attachment
                            if (!reader.Eof && reader.Peek() < 0x80 && reader.Peek() > 0x1F)
                                fileName = reader.ReadTextString();
                            break;
                        }

                        default:
                            // 未知字段：编码宽度不可知，只能认为头部到此结束
                            warnings.Add($"part {i} 含未知字段 0x{field:X2}，其后头部被跳过");
                            goto headerDone;
                    }
                }
                catch (MmsFormatException)
                {
                    break;
                }
            }

        headerDone:

            // 对齐到声明的头部边界（头部长度是权威值）
            var headerEnd = partStart + headerLen;
            if (headerEnd > reader.Position) reader.TrySkip(headerEnd - reader.Position);

            if (headerEnd < reader.Position)
                warnings.Add($"part {i} 头部超长（声明 {headerLen}，实际 {reader.Position - partStart}）");

            // 数据长度同样是权威值：先按声明长度把「实际能拿到的」抠出来，
            // 再前进 dataLen —— 这样即使声明超出实际（数据被截断），
            // 也能拿到已经收到的部分，而不是整条彩信作废。
            var dataStart = reader.Position;
            var available = Math.Min(Math.Max(0, dataLen), Math.Max(0, reader.End - dataStart));

            if (available < dataLen)
                warnings.Add($"part {i} 数据不足（声明 {dataLen}，实收 {available}）");

            var raw = new byte[available];
            if (available > 0) Array.Copy(body, dataStart, raw, 0, available);

            reader.TrySkip(dataLen + (dataLen - available));

            var decoded = DecodeTransfer(raw, transferEncoding, warnings, i);

            var contentType = NormalizeMime(mime);

            parts.Add(new MmsPart
            {
                ContentType = contentType,
                TransferEncoding = transferEncoding,
                ContentId = NormalizeCid(contentId),
                ContentLocation = contentLocation,
                FileName = fileName ?? DeriveFileName(contentLocation, contentType, i),
                Disposition = disposition,
                Charset = charset,
                Data = decoded
            });
        }

        // 「读完之后剩余很多字节」说明我们把这个格式读错了，
        // 不要把垃圾数据当成功返回，交给标准 MIME 分支再试一次。
        if (reader.Remaining > 2)
            return Bail(out msg);

        msg = new MmsMessage
        {
            Parts = parts,
            RootContentType = "application/vnd.wap.multipart.related",
            Warnings = warnings
        };

        return true;
    }

    private static bool Bail(out MmsMessage msg)
    {
        msg = new MmsMessage();
        return false;
    }

    // ================================================================== 标准 MIME

    /// <summary>
    /// 解析 RFC 2046 的 multipart。
    ///
    /// 逐行解析而不是正则：彩信只可能有单一层级，
    /// 用正则处理二进制正文非常容易在大文件上回溯失控。
    /// </summary>
    private static MmsMessage ParseStandardMime(byte[] body, string boundary, List<string> warnings)
    {
        var parts = new List<MmsPart>();

        // 统一成 \n 之后按文本处理（Latin1 保证 0~255 一一映射，不丢字节）
        var text = Encoding.Latin1.GetString(body);
        var delimiter = "--" + boundary;

        var segments = SplitOnBoundary(text, delimiter);

        foreach (var segment in segments)
        {
            if (segment.Length == 0) continue;
            if (parts.Count >= MaxParts)
            {
                warnings.Add($"part 数超过上限 {MaxParts}，其余已忽略");
                break;
            }

            var part = ParseStandardPart(segment, parts.Count, warnings);
            if (part is not null) parts.Add(part);
        }

        return new MmsMessage
        {
            Parts = parts,
            RootContentType = "multipart/related",
            Warnings = warnings
        };
    }

    /// <summary>
    /// 按 boundary 切段。
    ///
    /// 只认「行首是 boundary」的情形 —— 这是 RFC 要求的语义：
    /// 边界必须位于行首（前面只允许 CRLF）。
    /// 不做这个限制的话，正文里出现的 "--abc" 会切错。
    /// </summary>
    private static List<string> SplitOnBoundary(string text, string delimiter)
    {
        var segments = new List<string>();

        var idx = text.IndexOf(delimiter, StringComparison.Ordinal);
        if (idx < 0) return segments;

        while (idx >= 0)
        {
            var after = idx + delimiter.Length;

            // 结束边界 --boundary--
            if (after + 1 < text.Length && text[after] == '-' && text[after + 1] == '-')
                break;

            // 边界后面必须紧跟行结束（或结尾）
            var lineEnd = FindLineEnd(text, after);
            var contentStart = lineEnd;

            var next = text.IndexOf(delimiter, contentStart, StringComparison.Ordinal);

            var contentEnd = next < 0 ? text.Length : next;

            // 去掉内容末尾的换行（属于边界前的 CRLF，不属于正文）
            contentEnd = TrimTrailingNewline(text, contentEnd);

            if (contentStart < contentEnd)
                segments.Add(text[contentStart..contentEnd]);

            if (next < 0) break;
            idx = next;
        }

        return segments;
    }

    private static int FindLineEnd(string s, int from)
    {
        for (var i = from; i < s.Length; i++)
        {
            if (s[i] == '\n') return i + 1;
            if (s[i] == '-' ) return i;      // 同一行上还有 '-'，说明不是真边界
        }
        return s.Length;
    }

    private static int TrimTrailingNewline(string s, int end)
    {
        if (end > 0 && s[end - 1] == '\n') end--;
        if (end > 0 && s[end - 1] == '\r') end--;
        return end;
    }

    /// <summary>解析单个标准 MIME part：头部 + 空行 + 数据。</summary>
    private static MmsPart? ParseStandardPart(string segment, int index, List<string> warnings)
    {
        var split = FindHeaderEnd(segment);

        // FindHeaderEnd 返回的已经是「正文第一个字节」的下标
        var headerText = split >= 0 ? segment[..split] : segment;
        var bodyStart = split >= 0 ? split : segment.Length;

        var headers = ParsePartHeaders(headerText);

        var contentType = NormalizeMime(Get(headers, "content-type"));
        var charset = ExtractParameter(Get(headers, "content-type"), "charset");
        var transfer = Get(headers, "content-transfer-encoding")?.Trim().ToLowerInvariant();
        var cid = NormalizeCid(Get(headers, "content-id"));
        var location = Get(headers, "content-location");
        var disposition = Get(headers, "content-disposition");
        var fileName = ExtractParameter(Get(headers, "content-disposition"), "filename")
                    ?? ExtractParameter(Get(headers, "content-type"), "name");

        var rawBody = Encoding.Latin1.GetBytes(segment[bodyStart..]);
        var decoded = DecodeTransfer(rawBody, transfer, warnings, index);

        if (decoded.Length == 0 && rawBody.Length > 0)
            warnings.Add($"part {index} 解码后为空（transfer={transfer ?? "无"}）");

        return new MmsPart
        {
            ContentType = contentType,
            TransferEncoding = transfer,
            ContentId = cid,
            ContentLocation = location,
            FileName = fileName ?? DeriveFileName(location, contentType, index),
            Disposition = disposition,
            Charset = charset,
            Data = decoded
        };
    }

    /// <summary>
    /// 找头部与正文的分界（空行）。
    ///
    /// ★ 必须按「连续两个换行」找，不能只找第一个 '\n'：
    ///   part 头可能有多行（Content-Type 带参数会折行）。
    /// ★ 返回的是**正文第一个字节**的下标（跳过整个空行），
    ///   早期版本少加了 1，导致每个 part 的数据都多出一个前导换行 ——
    ///   对文本只是多个空白，对二进制（图片）就是整整一个坏字节，
    ///   解码出来的图会偏移/花屏。
    /// </summary>
    private static int FindHeaderEnd(string segment)
    {
        var lf = segment.IndexOf("\n\n", StringComparison.Ordinal);      // 位置 i, i+1
        var crlf = segment.IndexOf("\r\n\r\n", StringComparison.Ordinal); // 位置 i..i+3

        if (crlf >= 0 && (lf < 0 || crlf < lf)) return crlf + 4;
        if (lf >= 0) return lf + 2;

        return -1;
    }

    private static Dictionary<string, string> ParsePartHeaders(string headerText)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string? currentKey = null;
        var currentValue = new StringBuilder();

        foreach (var rawLine in headerText.Split('\n'))
        {
            var line = rawLine.Trim('\r');

            // 折行（以空白开头）→ 续接上一行
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && currentKey is not null)
            {
                currentValue.Append(' ').Append(line.Trim());
                continue;
            }

            if (currentKey is not null)
            {
                map[currentKey] = currentValue.ToString().Trim();
                currentKey = null;
                currentValue.Clear();
            }

            var colon = line.IndexOf(':');
            if (colon <= 0) continue;

            currentKey = line[..colon].Trim();
            currentValue.Append(line[(colon + 1)..].Trim());
        }

        if (currentKey is not null)
            map[currentKey] = currentValue.ToString().Trim();

        return map;
    }

    private static string? Get(IReadOnlyDictionary<string, string> headers, string key)
        => headers.TryGetValue(key, out var v) ? v : null;

    /// <summary>从 Content-Type / Content-Disposition 里取某个参数。</summary>
    internal static string? ExtractParameter(string? headerValue, string parameter)
    {
        if (string.IsNullOrWhiteSpace(headerValue)) return null;

        foreach (var raw in headerValue.Split(';'))
        {
            var item = raw.Trim();
            var eq = item.IndexOf('=');
            if (eq <= 0) continue;

            var key = item[..eq].Trim();
            if (!key.Equals(parameter, StringComparison.OrdinalIgnoreCase)) continue;

            var value = item[(eq + 1)..].Trim();
            return value.Trim('"', '\'');
        }

        return null;
    }

    private static string? ExtractBoundary(string? contentType)
        => ExtractParameter(contentType, "boundary");

    /// <summary>
    /// Content-Type 没给 boundary 时，从正文里猜。
    ///
    /// 有些 MMSC 给的 Content-Type 里漏了 boundary 参数，但正文
    /// 第一行就是 "--某个东西"。这是不规范的，可是实际会遇到。
    /// </summary>
    private static string? ExtractBoundaryFromBody(byte[] body)
    {
        if (body.Length < 4) return null;

        // 前 512 字节里找第一行以 -- 开头的内容
        var head = Encoding.Latin1.GetString(body, 0, Math.Min(512, body.Length));

        foreach (var line in head.Split('\n'))
        {
            var t = line.Trim('\r');
            if (t.Length > 4 && t.StartsWith("--", StringComparison.Ordinal))
            {
                var candidate = t[2..].Trim();
                if (candidate.Length is >= 1 and <= 70 &&
                    !candidate.Contains(' ') && candidate.All(IsBoundaryChar))
                    return candidate;
            }

            // 第一行不是 boundary 就不猜了：避免在二进制正文里瞎找
            if (t.Length > 0) break;
        }

        return null;
    }

    private static bool IsBoundaryChar(char c)
        => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '+' or '/' or '=' or '\'';

    // ================================================================== 单 part

    /// <summary>响应体直接是一个 part（常见于 MMSC 返回纯图片）。</summary>
    private static MmsMessage ParseSinglePart(byte[] body, string? contentType, List<string> warnings)
    {
        var mime = NormalizeMime(contentType ?? SniffMime(body));
        var charset = ExtractParameter(contentType, "charset");

        warnings.Add($"按单 part 处理（Content-Type={mime}）");

        var part = new MmsPart
        {
            ContentType = mime,
            Charset = charset,
            FileName = DeriveFileName(null, mime, 0),
            Data = body
        };

        return new MmsMessage
        {
            Parts = new[] { part },
            RootContentType = mime,
            Warnings = warnings
        };
    }

    /// <summary>
    /// 内容嗅探：靠魔数判断类型。
    ///
    /// 为什么需要它：WAP 二进制里的 well-known 编号表有缺口
    /// （<see cref="MmsTokens.MapContentType"/> 有洞），
    /// 拿不到 MIME 时我们只会给 application/octet-stream，
    /// 而 UI 需要知道「这是图片还是音频才能正确渲染」。
    /// 魔数判定比猜编号可靠得多。
    /// </summary>
    public static string SniffMime(byte[]? data)
    {
        if (data is null || data.Length < 4) return "application/octet-stream";

        // JPEG: FF D8 FF
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";

        // PNG: 89 50 4E 47
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return "image/png";

        // GIF: "GIF8"
        if (data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8') return "image/gif";

        // BMP: "BM"
        if (data[0] == 'B' && data[1] == 'M' && data.Length > 14) return "image/bmp";

        // WBMP: 0x00 0x00 (类型 0 = 单色)
        if (data[0] == 0x00 && data[1] == 0x00 && data.Length > 8) return "image/vnd.wap.wbmp";

        // AMR: "#!AMR"
        if (data[0] == '#' && data[1] == '!' && data[2] == 'A' && data[3] == 'M') return "audio/amr";

        // 3GP/MP4: 第 4..7 字节是 "ftyp"
        if (data.Length >= 12 && data[4] == 'f' && data[5] == 't' && data[6] == 'y' && data[7] == 'p')
        {
            var brand = Encoding.Latin1.GetString(data, 8, 4);
            return brand.Contains("3gp", StringComparison.OrdinalIgnoreCase)
                ? "video/3gpp"
                : "video/mp4";
        }

        // ID3 → MP3
        if (data[0] == 'I' && data[1] == 'D' && data[2] == '3') return "audio/mpeg";

        // RIFF → WAV / AVI
        if (data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' && data.Length > 12)
        {
            var type = Encoding.Latin1.GetString(data, 8, 4);
            if (type == "WAVE") return "audio/wav";
            if (type == "AVI ") return "video/x-msvideo";
        }

        // SMIL / XML：以 '<' 开头
        if (data[0] == '<')
        {
            var head = Encoding.Latin1.GetString(data, 0, Math.Min(256, data.Length));
            if (head.Contains("<smil", StringComparison.OrdinalIgnoreCase)) return "application/smil";
            return "text/xml";
        }

        // 看起来是可打印文本 → text/plain（中文按多字节，粗略判 0x7F 以上也算）
        var printable = 0;
        for (var i = 0; i < Math.Min(64, data.Length); i++)
        {
            var b = data[i];
            if (b == 0) break;
            if (b is >= 0x20 or 0x09 or 0x0A or 0x0D || b >= 0x80) printable++;
        }

        if (printable >= Math.Min(64, data.Length) - 1 && printable > 4) return "text/plain";

        return "application/octet-stream";
    }

    // ================================================================== 解码

    /// <summary>
    /// 按 Content-Transfer-Encoding 解码。
    ///
    /// ★ base64 是彩信里最常见的传输编码，而且**允许折行**（RFC 2045）：
    ///   直接 Convert.FromBase64String 遇到 \r\n 会抛 FormatException，
    ///   所以必须先清掉所有空白。
    ///   另外有些 MMSC 会漏掉末尾的 '=' 填充，这里也要兜住。
    /// </summary>
    internal static byte[] DecodeTransfer(
        byte[] raw, string? transferEncoding, List<string> warnings, int partIndex)
    {
        if (raw.Length == 0) return raw;

        var encoding = transferEncoding?.Trim().ToLowerInvariant();

        switch (encoding)
        {
            case "base64":
            {
                var text = Encoding.Latin1.GetString(raw);
                var cleaned = new StringBuilder(text.Length);

                foreach (var c in text)
                {
                    if (c is ' ' or '\r' or '\n' or '\t') continue;
                    if (c == '=') break;              // 填充之后不再有有效数据
                    if (char.IsAsciiLetterOrDigit(c) || c is '+' or '/') cleaned.Append(c);
                }

                var b64 = cleaned.ToString();

                // 补齐 4 的倍数
                var rem = b64.Length % 4;
                if (rem is 2 or 3) b64 += new string('=', 4 - rem);

                if (b64.Length == 0) return Array.Empty<byte>();

                try
                {
                    return Convert.FromBase64String(b64);
                }
                catch (FormatException)
                {
                    warnings.Add($"part {partIndex} 的 base64 解码失败，按原文保留");
                    return raw;
                }
            }

            case "quoted-printable":
                return DecodeQuotedPrintable(raw, warnings, partIndex);

            case "7bit":
            case "8bit":
            case "binary":
            case null:
            case "":
                return raw;

            default:
                warnings.Add($"part {partIndex} 用了未知传输编码 \"{encoding}\"，按原文保留");
                return raw;
        }
    }

    /// <summary>quoted-printable 解码（=XX 与软换行 =CRLF）。</summary>
    private static byte[] DecodeQuotedPrintable(byte[] raw, List<string> warnings, int partIndex)
    {
        var output = new List<byte>(raw.Length);

        for (var i = 0; i < raw.Length; i++)
        {
            var b = raw[i];

            if (b != '=') { output.Add(b); continue; }

            // 软换行：= 后面直接跟 CRLF（或 LF）
            if (i + 1 < raw.Length && raw[i + 1] == '\r' &&
                i + 2 < raw.Length && raw[i + 2] == '\n')
            {
                i += 2;
                continue;
            }
            if (i + 1 < raw.Length && raw[i + 1] == '\n') { i += 1; continue; }

            // =XX
            if (i + 2 < raw.Length &&
                char.IsAsciiHexDigit((char)raw[i + 1]) &&
                char.IsAsciiHexDigit((char)raw[i + 2]))
            {
                var hex = Encoding.Latin1.GetString(raw, i + 1, 2);
                output.Add(byte.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 2;
                continue;
            }

            warnings.Add($"part {partIndex} 的 quoted-printable 有不完整转义，已原样保留");
            output.Add(b);
        }

        return output.ToArray();
    }

    // ================================================================== SMIL

    /// <summary>
    /// 把 SMIL part 从正文里挑出来解析，并从剩余 part 里剔除。
    /// </summary>
    private static MmsMessage AttachSmil(MmsMessage msg, out SmilLayout? layout)
    {
        layout = null;

        var smilPart = msg.Parts.FirstOrDefault(p => p.IsSmil);
        if (smilPart is null) return msg;

        try
        {
            layout = SmilParser.Parse(smilPart.GetText());
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            layout = null;
        }

        return msg;
    }

    // ================================================================== 工具

    /// <summary>去掉 Content-ID 的尖括号，便于与 SMIL 的 src 比对。</summary>
    internal static string? NormalizeCid(string? cid)
    {
        if (string.IsNullOrWhiteSpace(cid)) return null;
        var s = cid.Trim();
        if (s.StartsWith('<') && s.EndsWith('>') && s.Length >= 2) s = s[1..^1];
        return s.Length == 0 ? null : s;
    }

    internal static string NormalizeMime(string? mime) => MmsTokens.NormalizeMime(mime ?? "");

    /// <summary>
    /// 给 part 起个文件名（落盘要用）。
    ///
    /// 优先 Content-Location 的文件名部分；没有就按 MIME 类型 + 序号生成。
    /// 强制加扩展名，因为 UI 与系统看扩展名认识类型。
    /// </summary>
    internal static string DeriveFileName(string? contentLocation, string contentType, int index)
    {
        if (!string.IsNullOrWhiteSpace(contentLocation))
        {
            var loc = contentLocation.Trim();
            var q = loc.IndexOf('?');
            if (q >= 0) loc = loc[..q];

            var slash = loc.LastIndexOfAny(new[] { '/', '\\' });
            var name = slash >= 0 ? loc[(slash + 1)..] : loc;

            // 去掉路径穿越与非法字符：文件名来自外部输入，绝不能直接落盘
            name = SanitizeFileName(name);

            if (name.Length > 0)
            {
                if (!name.Contains('.')) name += ExtensionFor(contentType);
                return name;
            }
        }

        return $"part{index:D2}{ExtensionFor(contentType)}";
    }

    /// <summary>把任意字符串收拾成安全的文件名。</summary>
    internal static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";

        var sb = new StringBuilder(name.Length);

        foreach (var c in name)
        {
            if (c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' or '\0')
                sb.Append('_');
            else if (char.IsControl(c))
                sb.Append('_');
            else
                sb.Append(c);
        }

        var result = sb.ToString().Trim().Trim('.');

        // Windows 保留名
        var upper = result.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL" ||
            upper.StartsWith("COM") && upper.Length == 4 && char.IsDigit(upper[3]) ||
            upper.StartsWith("LPT") && upper.Length == 4 && char.IsDigit(upper[3]))
            result = "_" + result;

        return result.Length > 100 ? result[..100] : result;
    }

    /// <summary>MIME 类型 → 文件扩展名。</summary>
    internal static string ExtensionFor(string contentType) => NormalizeMime(contentType) switch
    {
        "image/jpeg" or "image/jpg" => ".jpg",
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/bmp" => ".bmp",
        "image/tiff" => ".tif",
        "image/vnd.wap.wbmp" => ".wbmp",
        "audio/amr" or "audio/amr-wb" => ".amr",
        "audio/mpeg" or "audio/mp3" => ".mp3",
        "audio/aac" or "audio/mp4" => ".aac",
        "audio/wav" or "audio/x-wav" => ".wav",
        "audio/midi" => ".mid",
        "video/mp4" => ".mp4",
        "video/3gpp" => ".3gp",
        "video/quicktime" => ".mov",
        "video/x-msvideo" => ".avi",
        "text/plain" => ".txt",
        "text/html" => ".html",
        "application/smil" or "application/smil+xml" => ".smil",
        "text/xml" or "application/xml" => ".xml",
        "application/vnd.wap.wbxml" => ".wbxml",
        _ => ".bin"
    };
}
