using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmsatBox.Core.Server;

/// <summary>HTTP 连接器的公共部分。</summary>
public abstract class HttpConnectorBase : IServerConnector
{
    protected readonly HttpClient Http;
    protected readonly ServerConfig Config;

    protected HttpConnectorBase(ServerConfig config, HttpClient? http = null)
    {
        Config = config;
        Http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    public abstract ServerKind Kind { get; }
    public virtual string Name => string.IsNullOrWhiteSpace(Config.Name) ? Kind.ToString() : Config.Name;

    public ServerState State { get; protected set; } = ServerState.Disconnected;
    public string? LastError { get; protected set; }
    public int SuccessCount { get; protected set; }
    public int FailCount { get; protected set; }

    public abstract Task<bool> ConnectAsync(CancellationToken ct = default);
    public abstract Task<PushResult> PushMessageAsync(MessagePayload payload, CancellationToken ct = default);
    public abstract Task<PushResult> PushStatusAsync(StatusPayload payload, CancellationToken ct = default);

    public virtual void Disconnect() => State = ServerState.Disconnected;

    /// <summary>解析自定义头。</summary>
    protected Dictionary<string, string> ParseHeaders()
    {
        var map = new Dictionary<string, string>();
        foreach (var line in (Config.Headers ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            map[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        return map;
    }

    /// <summary>POST JSON，带重试。</summary>
    protected async Task<PushResult> PostJsonAsync(
        string url,
        object payload,
        Dictionary<string, string>? headers = null,
        CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(payload);
        var attempts = Math.Max(1, Config.RetryCount);
        PushResult last = PushResult.Fail("未执行");

        for (var i = 0; i < attempts; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };

                foreach (var (k, v) in headers ?? ParseHeaders())
                    req.Headers.TryAddWithoutValidation(k, v);

                using var resp = await Http.SendAsync(req, ct);
                var code = (int)resp.StatusCode;

                if (resp.IsSuccessStatusCode)
                {
                    SuccessCount++;
                    LastError = null;
                    State = ServerState.Connected;
                    return PushResult.Success(code);
                }

                last = PushResult.Fail($"HTTP {code}", code);

                // 4xx 不重试（参数或鉴权问题，重试也没用）
                if (code is >= 400 and < 500) break;
            }
            catch (TaskCanceledException)
            {
                last = PushResult.Fail("超时");
            }
            catch (Exception ex)
            {
                last = PushResult.Fail(ex.Message);
            }

            if (i < attempts - 1) await Task.Delay(500 * (i + 1), ct);
        }

        FailCount++;
        LastError = last.Error;
        State = ServerState.Error;
        return last;
    }

    public virtual void Dispose() => Http.Dispose();
}

/// <summary>
/// 自建 SMSATBOX 服务端连接器。
///
/// 对应仓库里的 server/（FastAPI）。
/// 走设备侧接口：POST {base}/api/v1/device/messages
/// 鉴权用 X-Device-Token。
/// </summary>
public sealed class SelfHostedConnector : HttpConnectorBase
{
    public SelfHostedConnector(ServerConfig config, HttpClient? http = null) : base(config, http) { }

    public override ServerKind Kind => ServerKind.SelfHosted;

    private string BaseUrl
    {
        get
        {
            var u = (Config.Url ?? "").TrimEnd('/');
            if (u.Length == 0) return "";

            // 允许用户只填 http://host:8080，自动补 /api/v1
            if (!u.Contains("/api/")) u += "/api/v1";
            return u;
        }
    }

    public override async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            LastError = "服务端地址为空";
            State = ServerState.Error;
            return false;
        }

        State = ServerState.Connecting;

        try
        {
            // 用健康检查确认可达
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/version");
            req.Headers.TryAddWithoutValidation("X-Device-Token", Config.Token ?? "");

            using var resp = await Http.SendAsync(req, ct);

            if (resp.IsSuccessStatusCode)
            {
                State = ServerState.Connected;
                LastError = null;
                return true;
            }

            // 有些版本没有 /version，只要不是连不上就算 OK
            if ((int)resp.StatusCode is 404 or 401)
            {
                State = ServerState.Connected;
                return true;
            }

            LastError = $"HTTP {(int)resp.StatusCode}";
            State = ServerState.Error;
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            State = ServerState.Error;
            return false;
        }
    }

    public override Task<PushResult> PushMessageAsync(MessagePayload p, CancellationToken ct = default)
    {
        var headers = ParseHeaders();
        headers["X-Device-Token"] = Config.Token ?? "";

        var body = new
        {
            kind = p.Kind,
            slot_index = 1,
            sender = p.Number,
            content = string.IsNullOrEmpty(p.Content) ? (p.CallOutcome ?? "") : p.Content,
            received_at = p.OccurredAt
        };

        return PostJsonAsync($"{BaseUrl}/device/messages", body, headers, ct);
    }

    public override Task<PushResult> PushStatusAsync(StatusPayload p, CancellationToken ct = default)
    {
        var headers = ParseHeaders();
        headers["X-Device-Token"] = Config.Token ?? "";

        var body = new
        {
            firmware_version = "2.4",
            local_ip = "",
            net_mode = "4g",
            slots = new[]
            {
                new
                {
                    slot_index = 1,
                    phone_number = (string?)null,
                    carrier = p.Carrier,
                    signal_dbm = p.SignalDbm,
                    registered = p.Online
                }
            }
        };

        return PostJsonAsync($"{BaseUrl}/device/report", body, headers, ct);
    }
}

/// <summary>
/// 通用 Webhook 连接器。
///
/// 最简单的形式：把消息 JSON POST 到指定 URL。
/// 可以接企业微信机器人、钉钉、飞书、IFTTT、Node-RED 等。
/// </summary>
public sealed class WebhookConnector : HttpConnectorBase
{
    public WebhookConnector(ServerConfig config, HttpClient? http = null) : base(config, http) { }

    public override ServerKind Kind => ServerKind.Webhook;

    public override Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        var ok = Uri.TryCreate(Config.Url, UriKind.Absolute, out _);
        State = ok ? ServerState.Connected : ServerState.Error;
        if (!ok) LastError = "URL 格式无效";
        return Task.FromResult(ok);
    }

    public override Task<PushResult> PushMessageAsync(MessagePayload p, CancellationToken ct = default)
        => PostJsonAsync(Config.Url, p, null, ct);

    public override Task<PushResult> PushStatusAsync(StatusPayload p, CancellationToken ct = default)
        => PostJsonAsync(Config.Url, new { type = "status_stub", data = p }, null, ct);
}
