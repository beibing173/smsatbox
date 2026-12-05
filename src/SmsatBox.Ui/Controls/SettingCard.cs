using System.Windows;
using System.Windows.Controls;

namespace SmsatBox.Ui.Controls;

/// <summary>
/// 设置页的分组卡片：标题 + 说明 + 右上角操作 + 内容。
///
/// 设置页有 8 个分组，以前每处都手写
/// Border / TextBlock(H2) / TextBlock(Dim) / Content，
/// 拆成控件后标题字号、间距、说明文字颜色都统一了。
///
/// 它继承 ContentControl 而不是 UserControl，这点很关键：
/// UserControl 有自己的 XAML namescope，里面的 x:Name 不会进 MainWindow 的
/// 名字作用域，code-behind 就取不到 TxtDeviceName 这些控件了。
/// ContentControl + 模板则会把 Content 里的内容留在宿主（MainWindow）的作用域。
/// </summary>
public class SettingCard : ContentControl
{
    static SettingCard()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(SettingCard),
            new FrameworkPropertyMetadata(typeof(SettingCard)));
    }

    /// <summary>分组标题。</summary>
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingCard),
            new PropertyMetadata(""));

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    /// <summary>标题下的一句说明，可为空。</summary>
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingCard),
            new PropertyMetadata(""));

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>标题行右侧的操作区（通常放一个小按钮）。</summary>
    public static readonly DependencyProperty HeaderActionProperty =
        DependencyProperty.Register(nameof(HeaderAction), typeof(object), typeof(SettingCard),
            new PropertyMetadata(null));

    public object? HeaderAction
    {
        get => GetValue(HeaderActionProperty);
        set => SetValue(HeaderActionProperty, value);
    }

    /// <summary>内容区上方额外留白。默认 16，紧跟标题时用。</summary>
    public static readonly DependencyProperty ContentSpacingProperty =
        DependencyProperty.Register(nameof(ContentSpacing), typeof(double), typeof(SettingCard),
            new PropertyMetadata(16d));

    public double ContentSpacing
    {
        get => (double)GetValue(ContentSpacingProperty);
        set => SetValue(ContentSpacingProperty, value);
    }
}
