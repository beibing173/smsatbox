using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Modem;

/// <summary>运营商品牌（演示用枚举，便于界面直接绑定）。</summary>
public enum CarrierBrand
{
    Unknown = 0,
    /// <summary>中国移动。</summary>
    Mobile,
    /// <summary>中国联通。</summary>
    Unicom,
    /// <summary>中国电信。</summary>
    Telecom,
    /// <summary>中国广电。</summary>
    Broadnet
}

/// <summary>号码归属信息。</summary>
/// <param name="Number">原始号码。</param>
/// <param name="Brand">运营商品牌。</param>
/// <param name="BrandName">中文名，如「中国移动」。</param>
/// <param name="Prefix">命中的号段，如 "138"。</param>
/// <param name="Matched">是否成功识别。</param>
public sealed record NumberAttribution(
    string Number,
    CarrierBrand Brand,
    string BrandName,
    string? Prefix,
    bool Matched)
{
    public static NumberAttribution Unknown(string number) =>
        new(number, CarrierBrand.Unknown, "未知", null, false);

    /// <summary>品牌简称，用于窄列显示。</summary>
    public string ShortName => Brand switch
    {
        CarrierBrand.Mobile => "移动",
        CarrierBrand.Unicom => "联通",
        CarrierBrand.Telecom => "电信",
        CarrierBrand.Broadnet => "广电",
        _ => "未知"
    };
}

/// <summary>
/// 手机号段 → 运营商识别。
///
/// 用途：
///   · 通讯录里给每个联系人标上「移动 / 联通 / 电信」
///   · 收到短信时显示发送方是哪家运营商
///   · 判断来电是否跨网（跨网通话质量可能差一些）
///
/// 说明：号段会随运营商放号变化，这里收录的是当前主流号段。
/// 固话、短号、虚拟运营商（170/171 等）单独处理。
/// </summary>
public static class NumberBrandLookup
{
    /// <summary>
    /// 号段表：前 3 位 → 品牌。
    /// 注意 170/171 是虚拟运营商，归属需再查一级，这里先按基础网归属。
    /// </summary>
    private static readonly Dictionary<string, CarrierBrand> Table = Build();

    private static Dictionary<string, CarrierBrand> Build()
    {
        var map = new Dictionary<string, CarrierBrand>(StringComparer.Ordinal);

        // ---- 中国移动 ----
        foreach (var p in new[]
                 {
                     "134", "135", "136", "137", "138", "139",   // 经典号段
                     "147", "148",                                // 上网卡 / 物联
                     "150", "151", "152", "157", "158", "159",    // 3G 时代
                     "172", "178",                                // 4G
                     "182", "183", "184", "187", "188",           // 4G / TD
                     "195", "197", "198"                          // 新放号
                 })
            map[p] = CarrierBrand.Mobile;

        // ---- 中国联通 ----
        foreach (var p in new[]
                 {
                     "130", "131", "132",          // 经典
                     "145",                        // 上网卡
                     "155", "156",                 // 3G
                     "166",                        // 4G
                     "167",                        // 虚拟运营
                     "171",                        // 虚拟运营
                     "175", "176",                 // 4G
                     "185", "186",                 // 3G / 4G
                     "196"                         // 新放号
                 })
            map[p] = CarrierBrand.Unicom;

        // ---- 中国电信 ----
        foreach (var p in new[]
                 {
                     "133",           // 经典 CDMA
                     "149",           // 上网卡
                     "153",           // 3G
                     "173", "177",    // 4G
                     "180", "181",    // 3G
                     "189",           // 3G / 4G 主力
                     "190", "191",    // 新放号
                     "193",           // 新放号
                     "199"            // 4G
                 })
            map[p] = CarrierBrand.Telecom;

        // ---- 中国广电 ----
        map["192"] = CarrierBrand.Broadnet;

        return map;
    }

    /// <summary>品牌 → 中文全名。</summary>
    public static string NameOf(CarrierBrand brand) => brand switch
    {
        CarrierBrand.Mobile => "中国移动",
        CarrierBrand.Unicom => "中国联通",
        CarrierBrand.Telecom => "中国电信",
        CarrierBrand.Broadnet => "中国广电",
        _ => "未知"
    };

    /// <summary>
    /// 按号码识别运营商品牌。
    /// 支持 +86 / 0086 前缀、带空格横线的写法。
    /// </summary>
    public static NumberAttribution Recognize(string? rawNumber)
    {
        if (string.IsNullOrWhiteSpace(rawNumber)) return NumberAttribution.Unknown("");

        var digits = new string(rawNumber.Where(char.IsDigit).ToArray());

        // 去掉国家码
        if (digits.StartsWith("0086")) digits = digits[4..];
        else if (digits.StartsWith("86") && digits.Length == 13) digits = digits[2..];

        // 中国手机号：11 位且以 1 开头
        if (digits.Length == 11 && digits[0] == '1')
        {
            var prefix = digits[..3];
            if (Table.TryGetValue(prefix, out var brand))
                return new NumberAttribution(digits, brand, NameOf(brand), prefix, true);

            // 认不出号段，但确实是 11 位手机号格式
            return new NumberAttribution(digits, CarrierBrand.Unknown, "未知", prefix, false);
        }

        // 短号（10086 / 10010 / 10000）按运营商标识
        var shortBrand = digits switch
        {
            "10086" or "10085" or "10088" => CarrierBrand.Mobile,
            "10010" or "10011" or "10016" => CarrierBrand.Unicom,
            "10000" or "10001" or "10009" => CarrierBrand.Telecom,
            _ => CarrierBrand.Unknown
        };

        return shortBrand != CarrierBrand.Unknown
            ? new NumberAttribution(digits, shortBrand, NameOf(shortBrand), digits, true)
            : new NumberAttribution(digits, CarrierBrand.Unknown, "未知", null, false);
    }

    /// <summary>快捷判断：这个号码是不是某家运营商的。</summary>
    public static bool IsBrand(string? number, CarrierBrand brand)
        => Recognize(number).Brand == brand;

    /// <summary>
    /// 两家号码是否同网（同一运营商）。
    /// 同网通话通常更稳定，跨网可能走互连链路。
    /// </summary>
    public static bool SameNetwork(string? a, string? b)
    {
        var ra = Recognize(a);
        var rb = Recognize(b);
        return ra.Matched && rb.Matched && ra.Brand == rb.Brand;
    }
}
