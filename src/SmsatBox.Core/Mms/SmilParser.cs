using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SmsatBox.Core.Mms;

/// <summary>
/// ══════════════════════════════════════════════════════════════════
///  SMIL 布局解析（彩信的「播放脚本」）
/// ══════════════════════════════════════════════════════════════════
///
/// SMIL 是彩信里的多媒体编排描述：哪个 part 在屏幕的哪个位置、
/// 按什么顺序出现、各自停留多久。它本身就是一个 part
/// （application/smil），用 Content-ID 被顶层 multipart 的
/// <c>start</c> 参数指认，是整条彩信的「根」。
///
/// 典型结构：
///   &lt;smil&gt;
///     &lt;head&gt;&lt;layout&gt;
///       &lt;root-layout width="240" height="320"/&gt;
///       &lt;region id="Image" left="0" top="0" width="240" height="200"/&gt;
///       &lt;region id="Text" left="0" top="200" width="240" height="120"/&gt;
///     &lt;/layout&gt;&lt;/head&gt;
///     &lt;body&gt;
///       &lt;par dur="3s">
///         &lt;img src="image001.jpg" region="Image"/&gt;
///         &lt;text src="text001.txt" region="Text"/&gt;
///       &lt;/par&gt;
///     &lt;/body&gt;
///   &lt;/smil&gt;
///
/// 为什么不用 XDocument / XML 解析器：
///
///   1) 实际收到的 SMIL 大量不合法 —— 未闭合标签、裸 &amp;、
///      大小写混写（&lt;SMIL&gt;）、BOM、GBK 编码的声明。
///      XmlReader 一律抛 XmlException，而这是**正常业务数据**，
///      不能因为布局文件不完美就让整条彩信打不开。
///   2) 我们真正需要的信息极少：region 的 id/坐标，
///      以及 par/seq 的持续时间与 src。用正则容错提取，
///      拿不到就退化成「按 part 顺序显示」，永远有兜底。
///
/// 所以这是一个「尽力而为」的解析器：宁可少解析，不许抛异常。
/// </summary>
public static class SmilParser
{
    /// <summary>
    /// 标签最长长度限制。
    ///
    /// 为什么要限：正则里 &lt;[^&gt;]*&gt; 这种模式在遇到「没有闭合 &gt; 的畸形数据」时
    /// 会跨越整个文件扫描，几 MB 的 part 就可能让解析变得极慢。
    /// 限定标签只能在一个短窗口内，可以把它变成线性行为。
    /// </summary>
    private const int MaxSmilBytes = 512 * 1024;

    /// <summary>
    /// 解析 SMIL 文本。
    /// </summary>
    /// <param name="smilText">SMIL 文件内容（任何编码，已由 MmsPart.GetText 转成字符串）。</param>
    /// <returns>布局；输入为空或完全无法解析时返回空布局（不是 null）。</returns>
    public static SmilLayout Parse(string? smilText)
    {
        if (string.IsNullOrWhiteSpace(smilText))
            return new SmilLayout();

        var text = smilText;

        // 过大就截断：SMIL 本身只有几百字节，超长的只可能是垃圾数据
        if (text.Length > MaxSmilBytes) text = text[..MaxSmilBytes];

        // 去掉 BOM 与 XML 声明，简化后续处理
        text = text.TrimStart('\uFEFF', '\u200B');

        var regions = ParseRegions(text);
        var slides = ParseSlides(text);

        return new SmilLayout
        {
            Regions = regions,
            Slides = slides
        };
    }

    // ================================================================== 区域

    /// <summary>
    /// 解析 &lt;region .../&gt; 定义。
    ///
    /// 属性值可能带引号（单/双），正则同时兼容；
    /// 坐标/尺寸原样保留为字符串 —— 因为可能是 "80%" 或 "120px"，
    /// 强行转数字会丢掉单位。
    /// </summary>
    private static IReadOnlyList<SmilRegion> ParseRegions(string text)
    {
        var list = new List<SmilRegion>();

        foreach (Match m in Regex.Matches(text, @"<\s*region\b([^>]{0,400})>",
                     RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var attrs = m.Groups[1].Value;

            var id = Attribute(attrs, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;

            list.Add(new SmilRegion
            {
                Id = id,
                Left = Attribute(attrs, "left"),
                Top = Attribute(attrs, "top"),
                Width = Attribute(attrs, "width"),
                Height = Attribute(attrs, "height")
            });

            if (list.Count >= 32) break;   // 防御：畸形文件里可能有成百上千个
        }

        return list;
    }

    // ================================================================== 分屏

    /// <summary>
    /// 解析播放序列。
    ///
    /// SMIL 有两种容器：
    ///   · &lt;par&gt; —— 内部元素**同时**出现（一个「屏」）
    ///   · &lt;seq&gt; —— 内部元素**依次**出现
    /// 彩信里绝大多数是 par；遇到 seq 时把它内部的子元素也按 par 处理 ——
    /// 因为我们的目标是「给 UI 一个能按顺序展示的列表」，
    /// 屏幕上的时间轴细节在手机小屏上没有实际价值，
    /// 拆成「一屏一组」已经足够还原用户体验。
    /// </summary>
    private static IReadOnlyList<SmilSlide> ParseSlides(string text)
    {
        var slides = new List<SmilSlide>();

        // 先按 <par ...>...</par> 切块（忽略大小写与属性）
        var parMatches = Regex.Matches(text, @"<\s*par\b([^>]{0,200})>(.*?)<\s*/\s*par\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        foreach (Match par in parMatches)
        {
            var parDur = ParseDuration(Attribute(par.Groups[1].Value, "dur"));

            var items = ParseItems(par.Groups[2].Value);

            if (items.Count == 0) continue;

            slides.Add(new SmilSlide
            {
                Items = items,
                DurationSeconds = parDur ?? LongestItemDuration(items)
            });

            if (slides.Count >= 64) break;
        }

        // 没有 <par>（有些极简 SMIL 直接把 img/text 放 body 里）
        // → 整个 body 当成一屏，不拆分
        if (slides.Count == 0)
        {
            var body = ExtractBody(text);
            var items = ParseItems(body);

            if (items.Count > 0)
            {
                slides.Add(new SmilSlide
                {
                    Items = items,
                    DurationSeconds = LongestItemDuration(items)
                });
            }
        }

        return slides;
    }

    /// <summary>一屏的时长：取内部元素里最长的那个（并存的元素同时显示）。</summary>
    private static double? LongestItemDuration(IReadOnlyList<SmilSlideItem> items)
    {
        double? best = null;

        foreach (var item in items)
        {
            if (item.DurationSeconds is null) continue;
            if (best is null || item.DurationSeconds > best) best = item.DurationSeconds;
        }

        return best;
    }

    private static string ExtractBody(string text)
    {
        var body = Regex.Match(text, @"<\s*body\b[^>]{0,200}>(.*?)<\s*/\s*body\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        return body.Success ? body.Groups[1].Value : text;
    }

    /// <summary>
    /// 从一个容器里提取展示元素：img / text / video / audio / ref。
    ///
    /// ★ 正则的坑（实测踩过）：属性段用 &lt;[^&gt;]*&gt; 的贪婪/非贪婪组合时，
    ///   &lt;img src="a.jpg"/&gt; 这种自闭合写法会匹配失败或被误吞。
    ///   这里改成「匹配到标签结束符」的写法：/&gt; 和 &gt; 都作为终止，
    ///   属性窗口限制在 400 字符内以防畸形数据导致的回溯。
    /// </summary>
    private static IReadOnlyList<SmilSlideItem> ParseItems(string container)
    {
        var items = new List<SmilSlideItem>();

        foreach (var kind in new[] { "img", "text", "video", "audio", "ref" })
        {
            var pattern = $@"<\s*{kind}\b([^<>]{{0,400}}?)\s*/?\s*>";

            foreach (Match m in Regex.Matches(container, pattern,
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                var attrs = m.Groups[1].Value.TrimEnd('/', ' ', '\t', '\r', '\n');

                var src = Attribute(attrs, "src");
                var region = Attribute(attrs, "region");

                // text 元素可以没有 src，正文直接写在标签里：
                //   <text region="Text">你好</text>
                // 这种情况保留内联文本，让上层按「内联文本」处理。
                var inline = ExtractInlineText(container, m.Index, kind);

                items.Add(new SmilSlideItem
                {
                    Kind = kind,
                    Src = src ?? inline ?? "",
                    Region = region,
                    DurationSeconds = ParseDuration(Attribute(attrs, "dur"))
                });

                if (items.Count >= 32) return items;
            }
        }

        return items;
    }

    /// <summary>
    /// 取 &lt;text ...&gt;内联正文&lt;/text&gt;。
    ///
    /// 只在调用点之后的一小段里找结束标签：
    /// 全程 IndexOf 的写法在畸形文件上会配对到很远的 '&lt;/text&gt;'，
    /// 把无关内容当成正文。
    /// </summary>
    private static string? ExtractInlineText(string container, int tagStart, string kind)
    {
        if (kind != "text") return null;

        var close = container.IndexOf("</", tagStart, StringComparison.Ordinal);
        if (close < 0) return null;

        var gt = container.IndexOf('>', close);
        if (gt < 0 || gt - close > 400) return null;

        var bodyStart = container.IndexOf('>', tagStart);
        if (bodyStart < 0 || bodyStart >= close) return null;

        var raw = container[(bodyStart + 1)..close];

        return raw.Length > 4096 ? raw[..4096] : raw;
    }

    // ================================================================== 属性

    /// <summary>
    /// 取属性值。
    ///
    /// 兼容三种写法：key="v"、key='v'、key=v。
    /// 并要求 key 前是空白或标签名边界 —— 否则 "root-region" 里的
    /// "region" 会被误匹配成属性名。
    /// </summary>
    internal static string? Attribute(string attrs, string name)
    {
        if (string.IsNullOrEmpty(attrs) || string.IsNullOrEmpty(name)) return null;

        var pattern = $@"(?:^|[\s""']) {Regex.Escape(name)} \s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'/>]+))";

        var m = Regex.Match(attrs, pattern,
            RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant);

        if (!m.Success) return null;

        for (var g = 1; g <= 3; g++)
            if (m.Groups[g].Success)
            {
                var v = m.Groups[g].Value.Trim();
                return v.Length == 0 ? null : v;
            }

        return null;
    }

    /// <summary>
    /// 解析 SMIL 时间值。
    ///
    /// 单位：s（秒）/ ms（毫秒）/ 无单位（默认秒）。
    /// 还有 "3.5s"、"1500ms" 这类小数形式。
    /// 解析不出来返回 null —— 上层据此按「未声明时长」处理，
    /// 而不是拿一个猜的值去定时间轴。
    /// </summary>
    internal static double? ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var s = value.Trim().ToLowerInvariant();

        // "hh:mm:ss.mmm" 形式（SMIL 也允许）
        if (s.Contains(':') && TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var ts))
            return Math.Max(0, ts.TotalSeconds);

        var multiplier = 1.0;
        if (s.EndsWith("ms", StringComparison.Ordinal)) { multiplier = 0.001; s = s[..^2]; }
        else if (s.EndsWith("s", StringComparison.Ordinal)) { s = s[..^1]; }

        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return null;

        var seconds = v * multiplier;

        // 负数/离谱值是数据问题，不是业务意图
        if (seconds < 0 || seconds > 3600) return null;

        return seconds;
    }
}
