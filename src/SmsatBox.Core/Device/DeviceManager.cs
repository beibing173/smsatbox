using System.Collections.Generic;
using System.Linq;
using SmsatBox.Core.Atv;
using SmsatBox.Core.Modem;

namespace SmsatBox.Core.Device;

/// <summary>
/// 设备管理器：管理一台或多台模组。
///
/// 单设备是最常见的用法；多设备（多块模组插在不同 USB 口）时，
/// 按 IMEI 做唯一标识，避免重新插拔后 COM 口号变了就认不出。
/// </summary>
public sealed class DeviceManager : IDisposable
{
    private readonly List<DeviceInfo> _devices = new();
    private readonly object _gate = new();

    /// <summary>当前选中的设备 Id（界面用）。</summary>
    public string? SelectedId { get; set; }

    /// <summary>设备列表快照。</summary>
    public IReadOnlyList<DeviceInfo> Devices
    {
        get { lock (_gate) return _devices.ToList(); }
    }

    public int Count { get { lock (_gate) return _devices.Count; } }

    /// <summary>没有任何设备时为 true —— 界面据此显示「无设备」。</summary>
    public bool IsEmpty => Count == 0;

    public DeviceInfo? Selected
    {
        get
        {
            lock (_gate)
            {
                if (SelectedId is null) return _devices.FirstOrDefault();
                return _devices.FirstOrDefault(d => d.Id == SelectedId) ?? _devices.FirstOrDefault();
            }
        }
    }

    /// <summary>新增或更新设备（按 Id 匹配）。</summary>
    public DeviceInfo AddOrUpdate(DeviceInfo device)
    {
        if (string.IsNullOrWhiteSpace(device.Id))
            device.Id = device.Imei ?? device.PortName;

        lock (_gate)
        {
            var existing = _devices.FirstOrDefault(d => d.Id == device.Id);

            if (existing is not null)
            {
                existing.Name = string.IsNullOrWhiteSpace(device.Name) ? existing.Name : device.Name;
                existing.PortName = device.PortName;
                existing.Model = device.Model ?? existing.Model;
                existing.Firmware = device.Firmware ?? existing.Firmware;
                existing.Imei = device.Imei ?? existing.Imei;
                existing.Online = device.Online;
                existing.LastSeen = DateTimeOffset.Now;

                if (device.Slots.Count > 0) existing.Slots = device.Slots;

                return existing;
            }

            if (string.IsNullOrWhiteSpace(device.Name))
                device.Name = $"设备{_devices.Count + 1}";

            device.LastSeen = DateTimeOffset.Now;
            _devices.Add(device);

            if (SelectedId is null) SelectedId = device.Id;

            return device;
        }
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var d = _devices.FirstOrDefault(x => x.Id == id);
            if (d is null) return false;

            _devices.Remove(d);
            if (SelectedId == id) SelectedId = _devices.FirstOrDefault()?.Id;
            return true;
        }
    }

    /// <summary>给设备改名。</summary>
    public void Rename(string id, string newName)
    {
        lock (_gate)
        {
            var d = _devices.FirstOrDefault(x => x.Id == id);
            if (d is not null) d.Name = newName;
        }
    }

    /// <summary>把所有设备标为离线（重连前调用）。</summary>
    public void MarkAllOffline()
    {
        lock (_gate)
        {
            foreach (var d in _devices) d.Online = false;
        }
    }

    public void Dispose()
    {
        lock (_gate) _devices.Clear();
    }
}

/// <summary>
/// eUICC 能力探测。
///
/// 检测逻辑（基于实测）：
///   1. AT+CGLA=? 不通 → 模组不支持逻辑通道 → NotSupported
///   2. AT+MEID?  读不到 eID → 模组支持但插的是物理卡 → NoEuiccCard
///   3. 用 AT+CCHO 打开 ISD-R → 失败说明卡不是 eUICC → NoEuiccCard
///   4. 全部成功 → Supported
///
/// 之后可以扩展读 profile 列表（BF2D/GetProfilesInfo），
/// 但目前没有可用的 eSIM 卡实测，先只做到「能识别能不能用」。
/// </summary>
public sealed class EuiccDetector
{
    /// <summary>ISD-R 的 AID（eSIM 管理应用）。</summary>
    private const string IsdrAid = "A0000005591010FFFFFFFF8900000100";

    private readonly AtChannel _at;

    public EuiccDetector(AtChannel at) => _at = at;

    /// <summary>探测当前卡的 eUICC 能力。</summary>
    public EuiccStatus Detect()
    {
        // ---- 1. 模组是否支持逻辑通道 ----
        var cgla = _at.Send("AT+CGLA=?", 2500);
        if (!cgla.Ok)
        {
            return new EuiccStatus
            {
                Support = EuiccSupport.NotSupported,
                Message = "模组不支持 eUICC 逻辑通道（AT+CGLA 不可用）"
            };
        }

        // ---- 2. 读 eID ----
        var meid = _at.Send("AT+MEID?", 2500);
        var eid = meid.Ok ? meid.ValueOf("+MEID")?.Trim('"') : null;

        if (string.IsNullOrWhiteSpace(eid))
        {
            return new EuiccStatus
            {
                Support = EuiccSupport.NoEuiccCard,
                Message = "模组支持 eSIM，但当前插入的是普通物理卡（读不到 eID）"
            };
        }

        // ---- 3. 尝试打开 ISD-R 逻辑通道 ----
        var ccho = _at.Send($"AT+CCHO=\"{IsdrAid}\"", 5000);

        if (!ccho.Ok)
        {
            // 能读 eID 但开不了通道 —— 少见，可能卡处于某种锁定态
            return new EuiccStatus
            {
                Support = EuiccSupport.NoEuiccCard,
                Eid = eid,
                Message = $"读到 eID 但无法打开逻辑通道（{ccho.Error ?? "超时"}）"
            };
        }

        // 拿到 sessionid 就关掉，不做实际读写
        var sidText = ccho.Lines.FirstOrDefault(l => int.TryParse(l.Trim(), out _));
        if (int.TryParse(sidText?.Trim(), out var sessionId))
            _at.Send($"AT+CCHC={sessionId}", 3000);

        return new EuiccStatus
        {
            Support = EuiccSupport.Supported,
            Eid = eid,
            Message = "eSIM 可用"
        };
    }
}
