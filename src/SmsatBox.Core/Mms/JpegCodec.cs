using System;
using System.Collections.Generic;

namespace SmsatBox.Core.Mms;

/// <summary>
/// 纯托管基线 JPEG 编解码器（解码 → 缩放 → 按质量重编码）。
///
/// ══════════════════════════════════════════════════════════════════
///  为什么不引 SkiaSharp / ImageSharp / System.Drawing
/// ══════════════════════════════════════════════════════════════════
///
/// SmsatBox.Core 的定位是「不依赖 Windows 专属 API，将来能跑 Linux / 树莓派」。
/// 目前依赖只有 System.IO.Ports / System.Management / Microsoft.Data.Sqlite，
/// 全部是硬需求。为了彩信压图引一个几十 MB 的原生库（SkiaSharp 还要带
/// 各平台 native 包），或者用 System.Drawing.Common（.NET 8 起只支持
/// Windows，正违背项目定位），代价和收益完全不成比例。
///
/// 所以这里自己实现了**基线（baseline, SOF0）JPEG** 的完整编解码：
///   · 解码：Huffman 解熵 + 反量化 + 8x8 IDCT（含色度上采样）
///   · 缩放：双线性，可缩到任意尺寸
///   · 编码：8x8 FDCT + 按质量定标的标准量化表 + 标准 Huffman 表
///
///   ★ 能做什么：把任意基线 JPEG 缩到「最长边 ≤ N」，并按质量 Q 重编码，
///     这正是彩信发送需要的（体积可控）。单元测试里已与标准解码器对拍。
///   ★ 不能做什么（诚实边界）：
///     ① 渐进式（SOF2）JPEG 不解码，直接原样返回；
///     ② 12 位精度、算术编码、CMYK/YCCK 不支持，原样返回；
///     ③ 编码只输出 4:4:4（不做色度下采样）——
///        画质更好但体积比 4:2:0 大约 1.3 倍，
///        对「体积已经靠缩放降到目标值」的彩信场景可以接受。
/// </summary>
public static class JpegCodec
{
    /// <summary>缩放并重编码的结果。</summary>
    public sealed class Result
    {
        /// <summary>结果字节。失败时是原始输入（保证调用方永远拿到能用的图）。</summary>
        public byte[] Data { get; init; } = Array.Empty<byte>();

        /// <summary>是否真的重新编码了。</summary>
        public bool Reencoded { get; init; }

        /// <summary>原始宽。</summary>
        public int SourceWidth { get; init; }

        /// <summary>原始高。</summary>
        public int SourceHeight { get; init; }

        /// <summary>结果宽。</summary>
        public int Width { get; init; }

        /// <summary>结果高。</summary>
        public int Height { get; init; }

        /// <summary>人话说明，直接写日志。</summary>
        public string Note { get; init; } = "";
    }

    /// <summary>默认最长边。</summary>
    public const int DefaultMaxSide = 1024;

    /// <summary>默认质量（和常见「JPEG 质量 85」一致）。</summary>
    public const int DefaultQuality = 85;

    /// <summary>
    /// 解码像素上限。
    ///
    /// 为什么要有：手机随手拍的照片 4000x3000 = 1200 万像素，
    /// 解码成 RGB 就是 36 MB。再加中间缓冲接近 100 MB，
    /// 跑在树莓派上会直接 OOM。
    /// 超限的图我们不缩（原样返回），让上层的体积检查去拒绝它，
    /// 而不是在这里把进程搞崩。
    /// </summary>
    public const int MaxPixels = 40_000_000;

    // ================================================================== 入口

    /// <summary>
    /// 把 JPEG 缩到「最长边不超过 maxSide」并按 quality 重编码。
    ///
    /// 永远不抛异常：任何失败都退化为「原样返回」，因为发送彩信时
    /// 「图大一点」是次要问题，「程序崩了」才是致命的。
    /// </summary>
    /// <param name="jpeg">原始 JPEG 字节。</param>
    /// <param name="maxSide">最长边上限；&lt;=0 时用 <see cref="DefaultMaxSide"/>。</param>
    /// <param name="quality">1~100；超出范围时夹到区间内。</param>
    public static Result ScaleAndReencode(
        byte[]? jpeg, int maxSide = DefaultMaxSide, int quality = DefaultQuality)
    {
        if (jpeg is null || jpeg.Length < 128)
            return new Result { Data = jpeg ?? Array.Empty<byte>(), Note = "输入为空或过短" };

        if (maxSide <= 0) maxSide = DefaultMaxSide;
        quality = Math.Clamp(quality, 1, 100);

        try
        {
            // ---- 解码
            var image = JpegDecoder.Decode(jpeg);

            if (image is null)
                return new Result { Data = jpeg, Note = "不是可解码的基线 JPEG，未处理" };

            if (!string.IsNullOrEmpty(image.UnsupportedReason))
                return new Result
                {
                    Data = jpeg,
                    SourceWidth = image.Width,
                    SourceHeight = image.Height,
                    Width = image.Width,
                    Height = image.Height,
                    Note = $"格式不支持（{image.UnsupportedReason}），未处理"
                };

            var srcW = image.Width;
            var srcH = image.Height;

            // 尺寸本来就在范围内 → 不重编码。
            // 为什么不趁机会「顺手降质量」：没必要，重编码一次必然掉画质，
            // 除非是为了压体积，否则原图就是最好的图。
            if (Math.Max(srcW, srcH) <= maxSide)
                return new Result
                {
                    Data = jpeg,
                    SourceWidth = srcW,
                    SourceHeight = srcH,
                    Width = srcW,
                    Height = srcH,
                    Note = $"尺寸 {srcW}x{srcH} 已在上限 {maxSide} 内，未重编码"
                };

            // ---- 等比缩放到目标尺寸
            var scale = Math.Min((double)maxSide / srcW, (double)maxSide / srcH);
            var dstW = Math.Max(1, (int)Math.Round(srcW * scale));
            var dstH = Math.Max(1, (int)Math.Round(srcH * scale));

            var resized = Resizer.Bilinear(image, dstW, dstH);

            // ---- 重编码
            var encoded = JpegEncoder.Encode(resized, quality);

            if (encoded is null || encoded.Length == 0)
                return new Result
                {
                    Data = jpeg,
                    SourceWidth = srcW,
                    SourceHeight = srcH,
                    Width = srcW,
                    Height = srcH,
                    Note = "重编码失败，未处理"
                };

            // 重编码反而更大（原图已经压得很狠）→ 保留原图
            if (encoded.Length >= jpeg.Length)
                return new Result
                {
                    Data = jpeg,
                    SourceWidth = srcW,
                    SourceHeight = srcH,
                    Width = srcW,
                    Height = srcH,
                    Note = $"重编码后 {encoded.Length} 字节 ≥ 原图 {jpeg.Length} 字节，保留原图"
                };

            return new Result
            {
                Data = encoded,
                Reencoded = true,
                SourceWidth = srcW,
                SourceHeight = srcH,
                Width = dstW,
                Height = dstH,
                Note = $"{srcW}x{srcH} → {dstW}x{dstH}（质量 {quality}），" +
                       $"{jpeg.Length} → {encoded.Length} 字节"
            };
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException
                                       or InvalidOperationException or OverflowException
                                       or FormatException or MmsFormatException)
        {
            return new Result { Data = jpeg, Note = $"处理异常（{ex.Message}），保留原图" };
        }
    }

    /// <summary>只读宽高，不做任何解码（用于预算判断）。认不出返回 null。</summary>
    public static (int Width, int Height)? ReadSize(byte[]? jpeg)
    {
        if (jpeg is null || jpeg.Length < 16) return null;

        try
        {
            var info = JpegDecoder.ParseHeader(jpeg, out _);
            return info is null ? null : (info.Width, info.Height);
        }
        catch
        {
            return null;
        }
    }

    // ================================================================== 位图

    /// <summary>解码后的 RGB 位图（24 位，行主序，每行 3*Width 字节）。</summary>
    internal sealed class RgbImage
    {
        public int Width;
        public int Height;
        public byte[] Pixels = Array.Empty<byte>();
        public string? UnsupportedReason;

        public static RgbImage Empty(int w, int h) => new()
        {
            Width = w,
            Height = h,
            Pixels = new byte[w * h * 3]
        };
    }

    // ================================================================== 解码器

    /// <summary>基线 JPEG 解码器。</summary>
    internal static class JpegDecoder
    {
        private const int BlockSize = 8;

        /// <summary>解析头部（到 SOS 之前）。认不出返回 null。</summary>
        internal static Header? ParseHeader(byte[] jpeg, out string? error)
        {
            error = null;

            if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            {
                error = "缺少 SOI";
                return null;
            }

            var header = new Header();
            var pos = 2;

            while (pos + 1 < jpeg.Length)
            {
                if (jpeg[pos] != 0xFF) { pos++; continue; }

                var marker = jpeg[pos + 1];
                if (marker == 0xFF) { pos++; continue; }

                if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { pos += 2; continue; }

                if (pos + 3 >= jpeg.Length) { error = "段头不完整"; return null; }

                var len = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                if (len < 2 || pos + 2 + len > jpeg.Length) { error = "段长度越界"; return null; }

                var payloadStart = pos + 4;
                var payloadLen = len - 2;
                var payload = new byte[payloadLen];
                Array.Copy(jpeg, payloadStart, payload, 0, payloadLen);

                switch (marker)
                {
                    case 0xC0:
                    case 0xC1:
                        if (!ParseSof(header, payload)) { error = "SOF 解析失败"; return null; }
                        break;

                    case 0xC2:
                        header.UnsupportedReason ??= "渐进式 JPEG";
                        if (!ParseSof(header, payload)) { error = "SOF 解析失败"; return null; }
                        break;

                    case 0xC3: case 0xC5: case 0xC6: case 0xC7:
                    case 0xC9: case 0xCA: case 0xCB:
                    case 0xCD: case 0xCE: case 0xCF:
                        header.UnsupportedReason ??= $"不支持的 SOF 类型 0x{marker:X2}";
                        return header;

                    case 0xDB:
                        if (!ParseDqt(header, payload)) { error = "DQT 解析失败"; return null; }
                        break;

                    case 0xC4:
                        if (!ParseDht(header, payload)) { error = "DHT 解析失败"; return null; }
                        break;

                    case 0xDD:
                        // DRI：带重启标记，解码要处理 RSTn，我们不实现
                        header.UnsupportedReason ??= "含重启标记（DRI）";
                        break;

                    case 0xDA:
                        header.ScanOffset = payloadStart + payloadLen;
                        header.ScanLength = jpeg.Length - header.ScanOffset;
                        header.Payload = payload;
                        return header;

                    default:
                        break;
                }

                pos = payloadStart + payloadLen;
            }

            error = "没有找到 SOS 段";
            return null;
        }

        private static bool ParseSof(Header header, byte[] p)
        {
            if (p.Length < 6) return false;

            header.Height = (p[1] << 8) | p[2];
            header.Width = (p[3] << 8) | p[4];
            var count = p[5];

            if (header.Width <= 0 || header.Height <= 0) return false;
            if (count is 0 or > 4) return false;
            if (p.Length < 6 + count * 3) return false;

            header.Components.Clear();

            for (var i = 0; i < count; i++)
            {
                var b = 6 + i * 3;
                var h = (p[b + 1] >> 4) & 0x0F;
                var v = p[b + 1] & 0x0F;

                if (h is < 1 or > 4 || v is < 1 or > 4)
                {
                    header.UnsupportedReason ??= "异常采样因子";
                    return true;
                }

                header.Components.Add(new Component
                {
                    Id = p[b],
                    H = h,
                    V = v,
                    QuantTableId = p[b + 2]
                });
            }

            header.MaxH = 1;
            header.MaxV = 1;
            foreach (var c in header.Components)
            {
                if (c.H > header.MaxH) header.MaxH = c.H;
                if (c.V > header.MaxV) header.MaxV = c.V;
            }

            return true;
        }

        private static bool ParseDqt(Header header, byte[] p)
        {
            var pos = 0;

            while (pos < p.Length)
            {
                var pq = (p[pos] >> 4) & 0x0F;
                var tq = p[pos] & 0x0F;
                pos++;

                var table = new int[64];

                if (pq == 0)
                {
                    if (pos + 64 > p.Length) return false;
                    for (var i = 0; i < 64; i++) table[i] = p[pos + i];
                    pos += 64;
                }
                else
                {
                    if (pos + 128 > p.Length) return false;
                    for (var i = 0; i < 64; i++)
                        table[i] = (p[pos + i * 2] << 8) | p[pos + i * 2 + 1];
                    pos += 128;
                }

                header.QuantTables[tq] = table;
            }

            return true;
        }

        private static bool ParseDht(Header header, byte[] p)
        {
            var pos = 0;

            while (pos + 17 <= p.Length)
            {
                var classAndId = p[pos];
                var cls = (classAndId >> 4) & 0x0F;
                var id = classAndId & 0x0F;
                pos++;

                if (cls > 1 || id > 3) return false;

                var counts = new int[16];
                var total = 0;
                for (var i = 0; i < 16; i++) { counts[i] = p[pos + i]; total += counts[i]; }
                pos += 16;

                if (pos + total > p.Length) return false;

                var values = new byte[total];
                Array.Copy(p, pos, values, 0, total);
                pos += total;

                header.Huffman[(cls << 4) | id] = new HuffmanTable(counts, values);
            }

            return true;
        }

        /// <summary>完整解码成 RGB。</summary>
        internal static RgbImage? Decode(byte[] jpeg)
        {
            var header = ParseHeader(jpeg, out var error);
            if (header is null) return null;

            if (header.UnsupportedReason is not null)
                return new RgbImage
                {
                    Width = header.Width,
                    Height = header.Height,
                    UnsupportedReason = header.UnsupportedReason
                };

            var pixels = (long)header.Width * header.Height;
            if (pixels > MaxPixels)
                return new RgbImage
                {
                    Width = header.Width,
                    Height = header.Height,
                    UnsupportedReason = $"像素数 {pixels} 超过解码上限 {MaxPixels}"
                };

            if (header.Components.Count == 0)
                return new RgbImage
                {
                    Width = header.Width,
                    Height = header.Height,
                    UnsupportedReason = "没有分量"
                };

            if (!header.Huffman.TryGetValue(0x00, out var dc0) ||
                !header.Huffman.TryGetValue(0x10, out var ac0))
                return new RgbImage
                {
                    Width = header.Width,
                    Height = header.Height,
                    UnsupportedReason = "缺少亮度 Huffman 表"
                };

            _ = dc0;
            _ = ac0;

            // ---- 每个分量先解码到自己的采样网格
            var planes = new ComponentPlane[header.Components.Count];

            var mcuW = header.MaxH * BlockSize;
            var mcuH = header.MaxV * BlockSize;
            var mcusX = (header.Width + mcuW - 1) / mcuW;
            var mcusY = (header.Height + mcuH - 1) / mcuH;

            for (var c = 0; c < header.Components.Count; c++)
            {
                var comp = header.Components[c];

                planes[c] = new ComponentPlane
                {
                    Width = mcusX * comp.H * BlockSize,
                    Height = mcusY * comp.V * BlockSize,
                    H = comp.H,
                    V = comp.V,
                    Data = new byte[mcusX * comp.H * BlockSize * mcusY * comp.V * BlockSize]
                };
            }

            var reader = new BitReader(jpeg, header.ScanOffset, header.ScanLength);
            var dcPred = new int[header.Components.Count];

            for (var my = 0; my < mcusY; my++)
            for (var mx = 0; mx < mcusX; mx++)
            for (var c = 0; c < header.Components.Count; c++)
            {
                var comp = header.Components[c];

                if (!header.Huffman.TryGetValue((0 << 4) | comp.QuantTableId, out var dcTable))
                    return new RgbImage
                    {
                        Width = header.Width,
                        Height = header.Height,
                        UnsupportedReason = "DC Huffman 表与分量不匹配"
                    };

                if (!header.Huffman.TryGetValue((1 << 4) | comp.QuantTableId, out var acTable))
                    return new RgbImage
                    {
                        Width = header.Width,
                        Height = header.Height,
                        UnsupportedReason = "AC Huffman 表与分量不匹配"
                    };

                if (!header.QuantTables.TryGetValue(comp.QuantTableId, out var quant))
                    return new RgbImage
                    {
                        Width = header.Width,
                        Height = header.Height,
                        UnsupportedReason = "量化表缺失"
                    };

                var plane = planes[c];

                for (var by = 0; by < comp.V; by++)
                for (var bx = 0; bx < comp.H; bx++)
                {
                    var coef = new int[64];

                    if (!DecodeBlock(reader, dcTable, acTable, coef, ref dcPred[c]))
                        return new RgbImage
                        {
                            Width = header.Width,
                            Height = header.Height,
                            UnsupportedReason = "熵编码数据非法（可能被截断）"
                        };

                    // 反量化 + IDCT，写到本分量网格的对应位置
                    var sampleBlock = new byte[64];
                    Dct.InverseBlock(coef, quant, sampleBlock);

                    var px = (mx * comp.H + bx) * BlockSize;
                    var py = (my * comp.V + by) * BlockSize;

                    for (var y = 0; y < BlockSize; y++)
                    {
                        var rowStart = (py + y) * plane.Width + px;
                        var blockRow = y * BlockSize;

                        for (var x = 0; x < BlockSize; x++)
                            plane.Data[rowStart + x] = sampleBlock[blockRow + x];
                    }
                }
            }

            // ---- 分量合成 RGB
            return Compose(header, planes);
        }

        /// <summary>解一个块（基线顺序，无重启间隔）。</summary>
        private static bool DecodeBlock(
            BitReader reader, HuffmanTable dcTable, HuffmanTable acTable,
            int[] block, ref int dcPred)
        {
            Array.Clear(block);

            if (!reader.TryDecodeHuffman(dcTable, out var dcBits)) return false;

            var dcDiff = reader.ReceiveExtend(dcBits);
            dcPred += dcDiff;
            if (dcPred is < int.MinValue / 2 or > int.MaxValue / 2) return false;

            block[0] = dcPred;

            var k = 1;

            while (k < 64)
            {
                if (!reader.TryDecodeHuffman(acTable, out var rs)) return false;

                var run = (rs >> 4) & 0x0F;
                var size = rs & 0x0F;

                if (size == 0)
                {
                    if (run == 15) { k += 16; continue; }
                    break;                  // EOB
                }

                k += run;
                if (k >= 64) break;

                block[k] = reader.ReceiveExtend(size);
                k++;
            }

            return true;
        }

        /// <summary>把各分量合成为 RGBA→RGB（Y/Cb/Cr 或 RGB 直通）。</summary>
        private static RgbImage Compose(Header header, ComponentPlane[] planes)
        {
            var image = new RgbImage
            {
                Width = header.Width,
                Height = header.Height,
                Pixels = new byte[header.Width * header.Height * 3]
            };

            var count = header.Components.Count;
            var maxH = header.MaxH;
            var maxV = header.MaxV;

            for (var y = 0; y < header.Height; y++)
            for (var x = 0; x < header.Width; x++)
            {
                var outIdx = (y * header.Width + x) * 3;

                if (count >= 3)
                {
                    // 上采样：分量网格可能比图像小（4:2:0 等），
                    // 用最近邻取值 —— 色度本来就做过低通，最近邻已经足够，
                    // 双线性上采样只多花时间不会明显更好看。
                    var yy = planes[0].Sample(x, y, maxH, maxV);
                    var cb = planes[1].Sample(x, y, maxH, maxV);
                    var cr = planes[2].Sample(x, y, maxH, maxV);

                    YCbCrToRgb(yy, cb, cr, out var r, out var g, out var b);

                    image.Pixels[outIdx] = r;
                    image.Pixels[outIdx + 1] = g;
                    image.Pixels[outIdx + 2] = b;
                }
                else if (count == 1)
                {
                    // 灰度图
                    var v = planes[0].Sample(x, y, maxH, maxV);
                    image.Pixels[outIdx] = v;
                    image.Pixels[outIdx + 1] = v;
                    image.Pixels[outIdx + 2] = v;
                }
                else
                {
                    // 2 分量（极少见）→ 退化灰度
                    var v = planes[0].Sample(x, y, maxH, maxV);
                    image.Pixels[outIdx] = v;
                    image.Pixels[outIdx + 1] = v;
                    image.Pixels[outIdx + 2] = v;
                }
            }

            return image;
        }

        /// <summary>YCbCr → RGB（JFIF 系数）。</summary>
        private static void YCbCrToRgb(byte y, byte cb, byte cr,
            out byte r, out byte g, out byte b)
        {
            var yy = y;
            var cbb = cb - 128.0;
            var crr = cr - 128.0;

            var rf = yy + 1.402 * crr;
            var gf = yy - 0.344136 * cbb - 0.714136 * crr;
            var bf = yy + 1.772 * cbb;

            r = ClampByte(rf);
            g = ClampByte(gf);
            b = ClampByte(bf);
        }

        internal static byte ClampByte(double v)
            => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5);

        // ---- 头结构

        internal sealed class Header
        {
            public int Width;
            public int Height;
            public int MaxH = 1;
            public int MaxV = 1;
            public string? UnsupportedReason;

            public readonly List<Component> Components = new();
            public readonly Dictionary<int, int[]> QuantTables = new();
            public readonly Dictionary<int, HuffmanTable> Huffman = new();

            public int ScanOffset;
            public int ScanLength;
            public byte[] Payload = Array.Empty<byte>();
        }

        internal sealed class Component
        {
            public int Id;
            public int H;
            public int V;
            public int QuantTableId;
        }

        /// <summary>分量的采样平面。</summary>
        internal sealed class ComponentPlane
        {
            public int Width;
            public int Height;
            public int H;
            public int V;
            public byte[] Data = Array.Empty<byte>();

            /// <summary>取全分辨率坐标 (x,y) 处的采样（最近邻上采样）。</summary>
            public byte Sample(int x, int y, int maxH, int maxV)
            {
                var sx = x * H / maxH;
                var sy = y * V / maxV;

                if (sx < 0) sx = 0;
                if (sy < 0) sy = 0;
                if (sx >= Width) sx = Width - 1;
                if (sy >= Height) sy = Height - 1;

                return Data[sy * Width + sx];
            }
        }
    }
}
