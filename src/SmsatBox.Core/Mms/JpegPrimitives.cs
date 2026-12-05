using System;
using System.Collections.Generic;

namespace SmsatBox.Core.Mms;

/// <summary>
/// 8x8 二维 DCT / IDCT。
///
/// 为什么单独一个类：解码（IDCT）和编码（FDCT）都要用，
/// 而且这部分是全流程里数值最敏感的地方 —— 独立出来才好写单元测试。
///
/// 用的是最直白的「分离成两次 1D DCT」写法，而不是查表加速：
/// 彩信压图一次只处理一张图，性能瓶颈在熵编码和 IO 上，
/// 用清晰正确的实现换来可验证性，是更划算的交易。
/// </summary>
internal static class Dct
{
    /// <summary>8x8 的 DCT 基函数预计算表：cos[(2x+1)*u*pi/16]。</summary>
    private static readonly double[] CosTable = BuildCosTable();

    /// <summary>u=0 时的归一化系数 1/sqrt(2)，其余为 1。</summary>
    private static readonly double[] Norm = BuildNorm();

    private static double[] BuildCosTable()
    {
        var table = new double[8 * 8];

        for (var u = 0; u < 8; u++)
        for (var x = 0; x < 8; x++)
            table[u * 8 + x] = Math.Cos((2 * x + 1) * u * Math.PI / 16.0);

        return table;
    }

    private static double[] BuildNorm()
    {
        var table = new double[8];
        table[0] = 1.0 / Math.Sqrt(2.0);
        for (var i = 1; i < 8; i++) table[i] = 1.0;
        return table;
    }

    /// <summary>
    /// 反量化 + 反 DCT：64 个量化后的系数 → 64 个像素（0~255）。
    ///
    /// 严格按 T.81 A.2.4 的二维 IDCT 公式：
    ///   f(x,y) = 1/4 · Σu Σv C(u)C(v) F(u,v) cos((2x+1)uπ/16) cos((2y+1)vπ/16)
    /// 其中 C(0)=1/√2，C(n)=1。
    ///
    /// 实现上可分离成两次一维变换：每次带 1/2 系数，
    /// 两次相乘正好得到公式里的 1/4，计算量也从 O(64·64) 降到 O(2·8·8·8)。
    /// </summary>
    /// <param name="coef">zigzag 顺序的量化系数。</param>
    /// <param name="quant">zigzag 顺序的量化表。</param>
    /// <param name="output">输出的 8x8 像素（行主序）。</param>
    internal static void InverseBlock(int[] coef, int[] quant, byte[] output)
    {
        // ① 反量化 + 反 zigzag 成自然（行主序）顺序
        var natural = new double[64];

        for (var i = 0; i < 64; i++)
            natural[Zigzag[i]] = coef[i] * (double)quant[i];

        var temp = new double[64];

        // ② 第一遍：对每一行（固定 v）做水平 1D IDCT，输出到 temp[v][x]
        for (var v = 0; v < 8; v++)
        for (var x = 0; x < 8; x++)
        {
            var sum = 0.0;

            for (var u = 0; u < 8; u++)
                sum += Norm[u] * natural[v * 8 + u] * CosTable[u * 8 + x];

            temp[v * 8 + x] = sum * 0.5;
        }

        // ③ 第二遍：对每一列（固定 x）做垂直 1D IDCT，输出到 output[y][x]
        for (var x = 0; x < 8; x++)
        for (var y = 0; y < 8; y++)
        {
            var sum = 0.0;

            for (var v = 0; v < 8; v++)
                sum += Norm[v] * temp[v * 8 + x] * CosTable[v * 8 + y];

            // ④ 电平搬移：IDCT 输出是 -128..127，加 128 回到 0..255
            output[y * 8 + x] = JpegCodec.JpegDecoder.ClampByte(sum * 0.5 + 128.0);
        }
    }

    /// <summary>
    /// 正 DCT + 量化：64 个像素（0~255）→ 64 个 zigzag 顺序的量化系数。
    /// 是 <see cref="InverseBlock"/> 的严格逆过程（系数顺序、缩放全部对称）。
    /// </summary>
    /// <param name="pixels">64 个像素（行主序）。</param>
    /// <param name="quant">zigzag 顺序的量化表。</param>
    /// <param name="output">输出的 zigzag 顺序系数。</param>
    internal static void ForwardBlock(byte[] pixels, int[] quant, int[] output)
    {
        // ① 电平搬移（0..255 → -128..127）
        var input = new double[64];
        for (var i = 0; i < 64; i++) input[i] = pixels[i] - 128.0;

        // ② 第一遍：行方向 1D DCT
        var temp = new double[64];

        for (var y = 0; y < 8; y++)
        for (var u = 0; u < 8; u++)
        {
            var sum = 0.0;

            for (var x = 0; x < 8; x++)
                sum += input[y * 8 + x] * CosTable[u * 8 + x];

            temp[y * 8 + u] = sum * Norm[u] * 0.5;
        }

        // ③ 第二遍：列方向 1D DCT
        var coef = new double[64];

        for (var u = 0; u < 8; u++)
        for (var v = 0; v < 8; v++)
        {
            var sum = 0.0;

            for (var y = 0; y < 8; y++)
                sum += temp[y * 8 + u] * CosTable[v * 8 + y];

            coef[v * 8 + u] = sum * Norm[v] * 0.5;
        }

        // ④ 量化 + 转回 zigzag 顺序
        for (var i = 0; i < 64; i++)
        {
            var naturalPos = Zigzag[i];
            var q = quant[i];
            if (q <= 0) q = 1;

            output[i] = (int)Math.Round(coef[naturalPos] / q);
        }
    }

    /// <summary>
    /// zigzag 顺序下标 → 自然（行主序）下标。
    ///
    /// ★ 这张表必须和 JpegEncoder 里量化表的排列方向一致。
    ///   规范原文印的是自然顺序矩阵，但 DQT 段里必须按 zigzag 写；
    ///   我们两端都用 zigzag，靠这张表换算，就不会错位。
    /// </summary>
    internal static readonly int[] Zigzag =
    {
         0,  1,  8, 16,  9,  2,  3, 10,
        17, 24, 32, 25, 18, 11,  4,  5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13,  6,  7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63
    };
}

/// <summary>
/// Huffman 表：同时支持解码（按码字查值）与编码（按值查码字）。
///
/// 用规范码（canonical code）增量生成（T.81 附录 C）：
/// 长度 L 的码字按顺序连续分配，进入 L+1 时整体左移一位。
/// 这个算法保证「按表定义的码长分布生成前缀码」，是 JPEG 能互通的基础。
/// </summary>
internal sealed class HuffmanTable
{
    /// <summary>解码表：键 = (长度 &lt;&lt; 24) | 左对齐到 16 位的码字。</summary>
    private readonly Dictionary<int, byte> _decode = new();

    /// <summary>编码表：符号 → (码字, 码长)。</summary>
    private readonly Dictionary<byte, (int Code, int Length)> _encode = new();

    public HuffmanTable(int[] counts, byte[] values)
    {
        if (counts is null || values is null) return;

        var code = 0;
        var k = 0;

        for (var len = 1; len <= 16; len++)
        {
            var count = counts[len - 1];

            for (var i = 0; i < count && k < values.Length; i++)
            {
                var aligned = code << (16 - len);
                _decode[aligned | (len << 24)] = values[k];

                // 同一符号重复出现时保留第一次（只有畸形表才会发生）
                if (!_encode.ContainsKey(values[k]))
                    _encode[values[k]] = (code, len);

                code++;
                k++;
            }

            code <<= 1;
        }
    }

    /// <summary>按码字解一个符号。alignedCode 已左对齐到 16 位。</summary>
    public bool TryDecode(int alignedCode, int length, out byte value)
    {
        value = 0;
        if (length is < 1 or > 16) return false;
        return _decode.TryGetValue(alignedCode | (length << 24), out value);
    }

    /// <summary>按符号取码字。</summary>
    public bool TryGetCode(byte value, out int code, out int length)
    {
        if (_encode.TryGetValue(value, out var v))
        {
            code = v.Code;
            length = v.Length;
            return true;
        }

        code = 0;
        length = 0;
        return false;
    }
}

/// <summary>
/// 熵编码位读取器。
///
/// ★ 必须处理 0xFF00 字节填充：编码器在数据里遇到 0xFF 会插一个 0x00，
///   解码时要把这个 0x00 丢掉，否则位流错位，整幅图变噪声。
/// </summary>
internal sealed class BitReader
{
    private readonly byte[] _data;
    private readonly int _end;
    private int _pos;

    private int _bitBuf;
    private int _bitCount;

    public BitReader(byte[] data, int offset, int length)
    {
        _data = data ?? Array.Empty<byte>();
        _pos = Math.Max(0, Math.Min(offset, _data.Length));
        _end = Math.Max(_pos, Math.Min(offset + length, _data.Length));
    }

    /// <summary>读一位；数据耗尽返回 0。</summary>
    public int ReadBit()
    {
        if (_bitCount == 0 && !FillByte()) return 0;

        _bitCount--;
        return (_bitBuf >> _bitCount) & 1;
    }

    private bool FillByte()
    {
        if (_pos >= _end) return false;

        var b = _data[_pos++];

        if (b == 0xFF)
        {
            // 0xFF00 是转义的数据 0xFF；0xFFxx(xx≠0) 是标记，数据到此结束
            if (_pos < _end && _data[_pos] == 0x00) _pos++;
            else
            {
                _pos--;
                return false;
            }
        }

        _bitBuf = b;
        _bitCount = 8;
        return true;
    }

    /// <summary>按 Huffman 表逐位解一个符号（前缀码，最长 16 位）。</summary>
    public bool TryDecodeHuffman(HuffmanTable table, out byte value)
    {
        value = 0;
        var code = 0;

        for (var len = 1; len <= 16; len++)
        {
            code = (code << 1) | ReadBit();

            if (table.TryDecode(code << (16 - len), len, out value)) return true;
        }

        return false;
    }

    /// <summary>读 size 位并做符号扩展（T.81 F.2.2.1）。</summary>
    public int ReceiveExtend(int size)
    {
        if (size <= 0) return 0;
        if (size > 16) size = 16;

        var value = 0;
        for (var i = 0; i < size; i++)
            value = (value << 1) | ReadBit();

        // 最高位为 0 → 负数，补上 -(2^n - 1)
        if (value < (1 << (size - 1)))
            value -= (1 << size) - 1;

        return value;
    }
}

/// <summary>熵编码位写入器（自动 0xFF00 填充）。</summary>
internal sealed class BitWriter
{
    private readonly List<byte> _out = new(8192);
    private int _bitBuf;
    private int _bitCount;

    public byte[] Data => _out.ToArray();

    /// <summary>已写入的位数（用于体积估算）。</summary>
    public long BitLength { get; private set; }

    public void WriteBits(int value, int count)
    {
        if (count <= 0) return;

        for (var i = count - 1; i >= 0; i--)
        {
            _bitBuf = (_bitBuf << 1) | ((value >> i) & 1);
            _bitCount++;
            BitLength++;

            if (_bitCount != 8) continue;

            EmitByte((byte)_bitBuf);
            _bitBuf = 0;
            _bitCount = 0;
        }
    }

    /// <summary>
    /// 收尾：最后不足一字节的位用 1 补齐。
    ///
    /// ★ 必须补 1 而不是 0（T.81 F.1.2.3）：补 0 有可能与后续数据
    ///   组合出假的 0xFF 标记，解码器会提前结束扫描。
    /// </summary>
    public void Flush()
    {
        if (_bitCount <= 0) return;

        var padded = (_bitBuf << (8 - _bitCount)) | ((1 << (8 - _bitCount)) - 1);
        EmitByte((byte)padded);

        _bitBuf = 0;
        _bitCount = 0;
    }

    private void EmitByte(byte b)
    {
        _out.Add(b);
        if (b == 0xFF) _out.Add(0x00);       // 转义
    }
}

/// <summary>
/// 双线性缩放器。
///
/// 为什么用双线性而不是最近邻：缩图时最近邻会让照片出现明显锯齿，
/// 而彩信内容大多是照片；双线性只多一点计算量，观感好得多。
/// 也不做 Lanczos 之类的更高级插值 —— 在 1024 像素的最终显示尺寸下
/// 肉眼区分不出来，不值得为此引入更多代码和出错面。
/// </summary>
internal static class Resizer
{
    /// <summary>把图像缩放到指定尺寸。</summary>
    internal static JpegCodec.RgbImage Bilinear(JpegCodec.RgbImage source, int dstW, int dstH)
    {
        dstW = Math.Max(1, dstW);
        dstH = Math.Max(1, dstH);

        var output = JpegCodec.RgbImage.Empty(dstW, dstH);

        var srcW = source.Width;
        var srcH = source.Height;
        var src = source.Pixels;

        // 预计算映射表，避免在双层循环里重复做同样的浮点运算
        var xMap = BuildMap(srcW, dstW);
        var yMap = BuildMap(srcH, dstH);

        for (var y = 0; y < dstH; y++)
        {
            var (y0, y1, fy) = yMap[y];
            var dstRow = y * dstW * 3;

            for (var x = 0; x < dstW; x++)
            {
                var (x0, x1, fx) = xMap[x];

                var i00 = (y0 * srcW + x0) * 3;
                var i10 = (y0 * srcW + x1) * 3;
                var i01 = (y1 * srcW + x0) * 3;
                var i11 = (y1 * srcW + x1) * 3;

                for (var ch = 0; ch < 3; ch++)
                {
                    var top = src[i00 + ch] * (1 - fx) + src[i10 + ch] * fx;
                    var bottom = src[i01 + ch] * (1 - fx) + src[i11 + ch] * fx;

                    var value = top * (1 - fy) + bottom * fy;

                    output.Pixels[dstRow + x * 3 + ch] = JpegCodec.JpegDecoder.ClampByte(value);
                }
            }
        }

        return output;
    }

    /// <summary>
    /// 建缩放映射表：目标像素 i → (源起始, 源结束, 权重)。
    ///
    /// 用「像素中心对齐」的坐标变换（±0.5），
    /// 这样缩放不会整体偏移半个像素 —— 用朴素的 i*ratio
    /// 会让图像看起来往左上角挪了一点，对比缩略图和原图时很明显。
    /// </summary>
    private static (int I0, int I1, double F)[] BuildMap(int srcSize, int dstSize)
    {
        var map = new (int, int, double)[dstSize];
        var ratio = (double)srcSize / dstSize;

        for (var i = 0; i < dstSize; i++)
        {
            var center = (i + 0.5) * ratio - 0.5;

            var i0 = (int)Math.Floor(center);
            var f = center - i0;

            if (i0 < 0) { i0 = 0; f = 0; }
            if (i0 >= srcSize) { i0 = srcSize - 1; f = 0; }

            var i1 = Math.Min(i0 + 1, srcSize - 1);

            map[i] = (i0, i1, f);
        }

        return map;
    }
}
