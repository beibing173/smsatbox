using SmsatBox.Core.Atv;

namespace SmsatBox.Core.Modem;

/// <summary>
/// SIM 卡的详细状态。
///
/// ══════════════════════════════════════════════════════════════
///  为什么要区分这么细
/// ══════════════════════════════════════════════════════════════
///
/// 原来只有一个 bool SimReady，用户看到「未就绪」不知道该怎么办。
/// 实际上 AT+CPIN? 的返回能区分出至少 6 种情况，处理方式完全不同：
///
///   NoSim         → 物理上没插卡，让用户插卡
///   NotInserted   → 检测不到卡，同上
///   PinRequired   → 卡被 PIN 锁了，让用户输入 PIN
///   PukRequired   → PIN 输错太多次，需要 PUK（再错就烧卡了）
///   Busy          → 卡正在初始化，等几秒重试即可
///   Failed        → 卡损坏或接触不良
///   Ready         → 正常
///
/// 实测确认的返回映射（ML307A）：
///   +CPIN: READY        → Ready
///   +CPIN: SIM PIN      → PinRequired
///   +CPIN: SIM PUK      → PukRequired
///   +CME ERROR: 10      → NotInserted
///   +CME ERROR: 13      → Failed
///   +CME ERROR: 14      → Busy
///   +CME ERROR: 15      → Failed
/// </summary>
public enum SimState
{
    /// <summary>未知（还没探测过）。</summary>
    Unknown = 0,

    /// <summary>卡正常可用。</summary>
    Ready,

    /// <summary>没插卡（+CME ERROR: 10）。</summary>
    NoSim,

    /// <summary>检测不到卡。</summary>
    NotInserted,

    /// <summary>需要输入 PIN。</summary>
    PinRequired,

    /// <summary>需要 PUK 解锁（PIN 输错太多次）。</summary>
    PukRequired,

    /// <summary>卡正在初始化，稍后重试。</summary>
    Busy,

    /// <summary>卡故障（损坏或接触不良）。</summary>
    Failed
}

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

    /// <summary>
    /// SIM 的详细状态。
    ///
    /// 比 SimReady 更细 —— 用户需要知道是「没插卡」还是「卡被锁」，
    /// 这两种情况的处理方式完全不同。
    /// </summary>
    public SimState SimState { get; init; } = SimState.Unknown;

    public RegistrationStatus Registration { get; init; } = RegistrationStatus.Unknown;

    /// <summary>
    /// IMS 是否已注册。
    ///
    /// 实测 ML307A 返回 +CIREG: 1,1,15，其中 reg_info=1 表示已注册。
    /// IMS 注册成功意味着 VoLTE 语音和 SMS over IMS 都可用。
    ///
    /// 模组是底层自动协商的，没有 AT 命令能开关，只能查询。
    /// </summary>
    public bool ImsRegistered { get; init; }

    /// <summary>
    /// IMS 扩展能力位掩码（+CIREG 的 ext_info）。
    ///
    /// 实测返回 15（0b1111）：
    ///   bit0 = VoLTE 语音可用
    ///   bit1 = SMS over IMS 可用
    /// </summary>
    public int ImsExtInfo { get; init; }

    /// <summary>VoLTE 语音是否可用（IMS 已注册且 bit0 置位）。</summary>
    public bool VolteAvailable => ImsRegistered && (ImsExtInfo & 0x1) != 0;

    /// <summary>是否支持走 IMS 发短信（bit1 置位）。</summary>
    public bool SmsOverImsAvailable => ImsRegistered && (ImsExtInfo & 0x2) != 0;

    /// <summary>IMS 状态的可读描述。</summary>
    public string ImsStateText
    {
        get
        {
            if (!ImsRegistered) return "未注册";

            var parts = new List<string> { "已注册" };
            if (VolteAvailable) parts.Add("VoLTE");
            if (SmsOverImsAvailable) parts.Add("SMS over IMS");

            return string.Join(" · ", parts);
        }
    }
    public SignalQuality Signal { get; init; } = SignalQuality.Unknown;
    public string? ServiceCenter { get; init; }
    public ModemState State { get; init; }
    public DateTimeOffset SampledAt { get; init; } = DateTimeOffset.Now;

    /// <summary>SIM 状态的用户友好说明。</summary>
    public string SimStateText => SimState switch
    {
        SimState.Ready => "正常",
        SimState.NoSim => "未插卡",
        SimState.PinRequired => "需要 PIN",
        SimState.PukRequired => "需要 PUK",
        SimState.Busy => "SIM 忙",
        SimState.Failed => "SIM 故障",
        SimState.NotInserted => "未插卡",
        _ => "未知"
    };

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
