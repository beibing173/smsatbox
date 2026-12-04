namespace SmsatBox.Core.Pdu;

/// <summary>
/// GSM 03.38 默认 7 位字符集。
///
/// 短信若全部落在 GSM 7 位可表示范围内，就用 7 位编码发送：
/// 每条能装 160 字符，比 UCS2（70 字符）省一半。
/// 一旦出现中文、emoji 等，就必须退回 UCS2。
/// </summary>
public static class Gsm7Bit
{
    /// <summary>septet 值 → Unicode 字符（0x00..0x7F）。</summary>
    private static readonly char[] Table =
    {
        '@', '£', '$', '¥', 'è', 'é', 'ù', 'ì', 'ò', 'Ç', '\n', 'Ø', 'ø', '\r', 'Å', 'å',
        'Δ', '_', 'Φ', 'Γ', 'Λ', 'Ω', 'Π', 'Ψ', 'Σ', 'Θ', 'Ξ', '\u001B', 'Æ', 'æ', 'ß', 'É',
        ' ', '!', '"', '#', '¤', '%', '&', '\'', '(', ')', '*', '+', ',', '-', '.', '/',
        '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ':', ';', '<', '=', '>', '?',
        '¡', 'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'J', 'K', 'L', 'M', 'N', 'O',
        'P', 'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'X', 'Y', 'Z', 'Ä', 'Ö', 'Ñ', 'Ü', '§',
        '¿', 'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k', 'l', 'm', 'n', 'o',
        'p', 'q', 'r', 's', 't', 'u', 'v', 'w', 'x', 'y', 'z', 'ä', 'ö', 'ñ', 'ü', 'à'
    };

    /// <summary>需要用 ESC(0x1B) 转义的扩展字符。</summary>
    private static readonly Dictionary<char, byte> Extensions = new()
    {
        ['^'] = 0x14, ['{'] = 0x28, ['}'] = 0x29, ['\\'] = 0x2F,
        ['['] = 0x3C, ['~'] = 0x3D, [']'] = 0x3E, ['|'] = 0x40,
        ['€'] = 0x65,
    };

    /// <summary>字符 → septet 值（不含扩展字符，扩展字符单独处理）。</summary>
    private static readonly Dictionary<char, byte> Reverse = BuildReverse();

    private static Dictionary<char, byte> BuildReverse()
    {
        var map = new Dictionary<char, byte>(160);
        for (var i = 0; i < Table.Length; i++)
        {
            // 希腊字母等少数重复，先到先得；'¤' 与 '¥' 也允许覆盖
            if (!map.ContainsKey(Table[i])) map[Table[i]] = (byte)i;
        }
        return map;
    }

    /// <summary>该字符能否用 GSM 7 位表示。</summary>
    public static bool CanEncode(char c) => Reverse.ContainsKey(c) || Extensions.ContainsKey(c);

    /// <summary>整段文本能否用 GSM 7 位表示。</summary>
    public static bool CanEncode(string text)
    {
        foreach (var c in text)
            if (!CanEncode(c)) return false;
        return true;
    }

    /// <summary>
    /// 文本 → septet 序列。
    /// 扩展字符会拆成两个 septet：0x1B + 扩展码。
    /// </summary>
    public static List<byte> ToSeptets(string text)
    {
        var list = new List<byte>(text.Length);
        foreach (var c in text)
        {
            if (Extensions.TryGetValue(c, out var ext))
            {
                list.Add(0x1B);
                list.Add(ext);
            }
            else if (Reverse.TryGetValue(c, out var v))
            {
                list.Add(v);
            }
            else
            {
                // 不可编码字符退化成 '?'，调用方应先用 CanEncode 判断
                list.Add(0x3F);
            }
        }
        return list;
    }

    /// <summary>septet 序列 → 文本。</summary>
    public static string FromSeptets(IReadOnlyList<byte> septets)
    {
        var sb = new System.Text.StringBuilder(septets.Count);
        for (var i = 0; i < septets.Count; i++)
        {
            var v = septets[i];
            if (v == 0x1B && i + 1 < septets.Count)
            {
                var ext = septets[++i];
                sb.Append(ExtensionChar(ext));
                continue;
            }
            if (v < Table.Length) sb.Append(Table[v]);
        }
        return sb.ToString();
    }

    private static char ExtensionChar(byte code) => code switch
    {
        0x14 => '^',
        0x28 => '{',
        0x29 => '}',
        0x2F => '\\',
        0x3C => '[',
        0x3D => '~',
        0x3E => ']',
        0x40 => '|',
        0x65 => '€',
        _ => '\uFFFD'
    };

    /// <summary>
    /// 把 septet 序列按 7 位打包成字节。
    /// 返回的字节数 = ceil(septets.Count * 7 / 8)。
    /// </summary>
    public static byte[] Pack(IReadOnlyList<byte> septets)
    {
        var bitLength = septets.Count * 7;
        var octets = new byte[(bitLength + 7) / 8];

        for (var i = 0; i < septets.Count; i++)
        {
            var v = (int)septets[i] & 0x7F;
            var bitPos = i * 7;
            var byteIdx = bitPos >> 3;
            var bitIdx = bitPos & 7;

            octets[byteIdx] |= (byte)(v << bitIdx);

            // 跨越字节边界时把高位塞进下一字节
            if (bitIdx > 1 && byteIdx + 1 < octets.Length)
                octets[byteIdx + 1] |= (byte)(v >> (8 - bitIdx));
        }

        return octets;
    }

    /// <summary>
    /// 把打包的字节解回 septet 序列。
    /// </summary>
    /// <param name="octets">打包数据。</param>
    /// <param name="septetCount">要解出的 septet 个数（来自 UDL）。</param>
    public static byte[] Unpack(ReadOnlySpan<byte> octets, int septetCount)
    {
        var result = new byte[septetCount];

        for (var i = 0; i < septetCount; i++)
        {
            var bitPos = i * 7;
            var byteIdx = bitPos >> 3;
            var bitIdx = bitPos & 7;

            var v = byteIdx < octets.Length ? octets[byteIdx] >> bitIdx : 0;

            if (bitIdx > 1 && byteIdx + 1 < octets.Length)
                v |= octets[byteIdx + 1] << (8 - bitIdx);

            result[i] = (byte)(v & 0x7F);
        }

        return result;
    }
}
