namespace SmsatBox.Core.App;

/// <summary>
/// 主题模式。
///
/// 放在 Core 里是为了让配置能序列化，界面层直接用它，
/// 避免 Core 反过来依赖 WPF 的类型。
/// </summary>
public enum ThemeModeChoice
{
    /// <summary>跟随系统。</summary>
    System = 0,
    /// <summary>深色。</summary>
    Dark = 1,
    /// <summary>浅色。</summary>
    Light = 2
}
