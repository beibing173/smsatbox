using System.Collections.Generic;
using System.Linq;
using SmsatBox.Core.Call;
using SmsatBox.Core.Contacts;
using SmsatBox.Core.Modem;
using SmsatBox.Core.Storage;
using SmsatBox.Core.Uplink;

namespace SmsatBox.Core.App;

/// <summary>应用配置。</summary>
public sealed class AppSettings
{
    /// <summary>设备显示名。</summary>
    public string DeviceName { get; set; } = "SMSATBOX";

    /// <summary>串口名；空则自动探测。</summary>
    public string PortName { get; set; } = "";

    /// <summary>数据库路径；空则用 %APPDATA%\SMSATBOX\smsatbox.db。</summary>
    public string DatabasePath { get; set; } = "";

    /// <summary>判定未接的最短振铃秒数。</summary>
    public double MinRingSeconds { get; set; } = 2.0;

    /// <summary>
    /// 是否在启动时自动尝试修复「仅短信」状态（CFUN 复位）。
    ///
    /// 默认关闭，原因有三：
    ///   1. 物联网卡在运营商侧就没开语音业务，复位也救不回来，
    ///      只会白等 30-60 秒，把启动拖得很难受。
    ///   2. CFUN 复位会让模组短暂完全失去响应，期间任何 AT 都超时。
    ///   3. 短信功能不需要语音域，不影响主要用途。
    ///
    /// 真需要打电话时，手动跑 `SMSATBOX voice-fix` 或把这里改成 true。
    /// </summary>
    public bool AutoRecoverVoice { get; set; }

    /// <summary>
    /// 已知无法启用语音的 IMSI。
    ///
    /// 实测：物联网卡（如中国移动 460088 段）运营商侧压根没开语音业务，
    /// 无论怎么 CFUN 复位都只会拿到 +CREG stat=6，还白白多等几十秒。
    /// 记下来，下次插同一张卡直接跳过复位。
    /// </summary>
    public List<string> VoiceUnavailableImsi { get; set; } = new();

    /// <summary>Webhook 上行地址（空则关闭）。保留用于兼容旧配置。</summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>Webhook 自定义头，形如 "Key:Value" 每行一条。</summary>
    public string WebhookHeaders { get; set; } = "";

    /// <summary>
    /// 服务端配置列表（自建 / 涂鸦 / Webhook）。
    ///
    /// 支持同时配置多个，一条消息会推给所有启用的服务端。
    /// 这是比单个 WebhookUrl 更完整的方案，两者可以并存。
    /// </summary>
    public List<Server.ServerConfig> Servers { get; set; } = new();

    /// <summary>启动时是否自动连接所有服务端。</summary>
    public bool AutoConnectServers { get; set; } = true;

    /// <summary>状态心跳间隔（秒），0 表示不发。</summary>
    public int StatusHeartbeatSeconds { get; set; } = 300;

    /// <summary>是否开机自动重连。</summary>
    public bool AutoReconnect { get; set; } = true;

    // ------------------------------------------------------------------ 内置 Web 服务

    /// <summary>
    /// 是否启用内置 Web 服务（手机在局域网访问）。
    ///
    /// Windows 端默认关闭 —— 桌面工具没必要对外开端口，
    /// 用户确实需要时在设置里手动开。
    /// Linux / Docker 端默认开启。
    /// </summary>
    public bool WebEnabled { get; set; }

    /// <summary>Web 监听端口。</summary>
    public int WebPort { get; set; } = 8899;

    /// <summary>监听地址：0.0.0.0 = 局域网可访问，127.0.0.1 = 仅本机。</summary>
    public string WebBind { get; set; } = "0.0.0.0";

    /// <summary>
    /// Web 访问口令。
    /// 开启 Web 服务时强烈建议设置，否则同网段任何人都能看你的短信。
    /// </summary>
    public string WebAccessCode { get; set; } = "";

    /// <summary>
    /// 会话有效期（分钟）。
    /// </summary>
    public int WebSessionMinutes { get; set; } = 720;

    /// <summary>
    /// 卡槽自定义名称。
    ///
    /// 键是卡槽 ID 的字符串形式，值是显示名。
    /// 例如 {"0": "工作号", "1": "私人号"}。
    ///
    /// 不配的话 UI 显示「卡槽 1」「卡槽 2」。
    /// 单卡设备只有一个 "0"。
    /// </summary>
    public Dictionary<string, string> SlotNames { get; set; } = new();

    /// <summary>
    /// MMSC 地址（彩信中心）。
    ///
    /// 必须由用户配置，不能猜 —— 三家运营商用的网关完全不同：
    ///   移动  mmsc.monternet.com
    ///   联通  mmsc.myuni.com.cn
    ///   电信  mmsc.vnet.mobi
    /// 配错了会一直连不上。
    /// </summary>
    public string MmscUrl { get; set; } = "";

    /// <summary>
    /// 是否自动下载彩信。
    ///
    /// 默认关闭。实测确认 ML307A 无法下载彩信：
    ///   · 彩信必须走 3gwap APN，但模组不支持 HTTP 绑定 PDP 上下文
    ///   · 联通 MMSC 需要 WAP 代理协议，模组也不支持
    /// 四条技术路线全部失败，详见 docs/彩信真机测试报告.md
    ///
    /// 关闭时收到彩信通知只入库一条提示，不去尝试下载 ——
    /// 否则每次都要等 35 秒超时才失败，看起来像程序卡死。
    ///
    /// 将来换支持代理的模组（华为 ME909s / 移远 EC20）可手动开启。
    /// </summary>
    public bool MmsAutoDownload { get; set; }

    /// <summary>
    /// 彩信体积上限（字节）。
    ///
    /// 运营商限制不同（移动/联通通常 100KB，电信 300KB），
    /// 允许用户手动调。0 表示用默认 300KB。
    ///
    /// 发送前 MmsComposer 会按这个值强制压缩图片，
    /// 超限直接拒绝发送而不是让 MMSC 413 拒收。
    /// </summary>
    public int MmsMaxSizeBytes { get; set; }

    /// <summary>
    /// 手动指定的 MMSC 地址。
    /// 非空时覆盖自动检测（SIM 卡 / 内置库）的结果。
    /// </summary>
    public string? MmsManualMmsc { get; set; }

    /// <summary>手动指定的代理 IP。</summary>
    public string? MmsManualProxyIp { get; set; }

    /// <summary>手动指定的代理端口，0 表示用默认 80。</summary>
    public int MmsManualProxyPort { get; set; }

    /// <summary>手动指定的彩信 APN。</summary>
    public string? MmsManualApn { get; set; }

    /// <summary>
    /// 主题模式（存在 Core 里，界面层直接复用）。
    /// 默认跟随系统，用户换系统主题时程序自动跟着变。
    /// </summary>
    public ThemeModeChoice ThemeMode { get; set; } = ThemeModeChoice.System;

    /// <summary>默认数据库位置。</summary>
    public static string DefaultDatabasePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SMSATBOX", "smsatbox.db");
}

/// <summary>
/// 应用服务：把模组、存储、通讯录、上行串成一个整体。
///
/// 上层（WPF / 控制台 / Web API）只跟这个类打交道，
/// 不需要知道 AT 指令或 SQL 怎么写。
/// </summary>
public sealed class SmsatBoxService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly MessageStore _store;
    private readonly ContactBook _contacts = new();
    private readonly UplinkDispatcher _uplinks = new();
    private readonly Server.ServerHub _serverHub = new();

    /// <summary>长短信重组器。分段到齐后才会入库。</summary>
    private readonly Storage.ConcatAssembler _assembler = new();

    /// <summary>定期清理超时的分段缓存。</summary>
    private System.Threading.Timer? _concatCleanupTimer;

    /// <summary>彩信服务。模组就绪后才初始化。</summary>
    private Mms.MmsService? _mmsService;
    private Web.WebServer? _web;
    private Timer? _statusTimer;
    private readonly CallStateMachine _calls;

    private ModemController? _modem;
    private bool _disposed;
    private Timer? _reconnectTimer;
    private int _reconnectAttempt;

    /// <summary>
    /// 连接/初始化进行中的标志。
    ///
    /// 必须有这个：Connect() 本身要跑几十秒（CFUN 复位、等重注册），
    /// 如果看门狗在这期间触发，就会另开一个 AtChannel 抢同一个 COM 口，
    /// 表现为「请求的资源在使用中」并且把正常流程打断。
    /// </summary>
    private volatile bool _connecting;

    public SmsatBoxService(AppSettings settings)
    {
        _settings = settings;

        var dbPath = string.IsNullOrWhiteSpace(settings.DatabasePath)
            ? ResolveDatabasePath()
            : settings.DatabasePath;

        _store = new MessageStore(dbPath);
        _calls = new CallStateMachine(settings.MinRingSeconds);

        // 载入通讯录
        foreach (var c in _store.LoadContacts()) _contacts.Add(c);

        // 配置上行
        if (!string.IsNullOrWhiteSpace(settings.WebhookUrl))
        {
            var headers = ParseHeaders(settings.WebhookHeaders);
            _uplinks.Add(new WebhookUplink(settings.WebhookUrl, headers));
        }
    }

    /// <summary>
    /// 选一个确实可写的数据库位置。
    ///
    /// 优先级：
    ///   1. %APPDATA%\SMSATBOX\smsatbox.db   （标准位置）
    ///   2. exe 同目录\data\smsatbox.db      （便携模式）
    ///   3. 当前工作目录\smsatbox.db          （兜底）
    ///   4. 内存数据库                        （最后防线，重启丢数据）
    ///
    /// 之所以要逐级降级：受限账户、只读安装目录、
    /// 以及某些安全软件会拦截在 AppData 下创建目录。
    /// </summary>
    private static string ResolveDatabasePath()
    {
        var candidates = new List<string>();

        try
        {
            candidates.Add(AppSettings.DefaultDatabasePath);
        }
        catch
        {
            // GetFolderPath 在某些环境会抛，忽略
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "data", "smsatbox.db"));
        candidates.Add(Path.Combine(Environment.CurrentDirectory, "smsatbox.db"));

        foreach (var path in candidates)
        {
            if (!IsWritable(path)) continue;
            if (!string.Equals(path, candidates[0], StringComparison.OrdinalIgnoreCase))
                Console.Error.WriteLine($"[SMSATBOX] 数据库降级到：{path}");
            return path;
        }

        // 都不行就放内存里，至少能跑起来
        Console.Error.WriteLine("[SMSATBOX] ���告：没有可写目录，使用内存数据库（重启会丢失数据）");
        return ":memory:";
    }

    /// <summary>测试某个路径能否真正建目录并写文件。</summary>
    private static bool IsWritable(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir)) return false;

            Directory.CreateDirectory(dir);

            var probe = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, string> ParseHeaders(string raw)
    {
        var map = new Dictionary<string, string>();

        foreach (var line in (raw ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;

            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();
            if (key.Length > 0) map[key] = value;
        }

        return map;
    }

    // ------------------------------------------------------------------ 事件

    /// <summary>新消息（已入库）。</summary>
    public event EventHandler<MessageRecord>? MessageArrived;

    /// <summary>状态变化文本。</summary>
    public event Action<string>? StatusText;

    /// <summary>服务就绪（可用于刷新界面）。</summary>
    public event Action? Ready;

    /// <summary>未接来电（专门的事件，便于弹窗提醒）。</summary>
    public event EventHandler<MessageRecord>? MissedCall;

    // ------------------------------------------------------------------ 属性

    public MessageStore Store => _store;
    public ContactBook Contacts => _contacts;
    public CallStateMachine Calls => _calls;
    public ModemController? Modem => _modem;
    public UplinkDispatcher Uplinks => _uplinks;

    /// <summary>多服务端聚合调度器（自建 / 涂鸦 / Webhook）。</summary>
    public Server.ServerHub ServerHub => _serverHub;
    public AppSettings Settings => _settings;

    public bool IsOnline => _modem?.IsReady ?? false;

    public ModemSnapshot? Snapshot => _modem?.Snapshot;

    // ------------------------------------------------------------------ 启动

    /// <summary>启动服务：找口 → 连模组 → 开始监听。</summary>
    public bool Start()
    {
        if (_connecting) return false;
        _connecting = true;

        try
        {
            StatusText?.Invoke("正在查找模组…");

            var port = string.IsNullOrWhiteSpace(_settings.PortName)
                ? FindPort()
                : _settings.PortName;

            if (port is null)
            {
                StatusText?.Invoke("未找到模组串口");
                return false;
            }

            StatusText?.Invoke($"连接 {port}…");

            var transport = new Atv.SerialPortTransport(port);
            var at = new Atv.AtChannel(transport);

            at.RawLine += line => _store.LogAt("RX", line);
            at.Open();

            var modem = new ModemController(at, _calls);

            // 彩信服务。用同一根 AT 通道 —— MHTTP 和短信命令共用串口，
            // AtChannel 内部有发送闸门保证不会冲突。
            var dbDir = Path.GetDirectoryName(_store.DatabasePath);
            _mmsService = new Mms.MmsService(at, new Mms.MmsServiceOptions
            {
                MmscUrl = _settings.MmscUrl,
                AttachmentRoot = string.IsNullOrEmpty(dbDir)
                    ? null
                    : Path.Combine(dbDir, "mms")
            });

            _mmsService.Trace += msg => StatusText?.Invoke("[彩信] " + msg);

            modem.SmsReceived += OnSmsReceived;
            modem.CallChanged += OnCallChanged;
            modem.StatusChanged += (_, e) => StatusText?.Invoke(e.Message);
            modem.Error += msg => StatusText?.Invoke("错误：" + msg);

            var ok = modem.Connect(_settings.AutoRecoverVoice, _settings.VoiceUnavailableImsi);

            if (ok)
            {
                _modem = modem;
                _reconnectAttempt = 0;

                // 如果本轮确认这张卡没语音，记进配置，下次跳过复位
                if (modem.VoiceUnavailableImsi is { } badImsi &&
                    !_settings.VoiceUnavailableImsi.Contains(badImsi))
                {
                    _settings.VoiceUnavailableImsi.Add(badImsi);
                }

                _ = _uplinks.StartAllAsync();

                // 连接配置里的所有服务端
                if (_settings.AutoConnectServers && _settings.Servers.Count > 0)
                {
                    _ = _serverHub.RebuildAsync(_settings.Servers);
                    StatusText?.Invoke($"服务端：{_settings.Servers.Count(s => s.Enabled)} 个已配置");
                }

                StartStatusHeartbeat();

                StatusText?.Invoke("就绪");
                Ready?.Invoke();
            }
            else
            {
                modem.Dispose();
                StatusText?.Invoke("模组未连接，将每 15 秒自动重试");
            }

            return ok;
        }
        catch (Exception ex)
        {
            StatusText?.Invoke($"连接失败：{ex.Message}");
            return false;
        }
        finally
        {
            _connecting = false;

            // 无论成败都挂上重启看门狗，失败时它会负责重连
            if (_settings.AutoReconnect && !_disposed) StartReconnectWatchdog();
        }
    }

    /// <summary>
    /// 掉线看门狗。
    ///
    /// Windows 上串口可能因为 USB 选择性挂起、休眠恢复、驱动重载而失效，
    /// 表现为模组失联。这里每 15 秒检查一次，掉线就重连，退避上限 60 秒。
    /// </summary>
    private void StartReconnectWatchdog()
    {
        if (_disposed) return;

        _reconnectTimer?.Dispose();
        _reconnectTimer = new Timer(_ => ReconnectTick(), null, 15000, 15000);

        // 长短信超时清理：每分钟清一次。
        // 不清的话，如果某条长短信永久缺段，内存会一直涨。
        _concatCleanupTimer?.Dispose();
        _concatCleanupTimer = new Timer(_ =>
        {
            if (_disposed) return;

            var n = _assembler.Cleanup();
            if (n > 0) StatusText?.Invoke($"清理了 {n} 条超时的长短信缓存");
        }, null, 60000, 60000);
    }

    private void ReconnectTick()
    {
        if (_disposed) return;

        // 初始化还在跑，绝不能抢串口
        if (_connecting) return;

        // 已连接且健康，无需重连
        if (_modem is not null && _modem.IsReady) return;

        _connecting = true;
        _reconnectAttempt++;
        StatusText?.Invoke($"尝试重连（第 {_reconnectAttempt} 次）…");

        try
        {
            _modem?.Dispose();
            _modem = null;

            // 让上一个串口句柄彻底释放，否则会撞 "资源在使用中"
            Thread.Sleep(500);

            var port = string.IsNullOrWhiteSpace(_settings.PortName) ? FindPort() : _settings.PortName;
            if (port is null)
            {
                StatusText?.Invoke("重连失败：找不到串口");
                return;
            }

            var at = new Atv.AtChannel(new Atv.SerialPortTransport(port));
            at.RawLine += line => _store.LogAt("RX", line);
            at.Open();

            var modem = new ModemController(at, _calls);
            modem.SmsReceived += OnSmsReceived;
            modem.CallChanged += OnCallChanged;
            modem.StatusChanged += (_, e) => StatusText?.Invoke(e.Message);
            modem.Error += msg => StatusText?.Invoke("错误：" + msg);

            if (modem.Connect(_settings.AutoRecoverVoice, _settings.VoiceUnavailableImsi))
            {
                _modem = modem;
                _reconnectAttempt = 0;

                if (modem.VoiceUnavailableImsi is { } bad &&
                    !_settings.VoiceUnavailableImsi.Contains(bad))
                {
                    _settings.VoiceUnavailableImsi.Add(bad);
                }

                StatusText?.Invoke("已重新连接");
                Ready?.Invoke();
            }
            else
            {
                modem.Dispose();
            }
        }
        catch (Exception ex)
        {
            StatusText?.Invoke($"重连异常：{ex.Message}");
        }
        finally
        {
            _connecting = false;
        }
    }

    private static string? FindPort()
    {
        var ports = PortLocator.Enumerate();
        return (ports.FirstOrDefault(p => p.LooksLikeAtPort) ?? ports.FirstOrDefault())?.PortName;
    }

    // ------------------------------------------------------------------ 事件处理

    private void OnSmsReceived(object? sender, SmsReceivedEventArgs e)
    {
        var sms = e.Sms;

        // ---- 彩信通知分流 ----
        //
        // 彩信到达时，网络先发一条特殊的 WAP PUSH 短信（目标端口 2948），
        // 里面装着 MMSC 的下载地址。这不是普通短信，不能按普通消息展示。
        if (!string.IsNullOrEmpty(sms.RawPdu) && Mms.WapPushParser.TryParseFromSmsPdu(sms.RawPdu) is not null)
        {
            _ = HandleWapPushAsync(sms);
            return;
        }

        // 长短信重组。
        //
        // 模组可能把一条超长短信拆成多个分段陆续上报，
        // 顺序还可能是乱的。这里先喂给组装器：
        //   · 单段短信 → 立即返回，正常处理
        //   · 多段未齐 → 返回 null，先不入库
        //   · 多段到齐 → 返回合并后的完整消息
        var assembled = _assembler.Offer(new Pdu.IncomingSms
        {
            Sender = sms.Number,
            Text = sms.Content,
            ServiceCenter = sms.ServiceCenter,
            Timestamp = sms.ReceivedAt,
            ConcatReference = sms.ConcatRef,
            ConcatTotal = sms.ConcatTotal,
            ConcatSequence = sms.ConcatSeq,
            RawHex = sms.RawPdu ?? ""
        });

        if (assembled is null)
        {
            // 分段还没收齐，先不入库。
            // UI 可以通过 PartProgress 事件显示「接收中 2/3」。
            StatusText?.Invoke($"长短信接收中 {_assembler.PendingCount} 条待拼合");
            return;
        }

        var content = assembled.Text;
        var receivedAt = assembled.Timestamp;

        var record = new MessageRecord
        {
            Kind = MessageKind.Sms,
            Number = PhoneNumber.Normalize(assembled.Sender),
            Content = content,
            OccurredAt = receivedAt,
            Raw = sms.RawPdu,
            Code = CodeExtractor.Extract(content),
            DedupKey = BuildDedupKey(MessageKind.Sms, assembled.Sender, content, receivedAt),
            SlotId = sms.SlotId
        };

        // 联系人标记
        var match = _contacts.Match(assembled.Sender);
        if (match is not null) record.ContactName = match.Contact.Name;

        // 运营商标记
        var brand = NumberBrandLookup.Recognize(assembled.Sender);
        if (brand.Matched) record.CarrierBrand = brand.ShortName;

        // 卡槽名
        record.SlotName = GetSlotName(record.SlotId);

        _store.Insert(record);

        _ = DeliverAsync(record);

        MessageArrived?.Invoke(this, record);
    }

    /// <summary>
    /// 处理彩信通知（WAP PUSH）。
    ///
    /// 流程：
    ///   1. 解析出 MMSC 下载地址
    ///   2. 用 AT+MHTTP* 下载彩信内容
    ///   3. 解析 MIME multipart，存附件
    ///   4. 入库成 MessageKind.Mms
    ///
    /// 整个过程在后台线程跑，不阻塞短信处理。
    /// </summary>
    private async Task HandleWapPushAsync(Modem.ModemSms sms)
    {
        if (!_settings.MmsAutoDownload)
        {
            // 未开启自动下载：只入库一条提示，不尝试下载。
            //
            // 实测确认当前模组（ML307A）无法下载彩信 —— 需要走 3gwap APN
            // 和 WAP 代理，模组都不支持。详见 docs/彩信真机测试报告.md
            //
            // 所以这里不去下载，避免每次等 35 秒超时。
            // 用户能看到"收到彩信"，知道有内容，用手机去看。
            var hint = new MessageRecord
            {
                Kind = MessageKind.Mms,
                Number = PhoneNumber.Normalize(sms.Number),
                Content = "收到一条彩信（含图片或媒体内容）。\n" +
                          "当前设备不支持下载彩信，请用手机查看。",
                OccurredAt = sms.ReceivedAt,
                SlotId = sms.SlotId,
                SendStatus = SendStatus.DownloadFailed,
                LastError = "当前模组不支持彩信下载",
                DedupKey = BuildDedupKey(MessageKind.Mms, sms.Number, "mms-hint", sms.ReceivedAt)
            };

            var m = _contacts.Match(sms.Number);
            if (m is not null) hint.ContactName = m.Contact.Name;

            var brand = NumberBrandLookup.Recognize(sms.Number);
            if (brand.Matched) hint.CarrierBrand = brand.ShortName;

            hint.SlotName = GetSlotName(hint.SlotId);

            _store.Insert(hint);
            MessageArrived?.Invoke(this, hint);

            StatusText?.Invoke("收到一条彩信（当前设备不支持下载，请用手机查看）");
            return;
        }

        // ---- 以下是用户手动开启自动下载后的路径 ----
        // 当前模组走不通，保留代码供将来换设备使用。

        if (string.IsNullOrWhiteSpace(_settings.MmscUrl))
        {
            StatusText?.Invoke("彩信下载需要配置 MMSC 地址");
            return;
        }

        StatusText?.Invoke("收到彩信通知，正在下载…");

        try
        {
            // _mmsService 在 Start() 里模组就绪后创建。
            // 理论上收到短信时它一定已存在，但保险起见判空。
            var mms = _mmsService;
            if (mms is null)
            {
                StatusText?.Invoke("彩信服务未初始化");
                return;
            }

            var push = Mms.WapPushParser.TryParseFromSmsPdu(sms.RawPdu);
            if (push is null)
            {
                StatusText?.Invoke("彩信通知解析失败");
                return;
            }

            var result = await mms.DownloadAsync(push);

            if (!result.Ok)
            {
                var failed = new MessageRecord
                {
                    Kind = MessageKind.Mms,
                    Number = PhoneNumber.Normalize(sms.Number),
                    Content = "彩信下载失败：" + (result.Error ?? "未知原因"),
                    OccurredAt = sms.ReceivedAt,
                    SlotId = sms.SlotId,
                    SendStatus = SendStatus.DownloadFailed,
                    LastError = result.Error,
                    DedupKey = BuildDedupKey(MessageKind.Mms, sms.Number, "mms-fail", sms.ReceivedAt)
                };

                failed.SlotName = GetSlotName(failed.SlotId);
                _store.Insert(failed);
                MessageArrived?.Invoke(this, failed);
                return;
            }

            var rec = new MessageRecord
            {
                Kind = MessageKind.Mms,
                Number = PhoneNumber.Normalize(sms.Number),
                Content = string.IsNullOrEmpty(result.TextSummary) ? "（彩信）" : result.TextSummary,
                OccurredAt = sms.ReceivedAt,
                SlotId = sms.SlotId,
                SendStatus = SendStatus.Delivered,
                AttachmentsJson = System.Text.Json.JsonSerializer.Serialize(result.Attachments),
                HasRichMedia = result.HasRichMedia,
                DedupKey = BuildDedupKey(MessageKind.Mms, sms.Number, result.TextSummary, sms.ReceivedAt)
            };

            var m = _contacts.Match(sms.Number);
            if (m is not null) rec.ContactName = m.Contact.Name;

            rec.SlotName = GetSlotName(rec.SlotId);

            _store.Insert(rec);
            _ = DeliverAsync(rec);
            MessageArrived?.Invoke(this, rec);

            StatusText?.Invoke("彩信接收完成");
        }
        catch (Exception ex)
        {
            StatusText?.Invoke("彩信处理异常：" + ex.Message);
        }
    }

    private void OnCallChanged(object? sender, CallEventArgs e)
    {
        var call = e.Record;

        // 只在电话结束时入库，避免响铃过程中反复写
        if (!e.IsFinal) return;
        if (string.IsNullOrWhiteSpace(call.Number)) return;

        var outcome = call.Outcome;

        var record = new MessageRecord
        {
            Kind = MessageKind.Call,
            Number = PhoneNumber.Normalize(call.Number),
            Content = DescribeOutcome(outcome),
            OccurredAt = call.RingAt,
            CallOutcome = outcome.ToString(),
            RingSeconds = call.RingDuration?.TotalSeconds,
            Raw = call.RawTrace,
            DedupKey = BuildDedupKey(MessageKind.Call, call.Number, outcome.ToString(), call.RingAt)
        };

        var match = _contacts.Match(call.Number);
        if (match is not null) record.ContactName = match.Contact.Name;

        var brand = NumberBrandLookup.Recognize(call.Number);
        if (brand.Matched) record.CarrierBrand = brand.ShortName;

        _store.Insert(record);

        _ = DeliverAsync(record);

        MessageArrived?.Invoke(this, record);

        if (outcome == CallOutcome.Missed)
            MissedCall?.Invoke(this, record);
    }

    private static string DescribeOutcome(CallOutcome outcome) => outcome switch
    {
        CallOutcome.Missed => "未接来电",
        CallOutcome.Answered => "已接听",
        CallOutcome.Rejected => "已拒接",
        CallOutcome.Cancelled => "对方取消呼叫",
        _ => "来电"
    };

    /// <summary>
    /// 启动状态心跳。
    ///
    /// 定期把设备在线状态、信号、消息数推给服务端，
    /// 让远端知道盒子还活着。间隔可配，0 表示关闭。
    /// </summary>
    private void StartStatusHeartbeat()
    {
        _statusTimer?.Dispose();

        var seconds = _settings.StatusHeartbeatSeconds;
        if (seconds <= 0) return;

        _statusTimer = new Timer(async _ => await PushStatusAsync(), null,
            TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds));
    }

    /// <summary>
    /// 把一条消息送出去：旧 Webhook + 新 ServerHub 同时走。
    ///
    /// 两套并存是为了向后兼容 —— 老用户填的 WebhookUrl 继续有效，
    /// 新用户可以在设置里配多个服务端。
    /// </summary>
    private async Task DeliverAsync(MessageRecord record)
    {
        try
        {
            // 旧通道
            await _uplinks.BroadcastAsync(record);

            // 新通道（多服务端聚合）
            if (_serverHub.HasAny)
            {
                var payload = new Server.MessagePayload
                {
                    Kind = record.Kind switch
                    {
                        MessageKind.Sms => "sms",
                        MessageKind.Call => "call",
                        _ => "system"
                    },
                    Number = record.Number,
                    Contact = record.ContactName,
                    Carrier = record.CarrierBrand,
                    Content = record.Content,
                    Code = record.Code,
                    CallOutcome = record.CallOutcome,
                    RingSeconds = record.RingSeconds,
                    OccurredAt = record.OccurredAt.ToString("O"),
                    DeviceName = _settings.DeviceName
                };

                await _serverHub.BroadcastAsync(payload);
            }
        }
        catch
        {
            // 推送失败不能影响本地功能
        }
    }

    /// <summary>推送一次状态心跳到所有服务端。</summary>
    public async Task PushStatusAsync()
    {
        if (!_serverHub.HasAny) return;

        try
        {
            var snap = _modem?.Snapshot;
            var stats = _store.Stats();

            var payload = new Server.StatusPayload
            {
                DeviceName = _settings.DeviceName,
                Model = snap?.Model,
                Carrier = snap?.Carrier,
                SignalDbm = snap?.Signal.Dbm ?? 99,
                Online = _modem?.IsReady ?? false,
                VoiceAvailable = snap?.CanMakeVoiceCall ?? false,
                TotalMessages = stats.Total,
                MissedCalls = stats.MissedCall,
                At = DateTimeOffset.Now.ToString("O")
            };

            await _serverHub.BroadcastStatusAsync(payload);
        }
        catch
        {
            // 心跳失败忽略
        }
    }

    /// <summary>
    /// 去重键：模组重连后可能把同一条短信再推一次。
    /// 用「类型 + 号码 + 内容 + 分钟级时间」组合，容忍秒级抖动。
    /// </summary>
    private static string BuildDedupKey(MessageKind kind, string number, string content, DateTimeOffset at)
    {
        var h = $"{kind}|{PhoneNumber.Normalize(number)}|{content}|{at:yyyyMMddHHmm}";
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes(h)));
    }

    // ------------------------------------------------------------------ 操作

    /// <summary>发送短信。</summary>
    public bool SendSms(string number, string content, out string? error)
    {
        if (_modem is null)
        {
            error = "模组未连接";
            return false;
        }

        var ok = _modem.SendSms(number, content, out error);
        if (!ok) return false;

        // 自己发出的也存一份
        var record = new MessageRecord
        {
            Kind = MessageKind.Sms,
            Number = PhoneNumber.Normalize(number),
            Content = content,
            OccurredAt = DateTimeOffset.Now,
            IsRead = true,
            Raw = "[sent]"
        };

        var match = _contacts.Match(number);
        if (match is not null) record.ContactName = match.Contact.Name;

        _store.Insert(record);
        MessageArrived?.Invoke(this, record);

        return true;
    }

    public List<MessageRecord> GetMessages(int limit = 100, int offset = 0, MessageKind? kind = null)
        => _store.Query(limit, offset, kind);

    /// <summary>查询通话记录（未接来电页用）。</summary>
    public List<MessageRecord> GetCalls(int limit = 200, bool missedOnly = false)
        => _store.QueryCalls(limit, missedOnly);

    /// <summary>未接来电数量（侧栏角标用）。</summary>
    public int GetMissedCallCount() => _store.MissedCallCount();

    /// <summary>清空通话记录。</summary>
    public int ClearCallHistory() => _store.ClearCalls();

    public MessageStats GetStats() => _store.Stats();

    public void MarkRead(long id) => _store.MarkRead(id);

    public void MarkAllRead() => _store.MarkAllRead();

    /// <summary>新增/更新联系人（同时落库）。</summary>
    public void SaveContact(Contact contact)
    {
        contact.Number = PhoneNumber.Normalize(contact.Number);
        _contacts.Add(contact);
        _store.SaveContact(contact);
    }

    public void DeleteContact(long id)
    {
        _contacts.Remove((int)id);
        _store.DeleteContact(id);
    }

    /// <summary>四网扫描（移动 / 联通 / 电信 / 广电）。</summary>
    public NetworkScanResult? ScanNetworks() => _modem?.ScanNetworks();

    /// <summary>
    /// 探测 eUICC（eSIM）能力。
    ///
    /// 没有设备时返回 NotSupported 并给出说明，
    /// 界面据此显示「不支持」而不是空白页。
    /// </summary>
    public Device.EuiccStatus DetectEuicc()
    {
        if (_modem is null || !_modem.IsReady)
        {
            return new Device.EuiccStatus
            {
                Support = Device.EuiccSupport.NotSupported,
                Message = "设备未连接，无法检测 eSIM"
            };
        }

        try
        {
            var detector = new Device.EuiccDetector(_modem.Channel);
            return detector.Detect();
        }
        catch (Exception ex)
        {
            return new Device.EuiccStatus
            {
                Support = Device.EuiccSupport.Error,
                Message = $"检测失败：{ex.Message}"
            };
        }
    }

    /// <summary>把当前模组状态整理成一个设备对象（供多设备界面用）。</summary>
    public Device.DeviceInfo? BuildDeviceInfo()
    {
        var snap = _modem?.Snapshot;
        if (snap is null) return null;

        var brand = CarrierInfo.FromPlmn(
            CarrierLookup.FromImsi(snap.Imsi).Code);

        var slot = new Device.SimSlot
        {
            SlotIndex = 1,
            Name = "卡1",
            Iccid = snap.Iccid,
            Imsi = snap.Imsi,
            PhoneNumber = snap.PhoneNumber,
            Carrier = snap.Carrier,
            CarrierShort = brand.ShortName,
            Csq = snap.Signal.Csq,
            Dbm = snap.Signal.Dbm,
            SignalLevel = snap.Signal.Level,
            Registered = snap.Registration is not (
                RegistrationStatus.NotRegistered
                or RegistrationStatus.Searching
                or RegistrationStatus.RegistrationDenied
                or RegistrationStatus.Unknown),
            VoiceAvailable = snap.CanMakeVoiceCall,
            RegistrationText = NetworkScanResult.RegistrationText(snap.Registration),
            IsEuicc = !string.IsNullOrEmpty(snap.Eid),
            Eid = snap.Eid
        };

        return new Device.DeviceInfo
        {
            Id = snap.Imei ?? _modem?.Channel.PortName ?? "dev1",
            Name = string.IsNullOrWhiteSpace(_settings.DeviceName) ? "SMSATBOX" : _settings.DeviceName,
            PortName = _modem?.Channel.PortName ?? "",
            Model = snap.Model,
            Firmware = snap.FirmwareVersion,
            Imei = snap.Imei,
            Online = _modem?.IsReady ?? false,
            Slots = new List<Device.SimSlot> { slot }
        };
    }

    /// <summary>刷新状态。</summary>
    public ModemSnapshot? Refresh() => _modem?.Refresh();

    /// <summary>接听 / 挂断。</summary>
    public bool Answer() => _modem?.Answer() ?? false;
    public bool HangUp() => _modem?.HangUp() ?? false;

    /// <summary>
    /// 取卡槽的显示名。
    ///
    /// 从设置里的 SlotNames 字典查；没配就返回「卡槽 N」。
    /// </summary>
    private string? GetSlotName(int slotId)
    {
        var key = slotId.ToString();

        return _settings.SlotNames is not null &&
               _settings.SlotNames.TryGetValue(key, out var name) &&
               !string.IsNullOrWhiteSpace(name)
            ? name
            : null;
    }

    // ------------------------------------------------------------------ 彩信配置

    /// <summary>当前 AT 通道（供彩信配置界面读 SIM 卡用）。</summary>
    public Atv.AtChannel? AtChannel => _modem?.Channel;

    /// <summary>
    /// 把当前的彩信设置应用到 MmsService。
    ///
    /// 改完设置后调用，不需要重启程序。
    /// </summary>
    public void ApplyMmsSettings()
    {
        var mms = _mmsService;
        if (mms is null) return;

        var maxBytes = _settings.MmsMaxSizeBytes > 0
            ? _settings.MmsMaxSizeBytes
            : SmsatBox.Core.Modem.MmsConfigResolver.DefaultSizeBytes;

        mms.UpdateOptions(new Mms.MmsServiceOptions
        {
            MmscUrl = _settings.MmscUrl,
            MaxTotalBytes = maxBytes,
            AttachmentRoot = mms.Options.AttachmentRoot,
            MaxImageSide = mms.Options.MaxImageSide,
            ImageQuality = mms.Options.ImageQuality,
            MaxAttachments = mms.Options.MaxAttachments,
            Http = mms.Options.Http
        });
    }

    // ------------------------------------------------------------------ 备份与恢复

    /// <summary>
    /// 创建备份。
    ///
    /// 备份内容包括数据库、配置，可选日志。
    /// BackupService 内部用 VACUUM INTO 做热备份，
    /// 所以程序正在收短信时也能安全备份。
    /// </summary>
    public Task<Backup.BackupResult> CreateBackupAsync(
        string outputPath,
        string? password = null,
        bool includeLogs = false,
        CancellationToken ct = default)
    {
        // 传 settingsPath 让它读磁盘上的配置 —— 用户可能刚在设置页改完还没保存到内存
        var svc = new Backup.BackupService(
            _store.DatabasePath,
            _settings,
            SettingsPath,
            logProvider);

        return svc.CreateAsync(outputPath, password, includeLogs, ct);

        IReadOnlyList<string> logProvider()
        {
            // 日志目录约定：数据库同级的 logs/
            var dbDir = Path.GetDirectoryName(_store.DatabasePath);
            if (string.IsNullOrEmpty(dbDir)) return Array.Empty<string>();

            var logs = Path.Combine(dbDir, "logs");
            return Directory.Exists(logs) ? new[] { logs } : Array.Empty<string>();
        }
    }

    /// <summary>检查备份文件是否有效，不实际恢复。</summary>
    public Task<Backup.BackupInfo> InspectBackupAsync(
        string backupPath,
        string? password = null)
    {
        var svc = new Backup.BackupService(
            _store.DatabasePath,
            _settings,
            SettingsPath);

        return svc.InspectAsync(backupPath, password);
    }

    /// <summary>
    /// 从备份恢复。
    ///
    /// ⚠ 恢复成功后必须重启程序 —— 数据库文件被替换了，
    /// 现有连接指向的还是旧文件。
    /// </summary>
    public Task<Backup.RestoreResult> RestoreBackupAsync(
        string backupPath,
        string? password = null,
        CancellationToken ct = default)
    {
        // 先把自己手里的连接放开，否则文件被占用无法替换
        try { _store.PrepareForReplace(); } catch { }

        var svc = new Backup.RestoreService();

        return svc.RestoreAsync(backupPath, password, _store.DatabasePath, ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { SaveSettings(); } catch { /* 退出时保存失败不阻塞 */ }

        try { _web?.Dispose(); } catch { }
        try { _mmsService?.Dispose(); } catch { }
        _concatCleanupTimer?.Dispose();
        _assembler.Dispose();
        _reconnectTimer?.Dispose();
        _modem?.Dispose();
        _uplinks.Dispose();
        _serverHub.Dispose();
        _store.Dispose();
    }

    // ------------------------------------------------------------------ 内置 Web 服务

    /// <summary>Web 服务是否在运行。</summary>
    public bool IsWebRunning => _web?.IsRunning ?? false;

    /// <summary>Web 服务访问地址（未运行时为 null）。</summary>
    public string? WebUrl => IsWebRunning ? _web?.Url : null;

    /// <summary>
    /// 启动内置 Web 服务。
    ///
    /// Windows 端由用户在设置里手动开启；
    /// Linux / Docker 端启动时自动开。
    /// </summary>
    /// <param name="error">失败时的原因。</param>
    public bool StartWeb(out string? error)
    {
        error = null;

        if (IsWebRunning) return true;

        var cfg = new Web.WebServerConfig
        {
            Enabled = true,
            Port = _settings.WebPort,
            BindAddress = string.IsNullOrWhiteSpace(_settings.WebBind)
                ? "0.0.0.0"
                : _settings.WebBind,
            AccessCode = _settings.WebAccessCode,
            SessionMinutes = _settings.WebSessionMinutes
        };

        _web = new Web.WebServer(cfg, BuildWebProvider);
        _web.Log += msg => StatusText?.Invoke("[Web] " + msg);

        if (!_web.Start())
        {
            error = $"端口 {_settings.WebPort} 绑定失败（可能被占用）";
            _web = null;
            return false;
        }

        _settings.WebEnabled = true;
        SaveSettings();

        return true;
    }

    /// <summary>停止 Web 服务。</summary>
    public void StopWeb()
    {
        try { _web?.Dispose(); } catch { }
        _web = null;

        _settings.WebEnabled = false;
        SaveSettings();
    }

    /// <summary>给 Web 层提供数据。</summary>
    private Web.WebDataProvider BuildWebProvider()
    {
        var snap = _modem?.Snapshot;
        var stats = _store.Stats();

        return new Web.WebDataProvider
        {
            DeviceName = _settings.DeviceName,
            Model = snap?.Model,
            Carrier = snap?.Carrier,
            SignalDbm = snap?.Signal.Dbm ?? 99,
            Online = _modem?.IsReady ?? false,
            SimStateText = snap?.SimStateText,
            ImsStateText = snap?.ImsStateText,
            VolteAvailable = snap?.VolteAvailable ?? false,
            VoiceAvailable = snap?.CanMakeVoiceCall ?? false,

            TotalMessages = stats.Total,
            UnreadMessages = stats.Unread,
            MissedCalls = stats.MissedCall,

            GetMessages = (limit, missedOnly, unreadOnly) =>
            {
                var list = missedOnly
                    ? _store.QueryCalls(limit, missedOnly: true)
                    : _store.Query(limit);

                return list
                    .Where(m => !unreadOnly || !m.IsRead)
                    .Select(m => new Web.WebMessage
                    {
                        Id = m.Id,
                        Kind = m.Kind switch
                        {
                            MessageKind.Sms => "sms",
                            MessageKind.Call => "call",
                            _ => "system"
                        },
                        Number = m.Number,
                        Contact = m.ContactName,
                        Carrier = m.CarrierBrand,
                        Content = m.Content,
                        Code = m.Code,
                        Outcome = m.CallOutcome,
                        RingSeconds = m.RingSeconds,
                        At = m.OccurredAt.ToString("O"),
                        IsRead = m.IsRead,
                        SlotId = m.SlotId,
                        SlotLabel = m.SlotLabel,
                        SendStatus = m.SendStatus.ToString()
                    })
                    .ToList();
            },

            MarkRead = id => _store.MarkRead(id),
            MarkAllRead = () => _store.MarkAllRead(),
            SendSms = (number, content) =>
            {
                var ok = SendSms(number, content, out var err);
                return (ok, err);
            }
        };
    }

    // ------------------------------------------------------------------ 配置持久化

    /// <summary>配置文件路径：与数据库同目录的 settings.json。</summary>
    public string SettingsPath
    {
        get
        {
            var dbDir = Path.GetDirectoryName(_store.DatabasePath);
            return string.IsNullOrEmpty(dbDir)
                ? Path.Combine(Environment.CurrentDirectory, "settings.json")
                : Path.Combine(dbDir, "settings.json");
        }
    }

    /// <summary>从磁盘加载配置（找不到就用默认值）。</summary>
    public static AppSettings LoadSettings()
    {
        try
        {
            // 先在默认位置找
            var dir = Path.GetDirectoryName(AppSettings.DefaultDatabasePath);
            var candidate = Path.Combine(dir ?? "", "settings.json");

            if (!File.Exists(candidate))
                candidate = Path.Combine(AppContext.BaseDirectory, "data", "settings.json");

            if (!File.Exists(candidate))
                candidate = Path.Combine(Environment.CurrentDirectory, "settings.json");

            if (!File.Exists(candidate)) return new AppSettings();

            var json = File.ReadAllText(candidate);
            return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)
                   ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    /// <summary>把当前配置写回磁盘。</summary>
    public void SaveSettings()
    {
        try
        {
            var path = SettingsPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var json = System.Text.Json.JsonSerializer.Serialize(_settings,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

            File.WriteAllText(path, json);
        }
        catch
        {
            // 保存失败不影响运行
        }
    }
}
