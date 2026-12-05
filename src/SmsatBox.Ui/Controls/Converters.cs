using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace SmsatBox.Ui.Controls;

/// <summary>
/// 空字符串 → Collapsed，非空 → Visible。
///
/// 给模板里的「说明文字」用：Description 没填时整行收起，
/// 而不是留一段空白把卡片撑高。
/// </summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var s = value as string;
        return string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// double → Thickness（四边相同）。
///
/// 模板里拿 SettingCard.ContentSpacing 直接当 Margin 用。
/// </summary>
public sealed class DoubleToUniformThicknessConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var d = value is double v ? v : 0d;
        return new Thickness(d);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// 画刷兜底：GlyphForeground 没设时回落到三级文字色。
///
/// 模板里用 Converter 而不是给 DependencyProperty 设默认值，
/// 是因为默认值要在注册时固定，而主题色是 DynamicResource，会随主题变。
/// </summary>
public sealed class GlyphBrushFallbackConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Brush b) return b;

        var fallback = Application.Current?.TryFindResource("TextTertiaryBrush");
        return fallback is Brush fb ? fb : Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
