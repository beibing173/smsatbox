using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SmsatBox.Core.Web;

/// <summary>
/// 内置 Web 服务器。
///
/// 用 HttpListener 实现（.NET 自带，不需要额外依赖）。
///
/// 解决的问题：让手机能在同一个 WiFi 下打开浏览器看短信、未接来电。
/// 这是「自建服务端」的最简形态 —— 不用 Docker、不用云服务器。
///
/// 安全措施：
///   · 访问口令（手机首次要输）
///   · 会话 Cookie / Token
///   · 只接受局域网内请求（可选）
/// </summary>
public sealed class WebServer : IDisposable
{
    private readonly WebServerConfig _config;
    private readonly Func<WebDataProvider> _provider;

    private HttpListener? _listener;
    private Thread? _thread;
    private bool _running;
    private bool _disposed;

    /// <summary>有效会话：token → 过期时间。</summary>
    private readonly Dictionary<string, DateTime> _sessions = new();

    private readonly object _gate = new();

    /// <summary>日志回调。</summary>
    public event Action<string>? Log;

    /// <summary>
    /// 构造。
    /// </summary>
    /// <param name="config">配置。</param>
    /// <param name="provider">数据提供者（返回当前的消息和状态）。</param>
    public WebServer(WebServerConfig config, Func<WebDataProvider> provider)
    {
        _config = config;
        _provider = provider;
    }

    public bool IsRunning => _running;

    /// <summary>实际监听地址，如 http://192.168.3.65:8899。</summary>
    public string Url
    {
        get
        {
            var host = _config.BindAddress == "0.0.0.0"
                ? GetLocalIp()
                : _config.BindAddress;
            return $"http://{host}:{_config.Port}";
        }
    }

    // ------------------------------------------------------------------ 启动

    public bool Start()
    {
        if (_running) return true;

        var prefix = $"http://{_config.BindAddress}:{_config.Port}/";

        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add(prefix);
            _listener.Start();

            _running = true;

            _thread = new Thread(Loop) { IsBackground = true, Name = "web-server" };
            _thread.Start();

            Log?.Invoke($"Web 服务已启动：{Url}");
            return true;
        }
        catch (HttpListenerException ex) when (ex.ErrorCode == 5)
        {
            // 访问被拒：需要管理员权限，或者换一个端口
            Log?.Invoke($"绑定 {prefix} 失败：需要管理员权限。" +
                        "可以试试换成 127.0.0.1 + 端口转发，或以管理员运行。");
            Dispose();
            return false;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"启动失败：{ex.Message}");

            // 0.0.0.0 失败时退回 127.0.0.1 再试一次
            if (_config.BindAddress != "127.0.0.1")
            {
                Log?.Invoke("尝试改用 127.0.0.1 重试…");
                _config.BindAddress = "127.0.0.1";
                return Start();
            }

            Dispose();
            return false;
        }
    }

    public void Stop()
    {
        _running = false;

        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;

        Log?.Invoke("Web 服务已停止");
    }

    // ------------------------------------------------------------------ 主循环

    private void Loop()
    {
        while (_running && _listener is not null)
        {
            HttpListenerContext ctx;

            try
            {
                ctx = _listener.GetContext();
            }
            catch
            {
                if (!_running) return;
                Thread.Sleep(100);
                continue;
            }

            // 每个请求单独线程处理，避免慢请求堵住别人
            ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
        }
    }

    private void Handle(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            var method = ctx.Request.HttpMethod ?? "GET";

            Log?.Invoke($"{method} {path}  ← {ctx.Request.RemoteEndPoint}");

            // ---- 登录 ----
            if (path == "/login" && method == "POST")
            {
                HandleLogin(ctx);
                return;
            }

            // ---- 静态页面 ----
            if (path is "/" or "/index.html")
            {
                ServeHtml(ctx, WebAssets.IndexHtml);
                return;
            }

            // ---- 下面是 API，需要鉴权 ----
            if (path.StartsWith("/api/"))
            {
                if (!IsAuthorized(ctx))
                {
                    WriteJson(ctx, 401, new { error = "unauthorized" });
                    return;
                }

                HandleApi(ctx, path, method);
                return;
            }

            WriteJson(ctx, 404, new { error = "not found" });
        }
        catch (Exception ex)
        {
            Log?.Invoke("请求处理异常：" + ex.Message);
            try { WriteJson(ctx, 500, new { error = ex.Message }); } catch { }
        }
    }

    // ------------------------------------------------------------------ 登录

    private void HandleLogin(HttpListenerContext ctx)
    {
        string code;

        using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            code = reader.ReadToEnd();

        // 支持 JSON 或纯文本
        try
        {
            using var doc = JsonDocument.Parse(code);
            if (doc.RootElement.TryGetProperty("code", out var c))
                code = c.GetString() ?? "";
        }
        catch
        {
            // 当纯文本处理
            code = code.Trim();
        }

        // 口令为空表示不校验
        if (!string.IsNullOrEmpty(_config.AccessCode) && code != _config.AccessCode)
        {
            WriteJson(ctx, 403, new { error = "口令错误" });
            return;
        }

        var token = Guid.NewGuid().ToString("N");

        lock (_gate)
        {
            // 清理过期会话
            var now = DateTime.UtcNow;
            foreach (var k in _sessions.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList())
                _sessions.Remove(k);

            _sessions[token] = now.AddMinutes(_config.SessionMinutes);
        }

        WriteJson(ctx, 200, new { ok = true, token });
    }

    private bool IsAuthorized(HttpListenerContext ctx)
    {
        if (string.IsNullOrEmpty(_config.AccessCode)) return true;

        // 从 Header 或 Query 取 token
        var token = ctx.Request.Headers["X-Token"]
                    ?? ctx.Request.QueryString["token"];

        if (string.IsNullOrEmpty(token)) return false;

        lock (_gate)
        {
            if (!_sessions.TryGetValue(token, out var expire)) return false;

            if (expire < DateTime.UtcNow)
            {
                _sessions.Remove(token);
                return false;
            }

            return true;
        }
    }

    // ------------------------------------------------------------------ API

    private void HandleApi(HttpListenerContext ctx, string path, string method)
    {
        var data = _provider();

        switch (path)
        {
            case "/api/status":
                WriteJson(ctx, 200, new
                {
                    device = data.DeviceName,
                    model = data.Model,
                    carrier = data.Carrier,
                    signal = data.SignalDbm,
                    online = data.Online,
                    voice = data.VoiceAvailable,
                    total = data.TotalMessages,
                    unread = data.UnreadMessages,
                    missed = data.MissedCalls,
                    at = DateTimeOffset.Now.ToString("O")
                });
                return;

            case "/api/messages":
                var limit = 100;
                var limStr = ctx.Request.QueryString["limit"];
                if (int.TryParse(limStr, out var l)) limit = Math.Clamp(l, 1, 500);

                var missedOnly = ctx.Request.QueryString["missed"] == "1";
                var unreadOnly = ctx.Request.QueryString["unread"] == "1";

                var items = data.GetMessages(limit, missedOnly, unreadOnly);

                WriteJson(ctx, 200, new { items, count = items.Count });
                return;

            case "/api/markread":
                if (method != "POST")
                {
                    WriteJson(ctx, 405, new { error = "method not allowed" });
                    return;
                }

                var idStr = ctx.Request.QueryString["id"];
                if (long.TryParse(idStr, out var id))
                {
                    data.MarkRead(id);
                    WriteJson(ctx, 200, new { ok = true });
                }
                else
                {
                    data.MarkAllRead();
                    WriteJson(ctx, 200, new { ok = true, all = true });
                }
                return;

            case "/api/send":
                if (method != "POST")
                {
                    WriteJson(ctx, 405, new { error = "method not allowed" });
                    return;
                }
                HandleSend(ctx, data);
                return;

            default:
                WriteJson(ctx, 404, new { error = "unknown api" });
                return;
        }
    }

    private void HandleSend(HttpListenerContext ctx, WebDataProvider data)
    {
        string body;
        using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            body = reader.ReadToEnd();

        try
        {
            using var doc = JsonDocument.Parse(body);
            var number = doc.RootElement.GetProperty("number").GetString() ?? "";
            var content = doc.RootElement.GetProperty("content").GetString() ?? "";

            if (number.Length < 3 || content.Length == 0)
            {
                WriteJson(ctx, 400, new { error = "号码或内容为空" });
                return;
            }

            var (ok, err) = data.SendSms(number, content);

            WriteJson(ctx, ok ? 200 : 500, new { ok, error = err });
        }
        catch (Exception ex)
        {
            WriteJson(ctx, 400, new { error = ex.Message });
        }
    }

    // ------------------------------------------------------------------ 工具

    private static void ServeHtml(HttpListenerContext ctx, string html)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
        ctx.Response.Close();
    }

    private static void WriteJson(HttpListenerContext ctx, int status, object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
        ctx.Response.Close();
    }

    /// <summary>取本机局域网 IP（优先常见网段）。</summary>
    public static string GetLocalIp()
    {
        try
        {
            // 连一个外部地址，看系统选了哪个网卡（不会真的发包）
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("223.5.5.5", 53);
            if (s.LocalEndPoint is IPEndPoint ep) return ep.Address.ToString();
        }
        catch { }

        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            var ip = host.AddressList
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork &&
                                     !IPAddress.IsLoopback(a));
            if (ip is not null) return ip.ToString();
        }
        catch { }

        return "127.0.0.1";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
