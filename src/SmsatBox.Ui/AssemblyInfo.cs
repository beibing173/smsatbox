using System.Windows;

// ═══════════════════════════════════════════════════════════════
//  Themes/Generic.xaml 自动查找
// ═══════════════════════════════════════════════════════════════
//
//  WPF 只有在程序集上声明了 ThemeInfo 特性时，才会去
//  Themes/Generic.xaml 里找自定义控件的默认样式（DefaultStyleKey）。
//
//  没有这一行会怎样：
//    SettingCard / EmptyStateView 的 Template 为 null，
//    控件被渲染成「什么都没有」—— 界面上整块卡片区域是空白，
//    但不会抛异常，所以很难发现。这是踩过的坑。
//
//  ThemeDictionaryLocation.None：
//    我们不按「系统主题」分文件（Light/Dark 的切换是自己做的
//    Palette.Apply，不是靠系统主题感知），所以不需要 WPF 的
//    主题专用字典那一套。GenericDictionaryLocation 指到同一处即可。
//
//  Assembly：无参构造意味着「用当前程序集」。
[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,
    ResourceDictionaryLocation.SourceAssembly)]
