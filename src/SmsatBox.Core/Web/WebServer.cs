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
/// ══════════════════════════════════════════════════════════════
///  为什么不用 HttpListener
/// ══════════════════════════════════════════════════════════════
///
/// HttpListener 在 Windows 上绑定 http://0.0.0.0:port/ 需要：
///   · 管理员权限
///   · 或者用 netsh http add urlacl 注册 URL ACL
///
/// 实测报 HttpListenerException 5（访问被拒），用户体验很差。
///
/// 这里用 TcpListener 手写最小 HTTP/1.1：
///   · 任何权限都能绑定端口
///   · 不依赖 ASP.NET Core（Core 保持轻量）
///   · Linux / Windows / Docker 都能跑
///
/// 只实现需要的部分：GET / POST、请求头、Content-Length 请求体。
/// 不实现 keep-alive、分块传输、HTTP/2 —— 这个场景不需要。
/// </summary>
public sealed class WebServer : IDisposable
{
    private readonly WebServerConfig _config;
    private readonly Func<WebDataProvider> _provider;

    private TcpListener? _listener;
    private Thread? _thread;
    private bool _running;
    private bool _disposed;

    private readonly Dictionary<string, DateTime> _sessions = new();
    private readonly object _gate = new();

    public event Action<string>? Log;

    public WebServer(WebServerConfig config, Func<WebDataProvider> provider)
    {
        _config = config;
        _provider = provider;
    }

    public bool IsRunning => _running;

    /// <summary>访问地址。</summary>
    public string Url
    {
        get
        {
            var host = _config.BindAddress is "0.0.0.0" or "*"
                ? GetLocalIp()
                : _config.BindAddress;
            return $"http://{host}:{_config.Port}";
        }
    }

    // ------------------------------------------------------------------ 启动

    public bool Start()
    {
        if (_running) return true;

        try
        {
            var addr = _config.BindAddress is "0.0.0.0" or "*"
                ? IPAddress.Any
                : IPAddress.Parse(_config.BindAddress);

            _listener = new TcpListener(addr, _config.Port);
            _listener.Start();

            _running = true;

            _thread = new Thread(Loop) { IsBackground = true, Name = "web" };
            _thread.Start();

            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"绑定 {_config.BindAddress}:{_config.Port} 失败：{ex.Message}");
            _listener = null;
            return false;
        }
    }

    public void Stop()
    {
        _running = false;

        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    // ------------------------------------------------------------------ 主循环

    private void Loop()
    {
        while (_running && _listener is not null)
        {
            TcpClient client;

            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch
            {
                if (!_running) return;
                Thread.Sleep(50);
                continue;
            }

            ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
        }
    }

    private void HandleClient(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 8000;
                client.SendTimeout = 8000;

                using var stream = client.GetStream();

                var req = ReadRequest(stream);
                if (req is null) return;

                Log?.Invoke($"{req.Method} {req.Path} ← {client.Client.RemoteEndPoint}");

                Route(stream, req);
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("请求异常：" + ex.Message);
        }
    }

    // ------------------------------------------------------------------ 路由

    private void Route(Stream stream, HttpRequest req)
    {
        var path = req.Path;

        // ---- 登录 ----
        if (path == "/login" && req.Method == "POST")
        {
            HandleLogin(stream, req);
            return;
        }

        // ---- 静态页面 ----
        if (path is "/" or "/index.html")
        {
            WriteHtml(stream, WebAssets.IndexHtml);
            return;
        }

        if (path == "/favicon.ico")
        {
            WriteText(stream, 204, "text/plain", "");
            return;
        }

        // ---- API ----
        if (path.StartsWith("/api/"))
        {
            if (!IsAuthorized(req))
            {
                WriteJson(stream, 401, new { error = "unauthorized" });
                return;
            }

            HandleApi(stream, req);
            return;
        }

        WriteJson(stream, 404, new { error = "not found" });
    }

    private void HandleLogin(Stream stream, HttpRequest req)
    {
        string code = req.Body;

        try
        {
            using var doc = JsonDocument.Parse(req.Body);
            if (doc.RootElement.TryGetProperty("code", out var c))
                code = c.GetString() ?? "";
        }
        catch
        {
            code = req.Body.Trim();
        }

        if (!string.IsNullOrEmpty(_config.AccessCode) && code != _config.AccessCode)
        {
            WriteJson(stream, 403, new { error = "口令错误" });
            return;
        }

        var token = Guid.NewGuid().ToString("N");

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            foreach (var k in _sessions.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList())
                _sessions.Remove(k);

            _sessions[token] = now.AddMinutes(_config.SessionMinutes);
        }

        WriteJson(stream, 200, new { ok = true, token });
    }

    private bool IsAuthorized(HttpRequest req)
    {
        if (string.IsNullOrEmpty(_config.AccessCode)) return true;

        var token = req.Header("x-token") ?? req.Query("token");
        if (string.IsNullOrEmpty(token)) return false;

        lock (_gate)
        {
            if (!_sessions.TryGetValue(token, out var exp)) return false;

            if (exp < DateTime.UtcNow)
            {
                _sessions.Remove(token);
                return false;
            }
            return true;
        }
    }

    private void HandleApi(Stream stream, HttpRequest req)
    {
        var data = _provider();

        switch (req.Path)
        {
            case "/api/status":
                WriteJson(stream, 200, new
                {
                    device = data.DeviceName,
                    model = data.Model,
                    carrier = data.Carrier,
                    signal = data.SignalDbm,
                    signalText = data.SignalText,
                    online = data.Online,
                    simState = data.SimStateText,
                    imsState = data.ImsStateText,
                    volte = data.VolteAvailable,
                    voice = data.VoiceAvailable,
                    total = data.TotalMessages,
                    unread = data.UnreadMessages,
                    missed = data.MissedCalls,
                    at = DateTimeOffset.Now.ToString("O")
                });
                return;

            case "/api/messages":
            {
                var limit = 100;
                if (int.TryParse(req.Query("limit"), out var l)) limit = Math.Clamp(l, 1, 500);

                var missedOnly = req.Query("missed") == "1";
                var unreadOnly = req.Query("unread") == "1";

                var items = data.GetMessages(limit, missedOnly, unreadOnly);
                WriteJson(stream, 200, new { items, count = items.Count });
                return;
            }

            case "/api/markread":
            {
                if (req.Method != "POST")
                {
                    WriteJson(stream, 405, new { error = "method not allowed" });
                    return;
                }

                if (long.TryParse(req.Query("id"), out var id) && id > 0)
                {
                    data.MarkRead(id);
                    WriteJson(stream, 200, new { ok = true });
                }
                else
                {
                    data.MarkAllRead();
                    WriteJson(stream, 200, new { ok = true, all = true });
                }
                return;
            }

            case "/api/send":
            {
                if (req.Method != "POST")
                {
                    WriteJson(stream, 405, new { error = "method not allowed" });
                    return;
                }

                try
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var number = doc.RootElement.GetProperty("number").GetString() ?? "";
                    var content = doc.RootElement.GetProperty("content").GetString() ?? "";

                    if (number.Length < 3 || content.Length == 0)
                    {
                        WriteJson(stream, 400, new { error = "号码或内容为空" });
                        return;
                    }

                    var (ok, err) = data.SendSms(number, content);
                    WriteJson(stream, ok ? 200 : 500, new { ok, error = err });
                }
                catch (Exception ex)
                {
                    WriteJson(stream, 400, new { error = ex.Message });
                }
                return;
            }

            default:
                WriteJson(stream, 404, new { error = "unknown api" });
                return;
        }
    }

    // ------------------------------------------------------------------ HTTP 解析

    /// <summary>解析出来的请求。</summary>
    private sealed class HttpRequest
    {
        public string Method { get; init; } = "GET";
        public string Path { get; init; } = "/";
        public string RawQuery { get; init; } = "";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string Body { get; init; } = "";

        public string? Header(string name)
            => Headers.TryGetValue(name, out var v) ? v : null;

        public string? Query(string name)
        {
            if (string.IsNullOrEmpty(RawQuery)) return null;

            foreach (var pair in RawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var i = pair.IndexOf('=');
                if (i < 0) continue;

                if (Uri.UnescapeDataString(pair[..i]) == name)
                    return Uri.UnescapeDataString(pair[(i + 1)..]);
            }
            return null;
        }
    }

    private static HttpRequest? ReadRequest(Stream stream)
    {
        // ---- 读头部（直到 \r\n\r\n）----
        var headBuf = new List<byte>(2048);
        var one = new byte[1];

        while (headBuf.Count < 16384)
        {
            if (stream.Read(one, 0, 1) <= 0) return null;
            headBuf.Add(one[0]);

            // 检测 \r\n\r\n
            var n = headBuf.Count;
            if (n >= 4 &&
                headBuf[n - 4] == (byte)'\r' && headBuf[n - 3] == (byte)'\n' &&
                headBuf[n - 2] == (byte)'\r' && headBuf[n - 1] == (byte)'\n')
                break;
        }

        var headText = Encoding.UTF8.GetString(headBuf.ToArray());
        var lines = headText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        // ---- 请求行 ----
        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;

        var method = parts[0].ToUpperInvariant();
        var target = parts[1];

        string path = target;
        string query = "";

        var qIdx = target.IndexOf('?');
        if (qIdx >= 0)
        {
            path = target[..qIdx];
            query = target[(qIdx + 1)..];
        }

        // ---- 头部 ----
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;

            var k = lines[i][..colon].Trim();
            var v = lines[i][(colon + 1)..].Trim();
            headers[k] = v;
        }

        // ---- 请求体 ----
        var body = "";
        if (headers.TryGetValue("Content-Length", out var lenText) &&
            int.TryParse(lenText, out var len) && len > 0 && len < 1_000_000)
        {
            var bodyBuf = new byte[len];
            var read = 0;

            while (read < len)
            {
                var n = stream.Read(bodyBuf, read, len - read);
                if (n <= 0) break;
                read += n;
            }

            body = Encoding.UTF8.GetString(bodyBuf, 0, read);
        }

        return new HttpRequest
        {
            Method = method,
            Path = path,
            RawQuery = query,
            Headers = headers,
            Body = body
        };
    }

    // ------------------------------------------------------------------ 响应

    private static void WriteHtml(Stream stream, string html)
        => WriteText(stream, 200, "text/html; charset=utf-8", html);

    private static void WriteJson(Stream stream, int status, object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        WriteText(stream, status, "application/json; charset=utf-8", json);
    }

    private static void WriteText(Stream stream, int status, string contentType, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);

        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(status).Append(' ').Append(ReasonOf(status)).Append("\r\n");
        head.Append("Content-Type: ").Append(contentType).Append("\r\n");
        head.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        head.Append("Cache-Control: no-store\r\n");
        head.Append("Connection: close\r\n");
        head.Append("\r\n");

        var headBytes = Encoding.ASCII.GetBytes(head.ToString());

        stream.Write(headBytes, 0, headBytes.Length);
        if (body.Length > 0) stream.Write(body, 0, body.Length);
        stream.Flush();
    }

    private static string ReasonOf(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        500 => "Internal Server Error",
        _ => "OK"
    };

    // ------------------------------------------------------------------ 工具

    /// <summary>取本机局域网 IP。</summary>
    public static string GetLocalIp()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("223.5.5.5", 53);
            if (s.LocalEndPoint is IPEndPoint ep) return ep.Address.ToString();
        }
        catch { }

        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            var ip = host.AddressList.FirstOrDefault(a =>
                a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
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
