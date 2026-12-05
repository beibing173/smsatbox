using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SmsatBox.Core.Modem;

namespace SmsatBox.Ui;

/// <summary>
/// 主窗口的彩信配置逻辑。
///
/// ══════════════════════════════════════════════════════════════
///  设计原则
/// ══════════════════════════════════════════════════════════════
///
/// 用户不应该被迫理解 MMSC / 代理 / APN 这些概念。
/// 所以默认走「自动检测」，只在自动检测失败或用户主动勾选时
/// 才显示手填框。
///
/// 自动检测的三层来源（见 MmsConfigResolver）：
///   ① 用户手动配置
///   ② SIM 卡读到的
///   ③ 内置运营商数据库（按 IMSI/PLMN 匹配）
///
/// 体积上限则始终可调 —— 因为它是用户最容易遇到问题的地方
/// （运营商限制不同，需要试）。
/// </summary>
public partial class MainWindow
{
    /// <summary>当前解析出的彩信配置（保存时用）。</summary>
    private MmsConfigResolver.ResolvedConfig? _mmsConfig;

    /// <summary>防止初始化时触发 TextChanged / Checked 事件。</summary>
    private bool _mmsSuppress;

    // ------------------------------------------------------------------ 加载

    /// <summary>把设置回填到界面。</summary>
    private void LoadMmsSettings()
    {
        var svc = Svc;
        if (svc is null) return;

        _mmsSuppress = true;

        try
        {
            var s = svc.Settings;

            // 体积上限：显示成 KB
            var kb = s.MmsMaxSizeBytes > 0
                ? s.MmsMaxSizeBytes / 1024
                : MmsConfigResolver.DefaultSizeBytes / 1024;

            TxtMmsMaxKb.Text = kb.ToString();

            // 手动模式：只要用户填过 MMSC 就算手动
            var manual = !string.IsNullOrWhiteSpace(s.MmsManualMmsc);

            ChkMmsManual.IsChecked = manual;
            MmsManualPanel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;

            TxtMmsMmsc.Text = s.MmsManualMmsc ?? "";
            TxtMmsProxyIp.Text = s.MmsManualProxyIp ?? "";
            TxtMmsProxyPort.Text = s.MmsManualProxyPort > 0
                ? s.MmsManualProxyPort.ToString()
                : "80";
            TxtMmsApn.Text = s.MmsManualApn ?? "";
        }
        finally
        {
            _mmsSuppress = false;
        }

        ValidateMmsMaxKb();
        _ = RefreshMmsAutoAsync();
    }

    /// <summary>
    /// 刷新自动检测结果。
    ///
    /// 读 SIM 卡要发 AT+CRSM，可能慢（几秒），所以异步做，
    /// 期间界面显示「正在检测」。
    /// </summary>
    private async Task RefreshMmsAutoAsync()
    {
        var svc = Svc;

        if (svc is null)
        {
            MmsAutoTitle.Text = "服务未就绪";
            MmsAutoDetail.Text = "";
            return;
        }

        MmsAutoTitle.Text = "正在检测运营商…";
        MmsAutoDetail.Text = "正在读取 SIM 卡配置";

        try
        {
            // 模组连接是异步的，UI 初始化时可能还没连上。
            // 等最多 15 秒，期间每秒查一次快照有没有 IMSI。
            // 拿不到 IMSI 就匹配不了内置库，会误报"无法自动配置"。
            var snap = svc.Snapshot;

            for (var i = 0; i < 15 && string.IsNullOrWhiteSpace(snap?.Imsi); i++)
            {
                MmsAutoDetail.Text = $"正在等待模组连接…（{i + 1}/15）";
                await Task.Delay(1000).ConfigureAwait(true);
                snap = svc.Snapshot;
            }

            // 尝试从 SIM 读（可能超时，不阻塞太久）
            MmsCarrierDatabase.MmsProfile? sim = null;

            try
            {
                var reader = new MmsSimReader(svc.AtChannel);
                sim = await Task.Run(() => reader.TryRead(snap?.Carrier))
                    .ConfigureAwait(true);
            }
            catch
            {
                // SIM 读不到是常态，静默忽略，走内置库兜底
            }

            var overrides = BuildOverrides();
            var carrierName = snap?.Carrier;

            var resolved = MmsConfigResolver.Resolve(
                overrides,
                sim,
                imsi: snap?.Imsi,
                plmn: null,
                carrierName: carrierName);

            _mmsConfig = resolved;

            // 展示结果
            if (resolved.IsComplete)
            {
                MmsAutoTitle.Text = $"已自动配置：{carrierName ?? resolved.Apn}";

                var parts = new[]
                {
                    $"MMSC {resolved.MmscUrl}",
                    $"代理 {resolved.ProxyIp}:{resolved.ProxyPort}",
                    $"APN {resolved.Apn}",
                    $"上限 {resolved.MaxSizeBytes / 1024}KB"
                };

                MmsAutoDetail.Text = string.Join("  ·  ", parts.Where(p => !p.Contains("  ")));

                // 标注各项来源，让用户知道是自动匹配的还是手动填的
                if (resolved.Sources.Count > 0)
                {
                    var src = string.Join("，",
                        resolved.Sources
                            .Where(kv => kv.Key is "MMSC" or "APN" or "体积上限")
                            .Select(kv => $"{kv.Key}={kv.Value}"));

                    if (!string.IsNullOrEmpty(src))
                        MmsAutoDetail.Text += "\n来源：" + src;
                }
            }
            else
            {
                MmsAutoTitle.Text = "无法自动配置彩信";

                var missing = new System.Collections.Generic.List<string>();
                if (string.IsNullOrWhiteSpace(resolved.MmscUrl)) missing.Add("MMSC 地址");
                if (string.IsNullOrWhiteSpace(resolved.Apn)) missing.Add("彩信 APN");

                var hint = string.IsNullOrWhiteSpace(snap?.Imsi)
                    ? "模组尚未读取到 SIM 卡信息，请稍后点「保存」重试，或勾选「手动指定」填写。"
                    : "请勾选「手动指定」并填写，或确认 SIM 卡是三大运营商的卡。";

                MmsAutoDetail.Text = $"缺少：{string.Join("、", missing)}。\n{hint}";
            }

            // 体积上限回填（如果是自动匹配到的，显示运营商的建议值）
            if (!string.IsNullOrWhiteSpace(TxtMmsMaxKb.Text) &&
                int.TryParse(TxtMmsMaxKb.Text, out var userKb) &&
                userKb == MmsConfigResolver.DefaultSizeBytes / 1024 &&
                resolved.MaxSizeBytes != MmsConfigResolver.DefaultSizeBytes)
            {
                // 用户没改过（还是默认 300），而运营商建议不同 → 自动填入
                _mmsSuppress = true;
                TxtMmsMaxKb.Text = (resolved.MaxSizeBytes / 1024).ToString();
                _mmsSuppress = false;

                ValidateMmsMaxKb();
            }
        }
        catch (Exception ex)
        {
            MmsAutoTitle.Text = "检测失败";
            MmsAutoDetail.Text = "读取配置时出错：" + ex.Message;
        }
    }

    // ------------------------------------------------------------------ 交互

    private void ChkMmsManual_Changed(object sender, RoutedEventArgs e)
    {
        if (_mmsSuppress) return;

        var manual = ChkMmsManual.IsChecked == true;
        MmsManualPanel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;

        if (manual && string.IsNullOrWhiteSpace(TxtMmsMmsc.Text))
        {
            // 从自动检测结果里带出来，用户改一两个字段就行
            if (_mmsConfig is not null)
            {
                TxtMmsMmsc.Text = _mmsConfig.MmscUrl;
                TxtMmsProxyIp.Text = _mmsConfig.ProxyIp;
                TxtMmsProxyPort.Text = _mmsConfig.ProxyPort.ToString();
                TxtMmsApn.Text = _mmsConfig.Apn;
            }
        }
    }

    private void TxtMmsMaxKb_Changed(object sender, TextChangedEventArgs e)
    {
        if (_mmsSuppress) return;
        ValidateMmsMaxKb();
    }

    /// <summary>
    /// 实时校验体积输入。
    ///
    /// 边输入边提示，而不是等到点保存才报错 —— 用户能立刻知道错了。
    /// </summary>
    private void ValidateMmsMaxKb()
    {
        var (ok, _, err) = MmsConfigResolver.ParseSizeKb(TxtMmsMaxKb.Text);

        if (ok)
        {
            MmsMaxHint.Text = "";
            MmsMaxHint.Foreground = (System.Windows.Media.Brush)FindResource("TextDimBrush");
        }
        else
        {
            MmsMaxHint.Text = err;
            MmsMaxHint.Foreground = (System.Windows.Media.Brush)FindResource("ErrBrush");
        }
    }

    // ------------------------------------------------------------------ 保存

    private void BtnSaveMms_Click(object sender, RoutedEventArgs e)
    {
        var svc = Svc;
        if (svc is null) return;

        // ---- 1) 校验体积 ----
        var (sizeOk, sizeBytes, sizeErr) = MmsConfigResolver.ParseSizeKb(TxtMmsMaxKb.Text);

        if (!sizeOk)
        {
            ShowMmsValidation(sizeErr ?? "体积上限不正确", isError: true);
            return;
        }

        // ---- 2) 手动模式下校验各字段 ----
        string? mmsc = null;
        string? proxyIp = null;
        int proxyPort = 80;
        string? apn = null;

        if (ChkMmsManual.IsChecked == true)
        {
            var urlOk = MmsConfigResolver.ValidateMmscUrl(TxtMmsMmsc.Text);
            if (!urlOk.Ok)
            {
                ShowMmsValidation(urlOk.Error ?? "MMSC 地址不正确", isError: true);
                return;
            }

            var proxyOk = MmsConfigResolver.ValidateProxy(TxtMmsProxyIp.Text, TxtMmsProxyPort.Text);
            if (!proxyOk.Ok)
            {
                ShowMmsValidation(proxyOk.Error ?? "代理配置不正确", isError: true);
                return;
            }

            var apnOk = MmsConfigResolver.ValidateApn(TxtMmsApn.Text);
            if (!apnOk.Ok)
            {
                ShowMmsValidation(apnOk.Error ?? "APN 不正确", isError: true);
                return;
            }

            mmsc = TxtMmsMmsc.Text.Trim();
            proxyIp = TxtMmsProxyIp.Text.Trim();
            int.TryParse(TxtMmsProxyPort.Text.Trim(), out proxyPort);
            apn = TxtMmsApn.Text.Trim();
        }

        // ---- 3) 写入设置 ----
        svc.Settings.MmsMaxSizeBytes = sizeBytes;

        svc.Settings.MmsManualMmsc = mmsc;
        svc.Settings.MmsManualProxyIp = proxyIp;
        svc.Settings.MmsManualProxyPort = ChkMmsManual.IsChecked == true ? proxyPort : 0;
        svc.Settings.MmsManualApn = apn;

        // 兼容旧字段：MmscUrl 是 MmsService 实际读的那个
        svc.Settings.MmscUrl = mmsc ?? _mmsConfig?.MmscUrl ?? "";

        svc.SaveSettings();

        // ---- 4) 立即生效 ----
        svc.ApplyMmsSettings();

        ShowMmsValidation(
            $"已保存。体积上限 {sizeBytes / 1024}KB，" +
            (string.IsNullOrEmpty(svc.Settings.MmscUrl)
                ? "MMSC 尚未配置（无法收发彩信）"
                : $"MMSC {svc.Settings.MmscUrl}"),
            isError: false);

        SetStatus("彩信设置已保存");
    }

    private void ShowMmsValidation(string text, bool isError)
    {
        MmsValidationText.Text = text;
        MmsValidationText.Foreground = (System.Windows.Media.Brush)
            FindResource(isError ? "ErrBrush" : "OkBrush");
    }

    /// <summary>从界面组装用户覆盖项。</summary>
    private MmsConfigResolver.UserOverrides BuildOverrides()
    {
        var svc = Svc;
        if (svc is null) return new MmsConfigResolver.UserOverrides();

        return new MmsConfigResolver.UserOverrides
        {
            MmscUrl = svc.Settings.MmsManualMmsc,
            ProxyIp = svc.Settings.MmsManualProxyIp,
            ProxyPort = svc.Settings.MmsManualProxyPort > 0
                ? svc.Settings.MmsManualProxyPort
                : null,
            Apn = svc.Settings.MmsManualApn,
            MaxSizeBytes = null    // 体积走单独的处理，不在这里覆盖
        };
    }
}
