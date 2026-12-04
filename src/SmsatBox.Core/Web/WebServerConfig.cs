namespace SmsatBox.Core.Web;

/// <summary>
/// Web 服务配置。
/// </summary>
public sealed class WebServerConfig
{
    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }

    /// <summary>监听端口。</summary>
    public int Port { get; set; } = 8899;

    /// <summary>
    /// 监听地址。
    /// 0.0.0.0 = 局域网可访问（手机能连）；
    /// 127.0.0.1 = 只本机。
    /// </summary>
    public string BindAddress { get; set; } = "0.0.0.0";

    /// <summary>
    /// 访问口令。
    /// 手机首次打开要输入，防止同一局域网内别人随便看你的短信。
    /// 空字符串 = 不校验（不建议）。
    /// </summary>
    public string AccessCode { get; set; } = "";

    /// <summary>会话有效期（分钟）。</summary>
    public int SessionMinutes { get; set; } = 720;
}
