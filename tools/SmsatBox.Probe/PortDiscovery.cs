using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace SmsatBox.Probe;

/// <summary>一个可用的串口及其来源信息。</summary>
internal sealed record PortInfo(string PortName, string Description, string PnpId)
{
    /// <summary>是否通过 USB 接入（含 USB CDC / CH343 / CP210x / FTDI 等）。</summary>
    public bool IsUsb => PnpId.Contains("USB", StringComparison.OrdinalIgnoreCase);
}

internal static class PortDiscovery
{
    /// <summary>
    /// 依次尝试的波特率。USB CDC-ACM 通常忽略波特率，UART 转接板则需要精确匹配。
    /// ML307A 官方默认 115200，其余作为兜底。
    /// </summary>
    public static readonly int[] BaudCandidates = { 115200, 921600, 460800, 9600, 57600, 38400 };

    /// <summary>枚举全部串口，USB 设备排前面优先探测。</summary>
    public static List<PortInfo> Enumerate()
    {
        var pnp = QueryPnp();
        var list = new List<PortInfo>();

        foreach (var name in SerialPort.GetPortNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (pnp.TryGetValue(name, out var info))
                list.Add(new PortInfo(name, info.Description, info.PnpId));
            else
                list.Add(new PortInfo(name, "未知设备", ""));
        }

        return list.OrderByDescending(p => p.IsUsb).ThenBy(p => p.PortName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>通过 WMI 拿到「COM3 (COM3)」这类名字与 PNPDeviceID。</summary>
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

                // 名字里去掉 " (COMx)" 尾巴，只留设备描述
                var desc = Regex.Replace(name, @"\s*\((COM\d+)\)\s*$", "", RegexOptions.IgnoreCase);
                map[m.Groups[1].Value] = (desc, pnpId);
            }
        }
        catch
        {
            // WMI 不可用时退回「只有端口名」模式，不影响 AT 探测
        }

        return map;
    }
}
