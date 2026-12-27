using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SmsatBox.Core.App;
using SmsatBox.Core.Server;
using SmsatBox.Core.Storage;

namespace SmsatBox.DesktopHost;

internal sealed class DesktopHost : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ProjectUrl = "https://github.com/beibing173/smsatbox";
    private const string ReleaseApi = "https://api.github.com/repos/beibing173/smsatbox/releases/latest";
    private readonly SmsatBoxService service;
    private string status = "正在等待设备";

    private DesktopHost(AppSettings settings)
    {
        service = new SmsatBoxService(settings);
        service.StatusText += message => Volatile.Write(ref status, message);
        if (settings.WebEnabled && !service.StartWeb(out var error))
            status = error ?? "局域网服务启动失败";
    }

    private static async Task<int> Main(string[] args)
    {
        if (!args.SequenceEqual(new[] { "--stdio" }) &&
            !(args.Length == 3 && args[0] == "--stdio" && args[1] == "--data-dir"))
            return 2;

        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        // Keep protocol output independent of any logging in Core.
        var output = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            var settings = args.Length == 3
                ? LoadFromDirectory(args[2])
                : SmsatBoxService.LoadSettings();
            using var host = new DesktopHost(settings);
            while (await Console.In.ReadLineAsync() is { } line)
            {
                int? id = null;
                try
                {
                    using var request = JsonDocument.Parse(line);
                    var root = request.RootElement;
                    id = root.GetProperty("id").GetInt32();
                    var command = root.GetProperty("command").GetString();
                    var payload = root.GetProperty("payload");
                    var data = await host.HandleAsync(command, payload);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new { id, data }, Json));
                }
                catch (Exception ex)
                {
                    await output.WriteLineAsync(JsonSerializer.Serialize(new { id, error = ex.Message }, Json));
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static AppSettings LoadFromDirectory(string directory)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        var settings = File.Exists(path)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()
            : new AppSettings();
        settings.DatabasePath = Path.Combine(directory, "smsatbox.db");
        return settings;
    }

    private async Task<object?> HandleAsync(string? command, JsonElement payload)
    {
        var settings = service.Settings;
        switch (command)
        {
            case "snapshot":
                return new
                {
                    status = Volatile.Read(ref status),
                    online = service.IsOnline,
                    device = service.BuildDeviceInfo(),
                    stats = service.GetStats(),
                    settings.DeviceName,
                    settings.ThemeMode,
                    webUrl = service.WebUrl
                };
            case "messages":
                return service.GetMessages(500).Where(message => message.Kind != MessageKind.Call);
            case "calls":
                return service.GetCalls(500, missedOnly: payload.GetProperty("missedOnly").GetBoolean());
            case "contacts":
                return service.Contacts.All.Select(contact => new
                {
                    contact.Name,
                    contact.Number,
                    contact.Group,
                    carrier = SmsatBox.Core.Modem.NumberBrandLookup.Recognize(contact.Number).ShortName
                }).ToList();
            case "settings":
                return new
                {
                    databasePath = service.Store.DatabasePath,
                    settings.DeviceName,
                    settings.ThemeMode,
                    settings.WebEnabled,
                    settings.WebPort,
                    settings.WebBind,
                    settings.WebAccessCode,
                    webUrl = service.WebUrl,
                    settings.Servers,
                    connectedServers = service.ServerHub.ActiveCount
                };
            case "connect":
                return service.IsOnline || service.Start();
            case "refreshDevice":
                service.Refresh();
                return null;
            case "scan":
                return service.ScanNetworks() ?? throw new InvalidOperationException("设备未连接，无法扫描网络");
            case "recoverVoice":
                return service.Modem?.Detector.RecoverIfSmsOnly(30) ?? false;
            case "esim":
                return service.DetectEuicc();
            case "send":
                var number = ReadString(payload, "number").Trim();
                var message = ReadString(payload, "message");
                ValidateNumber(number);
                if (string.IsNullOrWhiteSpace(message))
                    throw new ArgumentException("短信内容不能为空");
                if (!service.SendSms(number, message, out var error))
                    throw new InvalidOperationException(error ?? "发送失败");
                return null;
            case "dial":
                var target = ReadString(payload, "number");
                ValidateNumber(target);
                if (service.Snapshot?.CanMakeVoiceCall != true)
                    throw new InvalidOperationException("当前 SIM 卡无法拨打语音电话");
                if (service.Modem?.Dial(target) != true)
                    throw new InvalidOperationException("回拨失败");
                return null;
            case "hangUp":
                if (!service.HangUp()) throw new InvalidOperationException("挂断失败");
                return null;
            case "markRead":
                service.MarkRead(payload.GetProperty("id").GetInt64());
                return null;
            case "markAllRead":
                service.MarkAllRead();
                return null;
            case "clearCalls":
                return service.ClearCallHistory();
            case "exportCsv":
                return ExportCsv(ReadString(payload, "path"));
            case "exportCsvWithDialog":
                var destination = WindowsFileDialog.SelectCsvDestination();
                return destination is null ? null : ExportCsv(destination);
            case "saveGeneral":
                var name = ReadString(payload, "deviceName").Trim();
                var theme = payload.GetProperty("themeMode").GetInt32();
                if (!Enum.IsDefined((ThemeModeChoice)theme))
                    throw new ArgumentException("无效的主题模式");
                settings.DeviceName = name.Length == 0 ? "SMSATBOX" : name;
                settings.ThemeMode = (ThemeModeChoice)theme;
                service.SaveSettings();
                return null;
            case "saveWeb":
                SaveWeb(payload);
                return null;
            case "openWeb":
                if (service.WebUrl is not { } url)
                    throw new InvalidOperationException("局域网服务尚未启动");
                OpenUrl(url);
                return null;
            case "openProject":
                OpenUrl(ProjectUrl);
                return null;
            case "openUi":
                OpenUrl("https://github.com/chen08209/prism_ui");
                return null;
            case "openRelease":
                var tag = ReadString(payload, "tag");
                ParseStableTag(tag);
                OpenUrl($"{ProjectUrl}/releases/tag/{Uri.EscapeDataString(tag)}");
                return null;
            case "checkUpdate":
                return await CheckUpdateAsync(ReadString(payload, "version"));
            case "saveServer":
                var config = ReadServer(payload);
                UpdateServer(payload, config);
                return null;
            case "deleteServer":
                UpdateServer(payload, null);
                return null;
            case "testServer":
                return await TestServerAsync(ReadServer(payload));
            default:
                throw new ArgumentException("未知桌面命令");
        }
    }

    private static string ReadString(JsonElement payload, string key) =>
        payload.GetProperty(key).GetString() ?? "";

    private static void OpenUrl(string url)
    {
        using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static Version ParseStableTag(string tag)
    {
        var number = tag.StartsWith('v') ? tag[1..] : tag;
        var parts = number.Split('.');
        if (parts.Length != 3 || parts.Any(part => part.Length == 0 || !part.All(char.IsAsciiDigit)) ||
            !Version.TryParse(number, out var parsed))
            throw new InvalidOperationException("无法识别发布版本号");
        return parsed;
    }

    private static async Task<object> CheckUpdateAsync(string installed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SMSATBOX-Windows");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.GetAsync(ReleaseApi, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"检查更新失败（HTTP {(int)response.StatusCode}）");
        await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var release = await JsonDocument.ParseAsync(content, cancellationToken: timeout.Token);
        var root = release.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidOperationException("未找到稳定版");
        var tag = ReadString(root, "tag_name");
        var stable = ParseStableTag(tag);
        var installedNumber = installed.Split('-', '+')[0];
        var current = ParseStableTag(installedNumber);
        return new { tag, newer = stable > current || stable == current && installed.Contains('-') };
    }

    private static void ValidateNumber(string number)
    {
        if (number.Length < 3 || number.TrimStart('+').Length == 0 ||
            number.Skip(number.StartsWith('+') ? 1 : 0).Any(c => !char.IsAsciiDigit(c) && c is not ('*' or '#')))
            throw new ArgumentException("请输入有效的号码");
    }

    private void SaveWeb(JsonElement payload)
    {
        var settings = service.Settings;
        var port = payload.GetProperty("port").GetInt32();
        if (port is < 1024 or > 65535)
            throw new ArgumentException("端口须在 1024 到 65535 之间");

        var bind = ReadString(payload, "bind");
        var enabled = payload.GetProperty("enabled").GetBoolean();
        var code = ReadString(payload, "code");
        if (bind != "127.0.0.1" && bind != "0.0.0.0" && bind != settings.WebBind)
            throw new ArgumentException("不支持的监听地址");

        var previous = (settings.WebPort, settings.WebBind, settings.WebAccessCode, settings.WebEnabled);
        if (previous == (port, bind, code, enabled) && enabled == service.IsWebRunning) return;

        service.StopWeb();
        settings.WebPort = port;
        settings.WebBind = bind;
        settings.WebAccessCode = code;
        if (enabled && !service.StartWeb(out var error))
        {
            (settings.WebPort, settings.WebBind, settings.WebAccessCode) =
                (previous.WebPort, previous.WebBind, previous.WebAccessCode);
            if (previous.WebEnabled) service.StartWeb(out _);
            service.SaveSettings();
            throw new InvalidOperationException(error ?? "局域网服务启动失败");
        }
        service.SaveSettings();
    }

    private static ServerConfig ReadServer(JsonElement payload)
    {
        var config = payload.GetProperty("config").Deserialize<ServerConfig>(Json)
            ?? throw new ArgumentException("缺少服务端设置");
        switch (config.Kind)
        {
            case ServerKind.Tuya:
                if (string.IsNullOrWhiteSpace(config.AccessId) || string.IsNullOrWhiteSpace(config.AccessSecret) ||
                    string.IsNullOrWhiteSpace(config.TuyaDeviceId))
                    throw new ArgumentException("请填写 Access ID、Access Secret 和设备 ID");
                if (config.TuyaRegion == TuyaRegion.Custom && string.IsNullOrWhiteSpace(config.TuyaCustomHost))
                    throw new ArgumentException("请填写自定义域名");
                break;
            case ServerKind.SelfHosted:
            case ServerKind.Webhook:
                if (!Uri.TryCreate(config.Url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
                    throw new ArgumentException("请输入 HTTP 或 HTTPS 地址");
                break;
            default:
                throw new ArgumentException("不支持的服务端类型");
        }

        if (string.IsNullOrWhiteSpace(config.Name))
            config.Name = config.Kind switch
            {
                ServerKind.SelfHosted => "自建服务端",
                ServerKind.Tuya => "涂鸦",
                _ => "Webhook"
            };
        return config;
    }

    private void UpdateServer(JsonElement payload, ServerConfig? config)
    {
        var current = service.Settings.Servers;
        var index = payload.GetProperty("index").GetInt32();
        var updated = new List<ServerConfig>(current);
        if (index == -1 && config is not null)
            updated.Add(config);
        else if (index < 0 || index >= updated.Count)
            throw new ArgumentException("服务端列表已变化，请刷新后再试");
        else if (config is null)
            updated.RemoveAt(index);
        else
            updated[index] = config;

        service.Settings.Servers = updated;
        service.SaveSettings();
        _ = service.ServerHub.RebuildAsync(updated);
    }

    private static async Task<string> TestServerAsync(ServerConfig config)
    {
        config.RetryCount = 1;
        using IServerConnector connector = config.Kind switch
        {
            ServerKind.SelfHosted => new SelfHostedConnector(config),
            ServerKind.Tuya => new TuyaConnector(config),
            _ => new WebhookConnector(config)
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        if (!await connector.ConnectAsync(timeout.Token))
            throw new InvalidOperationException(connector.LastError ?? "连接失败");
        return "连接成功";
    }

    private int ExportCsv(string path)
    {
        var messages = service.GetMessages(100000);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("时间,类型,号码,联系人,运营商,内容,验证码,通话结局,响铃秒数");
        foreach (var m in messages)
        {
            writer.WriteLine(string.Join(",", new[]
            {
                m.OccurredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                m.Kind.ToString(), m.Number, m.ContactName, m.CarrierBrand, m.Content,
                m.Code, m.CallOutcome, m.RingSeconds?.ToString("F0")
            }.Select(field => "\"" + (field ?? "").Replace("\"", "\"\"") + "\"")));
        }
        return messages.Count;
    }

    public void Dispose() => service.Dispose();
}
