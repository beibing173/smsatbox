namespace SmsatBox.Core.Server;

/// <summary>
/// 涂鸦数据中心区域。
///
/// ══════════════════════════════════════════════════════════════
///  为什么必须分区域
/// ══════════════════════════════════════════════════════════════
///
/// 涂鸦在全球部署了多个独立的数据中心。
/// 你的 AccessID 是在哪个数据中心注册的，就必须请求哪里的域名 ——
/// 用错域名会返回「client_id invalid」之类的错误，而且很难排查。
///
/// 官方域名（2024 年现行）：
///   中国数据中心        https://openapi.tuyacn.com
///   美西数据中心        https://openapi.tuyaus.com
///   美东数据中心        https://openapi-ueaz.tuyaus.com
///   中欧数据中心        https://openapi.tuyaeu.com
///   西欧数据中心        https://openapi-weaz.tuyaeu.com
///   印度数据中心        https://openapi.tuyain.com
///
/// 默认选中国区（开发者控制台在国内注册的账号都在这里）。
/// 也可以选「自定义」直接填域名，方便私有云或以后新增的区域。
/// </summary>
public enum TuyaRegion
{
    /// <summary>中国数据中心（默认）。</summary>
    China = 0,
    /// <summary>美西数据中心。</summary>
    UsWest = 1,
    /// <summary>美东数据中心。</summary>
    UsEast = 2,
    /// <summary>中欧数据中心。</summary>
    EuCentral = 3,
    /// <summary>西欧数据中心。</summary>
    EuWest = 4,
    /// <summary>印度数据中心。</summary>
    India = 5,
    /// <summary>自定义 Host（私有云 / 新区域）。</summary>
    Custom = 99
}

/// <summary>涂鸦区域 → 域名映射。</summary>
public static class TuyaEndpoints
{
    /// <summary>取某个区域的 API 基础地址。</summary>
    public static string BaseUrlOf(TuyaRegion region) => region switch
    {
        TuyaRegion.China => "https://openapi.tuyacn.com",
        TuyaRegion.UsWest => "https://openapi.tuyaus.com",
        TuyaRegion.UsEast => "https://openapi-ueaz.tuyaus.com",
        TuyaRegion.EuCentral => "https://openapi.tuyaeu.com",
        TuyaRegion.EuWest => "https://openapi-weaz.tuyaeu.com",
        TuyaRegion.India => "https://openapi.tuyain.com",
        _ => ""
    };

    /// <summary>区域的中文名。</summary>
    public static string NameOf(TuyaRegion region) => region switch
    {
        TuyaRegion.China => "中国",
        TuyaRegion.UsWest => "美西",
        TuyaRegion.UsEast => "美东",
        TuyaRegion.EuCentral => "中欧",
        TuyaRegion.EuWest => "西欧",
        TuyaRegion.India => "印度",
        _ => "自定义"
    };

    /// <summary>
    /// 解析最终要用的 Host。
    ///
    /// 优先级：自定义 Host &gt; 区域内置域名 &gt; 中国区兜底。
    /// 这样即使用户选了 Custom 但没填地址，也不会崩，而是回到中国区。
    /// </summary>
    public static string ResolveHost(TuyaRegion region, string? customHost)
    {
        if (region == TuyaRegion.Custom && !string.IsNullOrWhiteSpace(customHost))
        {
            var h = customHost.Trim().TrimEnd('/');
            if (!h.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                h = "https://" + h;
            return h;
        }

        var builtin = BaseUrlOf(region);
        return string.IsNullOrEmpty(builtin) ? BaseUrlOf(TuyaRegion.China) : builtin;
    }
}
