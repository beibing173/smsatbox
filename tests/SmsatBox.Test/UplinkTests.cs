using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SmsatBox.Core.Storage;
using SmsatBox.Core.Uplink;

namespace SmsatBox.Test;

/// <summary>
/// 上行适配器测试：起一个裸 TCP HTTP 服务器，验证真的能推出去。
///
/// 不用 HttpListener —— 它在受限账户下需要 URL ACL 注册，
/// 会直接抛「句柄无效」。这里用 TcpListener 手写最小 HTTP 响���，到处都能跑。
/// </summary>
internal static class UplinkTests
{
    public static void Run(Action<string, bool, string?> check, Action<string> section)
    {
        section("上行推送：Webhook");

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var url = $"http://127.0.0.1:{port}/hook";

        var received = new List<string>();
        var payloads = new List<JsonElement>();
        var stop = false;

        var server = new Thread(() =>
        {
            while (!stop)
            {
                try
                {
                    using var client = listener.AcceptTcpClient();
                    client.ReceiveTimeout = 2000;

                    using var stream = client.GetStream();

                    // 读 HTTP 头
                    var headerBuf = new StringBuilder();
                    var one = new byte[1];
                    while (headerBuf.Length < 8192 &&
                           !headerBuf.ToString().EndsWith("\r\n\r\n"))
                    {
                        if (stream.Read(one, 0, 1) <= 0) break;
                        headerBuf.Append((char)one[0]);
                    }

                    var headers = headerBuf.ToString();
                    var contentLength = 0;
                    foreach (var line in headers.Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line[15..].Trim(), out contentLength);
                    }

                    // 读 body
                    var body = new byte[contentLength];
                    var read = 0;
                    while (read < contentLength)
                    {
                        var n = stream.Read(body, read, contentLength - read);
                        if (n <= 0) break;
                        read += n;
                    }

                    var text = Encoding.UTF8.GetString(body, 0, read);
                    lock (received)
                    {
                        received.Add(text);
                        try { payloads.Add(JsonDocument.Parse(text).RootElement.Clone()); }
                        catch { /* 非 JSON 忽略 */ }
                    }

                    var resp = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");
                    stream.Write(resp, 0, resp.Length);
                    stream.Flush();
                }
                catch
                {
                    if (stop) return;
                    Thread.Sleep(10);
                }
            }
        })
        { IsBackground = true, Name = "test-http" };

        server.Start();

        try
        {
            var uplink = new WebhookUplink(url);
            check("Webhook 启动", uplink.StartAsync().GetAwaiter().GetResult(), null);

            var sms = new MessageRecord
            {
                Kind = MessageKind.Sms,
                Number = "13800138000",
                ContactName = "张三",
                CarrierBrand = "移动",
                Content = "验证码123456",
                Code = "123456",
                OccurredAt = DateTimeOffset.Now
            };

            check("短信推送成功", uplink.PushAsync(sms).GetAwaiter().GetResult(), uplink.Stats.LastError);
            WaitServer(received, 1);

            check("服务器确实收到", received.Count >= 1, $"收到 {received.Count} 次");

            if (payloads.Count > 0)
            {
                var p = payloads[0];
                check("推送含号码", GetStr(p, "number") == "13800138000", GetStr(p, "number"));
                check("推送含验证码", GetStr(p, "code") == "123456", GetStr(p, "code"));
                check("推送含联系人", GetStr(p, "contact") == "张三", GetStr(p, "contact"));
                check("推送含运营商", GetStr(p, "carrier") == "移动", GetStr(p, "carrier"));
            }

            // ---- 未接来电 ----
            received.Clear();
            payloads.Clear();

            var call = new MessageRecord
            {
                Kind = MessageKind.Call,
                Number = "13900139000",
                Content = "未接来电",
                CallOutcome = "Missed",
                RingSeconds = 5.2,
                OccurredAt = DateTimeOffset.Now
            };

            check("来电推送成功", uplink.PushAsync(call).GetAwaiter().GetResult(), null);
            WaitServer(received, 1);

            if (payloads.Count > 0)
            {
                var p = payloads[0];
                check("通话类型正确", GetStr(p, "kind") == "call", GetStr(p, "kind"));
                check("通话结局正确", GetStr(p, "outcome") == "Missed", GetStr(p, "outcome"));
            }

            // ---- 状态心跳 ----
            received.Clear();
            check("状态推送成功", uplink.PushStatusAsync(new UplinkStatus
            {
                DeviceName = "SMSATBOX",
                Carrier = "中国移动",
                SignalDbm = -63,
                Online = true,
                VoiceAvailable = false
            }).GetAwaiter().GetResult(), null);

            WaitServer(received, 1);
            check("状态到达服务器", received.Count >= 1, $"收到 {received.Count} 次");

            uplink.Dispose();

            // ---- 分发器 ----
            received.Clear();
            payloads.Clear();

            using var dispatcher = new UplinkDispatcher();
            dispatcher.Add(new WebhookUplink(url));
            dispatcher.Add(new WebhookUplink(url));
            dispatcher.StartAllAsync().GetAwaiter().GetResult();

            check("分发器广播成功", dispatcher.BroadcastAsync(sms).GetAwaiter().GetResult(), null);
            WaitServer(received, 2);
            check("两个适配器各推一次", received.Count >= 2, $"收到 {received.Count} 次");

            // ---- 关闭的地址应失败 ----
            var bad = new WebhookUplink("http://127.0.0.1:1/none");
            bad.StartAsync().GetAwaiter().GetResult();
            check("推不通时返回失败", !bad.PushAsync(sms).GetAwaiter().GetResult(), null);
            bad.Dispose();
        }
        finally
        {
            stop = true;
            try { listener.Stop(); } catch { /* 已停止 */ }
        }
    }

    private static string? GetStr(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) ? v.ToString() : null;

    private static void WaitServer(List<string> list, int expected)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 4000)
        {
            lock (list) { if (list.Count >= expected) return; }
            Thread.Sleep(20);
        }
    }
}

