using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace SmsatBox.Core.Mms;

/// <summary>组装一条待发送彩信所需的输入。</summary>
public sealed class MmsComposeRequest
{
    /// <summary>收件人号码（可带 + 和国际区号）。至少一个。</summary>
    public List<string> To { get; } = new();

    /// <summary>正文。</summary>
    public string Text { get; set; } = "";

    /// <summary>主题（可选，很多运营商要求必须有）。</summary>
    public string? Subject { get; set; }

    /// <summary>图片文件路径（本地）。</summary>
    public List<string> ImagePaths { get; } = new();

    /// <summary>音频文件路径（可选，不压缩）。</summary>
    public List<string> AudioPaths { get; } = new();

    /// <summary>视频文件路径（可选，不压缩）。</summary>
    public List<string> VideoPaths { get; } = new();

    /// <summary>图片最长边上限。</summary>
    public int MaxImageSide { get; set; } = JpegCodec.DefaultMaxSide;

    /// <summary>图片重编码质量。</summary>
    public int ImageQuality { get; set; } = JpegCodec.DefaultQuality;

    /// <summary>整条彩信 PDU 的体积上限（字节）。</summary>
    public int MaxTotalBytes { get; set; } = 300 * 1024;
}

/// <summary>组装结果。</summary>
public sealed class MmsComposeResult
{
    /// <summary>完整的 m-send-req PDU（就是要 POST 给 MMSC 的请求体）。</summary>
    public byte[] Pdu { get; init; } = Array.Empty<byte>();

    /// <summary>事务 id（用于关联 m-send-conf 回执）。</summary>
    public string TransactionId { get; init; } = "";

    /// <summary>实际装进去的 part 清单（含被压缩/被丢弃的说明）。</summary>
    public IReadOnlyList<MmsPart> Parts { get; init; } = Array.Empty<MmsPart>();

    /// <summary>PDU 字节数。</summary>
    public int Size => Pdu.Length;

    /// <summary>组装过程中的说明（压缩了什么、丢了什么）。</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    /// <summary>体积是否在上限内。</summary>
    public bool WithinBudget { get; init; }
}

/// <summary>
/// ══════════════════════════════════════════════════════════════════
///  彩信组装（发送方向）
/// ══════════════════════════════════════════════════════════════════
///
/// 产出的是一条完整的 **m-send-req** PDU，直接作为 HTTP POST 的
/// 请求体发给 MMSC。它由两段拼成：
///
///   ① MMS 头（WSP 编码）：Message-Type / Transaction-Id / Version /
///      Date / From / To / Subject / Content-Type
///   ② multipart 体（WAP 二进制 multipart）：
///       part 数量 + 每个 part 的 headerLen/dataLen/header/data
///
/// 为什么用 WAP 二进制 multipart 而不是标准 MIME：
///   运营商 MMSC 的 WAP 网关（mmsc.monternet.com 这类）只认
///   application/vnd.wap.mms-message 的二进制封装，
///   发标准 MIME 过去会被直接回 400 或者静默丢弃。
///   手机端 MMS 全部走这个格式。
///
///   我们自己也实现了这个格式的解析端（MimeParser.TryParseWapMultipart），
///   所以「组装 → 解析」可以闭环自测，见 <see cref="SelfCheck"/>。
/// </summary>
public static class MmsComposer
{
    /// <summary>单个 HTTP 请求体能塞多少字节（模组限制）。</summary>
    private const int HttploadLimitNote = 8192;

    /// <summary>
    /// 组装彩信。
    /// </summary>
    /// <exception cref="ArgumentException">号码/内容全空等非法输入。</exception>
    public static MmsComposeResult Compose(MmsComposeRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        var notes = new List<string>();

        // ---- 参数校验（对外 API，不能因为非法输入崩溃）
        var recipients = NormalizeNumbers(request.To);
        if (recipients.Count == 0)
            throw new ArgumentException("至少需要一个合法的收件人号码", nameof(request));

        var text = (request.Text ?? "").Trim();

        var hasImages = request.ImagePaths.Count > 0;
        var hasAudio = request.AudioPaths.Count > 0;
        var hasVideo = request.VideoPaths.Count > 0;

        if (text.Length == 0 && !hasImages && !hasAudio && !hasVideo)
            throw new ArgumentException("彩信必须包含文字、图片、音频或视频中的至少一项", nameof(request));

        var maxTotal = request.MaxTotalBytes > 0 ? request.MaxTotalBytes : 300 * 1024;

        // ---- 准备 part
        var parts = new List<MmsPart>();

        // SMIL 永远放第一个（start 参数指认它）
        var smilContentId = "smil@mms";
        var smilName = "smil.xml";

        var textPart = BuildTextPart(text);
        var imageParts = BuildImageParts(request, notes, maxTotal);
        var audioParts = BuildMediaParts(request.AudioPaths, "audio", notes);
        var videoParts = BuildMediaParts(request.VideoPaths, "video", notes);

        // 组装 SMIL 布局（它要引用各 part 的 Content-Location，所以放在最后生成）
        var smil = BuildSmil(textPart, imageParts, audioParts, videoParts, maxTotal);
        var smilPart = new MmsPart
        {
            ContentType = "application/smil",
            ContentId = smilContentId,
            ContentLocation = smilName,
            FileName = smilName,
            Data = Encoding.UTF8.GetBytes(smil)
        };

        parts.Add(smilPart);
        if (textPart is not null) parts.Add(textPart);
        parts.AddRange(imageParts);
        parts.AddRange(audioParts);
        parts.AddRange(videoParts);

        // ---- 拼 PDU
        var transactionId = NewTransactionId();

        var pdu = BuildSendRequestPdu(
            transactionId, recipients, request.Subject, parts, smilContentId, notes);

        // ---- 体积检查（硬性限制）
        //
        // 之前这里只在超标时记一条警告，然后照常返回 PDU ——
        // 上层会把它发出去，MMSC 直接 413 拒收，用户看到的是
        // 「发送失败」但不知道为什么。
        //
        // 现在改成硬限制：超预算就不允许发送，并在 Notes 里给出
        // 明确的原因和处理建议。
        var within = pdu.Length <= maxTotal;

        if (!within)
        {
            var over = pdu.Length - maxTotal;
            var overKb = Math.Max(1, over / 1024);

            notes.Add(
                $"彩信体积 {pdu.Length / 1024}KB 超出上限 {maxTotal / 1024}KB，超出 {overKb}KB。");

            // 给出可操作的建议，而不是只报错
            if (imageParts.Count > 1)
                notes.Add($"建议：减少图片数量（当前 {imageParts.Count} 张），或调高设置里的体积上限。");
            else if (imageParts.Count == 1)
                notes.Add("建议：换一张更小的图片，或调高设置里的体积上限。");
            else if (audioParts.Count + videoParts.Count > 0)
                notes.Add("建议：音视频体积通常很大，建议改用文字或图片。");
        }

        return new MmsComposeResult
        {
            Pdu = pdu,
            TransactionId = transactionId,
            Parts = parts,
            Notes = notes,
            WithinBudget = within
        };
    }

    /// <summary>
    /// 环回自检：把组装出来的 PDU 用本项目的解析器解回来，
    /// 确认 part 数量/类型/数据都对得上。
    ///
    /// 为什么要有这个：发送方向没有真实 MMSC 可测，
    /// 「自己编的二进制能被自己的解析器完整读回」是唯一能在
    /// 无硬件环境下验证封装正确性的手段。它能抓出绝大多数
    /// 长度字段写错、字段令牌用错、zigzag 顺序搞反这类问题。
    /// </summary>
    /// <returns>自检通过返回 true。</returns>
    public static bool SelfCheck(MmsComposeResult result, out string message)
    {
        if (result is null || result.Pdu.Length == 0)
        {
            message = "PDU 为空";
            return false;
        }

        try
        {
            // 跳过 MMS 头，定位 multipart 体
            var bodyOffset = FindMultipartBodyOffset(result.Pdu);

            if (bodyOffset < 0)
            {
                message = "无法在 PDU 内定位 multipart 体";
                return false;
            }

            var body = new byte[result.Pdu.Length - bodyOffset];
            Array.Copy(result.Pdu, bodyOffset, body, 0, body.Length);

            var parsed = MimeParser.Parse(body, "application/vnd.wap.multipart.related");

            if (parsed.Parts.Count != result.Parts.Count)
            {
                message = $"part 数量不一致：组装 {result.Parts.Count}，解析 {parsed.Parts.Count}";
                return false;
            }

            for (var i = 0; i < parsed.Parts.Count; i++)
            {
                var expected = result.Parts[i];
                var actual = parsed.Parts[i];

                if (!string.Equals(
                        MimeParser.NormalizeMime(expected.ContentType),
                        MimeParser.NormalizeMime(actual.ContentType),
                        StringComparison.OrdinalIgnoreCase))
                {
                    message = $"part {i} 类型不一致：{expected.ContentType} vs {actual.ContentType}";
                    return false;
                }

                if (expected.Data.Length != actual.Data.Length)
                {
                    message = $"part {i} 数据长度不一致：{expected.Data.Length} vs {actual.Data.Length}";
                    return false;
                }
            }

            message = $"自检通过：{parsed.Parts.Count} 个 part，" +
                      $"{result.Pdu.Length} 字节";
            return true;
        }
        catch (Exception ex)
        {
            message = $"自检异常：{ex.Message}";
            return false;
        }
    }

    // ================================================================== PDU 头

    /// <summary>
    /// 拼 m-send-req。
    ///
    /// 字段顺序按 WAP-209 的惯例：Message-Type 必须在最前，
    /// Content-Type 必须在最后（它标志头部的结束）。
    /// 换了顺序，有些严格的 MMSC 会拒收。
    /// </summary>
    private static byte[] BuildSendRequestPdu(
        string transactionId,
        IReadOnlyList<string> recipients,
        string? subject,
        IReadOnlyList<MmsPart> parts,
        string smilContentId,
        List<string> notes)
    {
        var w = new MmsPduWriter();

        // X-Mms-Message-Type = m-send-req
        w.WriteByte(MmsTokens.FieldMessageType);
        w.WriteByte(MmsTokens.MsgSendReq);

        // X-Mms-Transaction-Id
        w.WriteByte(MmsTokens.FieldTransactionId);
        w.WriteTextString(transactionId);

        // X-Mms-MMS-Version = 1.2（0x92）。
        // 用 1.2 而不是 1.0：现代手机与 MMSC 都按 1.2 协商，
        // 写 1.0 也能收，但某些网关会因此禁用已读回执等特性。
        w.WriteByte(MmsTokens.FieldMmsVersion);
        w.WriteByte(0x92);

        // Date
        w.WriteByte(MmsTokens.FieldDate);
        w.WriteLongInteger(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        // From：用 insert-address-token 让 MMSC 填本机号码。
        // 为什么不写真实号码：模组侧的号码运营商不一定知道
        // （很多卡没有 MSISDN），写错了 MMSC 会用错的号做计费/回执，
        // 交给 MMSC 填是标准做法。
        w.WriteByte(MmsTokens.FieldFrom);
        w.WriteValueLength(1);
        w.WriteByte(MmsTokens.FromInsertAddress);

        // To（可多个）
        foreach (var number in recipients)
        {
            w.WriteByte(MmsTokens.FieldTo);
            w.WriteEncodedString(number);
        }

        // Subject（可选）
        if (!string.IsNullOrWhiteSpace(subject))
        {
            w.WriteByte(MmsTokens.FieldSubject);
            w.WriteEncodedString(subject.Trim());
        }

        // X-Mms-Delivery-Report = Yes（要回执，便于更新送达状态）
        w.WriteByte(MmsTokens.FieldDeliveryReport);
        w.WriteByte(MmsTokens.ValueYes);

        // Content-Type: multipart/related; start="<smil@mms>"
        w.WriteByte(MmsTokens.FieldContentType);
        w.WriteMultipartRelatedContentType("<" + smilContentId + ">");

        // ---- multipart 体
        WriteMultipartBody(w, parts, notes);

        return w.ToArray();
    }

    /// <summary>
    /// 写 WAP 二进制 multipart 体：
    ///   &lt;n&gt; { &lt;headerLen&gt; &lt;dataLen&gt; &lt;header&gt; &lt;data&gt; } * n
    /// </summary>
    private static void WriteMultipartBody(
        MmsPduWriter w, IReadOnlyList<MmsPart> parts, List<string> notes)
    {
        w.WriteUint(parts.Count);

        foreach (var part in parts)
        {
            var header = BuildPartHeader(part);
            var data = part.Data;

            w.WriteUint(header.Length);
            w.WriteUint(data.Length);
            w.WriteBytes(header);
            w.WriteBytes(data);

            if (data.Length == 0)
                notes.Add($"part {part.ContentLocation ?? part.ContentType} 数据为空");
        }
    }

    /// <summary>
    /// 拼单个 part 的头部：Content-Type + Content-ID + Content-Location。
    ///
    /// ★ 关于 Content-ID / Content-Location 的令牌值，必须说明：
    ///   WAP-209 Table 25 只规定了**消息级**头部字段（0x80~0x9F 段）。
    ///   **part 级**的 Content-ID 用的是 0xC0，这一点在多家开源实现里一致；
    ///   Content-Location 在 part 里普遍沿用消息级的 0x83
    ///   （因为 MMS 的 Content-Location 语义与消息级完全相同）。
    ///
    ///   本项目的解析器（MimeParser）读的也是这两个值，
    ///   所以 `SelfCheck` 能闭环通过。**但这是内部自洽，
    ///   不等于已被真实 MMSC 验证过**（手上没有可用 MMSC）。
    ///   如果将来实测被拒，优先怀疑这里。
    /// </summary>
    private static byte[] BuildPartHeader(MmsPart part)
    {
        var w = new MmsPduWriter();

        // Content-Type（constrained-media 形式）
        w.WriteContentType(MimeParser.NormalizeMime(part.ContentType));

        // Content-ID
        if (!string.IsNullOrWhiteSpace(part.ContentId))
        {
            w.WriteByte(MmsTokens.FieldContentId);
            w.WriteTextString("<" + part.ContentId!.Trim('<', '>') + ">");
        }

        // Content-Location
        if (!string.IsNullOrWhiteSpace(part.ContentLocation))
        {
            w.WriteByte(MmsTokens.FieldContentLocation);
            w.WriteTextString(part.ContentLocation!);
        }

        return w.ToArray();
    }

    /// <summary>
    /// 在 PDU 里定位 multipart 体的起点。
    ///
    /// 做法：重新走一遍头部字段，找到 Content-Type 之后的位置。
    /// 不靠「搜索某个字节模式」—— 二进制里巧合太多，会定位错。
    ///
    /// ★ 关键点：现在 TryReadContentType 会自己把 start/type 参数读掉，
    ///   所以这里不需要再手动扫一遍参数。早期版本重复扫参数，
    ///   结果把 multipart 体的第一个字节当成参数吃掉了，
    ///   自检因此一直报「无法定位」。
    /// </summary>
    internal static int FindMultipartBodyOffset(byte[] pdu)
    {
        if (pdu is null || pdu.Length < 4) return -1;

        var reader = new MmsPduReader(pdu);

        while (!reader.Eof)
        {
            var field = reader.Peek();
            if (field < 0x80) return -1;          // 头部应当以字段令牌开始

            reader.ReadByte();

            if (field == MmsTokens.FieldContentType)
            {
                // Content-Type 是头部的最后一个字段，它之后就是 body
                if (!reader.TryReadContentType(out _, out _, out _)) return -1;
                return reader.Position;
            }

            // 跳过其它字段的值
            if (!SkipFieldValue(reader, field)) return -1;
        }

        return -1;
    }

    /// <summary>按字段类型跳过它的值。失败返回 false。</summary>
    private static bool SkipFieldValue(MmsPduReader reader, byte field)
    {
        try
        {
            switch (field)
            {
                // 单字节取值（枚举 / 布尔 / 令牌）
                case MmsTokens.FieldMessageType:
                case MmsTokens.FieldResponseStatus:
                case MmsTokens.FieldMmsVersion:        // 0x8D：一个字节的版本号
                case MmsTokens.FieldDeliveryReport:
                case MmsTokens.FieldReadReply:
                case MmsTokens.FieldReportAllowed:
                case MmsTokens.FieldSenderVisibility:
                case MmsTokens.FieldPriority:
                case MmsTokens.FieldStatus:
                case MmsTokens.FieldMessageClass:
                    reader.ReadByte();
                    return true;

                // 文本串
                case MmsTokens.FieldTransactionId:
                case MmsTokens.FieldMessageId:
                case MmsTokens.FieldContentLocation:
                    reader.ReadTextString();
                    return true;

                // 带字符集的字符串
                case MmsTokens.FieldSubject:
                case MmsTokens.FieldTo:
                case MmsTokens.FieldCc:
                case MmsTokens.FieldBcc:
                case MmsTokens.FieldResponseText:
                    reader.ReadEncodedStringValue();
                    return true;

                // 整数
                case MmsTokens.FieldDate:
                case MmsTokens.FieldMessageSize:
                    reader.ReadLongInteger();
                    return true;

                // Expiry / Delivery-Time：两种写法（平铺 / 包长度）都要能跳过
                case MmsTokens.FieldExpiry:
                case MmsTokens.FieldDeliveryTime:
                    SkipTimeValue(reader);
                    return true;

                // From-value：value-length { token + 可选字符串 }
                case MmsTokens.FieldFrom:
                {
                    var len = reader.ReadValueLength();

                    // ★ 长度是「值本身」的字节数，不含长度字节。
                    //   早期版本用 start + len 算边界，整整少跳了 1 字节，
                    //   结果后续字段全部错位 → 定位不到 multipart 体。
                    var skip = Math.Max(0, len);
                    return reader.TrySkip(Math.Min(skip, reader.Remaining));
                }

                default:
                    // 未知字段：无法安全跳过，返回 false 让上层放弃定位
                    return false;
            }
        }
        catch (MmsFormatException)
        {
            return false;
        }
    }

    /// <summary>跳过 Expiry / Delivery-Time 的值（兼容平铺与包长度两种写法）。</summary>
    private static void SkipTimeValue(MmsPduReader reader)
    {
        if (reader.Eof) return;

        var first = reader.Peek();

        // 包长度写法：先吃掉长度字节，再按值处理
        if (first < 31)
        {
            reader.ReadByte();
            if (reader.Eof) return;
            first = reader.Peek();
        }

        if (first == MmsTokens.ValueRelative)
        {
            reader.ReadByte();
            reader.ReadUint();
            return;
        }

        if (first == MmsTokens.ValueAbsolute)
        {
            reader.ReadByte();
            reader.ReadLongInteger();
            return;
        }

        // 认不出：按单字节跳过，至少让调用方还能继续
        reader.ReadByte();
    }

    // ================================================================== part 构造

    /// <summary>正文 part（text/plain，UTF-8）。</summary>
    private static MmsPart? BuildTextPart(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        return new MmsPart
        {
            ContentType = "text/plain",
            ContentLocation = "text0001.txt",
            FileName = "text0001.txt",
            Charset = "utf-8",
            Data = Encoding.UTF8.GetBytes(text)
        };
    }

    /// <summary>
    /// 图片 part：压缩 + 重编码。
    ///
    /// 压缩策略（从轻到重，直到体积够用或已尽力）：
    ///   ① 最长边 1024 / 质量 85（请求里的默认值）
    ///   ② 最长边 800  / 质量 80
    ///   ③ 最长边 640  / 质量 75
    ///   ④ 最长边 480  / 质量 70
    ///
    /// 为什么逐级降而不是一步到位：第一步对绝大多数照片就够了，
    /// 一步压太狠会把用户发的高清图糊掉。只有在体积确实超标时才继续降，
    /// 而且每一级都会记进 Notes，用户能知道发生了什么。
    /// </summary>
    private static List<MmsPart> BuildImageParts(
        MmsComposeRequest request, List<string> notes, int maxTotal)
    {
        var parts = new List<MmsPart>();

        var levels = new (int Side, int Quality)[]
        {
            (Math.Max(64, request.MaxImageSide), Math.Clamp(request.ImageQuality, 1, 100)),
            (800, 80),
            (640, 75),
            (480, 70)
        };

        var index = 1;

        foreach (var path in request.ImagePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                notes.Add("跳过空的图片路径");
                continue;
            }

            if (!File.Exists(path))
            {
                notes.Add($"图片不存在，已跳过：{path}");
                continue;
            }

            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"图片读取失败，已跳过：{Path.GetFileName(path)}（{ex.Message}）");
                continue;
            }

            if (data.Length == 0)
            {
                notes.Add($"图片为空，已跳过：{Path.GetFileName(path)}");
                continue;
            }

            var ext = Path.GetExtension(path).ToLowerInvariant();
            var isJpeg = ext is ".jpg" or ".jpeg" || IsJpeg(data);

            byte[] final = data;
            var finalWidth = 0;
            var finalHeight = 0;
            string contentType;

            if (isJpeg)
            {
                // 逐级尝试
                foreach (var (side, quality) in levels)
                {
                    var scaled = JpegCodec.ScaleAndReencode(data, side, quality);
                    final = scaled.Data;
                    finalWidth = scaled.Width;
                    finalHeight = scaled.Height;

                    // 已经能塞进「一条彩信平均分到的预算」就停
                    if (final.Length <= maxTotal / Math.Max(1, request.ImagePaths.Count + 1))
                        break;
                }

                contentType = "image/jpeg";
            }
            else
            {
                // 非 JPEG（PNG/GIF/BMP）：不重编码 ——
                // 纯托管实现 PNG 编码器的工作量远超收益，
                // 而且 MMSC 普遍接受这些格式。体积超标时由上层报错。
                contentType = MimeParser.SniffMime(data);

                // ★ 使命名与实际内容一致：如果扩展名说是 png 但内容不是，
                //   以内容为准（MMSC 按 Content-Type 渲染）。
                if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add($"无法识别的图片格式，已跳过：{Path.GetFileName(path)}");
                    continue;
                }
            }

            var location = $"image{index:D4}{MimeParser.ExtensionFor(contentType)}";
            index++;

            parts.Add(new MmsPart
            {
                ContentType = contentType,
                ContentLocation = location,
                FileName = MimeParser.SanitizeFileName(Path.GetFileName(path)) is { Length: > 0 } n
                    ? n
                    : location,
                Data = final
            });

            if (!isJpeg || final != data)
            {
                var sizeNote = finalWidth > 0
                    ? $"（{finalWidth}x{finalHeight}）"
                    : "";
                notes.Add($"图片 {Path.GetFileName(path)}：{data.Length} → {final.Length} 字节{sizeNote}");
            }
        }

        return parts;
    }

    /// <summary>音频/视频 part（不重编码，原样封装）。</summary>
    private static List<MmsPart> BuildMediaParts(
        IReadOnlyList<string> paths, string kind, List<string> notes)
    {
        var parts = new List<MmsPart>();
        var index = 1;

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                notes.Add($"跳过空的{kind}路径");
                continue;
            }

            if (!File.Exists(path))
            {
                notes.Add($"{kind} 文件不存在，已跳过：{path}");
                continue;
            }

            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"{kind} 读取失败，已跳过：{Path.GetFileName(path)}（{ex.Message}）");
                continue;
            }

            if (data.Length == 0)
            {
                notes.Add($"{kind} 文件为空，已跳过：{Path.GetFileName(path)}");
                continue;
            }

            var sniffed = MimeParser.SniffMime(data);
            var contentType = sniffed.StartsWith(kind + "/", StringComparison.OrdinalIgnoreCase)
                ? sniffed
                : DefaultMediaType(kind, Path.GetExtension(path));

            var location = $"{kind}{index:D4}{MimeParser.ExtensionFor(contentType)}";
            index++;

            parts.Add(new MmsPart
            {
                ContentType = contentType,
                ContentLocation = location,
                FileName = MimeParser.SanitizeFileName(Path.GetFileName(path)) is { Length: > 0 } n
                    ? n
                    : location,
                Data = data
            });

            notes.Add($"{kind} {Path.GetFileName(path)}：{data.Length} 字节（未压缩）");
        }

        return parts;
    }

    private static string DefaultMediaType(string kind, string extension)
        => (kind, extension.ToLowerInvariant()) switch
        {
            ("audio", ".amr") => "audio/amr",
            ("audio", ".mp3") => "audio/mpeg",
            ("audio", ".aac") => "audio/aac",
            ("audio", ".wav") => "audio/wav",
            ("audio", _) => "audio/amr",
            ("video", ".mp4") => "video/mp4",
            ("video", ".3gp") => "video/3gpp",
            ("video", _) => "video/3gpp",
            _ => "application/octet-stream"
        };

    private static bool IsJpeg(byte[] data)
        => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    // ================================================================== SMIL

    /// <summary>
    /// 生成 SMIL 布局。
    ///
    /// 布局策略（尽量简单，兼容性优先）：
    ///   · 画布 320x240 —— 这个尺寸几乎所有手机都能正确渲染
    ///   · 图片区占上方 80%，文字区占下方 20%
    ///   · 每个 part 一个 &lt;par&gt;，按「图片 + 文字」配对
    ///
    /// 为什么不做更复杂的布局：SMIL 是「尽力渲染」的，
    /// 各手机实现差异极大。越复杂的布局，在越多的机型上会渲染错乱。
    /// 一条简单的「图在上面、字在下面」几乎处处正确。
    /// </summary>
    private static string BuildSmil(
        MmsPart? textPart,
        IReadOnlyList<MmsPart> images,
        IReadOnlyList<MmsPart> audios,
        IReadOnlyList<MmsPart> videos,
        int maxTotal)
    {
        const int canvasWidth = 320;
        const int canvasHeight = 240;

        var sb = new StringBuilder(1024);

        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<smil xmlns=\"http://www.w3.org/2001/SMIL20/Language\">\n");
        sb.Append("  <head>\n");
        sb.Append("    <layout>\n");
        sb.Append($"      <root-layout width=\"{canvasWidth}\" height=\"{canvasHeight}\"/>\n");
        sb.Append("      <region id=\"Image\" left=\"0\" top=\"0\" width=\"320\" height=\"192\"/>\n");
        sb.Append("      <region id=\"Text\" left=\"0\" top=\"192\" width=\"320\" height=\"48\"/>\n");
        sb.Append("    </layout>\n");
        sb.Append("  </head>\n");
        sb.Append("  <body>\n");

        // 每个多媒件 part 一屏；文字通过 <par dur="3s"> 一直挂着
        var slideSeconds = ComputeSlideSeconds(maxTotal, images.Count + videos.Count + audios.Count);

        if (videos.Count > 0 || images.Count > 0)
        {
            var mediaList = images.Concat(videos).ToList();

            foreach (var m in mediaList)
            {
                var tag = m.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                    ? "video"
                    : "img";

                sb.Append($"    <par dur=\"{slideSeconds}s\">\n");
                sb.Append($"      <{tag} src=\"{XmlEscape(m.ContentLocation)}\" region=\"Image\"/>\n");

                if (textPart is not null)
                    sb.Append($"      <text src=\"{XmlEscape(textPart.ContentLocation)}\" " +
                              "region=\"Text\"/>\n");

                sb.Append("    </par>\n");
            }
        }
        else if (textPart is not null)
        {
            // 纯文字彩信
            sb.Append("    <par dur=\"5s\">\n");
            sb.Append($"      <text src=\"{XmlEscape(textPart.ContentLocation)}\" " +
                      "region=\"Text\"/>\n");
            sb.Append("    </par>\n");
        }

        // 音频跟着整条彩信播
        foreach (var a in audios)
            sb.Append($"    <audio src=\"{XmlEscape(a.ContentLocation)}\"/>\n");

        sb.Append("  </body>\n");
        sb.Append("</smil>\n");

        return sb.ToString();
    }

    /// <summary>
    /// 每屏停留时长。
    ///
    /// 简单规则：内容越多，每屏越短，但夹在 2~5 秒。
    /// 为什么要算而不是固定 3 秒：一条 20 张图的彩信如果每屏 3 秒
    /// 要播 1 分钟，用户早就退出了。反过来单张图 2 秒又太快看不清。
    /// </summary>
    private static int ComputeSlideSeconds(int maxTotal, int mediaCount)
    {
        if (mediaCount <= 0) return 5;
        if (mediaCount <= 3) return 5;
        if (mediaCount <= 8) return 4;
        if (mediaCount <= 16) return 3;

        _ = maxTotal;
        return 2;
    }

    /// <summary>XML 属性值转义。</summary>
    private static string XmlEscape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var sb = new StringBuilder(value.Length + 8);

        foreach (var c in value)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    // ================================================================== 工具

    /// <summary>
    /// 号码规范化。
    ///
    /// 去掉空格/横线/括号，保留开头 +。
    /// 去重（同一个号码写两次会让 MMSC 重复计费）。
    /// 长度不合理的丢弃：太短的（&lt;5 位）不可能是号码，
    /// 太长的（&gt;20 位）多半是误输入。
    /// </summary>
    internal static List<string> NormalizeNumbers(IEnumerable<string>? numbers)
    {
        var result = new List<string>();
        if (numbers is null) return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in numbers)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var sb = new StringBuilder(raw.Length);

            foreach (var c in raw)
            {
                if (char.IsDigit(c)) sb.Append(c);
                else if (c == '+' && sb.Length == 0) sb.Append('+');
            }

            var normalized = sb.ToString();
            var digits = normalized.TrimStart('+');

            if (digits.Length is < 5 or > 20) continue;
            if (!seen.Add(normalized)) continue;

            result.Add(normalized);
        }

        return result;
    }

    /// <summary>生成事务 id。</summary>
    private static string NewTransactionId()
        => "T" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
           + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
}
