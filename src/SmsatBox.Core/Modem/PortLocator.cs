using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace SmsatBox.Core.Modem;

/// <summary>一个串口及其设备描述。</summary>
public sealed record PortInfo(string PortName, string Description, string PnpId)
{
    /// <summary>是否 USB 接入。</summary>
    public bool IsUsb =>
        PnpId.Contains("USB", StringComparison.OrdinalIgnoreCase) ||
        PnpId.Contains("VID_", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否像模组的 AT 口。</summary>
    public bool LooksLikeAtPort =>
        Description.Contains("AT", StringComparison.OrdinalIgnoreCase) ||
        Description.Contains("Modem", StringComparison.OrdinalIgnoreCase) ||
        Description.Contains("ASR", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 串口发现。
///
/// 实测要点（ML307A 走 USB 时）：
///   同一块板子会枚举出 3~4 个接口，只有一个是 AT 口。
///   这块板子上 AT 口是 COM3「ASR Modem Device」，对应 USB 复合设备的 MI_02。
///   MI_03 是厂商 INF 未声明的接口，永远报错码 28，属于正常，忽略即可。
///
///   VID_2ECC 是 ASR 平台方案商的识别号，中移 ML307A 用的就是它。
/// </summary>
public static class PortLocator
{
    /// <summary>已知的模组厂商 VID。ASR 平台 = 2ECC。</summary>
    public static readonly string[] KnownVendorIds =
    {
        "VID_2ECC",   // ASR（中移 ML307 系列）
        "VID_1782",   // 展锐
        "VID_2DEB",   // 中移
        "VID_1E0E",   // 移远
        "VID_2C7C",   // 广和通
        "VID_1546"    // u-blox
    };

    /// <summary>枚举全部串口，AT 口与 USB 设备排前面。</summary>
    public static List<PortInfo> Enumerate()
    {
        var map = QueryPnp();
        var list = new List<PortInfo>();

        foreach (var name in SerialPort.GetPortNames()
                     .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(map.TryGetValue(name, out var info)
                ? new PortInfo(name, info.Description, info.PnpId)
                : new PortInfo(name, "未知设备", ""));
        }

        return list
            .OrderByDescending(p => p.LooksLikeAtPort)
            .ThenByDescending(p => p.IsUsb)
            .ThenBy(p => p.PortName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>是否已知模组厂商。</summary>
    public static bool IsKnownModemVendor(string pnpId)
        => KnownVendorIds.Any(v => pnpId.Contains(v, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, (string Description, string PnpId)> QueryPnp()
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");

            foreach (ManagementBaseObject raw in searcher.Get())
            {
                using var mo = raw as ManagementObject;
                if (mo is null) continue;

                var name = mo["Name"]?.ToString() ?? "";
                var pnpId = mo["PNPDeviceID"]?.ToString() ?? "";

                var m = Regex.Match(name, @"\((COM\d+)\)", RegexOptions.IgnoreCase);
                if (!m.Success) continue;

                var desc = Regex.Replace(name, @"\s*\((COM\d+)\)\s*$", "",
                    RegexOptions.IgnoreCase);
                map[m.Groups[1].Value] = (desc, pnpId);
            }
        }
        catch
        {
            // WMI 不可用时退化为「只用端口名」，不影响 AT 探测
        }

        return map;
    }
}
