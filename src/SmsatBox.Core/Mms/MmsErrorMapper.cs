using System.Collections.Generic;
using System.Net;

namespace SmsatBox.Core.Mms;

/// <summary>
/// MMSC 错误码转友好提示。
///
/// ══════════════════════════════════════════════════════════════
///  为什么要做这个
/// ══════════════════════════════════════════════════════════════
///
/// 直接给用户看「HTTP 413」等于没说 —— 用户不知道是自己图片太大、
/// 还是运营商不支持、还是网络有问题，也不知道该怎么办。
///
/// 每个错误码要回答两个问题：
///   ① 发生了什么（用户能懂的话）
///   ② 我该怎么做（可执行的动作）
///
/// ══════════════════════════════════════════════════════════════
///  MMSC 常见错误码（来自 3GPP 23.140 和三大运营商实测反馈）
/// ══════════════════════════════════════════════════════════════
///
/// HTTP 层：
///   400  请求格式错 —— 我们的 MMS PDU 不符合网关要求
///   401  需要认证 —— 代理配置错或 APN 不对
///   403  禁止 —— 号码未开通彩信业务
///   404  MMSC 路径不存在 —— MMSC URL 填错了
///   413  请求实体过大 —— 图片太大，这是最常见的错误
///   414  URL 过长
///   500  网关内部错误 —— MMSC 侧问题，稍后重试
///   502/503/504  网关不可用
///
/// 业务层（m-send-conf 里的状态码）：
///   128  事务失败
///   129  服务未开通
///   130  内容过大
///   131  内容不支持
///   132  收件人不存在
/// </summary>
public static class MmsErrorMapper
{
    /// <summary>映射结果。</summary>
    public sealed record FriendlyError(
        /// <summary>发生了什么（给用户看）。</summary>
        string Reason,
        /// <summary>怎么解决（可执行建议）。</summary>
        string? Action,
        /// <summary>是否是临时性问题（可以重试）。</summary>
        bool Retryable,
        /// <summary>原始错误（写日志用）。</summary>
        string Raw);

    /// <summary>
    /// 把 HTTP 状态码映射成友好提示。
    /// </summary>
    public static FriendlyError FromHttpStatus(int statusCode, int? pduBytes = null, int? limit = null)
    {
        var reason = "";
        string? action = null;
        var retryable = false;

        switch (statusCode)
        {
            case 400:
                reason = "MMSC 认为请求格式不正确，彩信被拒收";
                action = "这通常是我们发送的彩信结构不符合运营商网关要求。" +
                         "如果反复出现，请反馈这个问题（附上日志）。";
                break;

            case 401:
                reason = "MMSC 要求身份认证";
                action = "检查代理 IP 和端口是否正确（移动/联通 10.0.0.172:80，电信 10.0.0.200:80），" +
                         "以及彩信 APN 是否配置正确。";
                break;

            case 403:
                reason = "当前号码没有开通彩信业务，或该运营商拒绝此请求";
                action = "联系运营商确认这张卡是否开通了彩信。物联网卡通常不开通彩信。";
                break;

            case 404:
                reason = "MMSC 地址不存在";
                action = "检查设置里的 MMSC 地址是否正确（移动 mmsc.monternet.com，" +
                         "联通 mmsc.myuni.com.cn，电信 mmsc.vnet.mobi）。";
                break;

            case 413:
                // 最常见的错误，必须给出具体数字
                reason = limit is not null && pduBytes is not null
                    ? $"彩信体积 {pduBytes / 1024}KB 超过运营商限制 {limit / 1024}KB，被拒收"
                    : "彩信体积超过运营商的限制，被拒收";

                action = "减少图片数量，或在设置里调低「彩信体积上限」，" +
                         "也可以换一张更小的图片。";
                break;

            case 414:
                reason = "MMSC 地址过长";
                action = "检查 MMSC URL 是否填对了，不要带多余参数。";
                break;

            case 415:
                reason = "MMSC 不支持这个内容类型";
                action = "尝试只发文字，或换用 JPEG 格式的图片。";
                break;

            case 500:
                reason = "MMSC 服务端内部错误";
                action = "这是运营商侧的问题，稍后重试。";
                retryable = true;
                break;

            case 502:
            case 503:
            case 504:
                reason = "MMSC 暂时不可用";
                action = "稍等几分钟再试。如果持续失败，可能是当地网络到 MMSC 的链路有问题。";
                retryable = true;
                break;

            case 408:
                reason = "请求超时";
                action = "网络太慢或信号不好，换个位置再试。";
                retryable = true;
                break;

            default:
                if (statusCode >= 500)
                {
                    reason = $"MMSC 服务端错误（HTTP {statusCode}）";
                    action = "运营商侧问题，稍后重试。";
                    retryable = true;
                }
                else if (statusCode >= 400)
                {
                    reason = $"MMSC 拒绝请求（HTTP {statusCode}）";
                    action = "检查彩信配置是否正确。";
                }
                else
                {
                    reason = $"MMSC 返回异常状态（HTTP {statusCode}）";
                }
                break;
        }

        return new FriendlyError(reason, action, retryable, $"HTTP {statusCode}");
    }

    /// <summary>
    /// 把网络异常映射成友好提示。
    /// </summary>
    public static FriendlyError FromException(Exception ex)
    {
        return ex switch
        {
            OperationCanceledException =>
                new FriendlyError("彩信操作已取消", null, false, ex.GetType().Name),

            TimeoutException =>
                new FriendlyError(
                    "连接 MMSC 超时",
                    "检查信号强度；确认彩信 APN 是否配置正确。",
                    true,
                    ex.Message),

            System.Net.Http.HttpRequestException httpEx =>
                new FriendlyError(
                    "网络请求失败",
                    "检查数据网络是否可用，或稍后重试。",
                    true,
                    httpEx.Message),

            System.Net.Sockets.SocketException sockEx =>
                new FriendlyError(
                    "网络连接失败",
                    $"检查 APN 与信号。技术细节：{sockEx.SocketErrorCode}",
                    true,
                    sockEx.Message),

            UnauthorizedAccessException =>
                new FriendlyError(
                    "没有权限读取文件",
                    "检查图片文件是否被其他程序占用。",
                    false,
                    ex.Message),

            IOException ioEx =>
                new FriendlyError(
                    "读写文件失败",
                    "磁盘可能已满或文件被占用。",
                    true,
                    ioEx.Message),

            _ => new FriendlyError(
                "彩信处理失败：" + ex.Message,
                "如果反复出现，请反馈日志。",
                false,
                ex.ToString())
        };
    }

    /// <summary>
    /// 把 MMS 业务状态码（m-send-conf 里的）映射成友好提示。
    ///
    /// 参考 3GPP 23.140 附录 E。
    /// </summary>
    public static FriendlyError FromMmsStatus(int status)
    {
        return status switch
        {
            128 => new FriendlyError(
                "彩信发送失败（事务失败）",
                "运营商网关处理失败，稍后重试。", true, "MMS 128"),

            129 => new FriendlyError(
                "彩信服务未开通",
                "联系运营商确认彩信业务是否开通。", false, "MMS 129"),

            130 => new FriendlyError(
                "彩信内容过大，被拒收",
                "减少图片数量或调低体积上限。", false, "MMS 130"),

            131 => new FriendlyError(
                "彩信内容类型不被支持",
                "尝试只发文字，或换用 JPEG 图片。", false, "MMS 131"),

            132 => new FriendlyError(
                "收件人号码不存在",
                "检查号码是否正确。", false, "MMS 132"),

            133 => new FriendlyError(
                "服务被拒绝",
                "可能是运营商限制了此号码的彩信权限。", false, "MMS 133"),

            134 => new FriendlyError(
                "彩信已过期",
                "彩信在服务器上停留超时，重新发送。", true, "MMS 134"),

            135 => new FriendlyError(
                "收件人不在服务区",
                "对方可能关机或无信号，稍后重试。", true, "MMS 135"),

            _ => new FriendlyError(
                $"彩信发送返回状态 {status}",
                "未知状态码，稍后重试。", true, $"MMS {status}")
        };
    }

    /// <summary>
    /// 拼成一条给用户看的完整提示。
    /// </summary>
    public static string Format(FriendlyError err)
    {
        if (string.IsNullOrWhiteSpace(err.Action))
            return err.Reason;

        return err.Reason + "\n" + err.Action;
    }
}
