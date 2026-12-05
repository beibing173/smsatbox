using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SmsatBox.Ui.Controls;

/// <summary>
/// 空状态占位：一个大图标 + 一句主文案 + 一句解释。
///
/// 抽成控件的理由：消息页、未接来电页、通讯录页、eSIM profile 列表
/// 都要同一个东西，以前是四处手写 StackPanel，字号和间距还不一致。
///
/// 注意这个控件只做展示 —— 代码里只会对它的 Visibility 赋值，不碰内部结构，
/// 所以放在 MainWindow 的 namescope 里用 x:Name 引用完全没问题。
/// </summary>
public class EmptyStateView : Control
{
    static EmptyStateView()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(EmptyStateView),
            new FrameworkPropertyMetadata(typeof(EmptyStateView)));
    }

    /// <summary>图标字形（Segoe MDL2 Assets 的字符，如 "\uE715"）。</summary>
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(EmptyStateView),
            new PropertyMetadata("\uE7BA"));

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>主文案，例如「还没有消息」。</summary>
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(EmptyStateView),
            new PropertyMetadata(""));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>解释文案，例如「收到短信后会显示在这里」。</summary>
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(EmptyStateView),
            new PropertyMetadata(""));

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>图标颜色。默认跟随三级文字色，可指定状态色。</summary>
    public static readonly DependencyProperty GlyphForegroundProperty =
        DependencyProperty.Register(nameof(GlyphForeground), typeof(Brush), typeof(EmptyStateView),
            new PropertyMetadata(null));

    public Brush? GlyphForeground
    {
        get => (Brush?)GetValue(GlyphForegroundProperty);
        set => SetValue(GlyphForegroundProperty, value);
    }
}
