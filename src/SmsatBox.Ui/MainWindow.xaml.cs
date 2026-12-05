using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SmsatBox.Core.App;
using SmsatBox.Core.Contacts;
using SmsatBox.Core.Device;
using SmsatBox.Core.Modem;
using SmsatBox.Core.Storage;
using SmsatBox.Ui.Controls;
using SmsatBox.Ui.Theme;

namespace SmsatBox.Ui;

public partial class MainWindow : Window
{
    private enum Page { Messages, Missed, Device, Esim, Contacts, Settings }

    private readonly ThemeManager _theme = new();
    private readonly DeviceManager _devices = new();

    private Page _page = Page.Messages;
    private List<MessageRecord> _messages = new();
    private List<MessageRecord> _missedCalls = new();
    private EuiccStatus? _euicc;
    private bool _loaded;
    private bool _suppressThemeEvent;
    private bool _suppressDeviceEvent;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;

        // 材质要在窗口句柄存在之后才能申请。
        // SourceInitialized 是最早能拿到 HWND 的时机，比 Loaded 早，
        // 放在这里可以让首帧就是 Mica，不会先闪一下纯色再变材质。
        SourceInitialized += OnSourceInitialized;

        // 自适应窗口：屏幕不够大时按工作区大小收缩
        FitToScreen();
    }

    private static SmsatBoxService? Svc => App.Service;

    /// <summary>
    /// 按屏幕工作区调整初始窗口尺寸，避免在小屏上超出边界。
    ///
    /// 这个项目的主力屏是 1080x1468（工作区 1080x1428），窄而高。
    /// 所以设计稿按「宽度优先不溢出」来：宽度取工作区减 40，
    /// 高度按工作区减 40 —— 只要不超过就保留设计高度。
    /// </summary>
    private void FitToScreen()
    {
        try
        {
            var wa = SystemParameters.WorkArea;

            var maxW = wa.Width - 40;
            var maxH = wa.Height - 40;

            if (Width > maxW) Width = Math.Max(MinWidth, maxW);
            if (Height > maxH) Height = Math.Max(MinHeight, maxH);

            // 宽屏机器上别把窗口撑得太宽，内容区超过 1100 就不好读了
            if (Width > 1100) Width = 1100;
        }
        catch
        {
            // 拿不到工作区就用设计值
        }
    }

    /// <summary>
    /// 窗口句柄就绪：套上 Mica / Acrylic。
    ///
    /// 失败（Win10 或 DWM 拒绝）时 MaterialHelper 会把 IsMicaActive 置 false，
    /// 窗口背景回落成不透明纯色 —— 观感略平，但功能完全不受影响。
    /// </summary>
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var dark = _theme.IsDark;

            // 先套材质，再决定背景是半透明还是纯色 —— 顺序不能反，
            // 因为 ApplyBackground 要看 IsMicaActive。
            MaterialHelper.Apply(this, dark);

            // 材质生效时必须用半透明底色，否则会把系统材质整个盖住；
            // 没有材质就用不透明 AppBackground，保证不出黑边。
            MaterialHelper.ApplyBackground(
                this,
                tintBrush: TryBrush("MicaTintBrush"),
                solidBrush: TryBrush("AppBackgroundBrush"));
        }
        catch
        {
            // 材质是纯装饰，出错不影响使用
        }
    }

    /// <summary>安全取资源画刷（取不到返回 null，不抛）。</summary>
    private Brush? TryBrush(string key)
    {
        try { return FindResource(key) as Brush; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ 生命周期

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var svc = Svc;
        if (svc is null)
        {
            MessageBox.Show("服务初始化失败。", "SMSATBOX",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _theme.Initialize(svc.Settings.ThemeMode);
        _theme.SystemThemeChanged += dark => Dispatcher.Invoke(() => ApplyTheme(dark));
        ApplyTheme(_theme.IsDark);
        SyncThemeRadios();

        svc.StatusText += msg => Dispatcher.Invoke(() => SetStatus(msg));
        svc.MessageArrived += (_, m) => Dispatcher.Invoke(() => OnNewMessage(m));
        svc.MissedCall += (_, m) => Dispatcher.Invoke(() => OnMissedCall(m));
        svc.Ready += () => Dispatcher.Invoke(OnServiceReady);

        TxtDeviceName.Text = svc.Settings.DeviceName;
        DbPathText.Text = $"数据库：{svc.Store.DatabasePath}";

        // 服务端列表
        RenderServerList();

        // 彩信配置
        LoadMmsSettings();

        // 上报中心
        LoadUplinkSettings();

        // 局域网访问设置
        LoadWebSettings();

        // 服务端状态变化时刷新界面
        svc.ServerHub.StateChanged += _ => Dispatcher.Invoke(() =>
        {
            if (_page == Page.Settings) RenderServerList();
        });

        LoadMessages();
        UpdateDeviceUi();

        _loaded = true;

        Task.Run(() =>
        {
            var ok = svc.Start();
            Dispatcher.Invoke(() =>
            {
                UpdateDeviceUi();
                if (!ok) SetStatus("未连接设备");
            });
        });
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try { Svc?.SaveSettings(); } catch { }
        _theme.Dispose();
        _devices.Dispose();
    }

    // ------------------------------------------------------------------ 主题

    /// <summary>
    /// 应用主题。
    ///
    /// Fluent 版的切换方式和旧版不同：
    /// 不再逐个改画刷的 Color，而是让 Palette 直接换掉整个
    /// Colors.Light/Dark 资源字典。只要界面全是 DynamicResource 引用，
    /// 换字典就是原子的 —— 不会出现「切到一半只有部分控件变色」。
    ///
    /// 换完还要做两件收尾：
    ///   1. 同步 DWM 标题栏的深浅（否则深色窗口配浅色标题栏很割裂）
    ///   2. 按材质是否生效，重新决定窗口背景是半透明还是纯色
    /// </summary>
    private void ApplyTheme(bool dark)
    {
        Palette.Apply(Application.Current.Resources, dark);

        try
        {
            MaterialHelper.UpdateTheme(this, dark);
            MaterialHelper.ApplyBackground(
                this,
                tintBrush: TryBrush("MicaTintBrush"),
                solidBrush: TryBrush("AppBackgroundBrush"));
        }
        catch
        {
            // 材质相关失败不影响功能
        }

        ThemeStatus.Text = dark
            ? $"当前：深色{(_theme.Mode == ThemeModeChoice.System ? "（跟随系统）" : "")}"
            : $"当前：浅色{(_theme.Mode == ThemeModeChoice.System ? "（跟随系统）" : "")}";
    }

    private void SyncThemeRadios()
    {
        var mode = Svc?.Settings.ThemeMode ?? ThemeModeChoice.System;

        _suppressThemeEvent = true;
        ThemeSystem.IsChecked = mode == ThemeModeChoice.System;
        ThemeDark.IsChecked = mode == ThemeModeChoice.Dark;
        ThemeLight.IsChecked = mode == ThemeModeChoice.Light;
        _suppressThemeEvent = false;
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _suppressThemeEvent) return;

        var mode = sender == ThemeDark ? ThemeModeChoice.Dark
                 : sender == ThemeLight ? ThemeModeChoice.Light
                 : ThemeModeChoice.System;

        var dark = _theme.SetMode(mode);
        ApplyTheme(dark);

        if (Svc is not null)
        {
            Svc.Settings.ThemeMode = mode;
            Svc.SaveSettings();
        }
    }

    // ------------------------------------------------------------------ 导航

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        if (sender == NavMessages) SwitchTo(Page.Messages);
        else if (sender == NavMissed) SwitchTo(Page.Missed);
        else if (sender == NavDevice) SwitchTo(Page.Device);
        else if (sender == NavEsim) SwitchTo(Page.Esim);
        else if (sender == NavContacts) SwitchTo(Page.Contacts);
        else if (sender == NavSettings) SwitchTo(Page.Settings);
    }

    private void SwitchTo(Page page)
    {
        _page = page;

        PageMessages.Visibility = page == Page.Messages ? Visibility.Visible : Visibility.Collapsed;
        PageMissed.Visibility = page == Page.Missed ? Visibility.Visible : Visibility.Collapsed;
        PageDevice.Visibility = page == Page.Device ? Visibility.Visible : Visibility.Collapsed;
        PageEsim.Visibility = page == Page.Esim ? Visibility.Visible : Visibility.Collapsed;
        PageContacts.Visibility = page == Page.Contacts ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;

        // 页面切换淡入：只动 Opacity + 6px 位移，不做缩放
        var active = page switch
        {
            Page.Messages => (FrameworkElement)PageMessages,
            Page.Missed => PageMissed,
            Page.Device => PageDevice,
            Page.Esim => PageEsim,
            Page.Contacts => PageContacts,
            _ => PageSettings
        };

        MotionHelper.Enter(active, fromOffset: 6, milliseconds: 220);

        // 切页时重算一次遮罩，防止它残留在新页面上
        var online = Svc?.IsOnline ?? false;
        ApplyNoDeviceOverlay(online || _devices.Count > 0);

        BtnCompose.Visibility = page is Page.Messages or Page.Missed
            ? Visibility.Visible : Visibility.Collapsed;
        BtnRefresh.Visibility = page is Page.Messages or Page.Missed or Page.Device or Page.Esim
            ? Visibility.Visible : Visibility.Collapsed;
        BtnCallBack.Visibility = page == Page.Missed ? Visibility.Visible : Visibility.Collapsed;
        BtnClearCalls.Visibility = page == Page.Missed ? Visibility.Visible : Visibility.Collapsed;

        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            Page.Messages => ("消息", "短信与未接来电记录"),
            Page.Missed => ("未接来电", "所有未接听的来电"),
            Page.Device => ("设备", "模组状态与网络信息"),
            Page.Esim => ("eSIM", "可编程 SIM 卡管理"),
            Page.Contacts => ("通讯录", "号码与联系人对应关系"),
            _ => ("设置", "外观、推送与数据")
        };

        switch (page)
        {
            case Page.Messages: LoadMessages(); break;
            case Page.Missed: LoadMissedCalls(); break;
            case Page.Device: UpdateDeviceUi(); break;
            case Page.Esim: LoadEsim(); break;
            case Page.Contacts: LoadContacts(); break;
            case Page.Settings: SyncThemeRadios(); break;
        }
    }

    // ------------------------------------------------------------------ 设备

    private void OnServiceReady()
    {
        var info = Svc?.BuildDeviceInfo();
        if (info is not null) _devices.AddOrUpdate(info);

        UpdateDeviceUi();
        _euicc = null;
    }

    /// <summary>
    /// 更新设备相关的界面。
    ///
    /// 「无设备」遮罩只在真的需要时显示，且要在切页时同步收起 ——
    /// 之前它有机会和未接来电页同时可见，出现文字和按钮重叠。
    /// </summary>
    private void UpdateDeviceUi()
    {
        var info = Svc?.BuildDeviceInfo();
        if (info is not null) _devices.AddOrUpdate(info);

        var online = Svc?.IsOnline ?? false;
        var hasDevice = online || _devices.Count > 0;

        if (!hasDevice)
        {
            var ports = PortLocator.Enumerate();
            NoDeviceDetail.Text = ports.Count == 0
                ? "没有发现任何串口。可能是驱动没装，或模组没插好。"
                : $"发现 {ports.Count} 个串口：{string.Join("、", ports.Select(p => p.PortName))}，但都没能识别为模组。";

            StatusText.Text = "无设备";
            StatusDot.Fill = (Brush)FindResource("ErrBrush");
            StatusDetail.Text = "";
            RefreshDeviceCombo();
        }
        else
        {
            RefreshDeviceCombo();
            RefreshDeviceInfo();
        }

        // 遮罩是否显示，统一由这个方法决定，避免多处各改一遍造成状态不一致
        ApplyNoDeviceOverlay(hasDevice);
    }

    /// <summary>
    /// 控制「无设备」遮罩。
    ///
    /// 遮罩现在是内容区的兄弟节点（最外层 Grid 的 Column 1），
    /// 不再参与内容区内部的布局，所以收起时不会在页面上留残影。
    /// </summary>
    private void ApplyNoDeviceOverlay(bool hasDevice)
    {
        if (hasDevice)
        {
            _overlayDismissed = false;   // 设备回来了，重置关闭状态
            NoDevicePanel.Visibility = Visibility.Collapsed;
            return;
        }

        // 用户手动关掉过就不再自动弹
        NoDevicePanel.Visibility = _overlayDismissed
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    /// <summary>用户手动关闭了「无设备」提示。</summary>
    private bool _overlayDismissed;

    private void BtnDismissOverlay_Click(object sender, RoutedEventArgs e)
    {
        _overlayDismissed = true;
        NoDevicePanel.Visibility = Visibility.Collapsed;
        SetStatus("已关闭提示，可随时点「重新检测」再试");
    }

    private void RefreshDeviceCombo()
    {
        _suppressDeviceEvent = true;

        try
        {
            DeviceCombo.Items.Clear();
            var items = _devices.Devices;

            foreach (var d in items)
                DeviceCombo.Items.Add($"{d.Name}{(d.Online ? "" : "（离线）")}");

            DeviceSelectorBox.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            if (items.Count > 0)
            {
                var sel = _devices.Selected;
                var idx = sel is null ? 0 : items.ToList().FindIndex(d => d.Id == sel.Id);
                DeviceCombo.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }
        finally
        {
            _suppressDeviceEvent = false;
        }
    }

    private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _suppressDeviceEvent) return;

        var idx = DeviceCombo.SelectedIndex;
        var list = _devices.Devices;
        if (idx < 0 || idx >= list.Count) return;

        _devices.SelectedId = list[idx].Id;
        RefreshDeviceInfo();
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
        var online = Svc?.IsOnline ?? false;
        StatusDot.Fill = (Brush)FindResource(online ? "OkBrush" : "WarnBrush");
    }

    private void RefreshDeviceInfo()
    {
        var snap = Svc?.Snapshot;
        if (snap is null) return;

        StatusDot.Fill = (Brush)FindResource(snap.State == ModemState.Ready ? "OkBrush" : "WarnBrush");
        StatusText.Text = snap.State == ModemState.Ready ? "已连接" : "未连接";
        StatusDetail.Text = snap.Model is null ? "" : $"{snap.Model} · {snap.Carrier}";

        DeviceGrid.Children.Clear();
        DeviceGrid.RowDefinitions.Clear();

        AddRow(DeviceGrid, "型号", snap.Model ?? "-");
        AddRow(DeviceGrid, "厂商", snap.Manufacturer ?? "-");
        AddRow(DeviceGrid, "固件", snap.FirmwareVersion ?? "-");
        AddRow(DeviceGrid, "IMEI", snap.Imei ?? "-");
        AddRow(DeviceGrid, "端口", Svc?.Modem?.Channel.PortName ?? "-");
        AddRow(DeviceGrid, "短信中心", snap.ServiceCenter ?? "-");

        SlotList.Children.Clear();

        var info = Svc?.BuildDeviceInfo();
        var slots = info?.Slots ?? new List<SimSlot>();

        if (slots.Count == 0)
        {
            SlotList.Children.Add(new TextBlock
            {
                Text = "没有卡槽信息",
                Style = (Style)FindResource("Dim")
            });
        }
        else
        {
            foreach (var s in slots) SlotList.Children.Add(BuildSlotCard(s));
        }
    }

    private Border BuildSlotCard(SimSlot s)
    {
        var card = new Border
        {
            Background = Fluent.Brush("LayerAltBrush"),
            BorderBrush = Fluent.Brush("StrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();

        // 第一行：卡槽名 + 运营商名
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(Fluent.Text($"{s.Name}", 14, bold: true));
        titleRow.Children.Add(Fluent.NeutralChip(s.Carrier ?? "未知"));
        left.Children.Add(titleRow);

        left.Children.Add(new TextBlock
        {
            Text = s.PhoneNumber is { Length: > 0 } p ? p : (s.Iccid ?? "-"),
            FontSize = 13,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = Fluent.Brush("TextPrimaryBrush")
        });

        left.Children.Add(new TextBlock
        {
            Text = $"{s.RegistrationText ?? "-"}   ·   {s.Dbm} dBm（{s.SignalLevel}/4）",
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = Fluent.Brush("TextSecondaryBrush")
        });

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var badges = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        badges.Children.Add(MakeBadge(s.Registered ? "已注册" : "未注册",
            s.Registered ? "OkBrush" : "ErrBrush"));
        badges.Children.Add(MakeBadge(s.VoiceAvailable ? "可通话" : "仅短信",
            s.VoiceAvailable ? "OkBrush" : "WarnBrush"));

        if (s.IsEuicc) badges.Children.Add(MakeBadge("eSIM", "AccentBrush"));

        Grid.SetColumn(badges, 1);
        grid.Children.Add(badges);

        card.Child = grid;
        return card;
    }

    /// <summary>状态徽标：淡底 + 同色文字，圆角 4。</summary>
    private Border MakeBadge(string text, string brushKey)
    {
        return new Border
        {
            Background = Fluent.Tint(brushKey, 0x1F),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 0, 5),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Fluent.Brush(brushKey)
            }
        };
    }

    private void AddRow(Grid grid, string label, string value, string? brushKey = null)
        => Fluent.AddRow(grid, label, value, brushKey);

    // ------------------------------------------------------------------ 未接来电页

    private void MissedFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        LoadMissedCalls();
    }

    private void LoadMissedCalls()
    {
        var svc = Svc;
        if (svc is null) return;

        // 根据筛选条件取数据
        var onlyUnread = MissedFilterUnread.IsChecked == true;
        var onlyToday = MissedFilterToday.IsChecked == true;

        var all = svc.GetCalls(300, missedOnly: true);

        IEnumerable<MessageRecord> filtered = all;

        if (onlyUnread) filtered = filtered.Where(c => !c.IsRead);
        if (onlyToday)
        {
            var today = DateTimeOffset.Now.Date;
            filtered = filtered.Where(c => c.OccurredAt.LocalDateTime.Date == today);
        }

        _missedCalls = filtered.ToList();

        RenderMissedCalls();

        var total = svc.GetMissedCallCount();
        var unreadCount = all.Count(c => !c.IsRead);
        MissedSummary.Text = $"共 {all.Count} 条未接   ·   未读 {unreadCount}   ·   总计 {total}";
    }

    private void RenderMissedCalls()
    {
        MissedList.Children.Clear();

        if (_missedCalls.Count == 0)
        {
            // 列表空 → 只显示空提示，两者互斥，不会叠在一起
            MissedScroll.Visibility = Visibility.Collapsed;
            MissedEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        MissedScroll.Visibility = Visibility.Visible;
        MissedEmptyHint.Visibility = Visibility.Collapsed;

        // 按日期分组显示
        var grouped = _missedCalls.GroupBy(c => c.OccurredAt.LocalDateTime.Date);
        var index = 0;

        foreach (var group in grouped)
        {
            var header = new TextBlock
            {
                Text = FormatDateHeader(group.Key),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Fluent.Brush("TextTertiaryBrush"),
                Margin = new Thickness(2, index == 0 ? 0 : 14, 0, 8)
            };
            MissedList.Children.Add(header);

            foreach (var m in group)
            {
                var card = BuildMissedCard(m);
                MissedList.Children.Add(card);

                // 依次浮现，最多错峰 8 项（再多就会被察觉成卡顿）
                MotionHelper.StaggerIn(card, index++);
            }
        }
    }

    private static string FormatDateHeader(DateTime date)
    {
        var today = DateTime.Today;
        if (date == today) return "今天";
        if (date == today.AddDays(-1)) return "昨天";
        if (date.Year == today.Year) return date.ToString("M月d日");
        return date.ToString("yyyy年M月d日");
    }

    private Border BuildMissedCard(MessageRecord m)
    {
        var card = Fluent.HoverCard();
        card.Cursor = Cursors.Arrow;

        // 最外层再加一列，专门放未读的左侧竖条 —— 比在 HoverCard 内部
        // 嵌一层负边距的 Grid 简单得多，也不会影响悬停层圆角。
        var shell = new Grid();
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (!m.IsRead)
        {
            var bar = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5, 0, 0, 1.5),
                Background = Fluent.Brush("ErrBrush"),
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(2, 10, 0, 10)
            };
            Grid.SetColumn(bar, 0);
            shell.Children.Add(bar);
        }

        var root = new Grid { Margin = new Thickness(16, 14, 16, 14) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // ── 图标 ──
        var icon = Fluent.IconTile("\uE717", "ErrBrush", 38);
        icon.Margin = new Thickness(0, 0, 14, 0);
        Grid.SetColumn(icon, 0);
        root.Children.Add(icon);

        // ── 中间内容 ──
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(Fluent.Text(m.ContactName ?? m.Number, 14, bold: true));

        if (m.CarrierBrand is not null)
            title.Children.Add(Fluent.NeutralChip(m.CarrierBrand));

        if (m.ContactName is not null)
        {
            title.Children.Add(new TextBlock
            {
                Text = m.Number,
                FontSize = 12,
                Foreground = Fluent.Brush("TextSecondaryBrush"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        body.Children.Add(title);

        var detail = new List<string>();
        if (m.RingSeconds is { } secs) detail.Add($"响铃 {secs:F0} 秒");
        detail.Add(m.OccurredAt.LocalDateTime.ToString("HH:mm"));
        if (m.IsRead) detail.Add("已查看");

        body.Children.Add(new TextBlock
        {
            Text = string.Join("   ·   ", detail),
            FontSize = 12,
            Foreground = Fluent.Brush("TextSecondaryBrush"),
            Margin = new Thickness(0, 5, 0, 0)
        });

        Grid.SetColumn(body, 1);
        root.Children.Add(body);

        // ── 右侧回拨 ──
        var num = m.Number;
        var callback = Fluent.ActionPill("回拨", "AccentBrush", () => DoCallBack(num));
        callback.Margin = new Thickness(0);
        callback.VerticalAlignment = VerticalAlignment.Center;

        Grid.SetColumn(callback, 2);
        root.Children.Add(callback);

        Grid.SetColumn(root, 1);
        shell.Children.Add(root);

        Fluent.SetContent(card, shell);

        // 点卡片标已读
        var rec = m;
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (rec.IsRead) return;
            try
            {
                Svc?.MarkRead(rec.Id);
                LoadMissedCalls();
                UpdateStats();
            }
            catch { }
        };

        return card;
    }

    private void BtnCallBack_Click(object sender, RoutedEventArgs e)
    {
        // 取列表里第一条未处理的号码
        var first = _missedCalls.FirstOrDefault(c => !c.IsRead) ?? _missedCalls.FirstOrDefault();
        if (first is null)
        {
            SetStatus("没有可回拨的号码");
            return;
        }

        DoCallBack(first.Number);
    }

    private void DoCallBack(string number)
    {
        if (Svc is null) return;

        if (!(Svc.Snapshot?.CanMakeVoiceCall ?? false))
        {
            ShowToast("无法回拨", "这张卡不支持语音通话", isAlert: true);
            return;
        }

        try
        {
            var ok = Svc.Modem?.Dial(number) ?? false;
            SetStatus(ok ? $"正在呼叫 {number}…" : $"回拨 {number} 失败");
            ShowToast(ok ? "正在呼叫" : "回拨失败", number, isAlert: !ok);
        }
        catch (Exception ex)
        {
            SetStatus($"回拨失败：{ex.Message}");
        }
    }

    private void BtnClearCalls_Click(object sender, RoutedEventArgs e)
    {
        if (Svc is null) return;

        var count = Svc.GetMissedCallCount();
        if (count == 0)
        {
            SetStatus("没有可清空的记录");
            return;
        }

        var r = MessageBox.Show($"确定清空全部 {count} 条未接来电记录？\n此操作不可恢复。",
            "SMSATBOX", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (r != MessageBoxResult.Yes) return;

        var removed = Svc.ClearCallHistory();
        LoadMissedCalls();
        UpdateStats();
        SetStatus($"已清空 {removed} 条通话记录");
    }

    // ------------------------------------------------------------------ eSIM 页

    private void LoadEsim()
    {
        if (!(Svc?.IsOnline ?? false))
        {
            _euicc = new EuiccStatus
            {
                Support = EuiccSupport.NotSupported,
                Message = "设备未连接，无法检测 eSIM"
            };
        }

        _euicc ??= Svc?.DetectEuicc() ?? new EuiccStatus
        {
            Support = EuiccSupport.NotSupported,
            Message = "服务未就绪"
        };

        var st = _euicc;
        var supported = st.Support == EuiccSupport.Supported;

        EsimUnsupportedBox.Visibility = supported ? Visibility.Collapsed : Visibility.Visible;
        EsimSupportedBox.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        EsimProfileBox.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;

        if (!supported)
        {
            EsimUnsupportedText.Text = st.Support switch
            {
                EuiccSupport.NoEuiccCard =>
                    st.Message + "\n\n这张是普通 USIM 卡。卡内只有 USIM 应用，没有 eUICC 的 ISD-R 应用，" +
                    "所以读不到 eID，也开不了逻辑通道。想用 eSIM 需要换运营商提供的 eUICC 可编程卡。",
                EuiccSupport.NotSupported =>
                    st.Message + "\n\n模组本身不支持 eUICC 逻辑通道，换卡也没用。",
                EuiccSupport.Error => st.Message,
                _ => st.Message
            };
        }
        else
        {
            EsimGrid.Children.Clear();
            EsimGrid.RowDefinitions.Clear();

            AddRow(EsimGrid, "eID", st.Eid ?? "-");
            AddRow(EsimGrid, "支持状态", "✓ 可用", "OkBrush");
            AddRow(EsimGrid, "Profile 数", st.Profiles.Count.ToString());

            ProfileList.Children.Clear();

            if (st.Profiles.Count == 0)
            {
                ProfileEmptyHint.Visibility = Visibility.Visible;
            }
            else
            {
                ProfileEmptyHint.Visibility = Visibility.Collapsed;

                foreach (var p in st.Profiles)
                {
                    var card = new Border
                    {
                        Background = Fluent.Brush("LayerAltBrush"),
                        BorderBrush = Fluent.Brush("StrokeBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(14, 11, 14, 11),
                        Margin = new Thickness(0, 0, 0, 8)
                    };

                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrEmpty(p.Name) ? p.Iccid : p.Name,
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Fluent.Brush("TextPrimaryBrush")
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = $"{p.Provider}   {p.Iccid}",
                        FontSize = 12,
                        Margin = new Thickness(0, 3, 0, 0),
                        Foreground = Fluent.Brush("TextSecondaryBrush")
                    });

                    card.Child = sp;
                    ProfileList.Children.Add(card);
                }
            }
        }

        // 检测详情表
        EsimDetailGrid.Children.Clear();
        EsimDetailGrid.RowDefinitions.Clear();

        var snap = Svc?.Snapshot;

        AddRow(EsimDetailGrid, "卡 ICCID", snap?.Iccid ?? "-");
        AddRow(EsimDetailGrid, "eID",
            string.IsNullOrEmpty(snap?.Eid) ? "读不到（非 eUICC 卡）" : snap!.Eid!);
        AddRow(EsimDetailGrid, "模组支持 CCHO", "✓ 支持（ML307A）", "OkBrush");
        AddRow(EsimDetailGrid, "当前卡支持", supported ? "✓ 支持" : "✗ 不支持",
            supported ? "OkBrush" : "ErrBrush");
        AddRow(EsimDetailGrid, "检测结论", st.Message);
    }

    // ------------------------------------------------------------------ 消息

    private void LoadMessages()
    {
        var svc = Svc;
        if (svc is null) return;

        _messages = svc.GetMessages(200);
        RenderMessages();
        UpdateStats();
    }

    private void RenderMessages()
    {
        MessageList.Children.Clear();

        if (_messages.Count == 0)
        {
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;

        var index = 0;
        foreach (var m in _messages)
        {
            var card = BuildMessageCard(m);
            MessageList.Children.Add(card);
            MotionHelper.StaggerIn(card, index++);
        }
    }

    private Border BuildMessageCard(MessageRecord m)
    {
        var isCall = m.Kind == MessageKind.Call;
        var accentKey = isCall ? "CallBrush" : "SmsBrush";

        var card = Fluent.HoverCard();

        var shell = new Grid();
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 未读：左侧竖条用强调色（短信蓝 / 通话紫）
        if (!m.IsRead)
        {
            var bar = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5, 0, 0, 1.5),
                Background = Fluent.Brush(accentKey),
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(2, 10, 0, 10)
            };
            Grid.SetColumn(bar, 0);
            shell.Children.Add(bar);
        }

        var root = new Grid { Margin = new Thickness(16, 14, 16, 14) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // ── 图标 ──
        var iconBox = Fluent.IconTile(isCall ? "\uE717" : "\uE715", accentKey, 36);
        iconBox.Margin = new Thickness(0, 0, 14, 0);
        Grid.SetColumn(iconBox, 0);
        root.Children.Add(iconBox);

        // ── 正文 ──
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(Fluent.Text(m.ContactName ?? m.Number, 14, bold: true));

        if (m.CarrierBrand is not null)
            header.Children.Add(Fluent.NeutralChip(m.CarrierBrand));

        if (m.CallOutcome == "Missed")
            header.Children.Add(Fluent.Chip("未接", "ErrBrush", filled: true));

        if (m.ContactName is not null)
        {
            header.Children.Add(new TextBlock
            {
                Text = m.Number,
                FontSize = 12,
                Foreground = Fluent.Brush("TextSecondaryBrush"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        body.Children.Add(header);

        body.Children.Add(new TextBlock
        {
            Text = m.Content,
            FontSize = 14,
            Foreground = Fluent.Brush("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
            Margin = new Thickness(0, 6, 0, 0),
            MaxHeight = 96
        });

        // ── 验证码：一键复制 ──
        if (!string.IsNullOrEmpty(m.Code))
        {
            var code = m.Code!;
            var codeBtn = Fluent.ActionPill($"验证码 {code}  ·  点击复制", "WarnBrush", () =>
            {
                try
                {
                    Clipboard.SetText(code);
                    SetStatus($"已复制验证码 {code}");
                    ShowToast("已复制", code, isAlert: false);
                }
                catch
                {
                    // 剪贴板被占用时忽略
                }
            });

            body.Children.Add(codeBtn);
        }

        Grid.SetColumn(body, 1);
        root.Children.Add(body);

        // ── 右侧时间 ──
        var time = new TextBlock
        {
            Text = FormatTime(m.OccurredAt),
            FontSize = 12,
            Foreground = Fluent.Brush("TextTertiaryBrush"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 2, 0, 0)
        };
        Grid.SetColumn(time, 2);
        root.Children.Add(time);

        Grid.SetColumn(root, 1);
        shell.Children.Add(root);

        Fluent.SetContent(card, shell);

        var record = m;
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (record.IsRead) return;
            try
            {
                Svc?.MarkRead(record.Id);
                LoadMessages();
            }
            catch { }
        };

        return card;
    }

    private static string FormatTime(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        var now = DateTimeOffset.Now;

        if (local.Date == now.Date) return local.ToString("HH:mm");
        if (local.Date == now.Date.AddDays(-1)) return "昨天 " + local.ToString("HH:mm");
        if (local.Year == now.Year) return local.ToString("MM-dd HH:mm");
        return local.ToString("yyyy-MM-dd");
    }

    private void UpdateStats()
    {
        var stats = Svc?.GetStats();
        if (stats is null) return;

        StatTotal.Text = stats.Total.ToString();
        StatUnread.Text = stats.Unread.ToString();
        StatToday.Text = stats.TodaySms.ToString();
        StatMissed.Text = stats.MissedCall.ToString();
    }

    private void OnNewMessage(MessageRecord m)
    {
        if (_page == Page.Messages) LoadMessages();

        if (_page != Page.Messages)
            SetStatus($"新{(m.Kind == MessageKind.Call ? "来电" : "短信")}：{m.ContactName ?? m.Number}");
    }

    private void OnMissedCall(MessageRecord m)
    {
        var who = m.ContactName ?? m.Number;

        SetStatus($"⚠ 未接来电：{who}");
        ShowToast("未接来电", who, isAlert: true);

        if (_page == Page.Messages) LoadMessages();
        if (_page == Page.Missed) LoadMissedCalls();
    }

    // ------------------------------------------------------------------ 浮层提示

    /// <summary>
    /// 右下角 Toast。
    ///
    /// Fluent 版的改动：
    ///   · 不再每次往根 Grid 里塞 Border（旧做法会把根布局越堆越乱），
    ///     改成统一投到 ToastHost 这个竖向 StackPanel，天然堆叠不错位
    ///   · 进场淡入 + 上浮 12px，退场先淡出再移除
    ///   · 最多同时留 3 条，多了把最旧的挤掉，避免刷屏时糊满右下角
    /// </summary>
    private void ShowToast(string title, string detail, bool isAlert = false)
    {
        if (ToastHost is null) return;

        while (ToastHost.Children.Count >= 3)
            ToastHost.Children.RemoveAt(0);

        var accentKey = isAlert ? "ErrBrush" : "AccentBrush";

        // 卡片本体
        var card = new Border
        {
            Background = Fluent.Brush("FlyoutBackgroundBrush"),
            BorderBrush = Fluent.Brush("StrokeStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 8, 0, 0),
            Width = 320,
            HorizontalAlignment = HorizontalAlignment.Right,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 20,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = 0.3,
                Color = Colors.Black
            }
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左侧状态色竖条，用它代替整块彩色背景，更克制
        var stripe = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5, 0, 0, 1.5),
            Background = Fluent.Brush(accentKey),
            Margin = new Thickness(0, 12, 0, 12)
        };
        Grid.SetColumn(stripe, 0);
        grid.Children.Add(stripe);

        var sp = new StackPanel { Margin = new Thickness(14, 12, 16, 12) };

        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Fluent.Brush(accentKey)
        });

        sp.Children.Add(new TextBlock
        {
            Text = detail,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Fluent.Brush("TextPrimaryBrush"),
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });

        Grid.SetColumn(sp, 1);
        grid.Children.Add(sp);

        card.Child = grid;

        ToastHost.Children.Add(card);
        MotionHelper.Enter(card, fromOffset: 12, milliseconds: 200);

        // 5 秒后自动淡出移除
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };

        timer.Tick += (_, _) =>
        {
            timer.Stop();
            MotionHelper.FadeOut(card, 180, () => ToastHost.Children.Remove(card));
        };

        timer.Start();
    }

    // ------------------------------------------------------------------ 通讯录

    private void LoadContacts()
    {
        ContactList.Children.Clear();

        var contacts = Svc?.Contacts.All.ToList() ?? new List<Contact>();

        if (contacts.Count == 0)
        {
            // 和其它页共用同一个空状态组件，避免每个页面各写一套占位样式
            ContactList.Children.Add(new EmptyStateView
            {
                Glyph = "\uE716",
                Title = "通讯录为空",
                Description = "收到短信或来电后，号码与联系人的对应关系会显示在这里",
                Margin = new Thickness(0, 60, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        var index = 0;

        foreach (var c in contacts)
        {
            var brand = NumberBrandLookup.Recognize(c.Number);

            var card = Fluent.HoverCard();

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(16, 12, 16, 12)
            };

            // 姓名缩写头像：Fluent 通讯录的常见做法，比纯文字列表更有识别度
            var initial = string.IsNullOrWhiteSpace(c.Name) ? "#" : c.Name[..1];
            var avatar = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Background = Fluent.AccentTint(0x22),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = initial,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Fluent.Brush("AccentBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            panel.Children.Add(avatar);

            panel.Children.Add(new TextBlock
            {
                Text = c.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Width = 150,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Fluent.Brush("TextPrimaryBrush")
            });

            panel.Children.Add(new TextBlock
            {
                Text = c.Number,
                FontSize = 13,
                Width = 150,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Fluent.Brush("TextSecondaryBrush")
            });

            if (brand.Matched)
                panel.Children.Add(Fluent.NeutralChip(brand.ShortName));

            Fluent.SetContent(card, panel);
            ContactList.Children.Add(card);

            MotionHelper.StaggerIn(card, index++);
        }
    }

    // ------------------------------------------------------------------ 按钮

    private void BtnRetryDevice_Click(object sender, RoutedEventArgs e)
    {
        SetStatus("正在重新检测设备…");

        Task.Run(() =>
        {
            Svc?.Start();
            Dispatcher.Invoke(() =>
            {
                UpdateDeviceUi();
                if (Svc?.IsOnline ?? false) SetStatus("设备已连接");
            });
        });
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        switch (_page)
        {
            case Page.Messages:
                LoadMessages();
                SetStatus("已刷新");
                break;

            case Page.Missed:
                LoadMissedCalls();
                SetStatus("已刷新");
                break;

            case Page.Esim:
                _euicc = null;
                LoadEsim();
                SetStatus("已重新检测 eSIM");
                break;

            default:
                Task.Run(() =>
                {
                    Svc?.Refresh();
                    Dispatcher.Invoke(UpdateDeviceUi);
                });
                SetStatus("已刷新");
                break;
        }
    }

    private void BtnMarkAllRead_Click(object sender, RoutedEventArgs e)
    {
        Svc?.MarkAllRead();
        LoadMessages();
        SetStatus("已全部标为已读");
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV 文件|*.csv",
            FileName = $"smsatbox-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
        };

        if (dlg.ShowDialog() != true) return;

        try
        {
            var messages = Svc?.GetMessages(100000) ?? new List<MessageRecord>();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("时间,类型,号码,联系人,运营商,内容,验证码,通话结局,响铃秒数");

            foreach (var m in messages)
            {
                sb.AppendLine(string.Join(",",
                    Csv(m.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss")),
                    Csv(m.Kind.ToString()),
                    Csv(m.Number),
                    Csv(m.ContactName ?? ""),
                    Csv(m.CarrierBrand ?? ""),
                    Csv(m.Content),
                    Csv(m.Code ?? ""),
                    Csv(m.CallOutcome ?? ""),
                    Csv(m.RingSeconds?.ToString("F0") ?? "")));
            }

            System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
            SetStatus($"已导出 {messages.Count} 条");
        }
        catch (Exception ex)
        {
            SetStatus($"导出失败：{ex.Message}");
        }
    }

    private static string Csv(string s)
        => s.Contains(',') || s.Contains('"') || s.Contains('\n')
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;


    private void BtnSaveDeviceName_Click(object sender, RoutedEventArgs e)
    {
        if (Svc is null) return;

        var name = TxtDeviceName.Text.Trim();
        if (name.Length == 0) name = "SMSATBOX";

        Svc.Settings.DeviceName = name;
        Svc.SaveSettings();

        if (_devices.Selected is { } d) _devices.Rename(d.Id, name);

        RefreshDeviceCombo();
        SetStatus($"设备名已改为「{name}」");
    }

    private async void BtnScan_Click(object sender, RoutedEventArgs e)
    {
        ScanResult.Text = "扫描中，约需 30-90 秒…";
        SetStatus("正在扫描网络…");

        var result = await Task.Run(() => Svc?.ScanNetworks());

        if (result is null)
        {
            ScanResult.Text = "扫描失败";
            return;
        }

        var lines = new List<string>
        {
            $"当前卡：{result.SimCarrier?.Name}",
            $"注册：{NetworkScanResult.RegistrationText(result.Registration)}",
            $"信号：{result.Signal.Dbm} dBm",
            ""
        };

        if (result.Networks.Count > 0)
        {
            lines.Add("周围的网络：");
            foreach (var n in result.Networks)
                lines.Add($"  {n.Plmn}   {n.CarrierName}  {n.StatusText}{(n.IsCurrent ? "   ← 当前" : "")}");
            lines.Add("");
        }

        lines.Add("四网可见性：");
        lines.Add($"  移动 {(result.MobileVisible ? "✓" : "✗")}    " +
                  $"联通 {(result.UnicomVisible ? "✓" : "✗")}    " +
                  $"电信 {(result.TelecomVisible ? "✓" : "✗")}    " +
                  $"广电 {(result.BroadnetVisible ? "✓" : "✗")}");

        ScanResult.Text = string.Join("\n", lines);
        SetStatus($"扫描完成，可见 {result.VisibleCount} 个运营商");
    }

    private async void BtnVoiceFix_Click(object sender, RoutedEventArgs e)
    {
        ScanResult.Text = "正在复位网络以启用语音，最多 60 秒…";

        var ok = await Task.Run(() => Svc?.Modem?.Detector.RecoverIfSmsOnly(30) ?? false);

        ScanResult.Text = ok
            ? "✓ 语音已启用，现在可以打电话了"
            : "✗ 语音仍不可用（该卡可能未开通语音业务）";

        UpdateDeviceUi();
    }

    // ------------------------------------------------------------------ 写短信

    private void BtnCompose_Click(object sender, RoutedEventArgs e)
    {
        ComposeOverlay.Visibility = Visibility.Visible;
        TxtSendTo.Text = "";
        TxtSendBody.Text = "";
        SendHint.Text = "";

        // 等布局完成再聚焦，IME 才能挂上
        Dispatcher.BeginInvoke(new Action(() =>
        {
            TxtSendTo.Focus();
            Keyboard.Focus(TxtSendTo);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void BtnCancelSend_Click(object sender, RoutedEventArgs e)
    {
        ComposeOverlay.Visibility = Visibility.Collapsed;
    }

    private async void BtnSendNow_Click(object sender, RoutedEventArgs e)
    {
        var to = TxtSendTo.Text.Trim();
        var body = TxtSendBody.Text.Trim();

        if (to.Length < 3) { SendHint.Text = "请输入正确的号码"; return; }
        if (body.Length == 0) { SendHint.Text = "短信内容不能为空"; return; }

        BtnSendNow.IsEnabled = false;
        SendHint.Text = "正在发送…";

        var svc = Svc;
        var (ok, err) = await Task.Run(() =>
        {
            if (svc is null) return (false, "服务未就绪");
            var success = svc.SendSms(to, body, out var error);
            return (success, error ?? "");
        });

        BtnSendNow.IsEnabled = true;

        if (ok)
        {
            ComposeOverlay.Visibility = Visibility.Collapsed;
            LoadMessages();
            SetStatus($"已发送到 {to}");
        }
        else
        {
            SendHint.Text = $"发送失败：{err}";
        }
    }
}
