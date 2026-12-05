using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using SmsatBox.Core.App;

namespace SmsatBox.Ui.Theme;

/// <summary>
/// 主题管理。
///
/// 三种模式：跟随系统 / 强制深色 / 强制浅色。
/// 跟随系统时读注册表判断当前深浅，并监听系统变化实时切换。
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
        try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; }
        catch { /* 已释放 */ }
    }
}

/// <summary>
/// 配色切换。
///
/// Fluent 版的实现换了思路：
/// 不再「遍历画刷逐个改 Color」（旧做法，容易被冻结的画刷坑到），
/// 而是把整个 Colors.Light/Dark.xaml 资源字典换掉。
///
/// 只要界面上一律用 DynamicResource 引用颜色，
/// 换字典时 WPF 会重新解析全部引用，深浅切换就是原子的、不会漏项。
/// </summary>
public static class Palette
{
    private const string LightUri = "Theme/Colors.Light.xaml";
    private const string DarkUri = "Theme/Colors.Dark.xaml";

    private static bool? _currentDark;

    /// <summary>最近一次应用的是不是深色（没应用过为 null）。</summary>
    public static bool? CurrentDark => _currentDark;

    /// <summary>
    /// 把整套配色应用到应用级资源。
    /// </summary>
    /// <param name="appResources">Application.Current.Resources</param>
    /// <param name="dark">是否深色。</param>
    public static void Apply(ResourceDictionary? appResources, bool dark)
    {
        if (appResources is null) return;

        // ── 为什么不是「换掉 MergedDictionaries 里的那份字典」──
        //
        // 试过、不行的做法：找到 Theme/Fluent.xaml 里嵌套的 Colors.Light.xaml，
        // 把那一项替换成 Colors.Dark.xaml。
        // 结果是：窗口背景变了，但卡片、文字、侧栏全没变 —— 只有半个主题生效。
        //
        // 原因：替换 MergedDictionaries 里的子项只对该字典自己的监听者生效，
        // 已经解析过的 DynamicResource 引用不会全部被重新求值。
        // 而且嵌套层里的字典优先级高，改顶层还会被它盖回去。
        //
        // 可行做法：把配色表的每个 key **直接写进 Application.Current.Resources**。
        //　 ResourceDictionary 的索引器赋值会抛出 ResourcesChanged，
        //  DynamicResource 引用一定会重新解析 —— 这是主题切换唯一可靠的路子。
        //  顶层 key 的优先级也高于任何 MergedDictionaries，不会被旧的盖住。
        //
        // 这样 Colors.Light.xaml / Colors.Dark.xaml 仍然是配色表的唯一来源（可编辑），
        // 这里只负责把它「展开」到顶层。

        var source = new ResourceDictionary
        {
            Source = new Uri(dark ? DarkUri : LightUri, UriKind.Relative)
        };

        foreach (var key in source.Keys)
        {
            try
            {
                appResources[key] = source[key];
            }
            catch
            {
                // 个别 key 写不进去不该中断整轮切换
            }
        }

        _currentDark = dark;
    }

    /// <summary>按 key 取画刷；取不到返回透明，绝不抛。</summary>
    public static Brush Brush(string key, Brush? fallback = null)
    {
        try
        {
            var res = Application.Current?.TryFindResource(key);
            if (res is Brush b) return b;
        }
        catch
        {
            // 忽略，走 fallback
        }

        return fallback ?? Brushes.Transparent;
    }

    /// <summary>取当前主题的主色（带缓存过期，切主题后自动更新）。</summary>
    public static Color AccentColor => (Brush("AccentBrush") as SolidColorBrush)?.Color
                                       ?? Color.FromRgb(0x00, 0x67, 0xC0);

    /// <summary>把某个颜色按比例淡化，做成 chip 底色。</summary>
    public static SolidColorBrush Tint(Brush source, byte alpha)
    {
        var color = source is SolidColorBrush sb ? sb.Color : Color.FromRgb(0x00, 0x67, 0xC0);
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }
}
