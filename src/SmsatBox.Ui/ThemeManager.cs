using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using SmsatBox.Core.App;

namespace SmsatBox.Ui;

/// <summary>
/// 主题管理。
///
/// 三种模式：跟随系统 / 强制深色 / 强制浅色。
/// 跟随系统时读注册表判断当前是深还是浅，并且监听系统变化实时切换。
///
/// 注意：只读注册表，绝不写入 —— 不能因为切主题就改掉用户的系统外观设置。
/// </summary>
public sealed class ThemeManager
{
    /// <summary>系统主题变化时触发（仅在 System 模式下才会实际应用）。</summary>
    public event Action<bool>? SystemThemeChanged;

    private bool _systemIsDark = true;

    public ThemeModeChoice Mode { get; private set; } = ThemeModeChoice.System;

    /// <summary>当前实际生效的是不是深色。</summary>
    public bool IsDark { get; private set; } = true;

    /// <summary>初始化：读系统主题并开始监听。</summary>
    public void Initialize(ThemeModeChoice mode)
    {
        _systemIsDark = ReadSystemIsDark();
        Mode = mode;
        IsDark = Resolve(mode);
        StartWatch();
    }

    /// <summary>切换模式并返回实际生效的深/浅。</summary>
    public bool SetMode(ThemeModeChoice mode)
    {
        Mode = mode;
        IsDark = Resolve(mode);
        return IsDark;
    }

    private bool Resolve(ThemeModeChoice mode) => mode switch
    {
        ThemeModeChoice.Dark => true,
        ThemeModeChoice.Light => false,
        _ => _systemIsDark
    };

    // ------------------------------------------------------------------ 系统主题

    /// <summary>
    /// 读系统当前是否深色。只读不写。
    ///
    /// AppsUseLightTheme = 0 → 深色，1 → 浅色。
    /// 键不存在时按深色处理（Win10 早期版本没有这个键）。
    /// </summary>
    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            if (key?.GetValue("AppsUseLightTheme") is int light)
                return light == 0;

            return true;
        }
        catch
        {
            return true;
        }
    }

    private void StartWatch()
    {
        try
        {
            // SystemEvents 是静态类，只能挂静态事件
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        catch
        {
            // 监听不了就只用手动切换，不影响功能
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General &&
            e.Category != UserPreferenceCategory.VisualStyle)
            return;

        var nowDark = ReadSystemIsDark();
        if (nowDark == _systemIsDark) return;

        _systemIsDark = nowDark;

        // 只有在「跟随系统」模式下才真的切
        if (Mode == ThemeModeChoice.System)
        {
            IsDark = nowDark;
            SystemThemeChanged?.Invoke(nowDark);
        }
    }

    /// <summary>停止监听（窗口关闭时调用）。</summary>
    public void Dispose()
    {
        try
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
        catch { /* 已释放 */ }
    }
}

/// <summary>
/// 配色方案：一套深色、一套浅色。
///
/// 关键：界面上所有颜色引用都必须用 DynamicResource，
/// 这样改画刷的 Color 时 WPF 会重新解析并刷新。
/// 如果用 StaticResource，改了也不生效 —— 这是之前主题切换没反应的根因。
///
/// 另外画刷本身必须在声明时不冻结（不加 x:Static 到 Freeze），
/// 否则 IsFrozen 为 true 时改不了，只能换新实例。
/// </summary>
public sealed class Palette
{
    // 深色
    private static readonly (string Key, Color C)[] Dark =
    {
        ("Bg", Color.FromRgb(0x0F, 0x14, 0x1C)),
        ("Panel", Color.FromRgb(0x16, 0x1C, 0x26)),
        ("Card", Color.FromRgb(0x1D, 0x25, 0x32)),
        ("BorderBrush2", Color.FromRgb(0x28, 0x31, 0x3F)),
        ("Text", Color.FromRgb(0xE8, 0xED, 0xF5)),
        ("TextDim", Color.FromRgb(0x8B, 0x97, 0xA8)),
        ("Input", Color.FromRgb(0x12, 0x18, 0x21)),
        ("Hover", Color.FromRgb(0x1E, 0x28, 0x36))
    };

    // 浅色
    private static readonly (string Key, Color C)[] Light =
    {
        ("Bg", Color.FromRgb(0xF4, 0xF7, 0xFB)),
        ("Panel", Color.FromRgb(0xFF, 0xFF, 0xFF)),
        ("Card", Color.FromRgb(0xFF, 0xFF, 0xFF)),
        ("BorderBrush2", Color.FromRgb(0xDC, 0xE3, 0xED)),
        ("Text", Color.FromRgb(0x1A, 0x21, 0x2C)),
        ("TextDim", Color.FromRgb(0x6B, 0x77, 0x88)),
        ("Input", Color.FromRgb(0xF2, 0xF5, 0xFA)),
        ("Hover", Color.FromRgb(0xEC, 0xF1, 0xF8))
    };

    /// <summary>把整套配色应用到资源字典。</summary>
    public static void Apply(ResourceDictionary res, bool dark)
    {
        var set = dark ? Dark : Light;

        foreach (var (key, color) in set)
        {
            // 画刷 key 有两种命名（BgBrush / BorderBrush2），统一处理
            var brushKeys = key == "BorderBrush2"
                ? new[] { "BorderBrush2" }
                : new[] { key + "Brush" };

            foreach (var bk in brushKeys)
            {
                if (res.Contains(bk) && res[bk] is SolidColorBrush brush)
                {
                    if (brush.IsFrozen)
                        res[bk] = new SolidColorBrush(color);   // 冻结过只能换新的
                    else
                        brush.Color = color;
                }
                else
                {
                    res[bk] = new SolidColorBrush(color);
                }
            }
        }
    }
}
