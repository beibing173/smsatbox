using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SmsatBox.Ui.Theme;

/// <summary>
/// Mica / Acrylic 材质 + 标题栏着色。
///
/// 全部走 DwmSetWindowAttribute，按系统版本逐级降级：
///
///   Windows 11 22H2 (build ≥ 22621)
///       → DWMWA_SYSTEMBACKDROP_TYPE = 2 (Mica) / 3 (Acrylic)
///   Windows 11 21H2 (build ≥ 22000)
///       → DWMWA_MICA_EFFECT = 1029（未文档化的旧入口）
///   Windows 10
///       → 没有 Mica。只做两件事：
///           · 深色模式下告诉 DWM 用深色标题栏（build ≥ 17763 支持）
///           · 窗口背景用不透明纯色，保证观感一致、不出黑边
///
/// 关键点：一旦 Mica 生效，WPF 的 Window.Background 必须改成半透明/透明，
/// 否则会把系统材质整个盖住 —— 这是 Mica「没反应」最常见的原因。
/// </summary>
public static class MaterialHelper
{
    // ── DWM 属性 ID（来自 dwmapi.h 与社区逆向结果） ──
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWA_MICA_EFFECT_UNDOCUMENTED = 1029;

    private const int DWMSBT_AUTO = 0;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;       // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3;  // Acrylic
    private const int DWMSBT_TABBEDWINDOW = 4;     // Mica Alt

    private const int DWMWCP_DEFAULT = 0;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWCP_ROUNDSMALL = 3;

    /// <summary>当前窗口有没有真的拿到系统材质。</summary>
    public static bool IsMicaActive { get; private set; }

    /// <summary>系统是不是 Windows 11（build ≥ 22000）。</summary>
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>系统是不是 22H2 及以上（有正式的 SYSTEMBACKDROP_TYPE）。</summary>
    private static bool HasModernBackdrop => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>
    /// 给窗口套上材质。
    /// </summary>
    /// <param name="window">目标窗口。</param>
    /// <param name="dark">是否深色主题。</param>
    /// <param name="acrylic">true 用 Acrylic（更透），false 用 Mica。</param>
    /// <returns>是否成功拿到系统材质。</returns>
    public static bool Apply(Window window, bool dark, bool acrylic = false)
    {
        IsMicaActive = false;

        if (window is null) return false;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;

        try
        {
            // ── 1. 深色标题栏：Win10 1809+ 都支持，跟有没有 Mica 无关 ──
            SetDarkTitleBar(hwnd, dark);

            // ── 2. 圆角窗口：只有 Win11 认 ──
            if (IsWindows11)
                SetInt(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND);

            // ── 3. 材质 ──
            if (HasModernBackdrop)
            {
                var kind = acrylic ? DWMSBT_TRANSIENTWINDOW : DWMSBT_MAINWINDOW;

                if (SetInt(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, kind))
                    IsMicaActive = true;
            }
            else if (IsWindows11)
            {
                // 21H2：只能用未文档化的旧开关
                if (SetInt(hwnd, DWMWA_MICA_EFFECT_UNDOCUMENTED, 1))
                    IsMicaActive = true;
            }

            // ── 4. 让客户区边框和底色靠拢，去掉 Win11 上那条突兀的深色描边 ──
            if (IsWindows11)
            {
                // 0xFFFFFFFE = DWMWA_COLOR_NONE，交给系统决定
                SetInt(hwnd, DWMWA_BORDER_COLOR, unchecked((int)0xFFFFFFFE));
            }
        }
        catch
        {
            // DWM 调用失败就当作不支持，退回纯色，不影响功能
            IsMicaActive = false;
        }

        return IsMicaActive;
    }

    /// <summary>
    /// 把窗口背景设成「有材质就用半透明色，没材质就用纯色」。
    ///
    /// 这个方法负责让窗口内容区和 DWM 材质正确叠在一起。
    /// </summary>
    public static void ApplyBackground(Window window, Brush? tintBrush, Brush? solidBrush)
    {
        if (window is null) return;

        if (IsMicaActive && tintBrush is not null)
        {
            // 半透明层：让底层 Mica 透出来 —— 这就是「材质」的观感来源
            window.Background = tintBrush;
        }
        else if (solidBrush is not null)
        {
            window.Background = solidBrush;
        }
    }

    /// <summary>切换深浅色时同步标题栏与材质配色。</summary>
    public static void UpdateTheme(Window window, bool dark)
    {
        if (window is null) return;

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            SetDarkTitleBar(hwnd, dark);

            if (HasModernBackdrop)
            {
                // 材质类型本身不用改，但深浅切换后要重新刷一次
                SetInt(hwnd, DWMWA_SYSTEMBACKDROP_TYPE,
                    IsMicaActive ? DWMSBT_MAINWINDOW : DWMSBT_NONE);
            }
        }
        catch
        {
            // 忽略
        }
    }

    // ------------------------------------------------------------------ 内部

    private static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        // 20 是正式 ID；19 是 1809-1903 的旧 ID。两个都试，反正失败也只是返回 false
        if (!SetInt(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, dark ? 1 : 0))
            SetInt(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, dark ? 1 : 0);
    }

    private static bool SetInt(IntPtr hwnd, int attr, int value)
    {
        try
        {
            var v = value;
            return DwmSetWindowAttribute(hwnd, attr, ref v, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
