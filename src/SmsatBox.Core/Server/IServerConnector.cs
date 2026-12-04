using System.Collections.Generic;

namespace SmsatBox.Core.Server;

/// <summary>
/// 服务端接入类型。
/// </summary>
public enum ServerKind
{
    /// <summary>未配置。</summary>
    None = 0,
    /// <summary>自建 SMSATBOX 服务端（FastAPI）。</summary>
    SelfHosted,
    /// <summary>涂鸦云（IoT 开放平台）。</summary>
    Tuya,
    /// <summary>通用 Webhook（任意 HTTP 端点）。</summary>
    Webhook,
    /// <summary>MQTT Broker。</summary>
    Mqtt
}

/// <summary>
/// 服务端配置。
///
/// 设计原则：一套抽象，多种实现。
/// 用户可以选择「只本机用」「推自建服务端」「推涂鸦云」，
/// 也可以同时开多个（比如本机存一份，再推一份到云上）。
/// </summary>
public sealed class ServerConfig
{
    public ServerKind Kind { get; set; } = ServerKind.None;

    /// <summary>显示名，例如「家里服务器」「涂鸦」。</summary>
    public string Name { get; set; } = "";

    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }

    /// <summary>服务端地址（自建 / Webhook 用）。</summary>
    public string Url { get; set; } = "";

    /// <summary>鉴权 Token（自建服务端的 Device_Token）。</summary>
    public string Token { get; set; } = "";

    /// <summary>涂鸦 AccessID。</summary>
    public string AccessId { get; set; } = "";

    /// <summary>涂鸦 AccessSecret。</summary>
    public string AccessSecret { get; set; } = "";

    /// <summary>涂鸦设备 ID。</summary>
    public string TuyaDeviceId { get; set; } = "";

    /// <summary>涂鸦数据中心区域。默认中国区。</summary>
    public TuyaRegion TuyaRegion { get; set; } = TuyaRegion.China;

    /// <summary>
    /// 自定义涂鸦 Host（仅 TuyaRegion = Custom 时生效）。
    /// 用于私有云部署，或涂鸦新增了尚未内置的区域。
    /// </summary>
    public string TuyaCustomHost { get; set; } = "";

    /// <summary>MQTT 地址，如 tcp://broker:1883。</summary>
    public string MqttBroker { get; set; } = "";

    /// <summary>MQTT 主题前缀。</summary>
    public string MqttTopic { get; set; } = "";

    /// <summary>自定义请求头，每行 "Key: Value"。</summary>
    public string Headers { get; set; } = "";

    /// <summary>自动重试次数。</summary>
    public int RetryCount { get; set; } = 3;

    public override string ToString()
        => $"{Name}（{Kind}）{(Enabled ? "" : " [未启用]")}";
}

/// <summary>推送结果。</summary>
public sealed class PushResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public int StatusCode { get; init; }

    public static PushResult Success(int code = 200) => new() { Ok = true, StatusCode = code };
    public static PushResult Fail(string error, int code = 0) => new() { Ok = false, Error = error, StatusCode = code };
}

/// <summary>服务端连接状态。</summary>
public enum ServerState
{
    Disconnected = 0,
    Connecting,
    Connected,
    Error
}

/// <summary>
/// 服务端连接器的统一接口。
///
/// 每种实现只负责「怎么把数据送出去」，不管数据从哪来。
/// 这样以后加微信、钉钉、飞书、Telegram 都只是多一个实现。
/// </summary>
public interface IServerConnector : IDisposable
{
    ServerKind Kind { get; }
    string Name { get; }
    ServerState State { get; }

    /// <summary>最近一次错误。</summary>
    string? LastError { get; }

    /// <summary>成功推送次数。</summary>
    int SuccessCount { get; }

    /// <summary>失败推送次数。</summary>
    int FailCount { get; }

    /// <summary>建立连接 / 校验配置。</summary>
    Task<bool> ConnectAsync(CancellationToken ct = default);

    /// <summary>推送一条消息。</summary>
    Task<PushResult> PushMessageAsync(MessagePayload payload, CancellationToken ct = default);

    /// <summary>推送设备状态心跳。</summary>
    Task<PushResult> PushStatusAsync(StatusPayload payload, CancellationToken ct = default);

    /// <summary>断开。</summary>
    void Disconnect();
}

/// <summary>要推送的一条消息（与存储层解耦，方便序列化）。</summary>
public sealed class MessagePayload
{
    public string Kind { get; set; } = "sms";
    public string Number { get; set; } = "";
    public string? Contact { get; set; }
    public string? Carrier { get; set; }
    public string Content { get; set; } = "";
    public string? Code { get; set; }
    public string? CallOutcome { get; set; }
    public double? RingSeconds { get; set; }
    public string OccurredAt { get; set; } = "";
    public string? DeviceName { get; set; }
}

/// <summary>设备状态。</summary>
public sealed class StatusPayload
{
    public string? DeviceName { get; set; }
    public string? Model { get; set; }
    public string? Carrier { get; set; }
    public int SignalDbm { get; set; }
    public bool Online { get; set; }
    public bool VoiceAvailable { get; set; }
    public int TotalMessages { get; set; }
    public int MissedCalls { get; set; }
    public string At { get; set; } = "";
}
