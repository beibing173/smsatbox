using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Modem;

/// <summary>运营商信息。</summary>
public sealed record CarrierInfo(string Mcc, string Mnc, string Code)
{
    /// <summary>"46001" 这种完整 PLMN 码。</summary>
    public static CarrierInfo FromPlmn(string plmn)
    {
        var digits = new string(plmn.Where(char.IsDigit).ToArray());
        return digits.Length >= 5
            ? new CarrierInfo(digits[..3], digits[3..5], digits)
            : new CarrierInfo("", "", plmn);
    }

    /// <summary>三大运营商名称。</summary>
    public string Name => Code switch
    {
        "46000" or "46002" or "46004" or "46007" or "46008" => "中国移动",
        "46001" or "46006" or "46009" => "中国联通",
        "46003" or "46005" or "46011" or "46012" => "中国电信",
        "46015" => "中国广电",
        _ => Known(code: Code) ?? (Code.Length > 0 ? $"未知({Code})" : "未知")
    };

    /// <summary>简称，用于窄列显示。</summary>
    public string ShortName => Name switch
    {
        "中国移动" => "移动",
        "中国联通" => "联通",
        "中国电信" => "电信",
        "中国广电" => "广电",
        _ => Name
    };

    private static string? Known(string code) => code switch
    {
        "45400" or "45406" or "45412" => "香港数码通",
        "45500" or "45504" => "澳门电讯",
        "46692" => "中华电信",
        _ => null
    };
}

/// <summary>
/// 运营商与国家识别。
///
/// 数据来源：
///   MCC 460 = 中国（含移动/联通/电信/广电）
///   MCC 454 = 香港，455 = 澳门，466 = 台湾
/// </summary>
public static class CarrierLookup
{
    /// <summary>IMSI 前 5 位 → 运营商。</summary>
    public static CarrierInfo FromImsi(string? imsi)
    {
        if (string.IsNullOrWhiteSpace(imsi)) return new CarrierInfo("", "", "");
        var digits = new string(imsi.Where(char.IsDigit).ToArray());
        return digits.Length >= 5
            ? CarrierInfo.FromPlmn(digits[..5])
            : new CarrierInfo("", "", "");
    }

    /// <summary>
    /// +COPS 返回的运营商名（可能是 "CHN-UNICOM" 这种）翻成中文。
    /// 优先用 PLMN 码判断，名字只作兜底。
    /// </summary>
    public static CarrierInfo FromCops(string? plmn, string? alphaName)
    {
        if (!string.IsNullOrWhiteSpace(plmn) && plmn.Any(char.IsDigit))
        {
            var info = CarrierInfo.FromPlmn(plmn);
            if (info.Code.Length >= 5) return info;
        }

        var name = (alphaName ?? "").ToUpperInvariant();
        var code = name switch
        {
            var s when s.Contains("UNICOM") => "46001",
            var s when s.Contains("MOBILE") || s.Contains("CMCC") => "46000",
            var s when s.Contains("CBN") || s.Contains("BROADNET") => "46015",
            var s when s.Contains("TELECOM") => "46011",
            // 「CHN-CT」这种缩写：CT 单独出现才是电信，避免误吞 CHN-UNICOM
            var s when System.Text.RegularExpressions.Regex.IsMatch(s, @"\bCT\b") => "46011",
            _ => ""
        };

        return code.Length > 0 ? CarrierInfo.FromPlmn(code) : new CarrierInfo("", "", plmn ?? "");
    }

    /// <summary>MCC → 国家。</summary>
    public static string CountryOf(string mcc) => mcc switch
    {
        "460" => "中国",
        "454" => "中国香港",
        "455" => "中国澳门",
        "466" => "中国台湾",
        "440" or "441" => "日本",
        "450" => "韩国",
        "310" or "311" or "312" or "313" or "314" or "315" or "316" => "美国",
        "234" or "235" => "英国",
        "262" => "德国",
        _ => "未知"
    };
}

/// <summary>APN 配置：决定 4G 数据能不能上网。</summary>
public sealed record ApnProfile(string Carrier, string Apn, string User = "", string Password = "");

/// <summary>
/// 三大运营商常用 APN。
///
/// 用途：模组插上卡后如果拿不到 IP，就按运营商自动试这些 APN。
/// 普通消费级卡多数插上即可用，但物联网卡往往必须显式配置。
/// </summary>
public static class ApnCatalog
{
    private static readonly Dictionary<string, ApnProfile[]> Table = new()
    {
        ["中国移动"] = new[]
        {
            new ApnProfile("中国移动", "cmnet"),
            new ApnProfile("中国移动", "cmiot")       // 物联网卡常用
        },
        ["中国联通"] = new[]
        {
            new ApnProfile("中国联通", "3gnet"),
            new ApnProfile("中国联通", "uninet"),
            new ApnProfile("中国联通", "scuiot")      // 物联网卡
        },
        ["中国电信"] = new[]
        {
            new ApnProfile("中国电信", "ctnet"),
            new ApnProfile("中国电信", "ctlte"),
            new ApnProfile("中国电信", "ctnet@mycdma.cn")
        },
        ["中国广电"] = new[]
        {
            new ApnProfile("中国广电", "cbnet"),
            new ApnProfile("中国广电", "cbnnet")
        }
    };

    /// <summary>按运营商简称取推荐 APN 列表（简称：移动/联通/电信/广电）。</summary>
    public static IReadOnlyList<ApnProfile> For(string carrierShortName)
    {
        // 同时接受简称和全名，调用方不用纠结
        var key = carrierShortName switch
        {
            "移动" or "中国移动" => "中国移动",
            "联通" or "中国联通" => "中国联通",
            "电信" or "中国电信" => "中国电信",
            "广电" or "中国广电" => "中国广电",
            _ => carrierShortName
        };

        return Table.TryGetValue(key, out var list) ? list : Array.Empty<ApnProfile>();
    }

    /// <summary>按 PLMN 码取推荐 APN。</summary>
    public static IReadOnlyList<ApnProfile> ForPlmn(string plmn)
    {
        var info = CarrierInfo.FromPlmn(plmn);
        return For(info.Name);
    }
}
