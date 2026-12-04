using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using SmsatBox.Core.Storage;

namespace SmsatBox.Core.Uplink;

/// <summary>
/// 上行适配器接口 —— 把本机收到的事件转发到外部。
///
/// 设计目标：同时满足用户提的两种用法，一套代码不二选一
///   · 本机直接处理（不联网，数据只在当地）
///   · 接入第三方（涂鸦 / 自建 server / 企业微信 / Webhook）
///
/// 每个实现只管「怎么发出去」，不关心数据从哪来。
/// </summary>
public interface IUplink : IDisposable
{
    /// <summary>适配器名字，用于界面显示与日志。</summary>
    string Name { get; }

    /// <summary>是否已启用。</summary>
    bool Enabled { get; }

    /// <summary>初始化（读配置、建连接）。返回 false 表示不可用。</summary>
    Task<bool> StartAsync(CancellationToken ct = default);

    /// <summary>推送一条消息。</summary>
    Task<bool> PushAsync(MessageRecord message, CancellationToken ct = default);

    /// <summary>推送状态心跳。</summary>
    Task<bool> PushStatusAsync(UplinkStatus status, CancellationToken ct = default);
}

/// <summary>上行心跳状态。</summary>
public sealed class UplinkStatus
{
    public string? DeviceName { get; set; }
    public string? Carrier { get; set; }
    public int SignalDbm { get; set; }
    public bool Online { get; set; }
    public bool VoiceAvailable { get; set; }
    public int TotalMessages { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

/// <summary>推送结果统计。</summary>
public sealed class UplinkStats
{
    public int Sent { get; set; }
    public int Failed { get; set; }
    public DateTimeOffset? LastSuccess { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// 通用 Webhook 适配器。
///
/// 这是最通用的一种：把消息以 JSON POST 到任意 URL。
/// 自建 server、企业微信机器人（需改成对应格式）、IFTTT 都能接。
/// </summary>
public sealed class WebhookUplink : IUplink
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly Dictionary<string, string> _headers;

    public WebhookUplink(string url, Dictionary<string, string>? headers = null, HttpClient? http = null)
    {
        _url = url;
        _headers = headers ?? new Dictionary<string, string>();
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public string Name => "Webhook";
    public bool Enabled { get; private set; }
    public UplinkStats Stats { get; } = new();

    public Task<bool> StartAsync(CancellationToken ct = default)
    {
        Enabled = Uri.TryCreate(_url, UriKind.Absolute, out _);
        return Task.FromResult(Enabled);
    }

    public async Task<bool> PushAsync(MessageRecord message, CancellationToken ct = default)
    {
        if (!Enabled) return false;

        var payload = new
        {
            kind = message.Kind.ToString().ToLowerInvariant(),
            number = message.Number,
            contact = message.ContactName,
            carrier = message.CarrierBrand,
            content = message.Content,
            code = message.Code,
            outcome = message.CallOutcome,
            ring_seconds = message.RingSeconds,
            at = message.OccurredAt.ToString("O")
        };

        return await PostAsync(payload, ct);
    }

    public async Task<bool> PushStatusAsync(UplinkStatus status, CancellationToken ct = default)
    {
        if (!Enabled) return false;

        var payload = new
        {
            type = "status",
            device = status.DeviceName,
            carrier = status.Carrier,
            signal_dbm = status.SignalDbm,
            online = status.Online,
            voice = status.VoiceAvailable,
            total = status.TotalMessages,
            at = status.At.ToString("O")
        };

        return await PostAsync(payload, ct);
    }

    private async Task<bool> PostAsync(object payload, CancellationToken ct)
    {
        try
        {
            var json = JsonSerializer.Serialize(payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, _url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            foreach (var (k, v) in _headers) req.Headers.TryAddWithoutValidation(k, v);

            using var resp = await _http.SendAsync(req, ct);

            if (resp.IsSuccessStatusCode)
            {
                Stats.Sent++;
                Stats.LastSuccess = DateTimeOffset.Now;
                return true;
            }

            Stats.Failed++;
            Stats.LastError = $"HTTP {(int)resp.StatusCode}";
            return false;
        }
        catch (Exception ex)
        {
            Stats.Failed++;
            Stats.LastError = ex.Message;
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// 涂鸦云接入。
///
/// 重要说明：涂鸦 IoT 平台只认自家模组（需烧 Tuya 固件、带 productKey/deviceSecret）。
/// 一台 Windows 电脑在涂鸦体系里的正确角色是「云开发者 MQTT 客户端」，
/// 用自定义物模型上报 DP 数据点 —— 不是涂鸦原生的直连设备。
///
/// 本实现按涂鸦「云 API 上报设备属性」走：
///   POST https://openapi.tuyacn.com/v1.0/iot-03/devices/{device_id}/properties
/// 需要 AccessID / AccessSecret / DeviceID 三项，来自涂鸦开发者控制台。
///
/// 因为有签名算法（HMAC-SHA256）与 token 刷新，这里只保留接口与骨架，
/// 实际签名逻辑等拿到凭据后再补 —— 避免写不可能被验证的代码。
/// </summary>
public sealed class TuyaUplink : IUplink
{
    private readonly string _accessId;
    private readonly string _accessSecret;
    private readonly string _deviceId;
    private readonly HttpClient _http;

    public TuyaUplink(string accessId, string accessSecret, string deviceId, HttpClient? http = null)
    {
        _accessId = accessId;
        _accessSecret = accessSecret;
        _deviceId = deviceId;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public string Name => "涂鸦云";
    public bool Enabled { get; private set; }

    public string? StatusNote { get; private set; }

    public Task<bool> StartAsync(CancellationToken ct = default)
    {
        // 三项凭据齐了才算启用
        Enabled = !string.IsNullOrWhiteSpace(_accessId)
                  && !string.IsNullOrWhiteSpace(_accessSecret)
                  && !string.IsNullOrWhiteSpace(_deviceId);

        StatusNote = Enabled
            ? "已配置（签名逻辑待接入）"
            : "缺少 AccessID / AccessSecret / DeviceID";

        return Task.FromResult(Enabled);
    }

    public async Task<bool> PushAsync(MessageRecord message, CancellationToken ct = default)
    {
        if (!Enabled) return false;

        // DP 定义（需在涂鸦控制台先建好对应的物模型）：
        //   1 = 消息类型（string）
        //   2 = 来源号码（string）
        //   3 = 内容（string）
        //   4 = 验证码（string）
        var properties = new
        {
            properties = new object[]
            {
                new { code = "message_kind", value = message.Kind.ToString().ToLowerInvariant() },
                new { code = "sender", value = message.Number },
                new { code = "content", value = message.Content },
                new { code = "verify_code", value = message.Code ?? "" }
            }
        };

        try
        {
            var json = JsonSerializer.Serialize(properties);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"https://openapi.tuyacn.com/v1.0/iot-03/devices/{_deviceId}/properties")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            // TODO: 需要补 tuya 签名头（t, sign, client_id, access_token）
            using var resp = await _http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public Task<bool> PushStatusAsync(UplinkStatus status, CancellationToken ct = default)
        => Task.FromResult(Enabled);

    public void Dispose() => _http.Dispose();
}

/// <summary>上行分发器：把一条消息同时推给多个适配器。</summary>
public sealed class UplinkDispatcher : IDisposable
{
    private readonly List<IUplink> _uplinks = new();

    public IReadOnlyList<IUplink> Uplinks => _uplinks;

    public void Add(IUplink uplink) => _uplinks.Add(uplink);

    public async Task StartAllAsync(CancellationToken ct = default)
    {
        foreach (var u in _uplinks)
        {
            try { await u.StartAsync(ct); }
            catch { /* 单个适配器启动失败不影响其他 */ }
        }
    }

    /// <summary>广播一条消息。任一成功即算成功。</summary>
    public async Task<bool> BroadcastAsync(MessageRecord message, CancellationToken ct = default)
    {
        var active = _uplinks.Where(u => u.Enabled).ToList();
        if (active.Count == 0) return false;

        var results = await Task.WhenAll(active.Select(async u =>
        {
            try { return await u.PushAsync(message, ct); }
            catch { return false; }
        }));

        return results.Any(r => r);
    }

    public async Task BroadcastStatusAsync(UplinkStatus status, CancellationToken ct = default)
    {
        var active = _uplinks.Where(u => u.Enabled).ToList();
        if (active.Count == 0) return;

        await Task.WhenAll(active.Select(async u =>
        {
            try { await u.PushStatusAsync(status, ct); }
            catch { /* 心跳失败忽略 */ }
        }));
    }

    public void Dispose()
    {
        foreach (var u in _uplinks)
        {
            try { u.Dispose(); } catch { /* 已释放 */ }
        }
        _uplinks.Clear();
    }
}
