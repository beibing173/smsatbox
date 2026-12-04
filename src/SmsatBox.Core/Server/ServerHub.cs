using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Server;

/// <summary>
/// 服务端聚合调度器。
///
/// 用户可能同时开多个出口：
///   · 本机存一份（永远有）
///   · 推自建服务端（家里 NAS）
///   · 推涂鸦云（远程看）
///   · 推企业微信机器人（告警）
///
/// 一条消息会同时推给所有启用的连接器，
/// 任一成功即算送达；全部失败才标记为失败。
///
/// 断线自动重连：每 60 秒检查一次，掉线的尝试重连。
/// </summary>
public sealed class ServerHub : IDisposable
{
    private readonly List<IServerConnector> _connectors = new();
    private readonly object _gate = new();
    private Timer? _healthTimer;
    private bool _disposed;

    /// <summary>任一连接器状态变化时触发。</summary>
    public event Action<IServerConnector>? StateChanged;

    /// <summary>推送完成时触发（成功/失败都有）。</summary>
    public event Action<MessagePayload, PushResult>? Pushed;

    public IReadOnlyList<IServerConnector> Connectors
    {
        get { lock (_gate) return _connectors.ToList(); }
    }

    /// <summary>已启用的连接器数量。</summary>
    public int ActiveCount
    {
        get { lock (_gate) return _connectors.Count(c => c.State == ServerState.Connected); }
    }

    public bool HasAny { get { lock (_gate) return _connectors.Count > 0; } }

    // ------------------------------------------------------------------ 管理

    /// <summary>按配置创建连接器。</summary>
    public IServerConnector? Add(ServerConfig config)
    {
        if (!config.Enabled) return null;

        IServerConnector? connector = config.Kind switch
        {
            ServerKind.SelfHosted => new SelfHostedConnector(config),
            ServerKind.Webhook => new WebhookConnector(config),
            ServerKind.Tuya => new TuyaConnector(config),
            _ => null
        };

        if (connector is null) return null;

        lock (_gate) _connectors.Add(connector);
        return connector;
    }

    /// <summary>按一批配置重建全部连接器。</summary>
    public async Task RebuildAsync(IEnumerable<ServerConfig> configs, CancellationToken ct = default)
    {
        await DisconnectAllAsync();

        lock (_gate) _connectors.Clear();

        foreach (var cfg in configs)
        {
            var c = Add(cfg);
            if (c is not null)
            {
                try { await c.ConnectAsync(ct); }
                catch { /* 单个失败不影响其他 */ }
                StateChanged?.Invoke(c);
            }
        }

        StartHealthCheck();
    }

    public async Task ConnectAllAsync(CancellationToken ct = default)
    {
        foreach (var c in Connectors)
        {
            try { await c.ConnectAsync(ct); }
            catch { }
            StateChanged?.Invoke(c);
        }

        StartHealthCheck();
    }

    public Task DisconnectAllAsync()
    {
        foreach (var c in Connectors)
        {
            try { c.Disconnect(); } catch { }
            StateChanged?.Invoke(c);
        }
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ 推送

    /// <summary>
    /// 广播一条消息到所有已连接的服务端。
    /// </summary>
    public async Task<bool> BroadcastAsync(MessagePayload payload, CancellationToken ct = default)
    {
        var active = Connectors.Where(c => c.State == ServerState.Connected).ToList();

        if (active.Count == 0)
        {
            // 没有服务端不算失败 —— 本机存储始终有效
            Pushed?.Invoke(payload, PushResult.Success());
            return true;
        }

        var results = await Task.WhenAll(active.Select(async c =>
        {
            try { return await c.PushMessageAsync(payload, ct); }
            catch (Exception ex) { return PushResult.Fail(ex.Message); }
        }));

        var anyOk = results.Any(r => r.Ok);

        Pushed?.Invoke(payload, anyOk
            ? PushResult.Success()
            : PushResult.Fail(results.FirstOrDefault(r => !r.Ok)?.Error ?? "全部失败"));

        foreach (var c in active) StateChanged?.Invoke(c);

        return anyOk;
    }

    /// <summary>广播状态心跳。</summary>
    public async Task BroadcastStatusAsync(StatusPayload payload, CancellationToken ct = default)
    {
        var active = Connectors.Where(c => c.State == ServerState.Connected).ToList();
        if (active.Count == 0) return;

        await Task.WhenAll(active.Select(async c =>
        {
            try { await c.PushStatusAsync(payload, ct); } catch { }
        }));
    }

    // ------------------------------------------------------------------ 健康检查

    /// <summary>
    /// 定期检查连接状态，掉线的自动重连。
    ///
    /// Windows 机器可能休眠、网络切换、服务端重启，
    /// 不主动重连的话会一直静默失败。
    /// </summary>
    private void StartHealthCheck()
    {
        if (_disposed) return;

        _healthTimer?.Dispose();
        _healthTimer = new Timer(async _ => await HealthTickAsync(), null,
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
    }

    private async Task HealthTickAsync()
    {
        if (_disposed) return;

        foreach (var c in Connectors)
        {
            if (c.State == ServerState.Connected) continue;

            try
            {
                var ok = await c.ConnectAsync();
                StateChanged?.Invoke(c);
                _ = ok;
            }
            catch
            {
                // 重连失败下轮再试
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _healthTimer?.Dispose();

        lock (_gate)
        {
            foreach (var c in _connectors)
            {
                try { c.Dispose(); } catch { }
            }
            _connectors.Clear();
        }
    }
}
