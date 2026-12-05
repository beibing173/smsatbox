using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SmsatBox.Ui.Theme;

namespace SmsatBox.Ui.Controls;

/// <summary>
/// code-behind 里动态造控件时的公共小工具。
///
/// 为什么需要这一层：
///   消息卡、未接来电卡、服务端卡、卡槽卡、通讯录行都是运行时 new 出来的，
///   没法在 XAML 里套 Style；如果每处各写一套字号颜色，观感会散。
///   统一走这里，保证它们跟 XAML 里的控件用同一批 token。
///
/// 所有取色都用 Palette.Brush（内部走 TryFindResource），
/// 取不到给兜底色而不是抛异常 —— 动态构建过程中抛异常会让整个列表空白。
/// </summary>
internal static class Fluent
{
    // ──────────────────────────────────────────────────────────── 资源

    /// <summary>按 key 取画刷，取不到给透明。</summary>
    public static Brush Brush(string key) => Palette.Brush(key);

    /// <summary>按 key 取画刷，取不到给指定兜底。</summary>
    public static Brush Brush(string key, Brush fallback) => Palette.Brush(key, fallback);

    /// <summary>按 key 取颜色。</summary>
    public static Color Color(string key)
        => (Palette.Brush(key) as SolidColorBrush)?.Color ?? Colors.Gray;

    /// <summary>把某个主题色按 alpha 淡化，做 chip / 图标底。</summary>
    public static SolidColorBrush Tint(string brushKey, byte alpha)
    {
        var c = Color(brushKey);
        return new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>主题色淡版（直接用 AccentBrush）。</summary>
    public static SolidColorBrush AccentTint(byte alpha) => Tint("AccentBrush", alpha);

    // ──────────────────────────────────────────────────────────── 文本

    /// <summary>正文（14 / 主色）。</summary>
    public static TextBlock Text(string text, double size = 14, bool bold = false,
        string brushKey = "TextPrimaryBrush")
    {
        return new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)(Application.Current?.TryFindResource("FluentFontFamily")
                                      ?? new FontFamily("Microsoft YaHei UI")),
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brush(brushKey),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    /// <summary>次要说明文字（12 / 次要色，可换行）。</summary>
    public static TextBlock Caption(string text, string brushKey = "TextSecondaryBrush",
        double size = 12)
    {
        return new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)(Application.Current?.TryFindResource("FluentFontFamily")
                                      ?? new FontFamily("Microsoft YaHei UI")),
            FontSize = size,
            Foreground = Brush(brushKey),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = size + 7
        };
    }

    // ──────────────────────────────────────────────────────────── 容器

    /// <summary>
    /// 可悬停的卡片。
    ///
    /// 悬停不是换背景色（那会让 DynamicResource 画刷被改），
    /// 而是在上面盖一层 4% 的白色/黑色，用 Opacity 淡入淡出 ——
    /// 和 Controls.xaml 里按钮的做法一致。
    /// </summary>
    public static Border HoverCard(Brush? background = null)
    {
        var host = new Grid();

        var bg = new Border
        {
            Background = background ?? Brush("LayerBrush"),
            BorderBrush = Brush("StrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };
        host.Children.Add(bg);

        var hover = new Border
        {
            Background = Brush("SubtleHoverBrush"),
            CornerRadius = new CornerRadius(8),
            Opacity = 0
        };
        host.Children.Add(hover);

        var content = new ContentPresenter();
        host.Children.Add(content);

        var card = new Border
        {
            Child = host,
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Arrow
        };

        // 进场淡入交给调用方按索引错峰；这里只挂悬停反馈
        card.MouseEnter += (_, _) => Animate(hover, 1, 120);
        card.MouseLeave += (_, _) => Animate(hover, 0, 160);

        // 用 Tag 把内容槽透出去，调用方 card.Tag = new ContentControl...
        // 太绕，所以直接在返回的 Border 上暴露一个附加属性式入口
        CardContent.SetSlot(card, content);

        return card;
    }

    /// <summary>给 HoverCard 塞内容。</summary>
    public static void SetContent(Border card, UIElement content)
    {
        var slot = CardContent.GetSlot(card);
        if (slot is not null) slot.Content = content;
        else card.Child = content;
    }

    /// <summary>图标方块：圆角 8、淡色底、居中的字形。</summary>
    public static Border IconTile(string glyph, string brushKey, double size = 36)
    {
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(8),
            Background = Tint(brushKey, 0x1F),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)(Application.Current?.TryFindResource("FluentIconFontFamily")
                                          ?? new FontFamily("Segoe MDL2 Assets")),
                FontSize = size * 0.42,
                Foreground = Brush(brushKey),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    /// <summary>小标签（chip）：4px 圆角，可选实心。</summary>
    public static Border Chip(string text, string brushKey, bool filled = false)
    {
        var fgKey = filled ? "TextOnAccentBrush" : brushKey;

        return new Border
        {
            Background = filled ? Brush(brushKey) : Tint(brushKey, 0x1A),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush(fgKey)
            }
        };
    }

    /// <summary>中性标签：浅底 + 次要文字，用于运营商名这类信息。</summary>
    public static Border NeutralChip(string text)
    {
        return new Border
        {
            Background = Brush("LayerAltBrush"),
            BorderBrush = Brush("StrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = Brush("TextSecondaryBrush")
            }
        };
    }

    /// <summary>
    /// 可点的文字胶囊（验证码复制、回拨这类行内操作）。
    /// 悬停时底色加深，给「这里能点」的暗示。
    /// </summary>
    public static Border ActionPill(string text, string brushKey, Action onClick)
    {
        var baseLayer = new Border
        {
            Background = Tint(brushKey, brushKey == "AccentBrush" ? (byte)0x1A : (byte)0x22),
            CornerRadius = new CornerRadius(4)
        };

        var hoverLayer = new Border
        {
            Background = Tint(brushKey, 0x2E),
            CornerRadius = new CornerRadius(4),
            Opacity = 0
        };

        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(brushKey),
            Margin = new Thickness(11, 5, 11, 5)
        };

        var host = new Grid();
        host.Children.Add(baseLayer);
        host.Children.Add(hoverLayer);
        host.Children.Add(label);

        var pill = new Border
        {
            Child = host,
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };

        pill.MouseEnter += (_, _) => Animate(hoverLayer, 1, 100);
        pill.MouseLeave += (_, _) => Animate(hoverLayer, 0, 140);

        pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };

        return pill;
    }

    /// <summary>极小号文字按钮（服务端列表的 启用/编辑/删除）。</summary>
    public static Border SmallButton(string text, Action onClick,
        bool isDanger = false, double leftMargin = 0)
    {
        var brushKey = isDanger ? "ErrBrush" : "TextSecondaryBrush";

        var hover = new Border
        {
            Background = Brush("SubtleHoverBrush"),
            CornerRadius = new CornerRadius(4),
            Opacity = 0
        };

        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = Brush(brushKey),
            Margin = new Thickness(10, 5, 10, 5)
        };

        var host = new Grid();
        host.Children.Add(hover);
        host.Children.Add(label);

        var btn = new Border
        {
            Child = host,
            Background = Brush("LayerAltBrush"),
            BorderBrush = Brush("StrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(leftMargin, 0, 0, 0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };

        btn.MouseEnter += (_, _) => Animate(hover, 1, 100);
        btn.MouseLeave += (_, _) => Animate(hover, 0, 140);
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };

        return btn;
    }

    /// <summary>
    /// 「键 : 值」两列信息行。
    ///
    /// 自动往传入 Grid 里加 RowDefinition，调用方只负责设置 ColumnDefinitions。
    /// </summary>
    public static void AddRow(Grid grid, string label, string value, string? valueBrushKey = null)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = Brush("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 10),
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetRow(lbl, row);
        Grid.SetColumn(lbl, 0);

        var val = new TextBlock
        {
            Text = value,
            FontSize = 14,
            Foreground = Brush(valueBrushKey ?? "TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetRow(val, row);
        Grid.SetColumn(val, 1);

        grid.Children.Add(lbl);
        grid.Children.Add(val);
    }

    // ──────────────────────────────────────────────────────────── 动效

    /// <summary>淡入到指定透明度（不换画刷，只动 Opacity）。</summary>
    public static void Animate(UIElement element, double to, int milliseconds)
    {
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        });
    }
}

/// <summary>给 HoverCard 传递内容槽的附加属性。</summary>
internal static class CardContent
{
    private static readonly DependencyProperty SlotProperty =
        DependencyProperty.RegisterAttached("Slot", typeof(ContentPresenter), typeof(CardContent));

    public static void SetSlot(DependencyObject element, ContentPresenter value)
        => element.SetValue(SlotProperty, value);

    public static ContentPresenter? GetSlot(DependencyObject element)
        => element.GetValue(SlotProperty) as ContentPresenter;
}

