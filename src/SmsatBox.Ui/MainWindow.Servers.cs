using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SmsatBox.Core.Server;

namespace SmsatBox.Ui;

/// <summary>
/// 服务端接管的界面逻辑。
///
/// 从 MainWindow 拆出来，避免文件过长，
/// 也方便单独调整这块而不碰其他页面。
/// </summary>
public sealed partial class MainWindow
{
    private ServerConfig? _editingServer;

    // ------------------------------------------------------------------ 渲染列表

    private void RenderServerList()
    {
        ServerList.Children.Clear();

        var configs = Svc?.Settings.Servers ?? new List<ServerConfig>();

        if (configs.Count == 0)
        {
            ServerEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        ServerEmptyHint.Visibility = Visibility.Collapsed;

        foreach (var cfg in configs)
            ServerList.Children.Add(BuildServerCard(cfg));

        RefreshServerSummary();
    }

    private void RefreshServerSummary()
    {
        var hub = Svc?.ServerHub;
        var configs = Svc?.Settings.Servers ?? new List<ServerConfig>();

        var enabled = configs.Count(c => c.Enabled);
        var connected = hub?.ActiveCount ?? 0;

        ServerSummary.Text = configs.Count == 0
            ? "还没有配置服务端（只在本机保存）"
            : $"已配置 {configs.Count} 个，启用 {enabled} 个，当前已连接 {connected} 个";
    }

    private Border BuildServerCard(ServerConfig cfg)
    {
        var hub = Svc?.ServerHub;
        var connector = hub?.Connectors.FirstOrDefault(c =>
            c.Kind == cfg.Kind && c.Name == (string.IsNullOrWhiteSpace(cfg.Name) ? c.Kind.ToString() : cfg.Name));

        var state = connector?.State ?? ServerState.Disconnected;

        var card = new Border
        {
            Background = (Brush)FindResource("InputBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();

        // 标题行：名字 + 类型 + 状态点
        var title = new StackPanel { Orientation = Orientation.Horizontal };

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Fill = (Brush)FindResource(state switch
            {
                ServerState.Connected => "OkBrush",
                ServerState.Error => "ErrBrush",
                ServerState.Connecting => "WarnBrush",
                _ => "TextDimBrush"
            })
        };
        title.Children.Add(dot);

        title.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(cfg.Name) ? KindName(cfg.Kind) : cfg.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });

        title.Children.Add(new Border
        {
            Background = (Brush)FindResource("BorderBrush2"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = KindName(cfg.Kind),
                FontSize = 10,
                Foreground = (Brush)FindResource("TextDimBrush")
            }
        });

        if (!cfg.Enabled)
        {
            title.Children.Add(new TextBlock
            {
                Text = "已停用",
                FontSize = 10.5,
                Foreground = (Brush)FindResource("TextDimBrush"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        left.Children.Add(title);

        // 地址/详情
        var detail = cfg.Kind switch
        {
            ServerKind.SelfHosted => cfg.Url,
            ServerKind.Tuya => $"设备 {cfg.TuyaDeviceId}",
            ServerKind.Webhook => cfg.Url,
            _ => ""
        };

        if (!string.IsNullOrWhiteSpace(detail))
        {
            left.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 11.5,
                Margin = new Thickness(16, 3, 0, 0),
                Foreground = (Brush)FindResource("TextDimBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        // 统计 / 错误
        var stats = connector is null
            ? ""
            : $"成功 {connector.SuccessCount}  失败 {connector.FailCount}" +
              (connector.LastError is null ? "" : $"   ·   {connector.LastError}");

        if (stats.Length > 0)
        {
            left.Children.Add(new TextBlock
            {
                Text = stats,
                FontSize = 11,
                Margin = new Thickness(16, 3, 0, 0),
                Foreground = (Brush)FindResource(
                    connector?.LastError is null ? "TextDimBrush" : "ErrBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        // 右侧操作
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        actions.Children.Add(MakeSmallButton(
            cfg.Enabled ? "停用" : "启用",
            () => ToggleServer(cfg)));

        actions.Children.Add(MakeSmallButton("编辑", () => OpenServerEditor(cfg), 8));
        actions.Children.Add(MakeSmallButton("删除", () => DeleteServer(cfg), 8, isDanger: true));

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        card.Child = grid;
        return card;
    }

    private Border MakeSmallButton(string text, Action onClick, double leftMargin = 0, bool isDanger = false)
    {
        var brushKey = isDanger ? "ErrBrush" : "TextDimBrush";
        var brush = (Brush)FindResource(brushKey);

        var btn = new Border
        {
            Background = (Brush)FindResource("CardBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(leftMargin, 0, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = brush
            }
        };

        btn.MouseLeftButtonUp += (_, _) => onClick();
        return btn;
    }

    private static string KindName(ServerKind kind) => kind switch
    {
        ServerKind.SelfHosted => "自建服务端",
        ServerKind.Tuya => "涂鸦云",
        ServerKind.Webhook => "Webhook",
        ServerKind.Mqtt => "MQTT",
        _ => "未配置"
    };

    // ------------------------------------------------------------------ 操作

    private void ToggleServer(ServerConfig cfg)
    {
        cfg.Enabled = !cfg.Enabled;

        if (Svc is not null)
        {
            Svc.SaveSettings();
            _ = Svc.ServerHub.RebuildAsync(Svc.Settings.Servers);
        }

        RenderServerList();
        SetStatus($"「{cfg.Name}」已{(cfg.Enabled ? "启用" : "停用")}");
    }

    private void DeleteServer(ServerConfig cfg)
    {
        if (Svc is null) return;

        var r = MessageBox.Show($"确定删除服务端「{cfg.Name}」？",
            "SMSATBOX", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (r != MessageBoxResult.Yes) return;

        Svc.Settings.Servers.Remove(cfg);
        Svc.SaveSettings();
        _ = Svc.ServerHub.RebuildAsync(Svc.Settings.Servers);

        RenderServerList();
        SetStatus("已删除");
    }

    private void BtnAddServer_Click(object sender, RoutedEventArgs e)
    {
        OpenServerEditor(null);
    }

    private void OpenServerEditor(ServerConfig? existing)
    {
        _editingServer = existing;

        ServerEditorTitle.Text = existing is null ? "添加服务端" : "编辑服务端";

        ServerKindBox.SelectedIndex = existing is null ? 0 : existing.Kind switch
        {
            ServerKind.SelfHosted => 0,
            ServerKind.Tuya => 1,
            ServerKind.Webhook => 2,
            _ => 0
        };

        ServerNameBox.Text = existing?.Name ?? "";
        ServerUrlBox.Text = existing?.Url ?? "";
        ServerTokenBox.Text = existing?.Token ?? "";

        // 涂鸦区域
        TuyaRegionBox.SelectedIndex = existing is null ? 0 : (int)existing.TuyaRegion switch
        {
            0 => 0,   // China
            1 => 1,   // UsWest
            2 => 2,   // UsEast
            3 => 3,   // EuCentral
            4 => 4,   // EuWest
            5 => 5,   // India
            _ => 6    // Custom
        };
        TuyaHostBox.Text = existing?.TuyaCustomHost ?? "";

        TuyaIdBox.Text = existing?.AccessId ?? "";
        TuyaSecretBox.Text = existing?.AccessSecret ?? "";
        TuyaDeviceBox.Text = existing?.TuyaDeviceId ?? "";
        ServerHeaderBox.Text = existing?.Headers ?? "";
        ServerEditorHint.Text = "";

        UpdateServerEditorFields();

        ServerEditorOverlay.Visibility = Visibility.Visible;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            ServerNameBox.Focus();
            System.Windows.Input.Keyboard.Focus(ServerNameBox);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ServerKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateServerEditorFields();
    }

    private void TuyaRegion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || TuyaCustomHostBox is null) return;

        // 只有选「自定义 Host」时才显示 Host 输入框
        TuyaCustomHostBox.Visibility = TuyaRegionBox.SelectedIndex == 6
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateServerEditorFields();
    }

    // ------------------------------------------------------------------ 局域网访问

    /// <summary>回填 Web 设置到界面。</summary>
    private void LoadWebSettings()
    {
        var svc = Svc;
        if (svc is null) return;

        ChkWebEnabled.IsChecked = svc.Settings.WebEnabled;
        TxtWebCode.Text = svc.Settings.WebAccessCode;
        TxtWebPort.Text = svc.Settings.WebPort.ToString();

        WebSettingsPanel.Visibility = svc.Settings.WebEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        RefreshWebStatus();
    }

    private void ChkWebEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        WebSettingsPanel.Visibility = ChkWebEnabled.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BtnSaveWeb_Click(object sender, RoutedEventArgs e)
    {
        var svc = Svc;
        if (svc is null) return;

        // 端口校验
        if (!int.TryParse(TxtWebPort.Text.Trim(), out var port) ||
            port < 1024 || port > 65535)
        {
            WebStatusText.Text = "端口要填 1024 到 65535 之间的数字";
            return;
        }

        svc.Settings.WebPort = port;
        svc.Settings.WebAccessCode = TxtWebCode.Text.Trim();

        // 先停再启，保证改端口生效
        svc.StopWeb();

        if (ChkWebEnabled.IsChecked == true)
        {
            if (svc.StartWeb(out var err))
            {
                WebStatusText.Text = "✓ 已启动";
            }
            else
            {
                WebStatusText.Text = "✗ 启动失败：" + err;
                ChkWebEnabled.IsChecked = false;
            }
        }
        else
        {
            WebStatusText.Text = "已关闭";
        }

        RefreshWebStatus();
        SetStatus("局域网访问设置已保存");
    }

    private void BtnOpenWeb_Click(object sender, RoutedEventArgs e)
    {
        var svc = Svc;
        if (svc is null) return;

        var url = svc.WebUrl;
        if (string.IsNullOrEmpty(url))
        {
            WebStatusText.Text = "服务没在运行，先点「保存并重启服务」";
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            WebStatusText.Text = "打开失败：" + ex.Message;
        }
    }

    /// <summary>刷新 Web 状态显示。</summary>
    private void RefreshWebStatus()
    {
        var svc = Svc;
        if (svc is null) return;

        if (svc.IsWebRunning)
        {
            var url = svc.WebUrl ?? "";

            WebStatusText.Text = string.IsNullOrEmpty(svc.Settings.WebAccessCode)
                ? "⚠ 运行中，但没设访问口令 —— 同网段的人都能看"
                : "✓ 运行中";

            WebUrlText.Text = $"手机扫码或输入：{url}";
        }
        else
        {
            WebStatusText.Text = "未运行";
            WebUrlText.Text = "";
        }
    }

    /// <summary>把界面的下拉索引转成涂鸦区域枚举。</summary>
    private TuyaRegion SelectedTuyaRegion() => TuyaRegionBox.SelectedIndex switch
    {
        1 => TuyaRegion.UsWest,
        2 => TuyaRegion.UsEast,
        3 => TuyaRegion.EuCentral,
        4 => TuyaRegion.EuWest,
        5 => TuyaRegion.India,
        6 => TuyaRegion.Custom,
        _ => TuyaRegion.China
    };

    /// <summary>按类型显示对应的输入框。</summary>
    private void UpdateServerEditorFields()
    {
        if (ServerKindBox is null || UrlFieldBox is null) return;

        var isTuya = ServerKindBox.SelectedIndex == 1;
        var isWebhook = ServerKindBox.SelectedIndex == 2;

        // 涂鸦只需要 AK/SK/设备ID，不需要 URL
        UrlFieldBox.Visibility = isTuya ? Visibility.Collapsed : Visibility.Visible;
        TokenFieldBox.Visibility = (isTuya || isWebhook) ? Visibility.Collapsed : Visibility.Visible;
        TuyaFieldsBox.Visibility = isTuya ? Visibility.Visible : Visibility.Collapsed;

        ServerEditorHint.Text = ServerKindBox.SelectedIndex switch
        {
            0 => "填自建 SMSATBOX 服务端地址，例如 http://192.168.1.100:8080",
            1 => "涂鸦开发者控制台的 AccessID / AccessSecret，以及要上报的目标设备 ID",
            2 => "任意接受 JSON POST 的地址，例如企业微信机器人 Webhook",
            _ => ""
        };
    }

    private void BtnSaveServer_Click(object sender, RoutedEventArgs e)
    {
        if (Svc is null) return;

        var kind = ServerKindBox.SelectedIndex switch
        {
            1 => ServerKind.Tuya,
            2 => ServerKind.Webhook,
            _ => ServerKind.SelfHosted
        };

        var name = ServerNameBox.Text.Trim();
        if (name.Length == 0) name = KindName(kind);

        // 校验必填项
        if (kind == ServerKind.Tuya)
        {
            if (string.IsNullOrWhiteSpace(TuyaIdBox.Text) ||
                string.IsNullOrWhiteSpace(TuyaSecretBox.Text) ||
                string.IsNullOrWhiteSpace(TuyaDeviceBox.Text))
            {
                ServerEditorHint.Text = "涂鸦需要填 AccessID / AccessSecret / 设备ID";
                return;
            }
        }
        else
        {
            if (!Uri.TryCreate(ServerUrlBox.Text.Trim(), UriKind.Absolute, out _))
            {
                ServerEditorHint.Text = "URL 格式不对，需要以 http:// 或 https:// 开头";
                return;
            }
        }

        var cfg = _editingServer ?? new ServerConfig();

        cfg.Kind = kind;
        cfg.Name = name;
        cfg.Enabled = true;
        cfg.Url = ServerUrlBox.Text.Trim();
        cfg.Token = ServerTokenBox.Text.Trim();
        cfg.AccessId = TuyaIdBox.Text.Trim();
        cfg.AccessSecret = TuyaSecretBox.Text.Trim();
        cfg.TuyaDeviceId = TuyaDeviceBox.Text.Trim();
        cfg.TuyaRegion = SelectedTuyaRegion();
        cfg.TuyaCustomHost = TuyaHostBox.Text.Trim();
        cfg.Headers = ServerHeaderBox.Text;

        if (_editingServer is null)
            Svc.Settings.Servers.Add(cfg);

        Svc.SaveSettings();
        _ = Svc.ServerHub.RebuildAsync(Svc.Settings.Servers);

        ServerEditorOverlay.Visibility = Visibility.Collapsed;
        RenderServerList();
        SetStatus($"「{name}」已保存");
    }

    private void BtnCancelServer_Click(object sender, RoutedEventArgs e)
    {
        ServerEditorOverlay.Visibility = Visibility.Collapsed;
        _editingServer = null;
    }

    private async void BtnTestServer_Click(object sender, RoutedEventArgs e)
    {
        if (Svc is null) return;

        ServerEditorHint.Text = "正在测试连接…";

        var kind = ServerKindBox.SelectedIndex switch
        {
            1 => ServerKind.Tuya,
            2 => ServerKind.Webhook,
            _ => ServerKind.SelfHosted
        };

        var temp = new ServerConfig
        {
            Kind = kind,
            Name = "测试",
            Enabled = true,
            Url = ServerUrlBox.Text.Trim(),
            Token = ServerTokenBox.Text.Trim(),
            AccessId = TuyaIdBox.Text.Trim(),
            AccessSecret = TuyaSecretBox.Text.Trim(),
            TuyaDeviceId = TuyaDeviceBox.Text.Trim(),
            TuyaRegion = SelectedTuyaRegion(),
            TuyaCustomHost = TuyaHostBox.Text.Trim(),
            Headers = ServerHeaderBox.Text,
            RetryCount = 1
        };

        // 涂鸦时把实际要访问的域名显示出来，方便排查区域选错
        if (kind == ServerKind.Tuya)
        {
            var host = TuyaEndpoints.ResolveHost(temp.TuyaRegion, temp.TuyaCustomHost);
            ServerEditorHint.Text = $"正在测试 {TuyaEndpoints.NameOf(temp.TuyaRegion)} · {host} …";
        }
        else
        {
            ServerEditorHint.Text = "正在测试连接…";
        }

        var ok = await Task.Run(async () =>
        {
            IServerConnector? c = kind switch
            {
                ServerKind.SelfHosted => new SelfHostedConnector(temp),
                ServerKind.Tuya => new TuyaConnector(temp),
                ServerKind.Webhook => new WebhookConnector(temp),
                _ => null
            };

            if (c is null) return (false, "未知类型");

            try
            {
                var connected = await c.ConnectAsync();
                return (connected, c.LastError ?? (connected ? "连接成功" : "连接失败"));
            }
            finally
            {
                c.Dispose();
            }
        });

        ServerEditorHint.Text = ok.Item1
            ? $"✓ {ok.Item2}"
            : $"✗ {ok.Item2}";
    }
}
