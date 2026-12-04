using SmsatBox.Core.Atv;

namespace SmsatBox.Core.Modem;

/// <summary>模组状态。</summary>
public enum ModemState
{
    /// <summary>未初始化 / 已关闭。</summary>
    Off = 0,
    /// <summary>正在握手初始化。</summary>
    Booting,
    /// <summary>就绪可用。</summary>
    Ready,
    /// <summary>无响应或发生错误，等待重连。</summary>
    Faulted
}

/// <summary>
/// 网络注册状态（+CREG / +CGREG / +CEREG 的 stat 值，3GPP TS 27.007）。
///
/// 注意 11 是「已注册，语音与数据都可用」—— 普通手机卡常见的就是它，
/// 而物联网卡常见 6/7（仅短信）。早期版本只列到 7，导致 11 被当成未知。
/// </summary>
public enum RegistrationStatus
{
    NotRegistered = 0,
    RegisteredHome = 1,
    Searching = 2,
    RegistrationDenied = 3,
    Unknown = 4,
    RegisteredRoaming = 5,
    /// <summary>仅短信（SMS only）—— 语音不可用。</summary>
    SmsOnlyHome = 6,
    /// <summary>仅短信（漫游）。</summary>
    SmsOnlyRoaming = 7,
    /// <summary>紧急服务专用。</summary>
    EmergencyOnly = 8,
    /// <summary>已注册，仅 CS 域（语音）。</summary>
    RegisteredCsOnly = 9,
    /// <summary>已注册，仅 PS 域（数据）。</summary>
    RegisteredPsOnly = 10,
    /// <summary>已注册，CS 与 PS 都可用（普通手机卡常见）。</summary>
    RegisteredCsPs = 11,
    /// <summary>已注册，仅短信（厂商扩展）。</summary>
    SmsOnly = 12,
    /// <summary>已注册，仅 CS 域（漫游）。</summary>
    RegisteredCsOnlyRoaming = 13,
    /// <summary>已注册，仅 PS 域（漫游）。</summary>
    RegisteredPsOnlyRoaming = 14,
    /// <summary>已注册，CS/PS 都可用（漫游）。</summary>
    RegisteredCsPsRoaming = 15
}

/// <summary>一次信号质量读数。</summary>
public sealed record SignalQuality(int Csq, int Dbm, int Level)
{
    public static readonly SignalQuality Unknown = new(99, 99, 0);

    /// <summary>CSQ 换算 dBm：-113 + 2*csq。</summary>
    public static SignalQuality FromCsq(int csq)
    {
        if (csq < 0 || csq > 31) return Unknown;
        return new SignalQuality(csq, -113 + 2 * csq, csq switch
        {
            >= 20 => 4,
            >= 15 => 3,
            >= 10 => 2,
            >= 2 => 1,
            _ => 0
        });
    }
}

/// <summary>模组的完整快照。</summary>
public sealed record ModemSnapshot
{
    public string? Model { get; init; }
    public string? Manufacturer { get; init; }
    public string? FirmwareVersion { get; init; }
    public string? Imei { get; init; }
    public string? Imsi { get; init; }
    public string? Iccid { get; init; }
    public string? Eid { get; init; }
    public string? Carrier { get; init; }
    public string? PhoneNumber { get; init; }
    public bool SimReady { get; init; }
    public RegistrationStatus Registration { get; init; } = RegistrationStatus.Unknown;
    public SignalQuality Signal { get; init; } = SignalQuality.Unknown;
    public string? ServiceCenter { get; init; }
    public ModemState State { get; init; }
    public DateTimeOffset SampledAt { get; init; } = DateTimeOffset.Now;

    /// <summary>能否发短信。SIM 就绪且已注册即可（含 SMS only）。</summary>
    public bool CanSendSms => SimReady && Registration switch
    {
        RegistrationStatus.NotRegistered => false,
        RegistrationStatus.Searching => false,
        RegistrationStatus.RegistrationDenied => false,
        RegistrationStatus.Unknown => false,
        RegistrationStatus.EmergencyOnly => false,
        _ => true
    };

    /// <summary>是否只注册了短信域（语音不可用）。</summary>
    public bool IsSmsOnly => Registration
        is RegistrationStatus.SmsOnlyHome
        or RegistrationStatus.SmsOnlyRoaming
        or RegistrationStatus.SmsOnly;

    /// <summary>
    /// 能否打电话。
    ///
    /// 需要 CS 域（电路域语音）可用：
    ///   1 / 5 / 11    = 已注册，含 CS
    ///   9 / 13        = 仅 CS（也能打）
    ///   6 / 7 / 12    = 仅短信，不能打
    ///   10 / 14       = 仅 PS（数据），不能打
    /// </summary>
    public bool CanMakeVoiceCall => SimReady && Registration is
        RegistrationStatus.RegisteredHome
        or RegistrationStatus.RegisteredRoaming
        or RegistrationStatus.RegisteredCsOnly
        or RegistrationStatus.RegisteredCsPs
        or RegistrationStatus.RegisteredCsOnlyRoaming
        or RegistrationStatus.RegisteredCsPsRoaming;
}
