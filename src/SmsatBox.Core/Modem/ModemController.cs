using System.Collections.Generic;
using System.Linq;
using SmsatBox.Core.Atv;
using SmsatBox.Core.Call;
using SmsatBox.Core.Pdu;

namespace SmsatBox.Core.Modem;

/// <summary>
/// 模组主控制器 —— 把 AT 通道、短信、来电、网络全部串起来。
///
/// 生命周期：
///   Connect() → 握手 → 初始化 → Ready → 常驻监听 URC
///
/// 关键行为（都是实测得出的，不是理论推导）：
///   · 开机首次注册可能只拿到 SMS 域（+CREG stat=6），此时拨号 ERROR。
///     所以握手后主动检测并自动 CFUN 复位。
///   · 发短信中文必须走 PDU 模式（CMGF=0），英文可走文本模式。
///   · 长短信要按 UDH 分片发，收的时候按 ConcatRef 拼。
/// </summary>
public sealed class ModemController : IDisposable
{
    private readonly AtChannel _at;
    private readonly NetworkDetector _detector;
    private readonly CallStateMachine _calls;
    private readonly object _gate = new();

    /// <summary>长短信暂存：ConcatRef → (序号 → 分片)。</summary>
    private readonly Dictionary<int, Dictionary<int, ModemSms>> _concatBuffer = new();

    /// <summary>短信读取的串行化锁，避免多条 +CMTI 同时读写串口。</summary>
    private readonly object _smsReadGate = new();

    private Timer? _tickTimer;
    private bool _disposed;
    private ModemSnapshot _snapshot = new() { State = ModemState.Off };

    public ModemController(AtChannel at, CallStateMachine? calls = null)
    {
        _at = at;
        _detector = new NetworkDetector(at);
        _calls = calls ?? new CallStateMachine();

        // 把网络复位的进度透传出去，否则界面会像卡死
        _detector.Progress += msg => StatusChanged?.Invoke(this,
            new ModemStatusEventArgs(Snapshot, msg));

        _at.UnsolicitedLine += OnUnsolicited;
        _at.RawLine += line => AtLog?.Invoke("RX", line);

        // 把状态机的变化转发出来，上层只需订阅这里
        _calls.Changed += (_, e) => CallChanged?.Invoke(this, e);
    }

    // ------------------------------------------------------------------ 事件

    /// <summary>短信到达（长短信会在拼完整后才触发）。</summary>
    public event EventHandler<SmsReceivedEventArgs>? SmsReceived;

    /// <summary>来电事件（振铃 / 接听 / 未接）。</summary>
    public event EventHandler<CallEventArgs>? CallChanged;

    /// <summary>状态变化。</summary>
    public event EventHandler<ModemStatusEventArgs>? StatusChanged;

    /// <summary>AT 收发日志。</summary>
    public event Action<string, string>? AtLog;

    /// <summary>错误。</summary>
    public event Action<string>? Error;

    // ------------------------------------------------------------------ 属性

    public ModemState State { get { lock (_gate) return _snapshot.State; } }

    public ModemSnapshot Snapshot { get { lock (_gate) return _snapshot; } }

    public AtChannel Channel => _at;

    public NetworkDetector Detector => _detector;

    public CallStateMachine Calls => _calls;

    public bool IsReady => State == ModemState.Ready;

    /// <summary>
    /// 本轮连接确认无法启用语音时，这里会记下对应的 IMSI。
    /// 上层应持久化它，下次插同一张卡直接跳过复位流程。
    /// </summary>
    public string? VoiceUnavailableImsi { get; private set; }

    // ------------------------------------------------------------------ 连接

    /// <summary>
    /// 建立连接并初始化模组。
    /// </summary>
    /// <param name="autoRecoverVoice">
    /// 是否自动修复「仅短信」状态。开启后如果检测到 stat=6，会 CFUN 复位一次。
    /// </param>
    /// <param name="knownVoiceUnavailableImsi">
    /// 已知无语音的 IMSI 集合。命中时跳过 CFUN 复位，避免每次启动白等几十秒。
    /// </param>
    public bool Connect(
        bool autoRecoverVoice = true,
        IReadOnlyCollection<string>? knownVoiceUnavailableImsi = null)
    {
        SetState(ModemState.Booting, "正在握手");

        // ---- 1) 握手 ----
        if (!Handshake())
        {
            SetState(ModemState.Faulted, "模组无响应");
            return false;
        }

        // ---- 2) 基础配置 ----
        SetState(ModemState.Booting, "配置模组参数");
        _at.Send("ATE0", 1000);                 // 关回显，串口干净
        _at.Send("AT+CMEE=1", 1000);            // 错误码用数字形式
        _at.Send("AT+CMGF=1", 2000);            // 文本模式（收短信依赖这个）
        _at.Send("AT+CNMI=2,1,0,0,0", 2000);    // 新短信 → +CMTI
        _at.Send("AT+CLIP=1", 2000);            // 来电显示号码
        _at.Send("AT+CRC=1", 2000);             // 扩展振铃 +CRING
        _at.Send("AT+CPMS=\"SM\",\"SM\",\"SM\"", 3000);

        // ---- 3) 读身份 ----
        SetState(ModemState.Booting, "读取模组身份");
        var snapshot = ReadIdentity();

        // ---- 4) 语音可用性自愈 ----
        // 注意：这一步可能要 15 秒以上（CFUN 复位 + 等重注册），
        // 期间必须让上层看到进度，否则界面像卡死。
        //
        // 重要：CFUN 复位是破坏性操作 —— 复位后模组会有 10-30 秒
        // 完全不回 AT。所以只在确实需要、且这张卡不是已知无语音时才做。
        var imsi = snapshot.Imsi ?? "";
        var knownNoVoice = knownVoiceUnavailableImsi?.Contains(imsi) == true;

        if (autoRecoverVoice && !knownNoVoice &&
            snapshot.Registration is RegistrationStatus.SmsOnlyHome or RegistrationStatus.SmsOnlyRoaming)
        {
            SetState(ModemState.Booting, "检测到仅短信状态，正在复位网络以启用语音…");
            var recovered = _detector.RecoverIfSmsOnly();

            // 无论成败，复位后都必须等模组重新活过来再继续查询
            WaitUntilResponsive(recovered ? 25 : 40);

            // 等到了响应再重读身份，否则 Quick() 里的 CSQ/COPS 会连环超时
            if (_at.Send("AT", 1500).Ok)
                snapshot = ReadIdentity();

            if (recovered)
            {
                SetState(ModemState.Booting, "语音已启用");
            }
            else
            {
                VoiceUnavailableImsi = imsi;
                SetState(ModemState.Booting,
                    "语音仍不可用（该卡未开通语音业务），已记住，下次启动直接跳过");
            }
        }
        else if (knownNoVoice)
        {
            SetState(ModemState.Booting, "该卡已确认无语音业务，跳过复位直接启动");
        }

        // ---- 5) 处理 SIM 卡里已有的未读短信 ----
        SetState(ModemState.Booting, "读取积压短信");
        DrainPendingSms();

        lock (_gate) _snapshot = snapshot with { State = ModemState.Ready };

        // ---- 6) 启动心跳 ----
        _tickTimer?.Dispose();
        _tickTimer = new Timer(_ => Tick(), null, 1000, 1000);

        SetState(ModemState.Ready, "就绪");
        return true;
    }

    private bool Handshake()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var r = _at.Send("AT", 2000);
            if (r.Ok) return true;
            Thread.Sleep(500);
        }
        return false;
    }

    private ModemSnapshot ReadIdentity()
    {
        var quick = _detector.Quick();

        // 模组刚复位网络时可能短暂不响应，这里每个命令都短超时 + 不阻塞太久
        Report("读取型号");
        var model = FirstDataLine(_at.Send("AT+CGMM", 1500));

        Report("读取厂商");
        var manufacturer = FirstDataLine(_at.Send("AT+CGMI", 1500));

        Report("读取固件版本");
        var firmware = FirstDataLine(_at.Send("AT+CGMR", 1500));

        Report("读取 IMEI");
        var imei = FirstDataLine(_at.Send("AT+GSN", 1500));

        Report("读取 IMSI");
        var imsi = FirstDataLine(_at.Send("AT+CIMI", 1500));

        Report("读取 ICCID");
        var iccid = _at.Send("AT+MCCID", 1500).ValueOf("+MCCID");

        Report("读取 eID");
        var eid = _at.Send("AT+MEID?", 1500).ValueOf("+MEID");

        Report("读取 IMS 状态");
        // IMS 是底层自动协商的，没有开关命令，只能查。
        // 查不到也不影响短信收发，只是 UI 少显示一项。
        var ims = ImsStateParser.Query(_at);

        Report("读取 SIM 状态");
        // 用解析器把 AT+CPIN? 的所有已知返回映射成明确状态，
        // 而不是简单 Contains("READY") —— 用户需要知道是没插卡还是卡被锁了。
        var simResult = _at.Send("AT+CPIN?", 1500);
        var simState = SimStateParser.Parse(simResult);
        var simReady = simState == SimState.Ready;

        Report("读取短信中心");
        var smsc = _at.Send("AT+CSCA?", 1500).ValueOf("+CSCA")?.Split(',')[0].Trim('"');

        return new ModemSnapshot
        {
            Model = model,
            Manufacturer = manufacturer,
            FirmwareVersion = firmware,
            Imei = imei,
            Imsi = imsi,
            Iccid = iccid,
            Eid = eid,
            Carrier = quick.SimCarrier?.Name,
            PhoneNumber = ParseCnum(_at.Send("AT+CNUM", 1500)),
            SimReady = simReady,
            SimState = simState,
            ImsRegistered = ims.Registered,
            ImsExtInfo = ims.ExtInfo,
            Registration = quick.Registration,
            Signal = quick.Signal,
            ServiceCenter = smsc,
            State = ModemState.Ready
        };
    }

    private void Report(string what)
        => StatusChanged?.Invoke(this, new ModemStatusEventArgs(Snapshot, what));

    /// <summary>
    /// 等模组恢复响应。
    ///
    /// CFUN 复位后模组会有一段时间（实测 10-30 秒）完全不回 AT，
    /// 此时如果急着发查询，每条都会超时，表现为「启动卡住」。
    ///
    /// 注意：不能用长超时的单次 AT 去等 —— 模组不回就是不回，
    /// 必须短超时反复重试，每次重试之间也让串口喘口气。
    /// </summary>
    private void WaitUntilResponsive(int maxSeconds = 40)
    {
        Report("等待模组响应…");

        var deadline = DateTime.UtcNow.AddSeconds(maxSeconds);
        var elapsed = 0;

        while (DateTime.UtcNow < deadline)
        {
            // 短超时探测，避免单次卡住太久
            if (_at.Send("AT", 1200).Ok)
            {
                // 再确认一次，防止误判（有时残留数据会凑出个 OK）
                Thread.Sleep(300);
                if (_at.Send("AT", 1200).Ok)
                {
                    if (elapsed >= 3) Report($"模组已恢复（等了 {elapsed} 秒）");
                    return;
                }
            }

            _at.Drain(200, 1500);
            Thread.Sleep(1500);
            elapsed += 2;
        }

        Report($"模组 {maxSeconds} 秒内无响应，稍后由看门狗重连");
    }

    private static string? FirstDataLine(AtResult r)
        => r.Lines.FirstOrDefault(l => !l.StartsWith("+") && l != "OK");

    private static string? ParseCnum(AtResult r)
    {
        var v = r.ValueOf("+CNUM");
        if (string.IsNullOrWhiteSpace(v)) return null;

        var q1 = v.IndexOf('"');
        if (q1 < 0) return null;
        var q2 = v.IndexOf('"', q1 + 1);
        return q2 > q1 ? v[(q1 + 1)..q2] : null;
    }

    // ------------------------------------------------------------------ URC

    private void OnUnsolicited(string line)
    {
        AtLog?.Invoke("URC", line);

        // 来电交给状态机
        if (_calls.Feed(line))
        {
            // 状态机内部会通过 Changed 事件外抛，这里只要转发即可
            return;
        }

        // 新短信提示
        if (line.StartsWith("+CMTI", StringComparison.OrdinalIgnoreCase))
        {
            var idx = ParseCmtiIndex(line);
            if (idx >= 0) ReadSmsAt(idx);
            return;
        }

        // 直接下发的短信（CNMI=2 时可能走这个）
        if (line.StartsWith("+CMT", StringComparison.OrdinalIgnoreCase))
        {
            ReadSmsAt(0);   // 0 表示直接读下一条
            return;
        }

        // 注册状态变化
        if (line.StartsWith("+CREG", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("+CEREG", StringComparison.OrdinalIgnoreCase))
        {
            RefreshSnapshotQuiet();
            return;
        }
    }

    private static int ParseCmtiIndex(string line)
    {
        // +CMTI: "SM",4
        var comma = line.LastIndexOf(',');
        if (comma < 0) return -1;
        return int.TryParse(line[(comma + 1)..].Trim(), out var i) ? i : -1;
    }

    // ------------------------------------------------------------------ 收短信

    /// <summary>
    /// 读取指定索引的短信（PDU 模式解码）。
    ///
    /// 注意串行化：短信可能连续到达（长短信就是多条 +CMTI），
    /// 如果并发进入本方法，会互相打断 CMGF 模式切换，
    /// 导致读到空数据或解码到半截 PDU。
    /// </summary>
    private void ReadSmsAt(int index)
    {
        // 用独立的锁串行化读短信，避免和心跳/其他短信读取抢串口
        lock (_smsReadGate)
        {
            try
            {
                _at.Send("AT+CMGF=0", 3000);

                var cmd = index > 0 ? $"AT+CMGR={index}" : "AT+CMGR=0";
                var r = _at.Send(cmd, 6000);

                var pdu = r.Lines.FirstOrDefault(IsLikelyPdu);

                // 先删掉再切回文本模式，减少窗口期
                if (index > 0) _at.Send($"AT+CMGD={index}", 3000);
                _at.Send("AT+CMGF=1", 3000);

                if (pdu is null) return;

                var decoded = SmsPduCodec.Decode(pdu);

                var sms = new ModemSms
                {
                    Number = decoded.Sender,
                    Content = decoded.Text,
                    ReceivedAt = decoded.Timestamp,
                    RawPdu = pdu,
                    StorageIndex = index,
                    ConcatRef = decoded.ConcatReference,
                    ConcatTotal = decoded.ConcatTotal,
                    ConcatSeq = decoded.ConcatSequence
                };

                HandleIncoming(sms);
            }
            catch (Exception ex)
            {
                Error?.Invoke($"读取短信失败：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// 判断一行是不是 PDU 数据。
    ///
    /// 不能只看「长度 > 20 且全是十六进制」：短短信的 PDU 也可能不到 20 字符，
    /// 而 +CMGR 头行里也有数字。实用判据是「偶数长度、全十六进制、
    /// 且不以 + 或字母开头（避免误认 response 文本）」。
    /// </summary>
    private static bool IsLikelyPdu(string line)
    {
        if (line.Length < 10 || line.Length % 2 != 0) return false;
        if (line.StartsWith("+", StringComparison.Ordinal)) return false;
        if (line.Equals("OK", StringComparison.OrdinalIgnoreCase)) return false;

        foreach (var c in line)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }

        // 至少要像 PDU：头一两个字节通常是 SMSC 长度与首字节
        return true;
    }

    /// <summary>处理收到的短信，长短信会先拼再抛。</summary>
    private void HandleIncoming(ModemSms sms)
    {
        if (string.IsNullOrWhiteSpace(sms.Content)) return;

        if (!sms.IsPart || sms.ConcatRef is null)
        {
            SmsReceived?.Invoke(this, new SmsReceivedEventArgs(sms));
            return;
        }

        var reference = sms.ConcatRef.Value;
        var total = sms.ConcatTotal ?? 1;
        var seq = sms.ConcatSeq ?? 1;

        ModemSms? complete = null;

        lock (_gate)
        {
            if (!_concatBuffer.TryGetValue(reference, out var parts))
            {
                parts = new Dictionary<int, ModemSms>();
                _concatBuffer[reference] = parts;
            }

            parts[seq] = sms;

            // 收齐了
            if (parts.Count >= total)
            {
                var ordered = Enumerable.Range(1, total)
                    .Select(i => parts.TryGetValue(i, out var p) ? p : null)
                    .ToList();

                if (ordered.All(p => p is not null))
                {
                    complete = new ModemSms
                    {
                        Number = ordered[0]!.Number,
                        Content = string.Concat(ordered.Select(p => p!.Content)),
                        ReceivedAt = ordered[0]!.ReceivedAt,
                        RawPdu = string.Join("|", ordered.Select(p => p!.RawPdu)),
                        StorageIndex = 0,
                        ConcatRef = reference,
                        ConcatTotal = total,
                        ConcatSeq = 1
                    };

                    _concatBuffer.Remove(reference);
                }
            }
        }

        if (complete is not null)
            SmsReceived?.Invoke(this, new SmsReceivedEventArgs(complete));
    }

    /// <summary>
    /// 开机时把 SIM 卡里积压的短信读出来。
    ///
    /// 注意：AT+CMGL=4 在 ML307A 上可能很久不返回（尤其卡里空的时候，
    /// 固件有时会一直等到超时）。所以这里：
    ///   · 先用 CPMS 看卡里到底有没有短信，没有就完全跳过
    ///   · 有才去 CMGL，且给足超时
    /// </summary>
    private void DrainPendingSms()
    {
        try
        {
            // 先查存储里有没有短信，避免空卡白等
            var cpms = _at.Send("AT+CPMS?", 3000);
            var cpmsVal = cpms.ValueOf("+CPMS");

            if (cpmsVal is not null)
            {
                // +CPMS: "SM",0,50,"SM",0,50,"SM",0,50
                //         存储名,已用,总数
                var parts = cpmsVal.Split(',');
                if (parts.Length >= 2 && int.TryParse(parts[1].Trim(), out var used) && used == 0)
                    return;   // 卡里没有短信，直接跳过
            }

            _at.Send("AT+CMGF=0", 3000);
            var r = _at.Send("AT+CMGL=4", 20000);
            _at.Send("AT+CMGF=1", 3000);

            if (!r.Ok) return;

            var indices = new List<int>();
            foreach (var line in r.Lines)
            {
                if (!line.StartsWith("+CMGL:", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = line[6..].Split(',');
                if (parts.Length > 0 && int.TryParse(parts[0].Trim(), out var idx))
                    indices.Add(idx);
            }

            if (indices.Count == 0) return;

            StatusChanged?.Invoke(this, new ModemStatusEventArgs(Snapshot,
                $"SIM 卡里有 {indices.Count} 条积压短信，正在读取"));

            foreach (var idx in indices) ReadSmsAt(idx);
        }
        catch
        {
            // 读不出来不影响启动
        }
    }

    // ------------------------------------------------------------------ 发短信

    /// <summary>
    /// 发送短信。中文自动走 PDU，超长自动分段。
    /// </summary>
    /// <returns>成功返回 true。</returns>
    public bool SendSms(string number, string content, out string? error)
    {
        error = null;

        if (!IsReady)
        {
            error = "模组未就绪";
            return false;
        }

        if (string.IsNullOrWhiteSpace(number) || string.IsNullOrWhiteSpace(content))
        {
            error = "号码或内容为空";
            return false;
        }

        try
        {
            var smsc = _snapshot.ServiceCenter;
            var needPdu = !Gsm7Bit.CanEncode(content);

            var parts = SmsPduCodec.Encode(number, content, smsc);

            // 中文或长短信 → PDU 模式
            if (needPdu || parts.Count > 1)
            {
                _at.Send("AT+CMGF=0", 3000);

                foreach (var part in parts)
                {
                    var r = _at.SendInteractive($"AT+CMGS={part.TpduLength}", part.PduHex,
                        promptTimeoutMs: 10000, resultTimeoutMs: 60000);

                    if (!r.Ok)
                    {
                        error = r.Error ?? "发送超时";
                        _at.Send("AT+CMGF=1", 3000);
                        return false;
                    }
                }

                _at.Send("AT+CMGF=1", 3000);
                return true;
            }

            // 纯英文单条 → 文本模式（更省事）
            _at.Send("AT+CMGF=1", 3000);
            _at.Send("AT+CSCS=\"GSM\"", 2000);

            var res = _at.SendInteractive($"AT+CMGS=\"{number}\"", content,
                promptTimeoutMs: 10000, resultTimeoutMs: 60000);

            if (res.Ok) return true;

            error = res.Error ?? "发送超时";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ------------------------------------------------------------------ 通话

    /// <summary>接听来电。</summary>
    public bool Answer()
    {
        var ok = _at.Send("ATA", 5000).Ok;
        if (ok) _calls.MarkAnswered();
        return ok;
    }

    /// <summary>挂断。</summary>
    public bool HangUp()
    {
        // ML307A 上 ATH 与 AT+CHUP 等价，优先 CHUP
        var ok = _at.Send("AT+CHUP", 5000).Ok || _at.Send("ATH", 5000).Ok;
        if (ok) _calls.MarkRejected();
        return ok;
    }

    /// <summary>主动拨号（测试用；无音频通道，仅验证链路）。</summary>
    public bool Dial(string number)
    {
        var r = _at.Send($"ATD{number};", 15000);
        return r.Ok;
    }

    // ------------------------------------------------------------------ 状态

    private void RefreshSnapshotQuiet()
    {
        try
        {
            var quick = _detector.Quick();
            lock (_gate)
            {
                _snapshot = _snapshot with
                {
                    Registration = quick.Registration,
                    Signal = quick.Signal,
                    Carrier = quick.SimCarrier?.Name ?? _snapshot.Carrier
                };
            }
        }
        catch
        {
            // 静默刷新失败不处理，下一轮再试
        }
    }

    private int _tickCount;

    private void Tick()
    {
        if (_disposed) return;

        try
        {
            _calls.Tick();

            _tickCount++;

            // 每 30 秒刷一次信号
            if (_tickCount % 30 == 0 && IsReady)
                RefreshSnapshotQuiet();

            // 每 5 分钟检查一次是否掉到「仅短信」
            if (_tickCount % 300 == 0 && IsReady)
            {
                if (_snapshot.Registration is RegistrationStatus.SmsOnlyHome
                    or RegistrationStatus.SmsOnlyRoaming)
                {
                    _detector.RecoverIfSmsOnly(10);
                    RefreshSnapshotQuiet();
                }
            }

            // 心跳：确认模组还活着
            if (_tickCount % 60 == 0 && IsReady)
            {
                if (!_at.Send("AT", 1500).Ok)
                {
                    SetState(ModemState.Faulted, "模组失联");
                }
            }
        }
        catch (Exception ex)
        {
            Error?.Invoke($"心跳异常：{ex.Message}");
        }
    }

    private void SetState(ModemState state, string message)
    {
        ModemSnapshot snap;
        lock (_gate)
        {
            _snapshot = _snapshot with { State = state, SampledAt = DateTimeOffset.Now };
            snap = _snapshot;
        }
        StatusChanged?.Invoke(this, new ModemStatusEventArgs(snap, message));
    }

    /// <summary>主动刷新完整状态。</summary>
    public ModemSnapshot Refresh()
    {
        var snap = ReadIdentity();
        lock (_gate) _snapshot = snap with { State = _snapshot.State, SampledAt = DateTimeOffset.Now };
        return _snapshot;
    }

    /// <summary>四网扫描（30-60 秒，阻塞）。</summary>
    public NetworkScanResult ScanNetworks() => _detector.Scan();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _tickTimer?.Dispose();
        _at.UnsolicitedLine -= OnUnsolicited;
        _at.Dispose();
    }
}
