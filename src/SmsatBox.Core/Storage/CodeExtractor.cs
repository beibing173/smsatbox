using System.Collections.Generic;

namespace SmsatBox.Core.Storage;

/// <summary>
/// 验证码提取。
///
/// 目标：从短信正文里找出验证码，让用户一点就能复制，不用肉眼找。
/// 难点是各家短信格式差异极大，这里用多级策略：
///   1. 关键词附近的数字（最可靠）
///   2. 孤立的长数字串（4-8 位）
///   3. 排除金额、日期、号码等干扰
/// </summary>
public static class CodeExtractor
{
    /// <summary>常见验证码关键词。</summary>
    private static readonly string[] Keywords =
    {
        "验证码", "校验码", "确认码", "激活码", "动态码", "登录码",
        "密码", "口令", "code", "Code", "CODE", "PIN", "otp", "OTP",
        "verification", "Verification"
    };

    /// <summary>需要排除的干扰词（附近有这些数字就不是验证码）。</summary>
    private static readonly string[] Noise =
    {
        "元", "¥", "$", "价格", "余额", "金额", "有效期", "积分",
        "订单号", "流水号", "快递", "电话", "热线", "退订"
    };

    /// <summary>
    /// 从正文提取验证码，找不到返回 null。
    /// </summary>
    public static string? Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        // ---- 策略 1：关键词附近的数字 ----
        foreach (var kw in Keywords)
        {
            var idx = text.IndexOf(kw, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;

            // 在关键词后 30 个字符内找
            var start = idx + kw.Length;
            var window = Math.Min(30, text.Length - start);
            if (window <= 0) continue;

            var seg = text.Substring(start, window);
            if (HasNoiseBefore(text, idx)) continue;

            var candidate = FindNumber(seg, allowShort: true);
            if (candidate is not null) return candidate;
        }

        // ---- 策略 2：整条里的孤立数字 ----
        return FindIsolatedNumber(text);
    }

    /// <summary>关键词前面有干扰词，说明不是验证码短信。</summary>
    private static bool HasNoiseBefore(string text, int kwIndex)
    {
        var from = Math.Max(0, kwIndex - 15);
        var before = text[from..kwIndex];
        return Noise.Any(n => before.Contains(n, StringComparison.Ordinal));
    }

    /// <summary>在片段里找第一串像验证码的数字（4-8 位）。</summary>
    private static string? FindNumber(string segment, bool allowShort)
    {
        var digits = new System.Text.StringBuilder();
        var minLen = allowShort ? 4 : 6;

        foreach (var c in segment)
        {
            if (char.IsDigit(c))
            {
                digits.Append(c);
                continue;
            }

            if (digits.Length >= minLen && digits.Length <= 8)
                return digits.ToString();

            digits.Clear();
        }

        return digits.Length is >= 4 and <= 8 ? digits.ToString() : null;
    }

    /// <summary>
    /// 策略 2：找孤立的长数字串。
    /// 「孤立」指前后不是数字/字母，避免从长串里截一段。
    /// </summary>
    private static string? FindIsolatedNumber(string text)
    {
        var best = new List<string>();
        var buf = new System.Text.StringBuilder();
        var bufStart = 0;

        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : '\0';

            if (i < text.Length && char.IsDigit(c))
            {
                if (buf.Length == 0) bufStart = i;
                buf.Append(c);
                continue;
            }

            if (buf.Length is >= 4 and <= 8)
            {
                var s = buf.ToString();

                // 排除明显不是验证码的：日期(2026)、金额、区号等
                if (!LooksLikeNoise(text, bufStart, buf.Length, s))
                    best.Add(s);
            }

            buf.Clear();
        }

        return best.Count > 0 ? best[0] : null;
    }

    private static bool LooksLikeNoise(string text, int start, int len, string value)
    {
        // 附近有金额/日期关键词
        var from = Math.Max(0, start - 12);
        var to = Math.Min(text.Length, start + len + 12);
        var around = text[from..to];

        if (Noise.Any(n => around.Contains(n, StringComparison.Ordinal)))
            return true;

        // 4 位且以 20 开头，多半是年份
        if (value.Length == 4 && value.StartsWith("20")) return true;

        return false;
    }
}
