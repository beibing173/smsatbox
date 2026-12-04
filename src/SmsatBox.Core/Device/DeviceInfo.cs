using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SmsatBox.Core.Device;

/// <summary>
/// 一个「设备」= 一套模组 + 对应 SIM 卡。
///
/// 多卡 / 多设备场景：
///   · 一块模组插一张卡 → 一个设备（当前形态）
///   · 两块模组各插一张卡 → 两个设备
///   · 同一块模组靠 eUICC 切 profile → 也表现为多个卡
/// 所以模型上抽象成「设备有若干卡槽，每个卡槽一张卡」，
/// 单卡就是只有一个槽的特例，不用写两套逻辑。
/// </summary>
public sealed class DeviceInfo
{
    /// <summary>设备唯一标识（用 IMEI，取不到再用端口名）。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示名，例如「客厅盒子」。</summary>
    public string Name { get; set; } = "";

    /// <summary>串口，例如 COM3。</summary>
    public string PortName { get; set; } = "";

    /// <summary>型号，例如 ML307A。</summary>
    public string? Model { get; set; }

    /// <summary>固件版本。</summary>
    public string? Firmware { get; set; }

    /// <summary>IMEI。</summary>
    public string? Imei { get; set; }

    /// <summary>卡槽列表。目前每台设备 1 个槽。</summary>
    public List<SimSlot> Slots { get; set; } = new();

    /// <summary>是否在线。</summary>
    public bool Online { get; set; }

    /// <summary>最后通讯时间。</summary>
    public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.Now;

    /// <summary>主卡槽（第一个）。</summary>
    public SimSlot? PrimarySlot => Slots.FirstOrDefault();

    public override string ToString() => $"{Name} ({PortName})";
}

/// <summary>一个卡槽 / 一张卡。</summary>
public sealed class SimSlot
{
    /// <summary>槽位号，从 1 开始。</summary>
    public int SlotIndex { get; set; } = 1;

    /// <summary>卡槽名，例如「卡1」「主卡」。</summary>
    public string Name { get; set; } = "";

    /// <summary>ICCID。</summary>
    public string? Iccid { get; set; }

    /// <summary>IMSI。</summary>
    public string? Imsi { get; set; }

    /// <summary>本机号码（卡里没写就为空）。</summary>
    public string? PhoneNumber { get; set; }

    /// <summary>运营商中文名。</summary>
    public string? Carrier { get; set; }

    /// <summary>运营商简称（移动/联通/电信/广电）。</summary>
    public string? CarrierShort { get; set; }

    /// <summary>信号 CSQ（0-31，99 未知）。</summary>
    public int Csq { get; set; } = 99;

    /// <summary>信号 dBm。</summary>
    public int Dbm { get; set; } = 99;

    /// <summary>信号格数 0-4。</summary>
    public int SignalLevel { get; set; }

    /// <summary>是否注册成功。</summary>
    public bool Registered { get; set; }

    /// <summary>能不能打电话。</summary>
    public bool VoiceAvailable { get; set; }

    /// <summary>注册状态描述。</summary>
    public string? RegistrationText { get; set; }

    /// <summary>是不是 eUICC（eSIM）。</summary>
    public bool IsEuicc { get; set; }

    /// <summary>eID（eUICC 才有）。</summary>
    public string? Eid { get; set; }

    public override string ToString()
        => $"{Name} {CarrierShort} {Dbm}dBm";
}

/// <summary>eUICC 的一个 profile（可编程卡里的一个运营商配置）。</summary>
public sealed class EsimProfile
{
    public string Iccid { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>运营商名。</summary>
    public string Provider { get; set; } = "";

    /// <summary>是否已启用。</summary>
    public bool Enabled { get; set; }

    /// <summary>状态码（eUICC 规范里的 profile state）。</summary>
    public int State { get; set; }
}

/// <summary>
/// eUICC 支持情况。
///
/// 实测过三种情况，界面要分别给出提示：
///   · 普通物理卡  → eID 读不到，CCHO 报错 → 显示「不支持」并说明原因
///   · eSIM 卡正常 → 能读 eID、能开逻辑通道 → 显示 profile 列表
///   · 模组不支持  → AT+CCHO 整条命令返回 ERROR
/// </summary>
public enum EuiccSupport
{
    /// <summary>还没检测。</summary>
    Unknown = 0,
    /// <summary>完全支持，可以管理 profile。</summary>
    Supported,
    /// <summary>模组支持，但当前插的不是 eSIM 卡。</summary>
    NoEuiccCard,
    /// <summary>模组本身不支持。</summary>
    NotSupported,
    /// <summary>检测过程出错。</summary>
    Error
}

/// <summary>eUICC 检测结果。</summary>
public sealed class EuiccStatus
{
    public EuiccSupport Support { get; init; } = EuiccSupport.Unknown;

    /// <summary>eID（有 eUICC 才有）。</summary>
    public string? Eid { get; init; }

    /// <summary>给用户看的一句话说明。</summary>
    public string Message { get; init; } = "";

    /// <summary>profile 列表。</summary>
    public List<EsimProfile> Profiles { get; init; } = new();

    /// <summary>能不能用（界面据此决定按钮是否可点）。</summary>
    public bool Usable => Support == EuiccSupport.Supported;
}
