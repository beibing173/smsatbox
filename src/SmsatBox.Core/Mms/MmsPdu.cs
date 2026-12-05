using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SmsatBox.Core.Mms;

/// <summary>
/// MMS PDU 二进制头部的解码器（WAP-209 / OMA MMS-ENC）。
///
/// ══════════════════════════════════════════════════════════════════
///  为什么 MMS 要自己写编解码，不能当文本处理
/// ══════════════════════════════════════════════════════════════════
///
/// 一条彩信在空口上是「一堆按位摆放的字段」，全靠 WSP 的几种原始类型：
///
///   · Text-string      —— 可选 0x7F 引号 + 原始字节 + 0x00 结尾
///   · Encoded-string   —— 可能带字符集（value-length + charset）再跟 text-string
///   · Uint             —— 每字节 7 位有效，最高位是「还有后续」
///   · Short-integer    —— 单字节，最高位置 1，低 7 位是值
///   · Long-integer     —— 先一个长度字节，再若干字节大端
///   · Value-length     —— &lt;31 是短长度；==31 表示后面跟一个 Uint
///
/// 头部字段本身是「0x80|编号」的单字节令牌（编号见 <see cref="MmsTokens"/>）。
/// 因为令牌最高位恒为 1，而字符串/长度的首个字节恒小于 0x80，
/// 解析器靠这个性质区分「这是字段」还是「这是值」——
/// 一旦读到小于 0x80 的字节，就说明头部结束了，后面是内容。
///
/// 这个读取器是只读的、无状态的对外视图；写方向见 <see cref="MmsPduWriter"/>。
/// </summary>
internal sealed class MmsPduReader
{
    private readonly byte[] _data;
    private int _pos;

    public MmsPduReader(byte[] data, int offset = 0, int? length = null)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));

        if (offset < 0 || offset > data.Length)
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "起始位置超出数据范围");

        var len = length ?? (data.Length - offset);
        if (len < 0 || offset + len > data.Length)
            throw new ArgumentOutOfRangeException(nameof(length), length, "长度超出数据范围");

        _pos = offset;
        End = offset + len;
    }

    /// <summary>可读区间的右边界（不含）。</summary>
    public int End { get; }

    /// <summary>当前位置。</summary>
    public int Position => _pos;

    /// <summary>是否已到末尾。</summary>
    public bool Eof => _pos >= End;

    /// <summary>剩余可读字节数。</summary>
    public int Remaining => Math.Max(0, End - _pos);

    /// <summary>看下一个字节但不前进；越界返回 0。</summary>
    public byte Peek() => _pos < End ? _data[_pos] : (byte)0;

    /// <summary>读一个字节。</summary>
    public byte ReadByte()
    {
        if (_pos >= End) throw new MmsFormatException("PDU 数据提前结束");
        return _data[_pos++];
    }

    public bool TryReadByte(out byte value)
    {
        if (_pos >= End) { value = 0; return false; }
        value = _data[_pos++];
        return true;
    }

    /// <summary>跳过 n 个字节。</summary>
    public bool TrySkip(int n)
    {
        if (n < 0 || _pos + n > End) return false;
        _pos += n;
        return true;
    }

    /// <summary>
    /// Uint：每字节低 7 位有效，最高位为 1 表示「还有下一字节」。
    /// 这是 WAP 的变长整数，multipart 的 part 数量/长度都用它。
    /// </summary>
    public int ReadUint()
    {
        var value = 0;
        var guard = 0;

        while (true)
        {
            if (_pos >= End) throw new MmsFormatException("Uint 读取越界");
            var b = _data[_pos++];
            value = (value << 7) | (b & 0x7F);

            if ((b & 0x80) == 0) break;

            // 防御损坏数据：最多 5 字节（35 位）已经远超任何合法长度
            if (++guard > 5) throw new MmsFormatException("Uint 过长，数据可能已损坏");
        }

        return value;
    }

    public bool TryReadUint(out int value)
    {
        var save = _pos;
        try
        {
            value = ReadUint();
            return true;
        }
        catch (MmsFormatException)
        {
            _pos = save;
            value = 0;
            return false;
        }
    }

    /// <summary>
    /// Value-length：&lt;31 时就是长度本身；
    /// ==31（0x1F）表示后面跟一个 Uint 表示长度。
    /// </summary>
    public int ReadValueLength()
    {
        var b = ReadByte();
        if (b < 31) return b;
        if (b == 31) return ReadUint();
        throw new MmsFormatException($"非法 Value-length 首字节 0x{b:X2}");
    }

    /// <summary>Short-integer：单字节，去掉最高位。</summary>
    public int ReadShortInteger() => ReadByte() & 0x7F;

    /// <summary>Long-integer：先长度字节，再大端整数。</summary>
    public long ReadLongInteger()
    {
        var octets = ReadByte();
        if (octets > 8) throw new MmsFormatException($"Long-integer 长度异常：{octets}");

        long value = 0;
        for (var i = 0; i < octets; i++)
            value = (value << 8) | ReadByte();

        return value;
    }

    /// <summary>
    /// Integer-value：&lt;31 → Long-integer；&gt;127 → Short-integer。
    /// （中间那段落 32~127 是非法的，说明数据不是我们以为的格式。）
    /// </summary>
    public long ReadIntegerValue()
    {
        var b = Peek();
        if (b < 31) return ReadLongInteger();
        if (b > 127) return ReadShortInteger();
        throw new MmsFormatException($"非法 Integer-value 首字节 0x{b:X2}");
    }

    /// <summary>
    /// Text-string：[Quote 0x7F] 原始字节 [0x00]。
    ///
    /// 引号的作用是允许字符串里出现 0x00 —— 带引号时 0x00 不结束，
    /// 只有下一个不带引号的字节才结束。实际几乎没人这么用，
    /// 但解析里保留这个分支，否则遇到带引号的串会提前截断。
    /// </summary>
    public string ReadTextString()
    {
        var quoted = false;
        if (Peek() == 0x7F)
        {
            quoted = true;
            _pos++;
        }

        var start = _pos;
        while (_pos < End)
        {
            var b = _data[_pos];
            if (b == 0x00 && !quoted) break;
            _pos++;
        }

        var length = _pos - start;
        if (_pos < End) _pos++;    // 吃掉 0x00

        return Encoding.Latin1.GetString(_data, start, Math.Max(0, length));
    }

    /// <summary>
    /// Encoded-string-value：
    ///   若下一字节 &lt; 0x20 → value-length，然后一个字符集字节，再 text-string；
    ///   否则直接当 text-string。
    ///
    /// ★ 字符集处理是彩信里最容易出乱码的地方：
    ///   中文主题、中文文件名都会带 UTF-8（0xEA）。
    ///   只按 Latin1 取字节的话，中文会变成一串问号或乱码。
    /// </summary>
    public string ReadEncodedStringValue()
    {
        if (Peek() >= 0x20)
            return DecodeStringBytes(ReadTextString(), null);

        var len = ReadValueLength();

        // ★ 长度是「字符集字节 + 字符串（含结尾 0）」的总字节数。
        //   用它划定本字符串的硬边界，防止畸形数据里读飞。
        var limit = Math.Min(End, _pos + len);

        var charsetByte = ReadByte();
        var charsetName = MmsTokens.MapCharset(charsetByte);

        var raw = ReadTextStringRaw(limit);

        return DecodeStringBytes(raw, charsetName);
    }

    /// <summary>
    /// 把「按 Latin1 取出的伪字符串」还原成字节再按目标字符集解码。
    ///
    /// 为什么这样绕：ReadTextString 返回的是 Latin1 字符串，
    /// 每个 char 就是一个字节原值（0~255 一一对应），
    /// 所以再取回 Latin1 字节是无损的。这样解析器内部只需要
    /// 一种字符串表示，不用到处传 byte[]。
    /// </summary>
    private static string DecodeStringBytes(string latin1Text, string? charsetName)
    {
        if (string.IsNullOrEmpty(latin1Text)) return "";
        if (charsetName is null) return latin1Text;

        try
        {
            var bytes = Encoding.Latin1.GetBytes(latin1Text);
            return Encoding.GetEncoding(charsetName).GetString(bytes);
        }
        catch (ArgumentException)
        {
            return latin1Text;    // 不认识的编码名，退回 Latin1，至少不丢数据
        }
    }

    /// <summary>按给定右边界读 text-string（越界按末尾处理）。</summary>
    private string ReadTextStringRaw(int limit)
    {
        if (Peek() == 0x7F) _pos++;

        var start = _pos;
        var end = Math.Min(limit, End);

        while (_pos < end && _data[_pos] != 0x00) _pos++;

        var length = Math.Max(0, _pos - start);
        if (_pos < end && _data[_pos] == 0x00) _pos++;

        return Encoding.Latin1.GetString(_data, start, length);
    }

    /// <summary>
    /// Content-type-value。
    ///
    /// 三种形态（WSP 规范）：
    ///   ① 首字节 &lt;31：Content-general-form —— value-length 包住 media+params
    ///   ② 首字节 32~127：Constrained-media，扩展媒体类型 —— 直接是 text-string
    ///   ③ 首字节 &gt;127：Constrained-media，well-known —— short-integer 编号
    ///
    /// 返回 MIME 字符串；同时把「根 part 的 start 参数」写进 out 参数。
    /// </summary>
    /// <param name="mime">解析出的 MIME 类型。</param>
    /// <param name="start">multipart 的 start 参数（根 part 的 Content-ID），没有则 null。</param>
    /// <param name="charset">通信用的字符集（MIBEnum 编号），没有则 null。</param>
    /// <returns>是否成功解析。</returns>
    public bool TryReadContentType(out string mime, out string? start, out int? charset)
    {
        mime = "application/octet-stream";
        start = null;
        charset = null;

        if (Eof) return false;

        var first = Peek();
        int? wellKnown = null;

        if (first < 31)
        {
            // ① 通用形式：value-length 包住「媒体类型 + 参数」
            var generalLen = ReadValueLength();

            // ★ 长度是「值的字节数」，不含长度字节本身，
            //   所以边界从「读完长度之后的位置」开始算。
            var generalEnd = Math.Min(End, _pos + generalLen);

            if (Eof) return false;

            var mediaByte = Peek();
            if (mediaByte > 31 && mediaByte < 128)
            {
                // 扩展媒体类型，就是一段 text-string
                mime = ReadTextString();
            }
            else if (mediaByte > 127)
            {
                wellKnown = Peek() & 0x7F;
                _pos++;
                mime = MmsTokens.MapContentType(wellKnown.Value) ?? $"application/x-wap-{wellKnown.Value:x2}";
            }
            else
            {
                return false;
            }

            // 参数（start / type / charset / name）
            ReadContentTypeParams(ref mime, ref start, ref charset, generalEnd);
            return true;
        }

        if (first < 128)
        {
            // ② 扩展媒体类型（constrained）
            mime = ReadTextString();
            return mime.Length > 0;
        }

        // ③ well-known 短整数。
        // ★ 这一形式后面同样可以跟参数（例如 image/jpeg 带 name 参数），
        //   早期版本这里直接 return，导致 multipart 的 start 参数被丢掉，
        //   SearchCheck / SelfCheck 定位不到 multipart 体就是这么来的。
        wellKnown = ReadShortInteger();
        mime = MmsTokens.MapContentType(wellKnown.Value)
               ?? $"application/x-wap-{wellKnown.Value:x2}";

        ReadContentTypeParams(ref mime, ref start, ref charset, End);
        return true;
    }

    /// <summary>
    /// 读 Content-Type 后面的参数。
    ///
    /// 参数名令牌与值交错排列，直到遇到非参数字节（此时属于下一个字段/内容）。
    /// 我们只关心 start（根 part 标识）与 charset。
    /// </summary>
    private void ReadContentTypeParams(ref string mime, ref string? start, ref int? charset, int limit)
    {
        while (_pos < Math.Min(End, limit))
        {
            var name = Peek();

            if (name == MmsTokens.ParamStart)
            {
                _pos++;
                start = ReadTextString();
                continue;
            }

            if (name == MmsTokens.ParamType)
            {
                _pos++;
                // 值的形态与 content-type 一致，用同样的三态解析
                if (Peek() > 127) _pos++;              // well-known，忽略
                else ReadTextString();
                continue;
            }

            if (name == MmsTokens.ParamName)
            {
                _pos++;
                ReadTextString();
                continue;
            }

            if (name == MmsTokens.CharsetUtf8 || name == MmsTokens.CharsetAscii ||
                name == MmsTokens.CharsetLatin1)
            {
                charset = name;
                _pos++;
                continue;
            }

            // 其它参数字节不是我们处理的类型 → 到头了
            break;
        }

        _ = mime;
    }
}

/// <summary>MMS PDU 格式错误。上层据此判断「这不是彩信 / 数据被截断」。</summary>
public sealed class MmsFormatException : Exception
{
    public MmsFormatException(string message) : base(message) { }
    public MmsFormatException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// MMS PDU 二进制头部的编码器。
///
/// 只实现上行真正需要的字段，不做「通用」抽象 ——
/// 通用抽象在这里没有价值，反而容易写出模组/MMSC 不认的编码。
/// </summary>
internal sealed class MmsPduWriter
{
    private readonly List<byte> _buf = new(512);

    /// <summary>已写入的字节数。</summary>
    public int Length => _buf.Count;

    /// <summary>取出完整字节。</summary>
    public byte[] ToArray() => _buf.ToArray();

    /// <summary>追加一个原始字节（多为字段令牌）。</summary>
    public void WriteByte(byte b) => _buf.Add(b);

    public void WriteBytes(byte[] data)
    {
        if (data is null || data.Length == 0) return;
        _buf.AddRange(data);
    }

    /// <summary>Uint：7 位一组，除最后一组外最高位都置 1。</summary>
    public void WriteUint(int value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "Uint 不能为负");

        // 先算出需要几个 7 位组
        var groups = new List<byte>(5);
        do
        {
            groups.Add((byte)(value & 0x7F));
            value >>= 7;
        } while (value > 0);

        for (var i = groups.Count - 1; i >= 0; i--)
            _buf.Add(i == 0 ? groups[i] : (byte)(groups[i] | 0x80));
    }

    /// <summary>Text-string：字节 + 0x00 结尾。</summary>
    public void WriteTextString(string text)
    {
        text ??= "";

        foreach (var b in Encoding.Latin1.GetBytes(text))
        {
            if (b == 0x00) continue;      // 内嵌 0 会提前截断，直接丢弃
            _buf.Add(b);
        }

        _buf.Add(0x00);
    }

    /// <summary>
    /// Encoded-string-value。
    ///
    /// 纯 ASCII 走无字符集的紧凑形式；含非 ASCII（中文主题/号码带名字）时
    /// 带 UTF-8 字符集，并把长度写全。
    ///
    /// ★ 为什么中文一定要带字符集：不带字符集的 text-string 按规范是
    ///   裸 ASCII，手机端会用默认字符集解，中文必乱码。
    /// </summary>
    public void WriteEncodedString(string text)
    {
        text ??= "";

        var ascii = true;
        foreach (var c in text)
            if (c > 0x7F) { ascii = false; break; }

        if (ascii)
        {
            WriteTextString(text);
            return;
        }

        var charsetByte = MmsTokens.CharsetUtf8;
        var payload = Encoding.UTF8.GetBytes(text);

        // Value-length 覆盖「字符集字节 + 字符串 + 结尾 0」
        WriteValueLength(1 + payload.Length + 1);
        _buf.Add(charsetByte);
        WriteTextStringRaw(payload);
    }

    private void WriteTextStringRaw(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (b == 0x00) continue;
            _buf.Add(b);
        }
        _buf.Add(0x00);
    }

    /// <summary>Value-length：短的就 1 字节，否则 0x1F + Uint。</summary>
    public void WriteValueLength(int length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length), "长度不能为负");

        if (length < 31)
        {
            _buf.Add((byte)length);
            return;
        }

        _buf.Add(31);
        WriteUint(length);
    }

    /// <summary>Short-integer：最高位置 1。</summary>
    public void WriteShortInteger(int value)
    {
        if (value is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(value), value, "Short-integer 只能是 0~127");
        _buf.Add((byte)(value | 0x80));
    }

    /// <summary>Long-integer：自动选择最少字节数。</summary>
    public void WriteLongInteger(long value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "Long-integer 不能为负");

        var octets = 1;
        while (octets < 8 && (value >> (octets * 8)) != 0) octets++;

        _buf.Add((byte)octets);
        for (var i = octets - 1; i >= 0; i--)
            _buf.Add((byte)((value >> (i * 8)) & 0xFF));
    }

    /// <summary>Date 值：Unix 秒的 Long-integer。</summary>
    public void WriteDate(DateTimeOffset when)
        => WriteLongInteger(Math.Max(0, when.ToUnixTimeSeconds()));

    /// <summary>
    /// 绝对时间字段（Date / Expiry-absolute）：
    /// value-length { absolute-token(0x80) + Long-integer(Unix 秒) }。
    ///
    /// 用于 X-Mms-Expiry 这类「某个时刻之前有效」的字段。
    /// </summary>
    public void WriteAbsoluteDate(DateTimeOffset when)
    {
        var seconds = Math.Max(0, when.ToUnixTimeSeconds());

        var payload = new List<byte>();
        payload.Add(MmsTokens.ValueAbsolute);
        payload.AddRange(EncodeLongInteger(seconds));

        WriteValueLength(payload.Count);
        _buf.AddRange(payload);
    }

    /// <summary>
    /// 相对时间字段（Expiry-relative）：
    /// { relative-token(0x81) + Uint(秒) }，**不套 value-length**。
    ///
    /// ★ 这里曾经套了一层 value-length，导致解析端多读了一个字节，
    ///   过期时间变成「几小时前」—— 已由 round-trip 测试抓出。
    ///   规范里 Expiry-value 有两种平铺形式：
    ///     Expiry-value = Value-length (Absolute-token Date-value | Relative-token Delta-seconds-value)
    ///                  | (Absolute-token Date-value | Relative-token Delta-seconds-value)
    ///   两种都合法，但平铺形式最省字节、也最不容易解析错，
    ///   所以我们写平铺的，同时解析端两种都认。
    /// </summary>
    public void WriteRelativeDate(int seconds)
    {
        seconds = Math.Max(0, seconds);

        _buf.Add(MmsTokens.ValueRelative);
        _buf.AddRange(EncodeUint(seconds));
    }

    /// <summary>单独编码 Long-integer（不写进主缓冲）。</summary>
    private static List<byte> EncodeLongInteger(long value)
    {
        var octets = 1;
        while (octets < 8 && (value >> (octets * 8)) != 0) octets++;

        var list = new List<byte>(1 + octets) { (byte)octets };
        for (var i = octets - 1; i >= 0; i--)
            list.Add((byte)((value >> (i * 8)) & 0xFF));

        return list;
    }

    /// <summary>单独编码 Uint（不写进主缓冲）。</summary>
    private static List<byte> EncodeUint(int value)
    {
        var groups = new List<byte>(5);
        do
        {
            groups.Add((byte)(value & 0x7F));
            value >>= 7;
        } while (value > 0);

        var list = new List<byte>(groups.Count);
        for (var i = groups.Count - 1; i >= 0; i--)
            list.Add(i == 0 ? groups[i] : (byte)(groups[i] | 0x80));

        return list;
    }

    /// <summary>
    /// Content-type-value（constrained-media 形态）。
    ///
    /// 能映射到 well-known 编号的走单字节（省字节、兼容性最好）；
    /// 映射不到的就写扩展媒体类型 text-string。
    /// </summary>
    public void WriteContentType(string mime)
    {
        var wellKnown = MmsTokens.MapMimeToWellKnown(mime);
        if (wellKnown is not null)
        {
            WriteShortInteger(wellKnown.Value);
            return;
        }

        WriteTextString(MmsTokens.NormalizeMime(mime));
    }

    /// <summary>
    /// multipart/related 的 Content-Type：well-known + start 参数。
    ///
    /// 只用 start 参数，不写 type 参数：
    /// type 的编码形态在「扩展媒体类型」时各家实现不一致，
    /// 写错会让 MMSC 直接拒收整条彩信；而 start 已经足够指认 SMIL 根，
    /// 少写一个高风险参数换来的兼容性更值。
    /// </summary>
    public void WriteMultipartRelatedContentType(string startContentId)
    {
        WriteShortInteger(MmsTokens.CtMultipartRelated);   // 0x33 → 0xB3

        if (string.IsNullOrEmpty(startContentId)) return;

        _buf.Add(MmsTokens.ParamStart);
        WriteTextString(startContentId);
    }
}
