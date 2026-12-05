using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SmsatBox.Ui.Theme;

/// <summary>
/// 动效工具箱。
///
/// Fluent 的动效原则是「克制」：
///   · 只做淡入 + 极小位移（不超过 12px），不做缩放弹跳
///   · 时长 150-350ms，超过就有拖沓感
///   · 一律 EaseOut，进场快、收尾软
///
/// 全部用代码建 Storyboard，因为要复用的地方多数是动态生成的元素
/// （消息卡、通话卡），在 XAML 里写一遍遍太重。
/// </summary>
public static class MotionHelper
{
    /// <summary>标准进场：淡入 + 从下方 8px 归位。</summary>
    public static void Enter(FrameworkElement element, double fromOffset = 8,
        int milliseconds = 220, double fromOpacity = 0)
    {
        if (element is null) return;

        // 已经被移除或不可见时不动画，省得堆积无用 Storyboard
        if (!element.IsVisible && fromOpacity <= 0) { /* 仍要执行，首帧就是不可见 */ }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var group = new TransformGroup();
        var translate = new TranslateTransform(0, fromOffset);
        group.Children.Add(translate);
        element.RenderTransform = group;

        var fade = new DoubleAnimation
        {
            From = fromOpacity,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = ease
        };

        var slide = new DoubleAnimation
        {
            From = fromOffset,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = ease
        };

        element.BeginAnimation(UIElement.OpacityProperty, fade);
        translate.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    /// <summary>轻量进场：只淡入，不动位置。用于列表项。</summary>
    public static void FadeIn(UIElement element, int milliseconds = 180)
    {
        if (element is null) return;

        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    /// <summary>
    /// 带延迟的淡入，用来做「列表依次浮现」。
    /// 上限 8 项 —— 再多就会被用户察觉成「卡」。
    /// </summary>
    public static void StaggerIn(UIElement element, int index, int stepMs = 22,
        int baseDelayMs = 0)
    {
        if (element is null) return;

        var delay = baseDelayMs + Math.Min(index, 8) * stepMs;

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            BeginTime = TimeSpan.FromMilliseconds(delay),
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>退场：淡出。完成回调通常用来移除元素。</summary>
    public static void FadeOut(UIElement element, int milliseconds = 160, Action? onDone = null)
    {
        if (element is null) return;

        var fade = new DoubleAnimation
        {
            From = element.Opacity,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        if (onDone is not null)
            fade.Completed += (_, _) => onDone();

        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>
    /// 弹层进场：淡入 + 轻微上浮。
    /// 弹层的位移要比页面小，否则会显得在「跳」。
    /// </summary>
    public static void OverlayIn(FrameworkElement element, int milliseconds = 200)
        => Enter(element, fromOffset: 12, milliseconds: milliseconds);

    /// <summary>
    /// 数值滚动：统计数字变化时用。
    /// 让「总消息 12 → 13」不是硬跳，观感更细腻。
    /// </summary>
    public static void CountUp(UIElement element)
    {
        if (element is null) return;

        // 只做一个非常轻的缩放脉冲，避免直接动文本（会干扰读屏）
        var scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0, 0.5);
        element.RenderTransform = scale;

        var animation = new DoubleAnimation
        {
            From = 1.06,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}
