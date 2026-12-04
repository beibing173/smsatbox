using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Modem;

/// <summary>扫描到的一个可用网络。</summary>
public sealed record ScannedNetwork(
    string Plmn,
    string AlphaName,
    string ShortName,
    int Status,
    bool IsCurrent)
{
    /// <summary>Status 取值见 3GPP 27.007：0 未知 1 可用 2 当前 3 禁止。</summary>
    public string StatusText => Status switch
    {
        0 => "未知",
        1 => "可用",
        2 => "当前",
        3 => "禁止",
        _ => $"状态{Status}"
    };

    public CarrierInfo Carrier => CarrierInfo.FromPlmn(Plmn);

    /// <summary>中国运营商的中文名。</summary>
    public string CarrierName => Carrier.Name;
}

/// <summary>
/// 四网检测结果（移动 / 联通 / 电信 / 广电）。
/// </summary>
public sealed class NetworkScanResult
{
    /// <summary>当前插着的卡所属运营商。</summary>
    public CarrierInfo? SimCarrier { get; init; }

    /// <summary>当前注册的网络。</summary>
    public string? CurrentPlmn { get; init; }

    /// <summary>扫到的所有网络。</summary>
    public IReadOnlyList<ScannedNetwork> Networks { get; init; } = Array.Empty<ScannedNetwork>();

    /// <summary>注册状态。</summary>
    public RegistrationStatus Registration { get; init; } = RegistrationStatus.Unknown;

    /// <summary>信号。</summary>
    public SignalQuality Signal { get; init; } = SignalQuality.Unknown;

    public DateTimeOffset ScannedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>四网里能看到的运营商。</summary>
    public IReadOnlyList<CarrierBrand> VisibleBrands =>
        Networks.Select(n => ToBrand(n.Plmn))
                .Where(b => b != CarrierBrand.Unknown)
                .Distinct()
                .ToList();

    /// <summary>移动 / 联通 / 电信 / 广电 各自是否可见。</summary>
    public bool MobileVisible => VisibleBrands.Contains(CarrierBrand.Mobile);
    public bool UnicomVisible => VisibleBrands.Contains(CarrierBrand.Unicom);
    public bool TelecomVisible => VisibleBrands.Contains(CarrierBrand.Telecom);
    public bool BroadnetVisible => VisibleBrands.Contains(CarrierBrand.Broadnet);

    /// <summary>看到的运营商数量。</summary>
    public int VisibleCount => VisibleBrands.Count;

    /// <summary>四网可见情况，形如「移动 联通 电信 广电」。</summary>
    public string VisibleText
    {
        get
        {
            var list = new List<string>();
            if (MobileVisible) list.Add("移动");
            if (UnicomVisible) list.Add("联通");
            if (TelecomVisible) list.Add("电信");
            if (BroadnetVisible) list.Add("广电");
            return list.Count > 0 ? string.Join(" ", list) : "无";
        }
    }

    public string Summary
    {
        get
        {
            var parts = new List<string>
            {
                $"卡：{SimCarrier?.Name ?? "未知"}",
                $"注册：{RegistrationText(Registration)}",
                $"信号：{Signal.Dbm} dBm",
                $"可见：{VisibleText}"
            };

            return string.Join("  |  ", parts);
        }
    }

    private static CarrierBrand ToBrand(string plmn) => CarrierInfo.FromPlmn(plmn).ShortName switch
    {
        "移动" => CarrierBrand.Mobile,
        "联通" => CarrierBrand.Unicom,
        "电信" => CarrierBrand.Telecom,
        "广电" => CarrierBrand.Broadnet,
        _ => CarrierBrand.Unknown
    };

    public static string RegistrationText(RegistrationStatus s) => s switch
    {
        RegistrationStatus.NotRegistered => "未注册",
        RegistrationStatus.RegisteredHome => "已注册（本地）",
        RegistrationStatus.Searching => "搜网中",
        RegistrationStatus.RegistrationDenied => "被拒绝",
        RegistrationStatus.Unknown => "未知",
        RegistrationStatus.RegisteredRoaming => "已注册（漫游）",
        RegistrationStatus.SmsOnlyHome => "仅短信（不能打电话）",
        RegistrationStatus.SmsOnlyRoaming => "仅短信（漫游）",
        RegistrationStatus.EmergencyOnly => "仅紧急呼叫",
        RegistrationStatus.RegisteredCsOnly => "已注册（仅语音）",
        RegistrationStatus.RegisteredPsOnly => "已注册（仅数据）",
        RegistrationStatus.RegisteredCsPs => "已注册（语音+数据）",
        RegistrationStatus.SmsOnly => "仅短信",
        RegistrationStatus.RegisteredCsOnlyRoaming => "已注册（仅语音·漫游）",
        RegistrationStatus.RegisteredPsOnlyRoaming => "已注册（仅数据·漫游）",
        RegistrationStatus.RegisteredCsPsRoaming => "已注册（语音+数据·漫游）",
        _ => "未知"
    };
}
