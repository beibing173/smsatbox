using System;
using System.Collections.Generic;

namespace SmsatBox.Core.Mms;

/// <summary>
/// 基线 JPEG 编码器（4:4:4，标准量化表 + 标准 Huffman 表）。
///
/// 为什么用标准表而不是为每张图动态生成最优 Huffman 表：
///   动态表要多写一趟统计 + 把表结构写进文件，代码量和出错面都翻倍，
///   收益通常只有 3~6%。彩信的场景是「图被缩过之后体积已经达标」，
///   省这几个百分点没有意义。
///
/// 为什么用 4:4:4 而不是 4:2:0：
///   4:2:0 体积更小（约省 1.3 倍），但要额外实现色度下采样与块配平，
///   而 4:2:0 的 bug 表现为「颜色发绿/发紫」这种很隐蔽的症状，
///   排查成本高。4:4:4 是「每个像素三个分量、MCU 就是一个 8x8 块」，
///   结构最简单、最不容易错。体积问题已由「缩放」解决，
///   这里的取舍是清晰正确 &gt; 极致压缩。
/// </summary>
internal static class JpegEncoder
{
    /// <summary>编码结果；失败返回 null。</summary>
    internal static byte[]? Encode(JpegCodec.RgbImage image, int quality)
    {
        if (image is null || image.Width <= 0 || image.Height <= 0) return null;
        if (image.Pixels.Length < image.Width * image.Height * 3) return null;

        quality = Math.Clamp(quality, 1, 100);

        // 量化表按质量定标。★ 注意两端都用 zigzag 顺序，
        // DCT 输出也是 zigzag 顺序，三者必须一致。
        var lumQuant = ScaleQuantTable(StdLuminanceQuant, quality);
        var chrQuant = ScaleQuantTable(StdChrominanceQuant, quality);

        var width = image.Width;
        var height = image.Height;

        // 4:4:4 下 MCU 就是一个 8x8 块，每分量一块
        var mcusX = (width + 7) / 8;
        var mcusY = (height + 7) / 8;

        var output = new List<byte>(image.Pixels.Length / 4 + 1024);

        // ---- SOI
        output.Add(0xFF);
        output.Add(0xD8);

        // ---- APP0 / JFIF
        WriteSegment(output, 0xE0, new byte[]
        {
            0x4A, 0x46, 0x49, 0x46, 0x00,      // "JFIF\0"
            0x01, 0x01,                         // 版本 1.1
            0x00,                               // 密度单位：无
            0x00, 0x01, 0x00, 0x01,             // X/Y 密度
            0x00, 0x00                          // 无缩略图
        });

        // ---- DQT（两张表）
        var dqtLum = new byte[1 + 64];
        dqtLum[0] = 0x00;                       // 精度 0，表 id 0
        for (var i = 0; i < 64; i++) dqtLum[1 + i] = (byte)lumQuant[i];
        WriteSegment(output, 0xDB, dqtLum);

        var dqtChr = new byte[1 + 64];
        dqtChr[0] = 0x01;                       // 精度 0，表 id 1
        for (var i = 0; i < 64; i++) dqtChr[1 + i] = (byte)chrQuant[i];
        WriteSegment(output, 0xDB, dqtChr);

        // ---- SOF0
        var sof = new List<byte>
        {
            0x08,                               // 精度 8 位
            (byte)((height >> 8) & 0xFF), (byte)(height & 0xFF),
            (byte)((width >> 8) & 0xFF), (byte)(width & 0xFF),
            0x03,                               // 三个分量

            0x01, 0x11, 0x00,                   // Y：1x1 采样，量化表 0
            0x02, 0x11, 0x01,                   // Cb：1x1 采样，量化表 1
            0x03, 0x11, 0x01                    // Cr：1x1 采样，量化表 1
        };
        WriteSegment(output, 0xC0, sof.ToArray());

        // ---- DHT（四张标准表）
        WriteSegment(output, 0xC4, BuildDht(0x00, StdDcLuminanceBits, StdDcLuminanceValues));
        WriteSegment(output, 0xC4, BuildDht(0x10, StdAcLuminanceBits, StdAcLuminanceValues));
        WriteSegment(output, 0xC4, BuildDht(0x01, StdDcChrominanceBits, StdDcChrominanceValues));
        WriteSegment(output, 0xC4, BuildDht(0x11, StdAcChrominanceBits, StdAcChrominanceValues));

        // ---- SOS
        WriteSegment(output, 0xDA, new byte[]
        {
            0x03,                               // 3 个分量
            0x01, 0x00,                         // Y  用 DC/AC 表 0
            0x02, 0x11,                         // Cb 用 DC/AC 表 1
            0x03, 0x11,                         // Cr 用 DC/AC 表 1
            0x00, 0x3F, 0x00                    // Ss/Se/Ah+Al
        });

        // ---- 熵编码数据
        var dcLum = new HuffmanTable(StdDcLuminanceBits, StdDcLuminanceValues);
        var acLum = new HuffmanTable(StdAcLuminanceBits, StdAcLuminanceValues);
        var dcChr = new HuffmanTable(StdDcChrominanceBits, StdDcChrominanceValues);
        var acChr = new HuffmanTable(StdAcChrominanceBits, StdAcChrominanceValues);

        var writer = new BitWriter();

        var yCoef = new int[64];
        var cbCoef = new int[64];
        var crCoef = new int[64];

        var yBlock = new byte[64];
        var cbBlock = new byte[64];
        var crBlock = new byte[64];

        var dcY = 0;
        var dcCb = 0;
        var dcCr = 0;

        for (var my = 0; my < mcusY; my++)
        for (var mx = 0; mx < mcusX; mx++)
        {
            // 边缘越界部分重复最近的像素，而不是填黑 ——
            // 填黑会在图右/下边缘产生一条明显的黑线。
            ExtractBlock(image, mx * 8, my * 8, yBlock, 0);
            ExtractBlock(image, mx * 8, my * 8, cbBlock, 1);
            ExtractBlock(image, mx * 8, my * 8, crBlock, 2);

            Dct.ForwardBlock(yBlock, lumQuant, yCoef);
            Dct.ForwardBlock(cbBlock, chrQuant, cbCoef);
            Dct.ForwardBlock(crBlock, chrQuant, crCoef);

            if (!EncodeBlock(writer, dcLum, acLum, yCoef, ref dcY)) return null;
            if (!EncodeBlock(writer, dcChr, acChr, cbCoef, ref dcCb)) return null;
            if (!EncodeBlock(writer, dcChr, acChr, crCoef, ref dcCr)) return null;
        }

        writer.Flush();
        output.AddRange(writer.Data);

        // ---- EOI
        output.Add(0xFF);
        output.Add(0xD9);

        return output.ToArray();
    }

    /// <summary>从 RGB 图里取一个 8x8 的单分量块。</summary>
    private static void ExtractBlock(
        JpegCodec.RgbImage image, int startX, int startY,
        byte[] block, int channel)
    {
        var width = image.Width;
        var height = image.Height;
        var pixels = image.Pixels;

        for (var y = 0; y < 8; y++)
        {
            var sy = startY + y;
            if (sy >= height) sy = height - 1;
            if (sy < 0) sy = 0;

            var row = sy * width;

            for (var x = 0; x < 8; x++)
            {
                var sx = startX + x;
                if (sx >= width) sx = width - 1;
                if (sx < 0) sx = 0;

                var idx = (row + sx) * 3;
                var r = pixels[idx];
                var g = pixels[idx + 1];
                var b = pixels[idx + 2];

                block[y * 8 + x] = channel switch
                {
                    0 => RgbToY(r, g, b),
                    1 => RgbToCb(r, g, b),
                    _ => RgbToCr(r, g, b)
                };
            }
        }
    }

    /// <summary>RGB → Y（JFIF 系数，与解码端的逆变换严格互逆）。</summary>
    private static byte RgbToY(byte r, byte g, byte b)
        => JpegCodec.JpegDecoder.ClampByte(0.299 * r + 0.587 * g + 0.114 * b);

    private static byte RgbToCb(byte r, byte g, byte b)
        => JpegCodec.JpegDecoder.ClampByte(-0.168736 * r - 0.331264 * g + 0.5 * b + 128.0);

    private static byte RgbToCr(byte r, byte g, byte b)
        => JpegCodec.JpegDecoder.ClampByte(0.5 * r - 0.418688 * g - 0.081312 * b + 128.0);

    /// <summary>编一个块（DC 差分 + AC 游程）。</summary>
    private static bool EncodeBlock(
        BitWriter writer, HuffmanTable dcTable, HuffmanTable acTable,
        int[] coef, ref int dcPred)
    {
        // ---- DC
        var diff = coef[0] - dcPred;
        dcPred = coef[0];

        var dcBits = MagnitudeBits(diff);

        // 基线 JPEG 的 DC 差值类别最大 11（-2047..2047）。
        // 越界说明量化表或输入有问题，宁可失败也不要写出非法流。
        if (dcBits > 11) return false;

        if (!dcTable.TryGetCode((byte)dcBits, out var dcCode, out var dcLen)) return false;

        writer.WriteBits(dcCode, dcLen);
        if (dcBits > 0) writer.WriteBits(ToMagnitude(diff, dcBits), dcBits);

        // ---- AC
        var last = 63;
        while (last >= 1 && coef[last] == 0) last--;

        var i = 1;

        while (i <= last)
        {
            var run = 0;
            while (i <= last && coef[i] == 0) { run++; i++; }

            if (i > last) break;

            // ZRL：16 个零用 0xF0 表示
            while (run >= 16)
            {
                if (!acTable.TryGetCode(0xF0, out var zCode, out var zLen)) return false;
                writer.WriteBits(zCode, zLen);
                run -= 16;
            }

            var value = coef[i];
            var bits = MagnitudeBits(value);

            // 基线 JPEG 的 AC 幅度类别 1~10
            if (bits is 0 or > 10) return false;

            var symbol = (byte)((run << 4) | bits);

            if (!acTable.TryGetCode(symbol, out var code, out var len)) return false;

            writer.WriteBits(code, len);
            writer.WriteBits(ToMagnitude(value, bits), bits);

            i++;
        }

        if (last < 63)
        {
            if (!acTable.TryGetCode(0x00, out var eobCode, out var eobLen)) return false;
            writer.WriteBits(eobCode, eobLen);
        }

        return true;
    }

    /// <summary>有符号值需要几位（T.81 F.1.2.1）。</summary>
    private static int MagnitudeBits(int value)
    {
        var abs = Math.Abs(value);
        var bits = 0;
        while (abs != 0) { abs >>= 1; bits++; }
        return bits;
    }

    /// <summary>值 → 补码幅度位。</summary>
    private static int ToMagnitude(int value, int bits)
        => value >= 0 ? value : value + (1 << bits) - 1;

    private static byte[] BuildDht(byte tableClassAndId, int[] bits, byte[] values)
    {
        var payload = new byte[1 + 16 + values.Length];
        payload[0] = tableClassAndId;

        for (var i = 0; i < 16; i++)
            payload[1 + i] = (byte)Math.Clamp(bits[i], 0, 255);

        Array.Copy(values, 0, payload, 17, values.Length);
        return payload;
    }

    /// <summary>
    /// 按质量定标量化表（IJG 的经典公式）。
    ///
    /// quality &lt; 50 时线性放大（压得更狠），&gt; 50 时线性收缩。
    /// 结果夹到 1~255：0 会让解码端除零，&gt;255 超出 8 位 DQT 范围。
    /// </summary>
    internal static int[] ScaleQuantTable(int[] baseTable, int quality)
    {
        var scale = quality < 50
            ? 5000 / Math.Max(1, quality)
            : 200 - quality * 2;

        var result = new int[64];

        for (var i = 0; i < 64; i++)
        {
            var v = (baseTable[i] * scale + 50) / 100;
            result[i] = Math.Clamp(v, 1, 255);
        }

        return result;
    }

    private static void WriteSegment(List<byte> output, byte marker, byte[] payload)
    {
        var len = payload.Length + 2;
        output.Add(0xFF);
        output.Add(marker);
        output.Add((byte)((len >> 8) & 0xFF));
        output.Add((byte)(len & 0xFF));
        output.AddRange(payload);
    }

    // ================================================================== 标准表

    /// <summary>
    /// ITU T.81 附录 K.1 亮度量化表（**zigzag 顺序**）。
    ///
    /// ★ 顺序极容易搞错：规范原文印的是自然（行主序）矩阵，
    ///   但 DQT 段里必须按 zigzag 顺序写。这里预先按 zigzag 排好，
    ///   DCT 与反量化两端用同一个顺序，才不会错位。
    /// </summary>
    internal static readonly int[] StdLuminanceQuant =
    {
        16,  11,  12,  14,  12,  10,  16,  14,
        13,  14,  18,  17,  16,  19,  24,  40,
        26,  24,  22,  22,  24,  49,  35,  37,
        29,  40,  58,  51,  61,  60,  57,  51,
        56,  55,  64,  72,  92,  78,  64,  68,
        87,  69,  55,  56,  80, 109,  81,  87,
        95,  98, 103, 104, 103,  62,  77, 113,
       121, 112, 100, 120,  92, 101, 103,  99
    };

    /// <summary>ITU T.81 附录 K.1 色度量化表（zigzag 顺序）。</summary>
    internal static readonly int[] StdChrominanceQuant =
    {
        17,  18,  18,  24,  21,  24,  47,  26,
        26,  47,  99,  66,  56,  66,  99,  99,
        99,  99,  99,  99,  99,  99,  99,  99,
        99,  99,  99,  99,  99,  99,  99,  99,
        99,  99,  99,  99,  99,  99,  99,  99,
        99,  99,  99,  99,  99,  99,  99,  99,
        99,  99,  99,  99,  99,  99,  99,  99,
        99,  99,  99,  99,  99,  99,  99,  99
    };

    internal static readonly int[] StdDcLuminanceBits =
        { 0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0 };

    internal static readonly byte[] StdDcLuminanceValues =
        { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };

    internal static readonly int[] StdAcLuminanceBits =
        { 0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D };

    internal static readonly byte[] StdAcLuminanceValues =
    {
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12,
        0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08,
        0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16,
        0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39,
        0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59,
        0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79,
        0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98,
        0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
        0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6,
        0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5,
        0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4,
        0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA,
        0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA
    };

    internal static readonly int[] StdDcChrominanceBits =
        { 0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0 };

    internal static readonly byte[] StdDcChrominanceValues =
        { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };

    internal static readonly int[] StdAcChrominanceBits =
        { 0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77 };

    internal static readonly byte[] StdAcChrominanceValues =
    {
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21,
        0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91,
        0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0,
        0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34,
        0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
        0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38,
        0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58,
        0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78,
        0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96,
        0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4,
        0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3,
        0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2,
        0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9,
        0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA
    };
}
