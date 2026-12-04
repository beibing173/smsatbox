using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmsatBox.Core.Server;

/// <summary>
/// 涂鸦云连接器。
///
/// ══════════════════════════════════════════════════════════════
///  重要说明：涂鸦接入的真实形态
/// ══════════════════════════════════════════════════════════════
///
/// 涂鸦 IoT 平台的原生设备需要烧涂鸦固件、带 productKey/deviceSecret，
/// 是「设备 → 涂鸦云」的直连模型。一台 Windows 电脑不是涂鸦原生设备。
///
/// 正确做法是走涂鸦「云开发者 API」：
///   · 在涂鸦开发者控制台创建一个「智能设备」或「自定义物模型」
///   · 拿到 AccessID / AccessSecret
///   · 用云 API 的签名鉴权，把数据当作设备属性上报
///
/// 签名算法（涂鸦云 API v1.0）：
///   str = client_id + access_token + t + nonce_str + [body 的 SHA256]
///   拼上 AccessSecret 后做 HMAC-SHA256，转大写十六进制
///
/// 本实现包含：
///   · Token 获取与缓存（有效期 2 小时，提前 5 分钟刷新）
///   · 请求签名
///   · 属性上报（DP）
/// </summary>
public sealed class TuyaConnector : IServerConnector
{
    private readonly HttpClient _http;
    private readonly ServerConfig _config;

    private string? _accessToken;
    private DateTimeOffset _tokenExpireAt = DateTimeOffset.MinValue;

    public TuyaConnector(ServerConfig config, HttpClient? http = null)
    {
        _config = config;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>
    /// API 基础地址，按配置的区域解析。
    ///
    /// 这是涂鸦最容易踩的坑：AccessID 属于哪个数据中心，
    /// 就必须请求哪个域名，否则一直报鉴权失败。
    /// </summary>
    private string BaseUrl =>
        TuyaEndpoints.ResolveHost(_config.TuyaRegion, _config.TuyaCustomHost);

    public ServerKind Kind => ServerKind.Tuya;
    public string Name => string.IsNullOrWhiteSpace(_config.Name)
        ? $"涂鸦云（{TuyaEndpoints.NameOf(_config.TuyaRegion)}）"
        : _config.Name;

    public ServerState State { get; private set; } = ServerState.Disconnected;
    public string? LastError { get; private set; }
    public int SuccessCount { get; private set; }
    public int FailCount { get; private set; }

    /// <summary>当前使用的区域说明，便于排查。</summary>
    public string RegionInfo => $"{TuyaEndpoints.NameOf(_config.TuyaRegion)} · {BaseUrl}";

    /// <summary>配置是否齐全。</summary>
    private bool ConfigReady =>
        !string.IsNullOrWhiteSpace(_config.AccessId) &&
        !string.IsNullOrWhiteSpace(_config.AccessSecret) &&
        !string.IsNullOrWhiteSpace(_config.TuyaDeviceId);

    // ------------------------------------------------------------------ 连接

    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        if (!ConfigReady)
        {
            LastError = "缺少 AccessID / AccessSecret / 设备ID";
            State = ServerState.Error;
            return false;
        }

        State = ServerState.Connecting;

        var ok = await EnsureTokenAsync(ct);

        State = ok ? ServerState.Connected : ServerState.Error;
        return ok;
    }

    /// <summary>确保有可用 token（过期前 5 分钟刷新）。</summary>
    private async Task<bool> EnsureTokenAsync(CancellationToken ct)
    {
        if (_accessToken is not null && DateTimeOffset.Now < _tokenExpireAt.AddMinutes(-5))
            return true;

        try
        {
            var path = "/v1.0/token?grant_type=1";
            var sign = Sign("GET", path, "");

            using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
            req.Headers.TryAddWithoutValidation("client_id", _config.AccessId);
            req.Headers.TryAddWithoutValidation("sign", sign);
            req.Headers.TryAddWithoutValidation("t", _lastT);
            req.Headers.TryAddWithoutValidation("sign_method", "HMAC-SHA256");

            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!root.TryGetProperty("success", out var okEl) || !okEl.GetBoolean())
            {
                LastError = root.TryGetProperty("msg", out var msg) ? msg.GetString() : "获取 token 失败";
                return false;
            }

            var result = root.GetProperty("result");
            _accessToken = result.GetProperty("access_token").GetString();

            var expireSec = result.TryGetProperty("expire_time", out var exp)
                ? exp.GetInt32() : 7200;

            _tokenExpireAt = DateTimeOffset.Now.AddSeconds(expireSec);
            LastError = null;
            return !string.IsNullOrEmpty(_accessToken);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    // ------------------------------------------------------------------ 签名

    private string _lastT = "";

    /// <summary>
    /// 涂鸦云 API 签名（2021-06-30 后的新版算法）。
    ///
    /// ══════════════════════════════════════════════════════════════
    ///  这里踩过坑，必须按官方多行结构来
    /// ══════════════════════════════════════════════════════════════
    ///
    /// 错误做法（会一直返回 1004 sign invalid）：
    ///     sign = HMAC(client_id + t, secret)
    ///
    /// 正确做法分两步：
    ///
    /// 1) 构造 stringToSign（多行，\n 分隔）：
    ///        HTTPMethod
    ///        ContentSHA256          ← 请求体的 SHA256 小写十六进制；GET 时为空串的 SHA256
    ///        [自定义签名头]          ← 可空，没有就是空行
    ///        URL                    ← 含查询串的路径
    ///
    /// 2) 拼最终串再签名：
    ///        str = client_id + [access_token] + t + nonce + stringToSign
    ///        sign = HMAC-SHA256(str, secret) 转大写
    ///
    /// 取 token 时还没有 access_token，所以那段为空。
    /// </summary>
    private string Sign(string method, string path, string body)
    {
        var t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        _lastT = t;

        // 1) stringToSign
        var contentHash = string.IsNullOrEmpty(body)
            ? Sha256Hex("")
            : Sha256Hex(body);

        var stringToSign = method + "\n" + contentHash + "\n\n" + path;

        // 2) str = client_id + access_token + t + nonce + stringToSign
        var str = (_config.AccessId ?? "")
                  + (_accessToken ?? "")
                  + t
                  + ""                    // nonce 可为空
                  + stringToSign;

        return HmacUpper(str, _config.AccessSecret ?? "");
    }

    /// <summary>SHA256，小写十六进制。</summary>
    private static string Sha256Hex(string s)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    /// <summary>HMAC-SHA256，转大写。</summary>
    private static string HmacUpper(string s, string key)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(s))).ToUpperInvariant();
    }

    // ------------------------------------------------------------------ 推送

    public async Task<PushResult> PushMessageAsync(MessagePayload p, CancellationToken ct = default)
    {
        if (!ConfigReady) return PushResult.Fail("涂鸦配置不完整");

        if (!await EnsureTokenAsync(ct))
            return PushResult.Fail(LastError ?? "token 不可用");

        try
        {
            var path = $"/v1.0/iot-03/devices/{_config.TuyaDeviceId}/properties";

            // 物模型 DP 需在涂鸦控制台预先创建
            var body = JsonSerializer.Serialize(new
            {
                properties = new object[]
                {
                    new { code = "message_kind", value = p.Kind },
                    new { code = "sender", value = p.Number },
                    new { code = "content", value = p.Content },
                    new { code = "verify_code", value = p.Code ?? "" }
                }
            });

            var sign = Sign("POST", path, body);

            using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };

            req.Headers.TryAddWithoutValidation("client_id", _config.AccessId);
            req.Headers.TryAddWithoutValidation("access_token", _accessToken);
            req.Headers.TryAddWithoutValidation("sign", sign);
            req.Headers.TryAddWithoutValidation("t", _lastT);
            req.Headers.TryAddWithoutValidation("sign_method", "HMAC-SHA256");

            using var resp = await _http.SendAsync(req, ct);
            var respBody = await resp.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(respBody);
            var success = doc.RootElement.TryGetProperty("success", out var ok) && ok.GetBoolean();

            if (success)
            {
                SuccessCount++;
                State = ServerState.Connected;
                LastError = null;
                return PushResult.Success((int)resp.StatusCode);
            }

            FailCount++;
            LastError = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "上报失败";
            State = ServerState.Error;
            return PushResult.Fail(LastError ?? "上报失败", (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            FailCount++;
            LastError = ex.Message;
            State = ServerState.Error;
            return PushResult.Fail(ex.Message);
        }
    }

    public Task<PushResult> PushStatusAsync(StatusPayload p, CancellationToken ct = default)
    {
        // 涂鸦物模型里可以再加「在线」「信号」等 DP，这里先只报消息
        // 保持简单：状态心跳不单独推送，避免物模型过于复杂
        return Task.FromResult(PushResult.Success());
    }

    public void Disconnect()
    {
        _accessToken = null;
        _tokenExpireAt = DateTimeOffset.MinValue;
        State = ServerState.Disconnected;
    }

    public void Dispose() => _http.Dispose();
}
