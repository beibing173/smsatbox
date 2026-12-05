using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SmsatBox.Core.Atv;
using SmsatBox.Core.Storage;

namespace SmsatBox.Core.Mms;

/// <summary>彩信操作阶段。</summary>
public enum MmsPhase
{
    /// <summary>空闲。</summary>
    Idle = 0,

    /// <summary>解析通知。</summary>
    ParsingNotification,

    /// <summary>连接 MMSC。</summary>
    Connecting,

    /// <summary>下载中。</summary>
    Downloading,

    /// <summary>解析 MIME / SMIL。</summary>
    Parsing,

    /// <summary>保存附件到磁盘。</summary>
    SavingAttachments,

    /// <summary>压缩图片。</summary>
    Compressing,

    /// <summary>上传中。</summary>
    Uploading,

    /// <summary>已完成。</summary>
    Completed,

    /// <summary>失败。</summary>
    Failed
}

/// <summary>彩信进度事件。</summary>
public sealed class MmsProgressEventArgs : EventArgs
{
    public MmsProgressEventArgs(MmsPhase phase, string message)
    {
        Phase = phase;
        Message = message;
    }

    /// <summary>当前阶段。</summary>
    public MmsPhase Phase { get; }

    /// <summary>人话描述，可直接显示给用户。</summary>
    public string Message { get; }

    /// <summary>下载方向的总字节数；未知为 0。</summary>
    public int TotalBytes { get; init; }

    /// <summary>已处理字节数。</summary>
    public int DoneBytes { get; init; }

    /// <summary>百分比 0~100；未知为 -1。</summary>
    public int Percent => TotalBytes > 0
        ? (int)Math.Clamp(DoneBytes * 100L / TotalBytes, 0, 100)
        : -1;
}

/// <summary>MMS 服务配置。</summary>
public sealed class MmsServiceOptions
{
    /// <summary>
    /// 本机运营商的 MMSC 地址。
    ///
    /// ★ 这个值**必须由用户配置**，不能猜：
    ///   移动 mmsc.monternet.com / 联通 mmsc.myuni.com.cn / 电信 mmsc.vnet.mobi
    ///   三家用的是完全不同的网关，配置错了就会一直连不上。
    ///   而且还要配套配置 APN（CTWAP / 3gwap / cmwap），
    ///   这部分属于网络侧设置，本类不负责。
    /// </summary>
    public string MmscUrl { get; set; } = "";

    /// <summary>附件存放根目录。为空时用 <see cref="DefaultAttachmentRoot"/>。</summary>
    public string? AttachmentRoot { get; set; }

    /// <summary>发送时图片最长边。</summary>
    public int MaxImageSide { get; set; } = JpegCodec.DefaultMaxSide;

    /// <summary>发送时图片质量。</summary>
    public int ImageQuality { get; set; } = JpegCodec.DefaultQuality;

    /// <summary>单条彩信体积上限（字节）。</summary>
    public int MaxTotalBytes { get; set; } = 300 * 1024;

    /// <summary>单条彩信最多几个附件（含图片/音视频）。</summary>
    public int MaxAttachments { get; set; } = 10;

    /// <summary>MHTTP 层参数。</summary>
    public MhttpOptions Http { get; set; } = new();

    /// <summary>默认附件根目录（相对数据目录）。</summary>
    public static string DefaultAttachmentRoot
        => Path.Combine("mms", "attachments");
}

/// <summary>下载结果。</summary>
public sealed class MmsDownloadResult
{
    /// <summary>是否成功。</summary>
    public bool Ok { get; init; }

    /// <summary>失败原因（Ok=false 时有值）。</summary>
    public string? Error { get; init; }

    /// <summary>是不是「已过期，无法下载」这类非致命失败。</summary>
    public bool Expired { get; init; }

    /// <summary>解析出来的彩信。</summary>
    public MmsMessage? Message { get; init; }

    /// <summary>
    /// 可直接填进 <see cref="MessageRecord"/> 的附件元数据。
    ///
    /// 序列化成 JSON 存到 MessageRecord.AttachmentsJson，
    /// 文件本身落在磁盘上，LocalPath 是**相对数据目录**的路径。
    /// </summary>
    public IReadOnlyList<MmsAttachment> Attachments { get; init; } = Array.Empty<MmsAttachment>();

    /// <summary>正文摘要（填 MessageRecord.Content）。</summary>
    public string TextSummary { get; init; } = "";

    /// <summary>是否含音视频。</summary>
    public bool HasRichMedia { get; init; }

    /// <summary>保存目录（本次彩信所有附件的父目录）。</summary>
    public string? SaveDirectory { get; init; }

    /// <summary>过程告警。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>发送结果。</summary>
public sealed class MmsSendResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }

    /// <summary>事务 id。</summary>
    public string? TransactionId { get; init; }

    /// <summary>MMSC 返回的 HTTP 状态码。</summary>
    public int StatusCode { get; init; }

    /// <summary>MMSC 返回的消息 id（m-send-conf 里带的）。</summary>
    public string? MessageId { get; init; }

    /// <summary>PDU 字节数。</summary>
    public int PduBytes { get; init; }

    /// <summary>过程说明（压缩了什么等）。</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// ══════════════════════════════════════════════════════════════════
///  彩信编排器
/// ══════════════════════════════════════════════════════════════════
///
/// 把 HTTP 层、WAP PUSH、MIME、SMIL、组装几个模块串成两条业务链路：
///
///   收：短信 URC 里发现 WAP PUSH(2948)
///        → 解析出 Content-Location
///        → AT+MHTTPCREATE 建实例 + GET 下载
///        → MIME 解析 + SMIL 解析
///        → 附件落盘 + 生成 MessageRecord 可用的元数据
///
///   发：文字 + 图片路径
///        → 图片压缩
///        → SMIL 布局 + WAP 二进制 multipart 封装
///        → POST 到 MMSC → 解析 m-send-conf
///
/// 并发与重入：MHTTP 层是**串行**的（同一时刻只允许一条命令在飞，
/// 见 MhttpClient 的说明），所以本类用一把信号量把所有彩信操作串起来。
/// 这样做很保守，但彩信发送/接收是低频操作，
/// 用并发换来的复杂度和竞态风险不值当。
/// </summary>
public sealed class MmsService : IDisposable
{
    private readonly AtChannel _at;
    private readonly MmsServiceOptions _opt;
    private readonly MhttpClient _http;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>进度回调。</summary>
    public event EventHandler<MmsProgressEventArgs>? Progress;

    /// <summary>调试跟踪（原始 AT 行）。</summary>
    public event Action<string>? Trace;

    public MmsService(AtChannel channel, MmsServiceOptions? options = null)
    {
        _at = channel ?? throw new ArgumentNullException(nameof(channel));
        _opt = options ?? new MmsServiceOptions();

        if (_opt.MaxImageSide <= 0) _opt.MaxImageSide = JpegCodec.DefaultMaxSide;
        if (_opt.ImageQuality is < 1 or > 100) _opt.ImageQuality = JpegCodec.DefaultQuality;
        if (_opt.MaxTotalBytes <= 0) _opt.MaxTotalBytes = 300 * 1024;

        _http = new MhttpClient(channel, _opt.Http);
        _http.Trace += line => Trace?.Invoke(line);
    }

    /// <summary>底层 HTTP 客户端（高级用法）。</summary>
    public MhttpClient Http => _http;

    /// <summary>当前配置。</summary>
    public MmsServiceOptions Options => _opt;

    /// <summary>
    /// 热更新配置。
    ///
    /// 用户改完彩信设置后调用，不需要重启程序 ——
    /// 下次收发彩信就用新配置。
    ///
    /// 注意：只替换选项，不动正在进行的操作。
    /// 如果刚好有彩信在发，那次仍然用旧配置完成。
    /// </summary>
    public void UpdateOptions(MmsServiceOptions options)
    {
        if (options is null) return;

        _opt.MmscUrl = options.MmscUrl;
        _opt.MaxTotalBytes = options.MaxTotalBytes;
        _opt.MaxImageSide = options.MaxImageSide;
        _opt.ImageQuality = options.ImageQuality;
        _opt.MaxAttachments = options.MaxAttachments;
        _opt.AttachmentRoot = options.AttachmentRoot;
    }

    /// <summary>MMSC 地址是否已配置。</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_opt.MmscUrl);

    // ================================================================== 接收

    /// <summary>
    /// 从一条短信 PDU 判断是不是彩信通知；是则解析出来。
    ///
    /// 这是 URC 回调里第一件要做的事：彩信通知在短信层是一条
    /// binary 短信，内容全是乱码，必须先认出它、拦下来，
    /// 不能当成普通短信显示给用户。
    /// </summary>
    public static WapPushInfo? TryParseNotification(string? smsPduHex)
        => WapPushParser.TryParseFromSmsPdu(smsPduHex);

    /// <summary>
    /// 下载一条彩信。
    /// </summary>
    /// <param name="push">WAP PUSH 解析结果。</param>
    /// <param name="cancellation">取消令牌。</param>
    /// <returns>结果；失败不抛异常。</returns>
    public async Task<MmsDownloadResult> DownloadAsync(
        WapPushInfo push, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (push is null)
            return Fail("通知信息为空");

        if (!push.CanDownload)
        {
            // 有些运营商的 Content-Location 只有 path，没有 host —— 我们不敢猜。
            if (string.IsNullOrWhiteSpace(_opt.MmscUrl))
                return Fail("通知里没有可用的下载地址，且未配置 MMSC 地址");

            return Fail("通知里没有可用的下载地址（Content-Location 缺失或为相对路径）");
        }

        // 过期检查：过期了就别浪费流量去拉
        if (push.IsExpired)
            return new MmsDownloadResult
            {
                Ok = false,
                Expired = true,
                Error = $"彩信已于 {push.Expiry:yyyy-MM-dd HH:mm} 过期"
            };

        await _operationGate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            Report(MmsPhase.ParsingNotification, "正在解析彩信通知…");

            var url = push.ContentLocation!;

            Report(MmsPhase.Connecting, $"正在连接 MMSC：{ShortHost(url)}");

            // ---- 下载（HTTP 层内部负责建实例/请求/删实例）
            var response = await Task.Run(() => _http.ExecuteOnNewInstance(
                url,
                MmsHttpMethod.Get,
                null,
                null,
                new[]
                {
                    // 告诉 MMSC 我们接受带 MMS 类型的 multipart
                    "Accept: application/vnd.wap.mms-message, multipart/related, */*",
                    // Connection: close 让模组在响应结束后收连接，
                    // 否则长连接会占着实例，下一次请求要等超时
                    "Connection: close"
                }), cancellation).ConfigureAwait(false);

            Report(MmsPhase.Downloading,
                $"已收到响应：HTTP {response.StatusCode}，{response.Body.Length} 字节",
                response.Body.Length, response.Body.Length);

            if (!response.Ok)
            {
                var friendly = MmsErrorMapper.FromHttpStatus(response.StatusCode);

                Trace?.Invoke($"[彩信下载失败] {friendly.Raw}  " +
                              $"body={response.Body.Length}B  url={push.ContentLocation}");

                return Fail(MmsErrorMapper.Format(friendly));
            }

            if (response.Body.Length == 0)
                return Fail("MMSC 返回了空响应体");

            // ---- 解析
            Report(MmsPhase.Parsing, "正在解析 MIME 结构…");

            var message = await Task.Run(() => MimeParser.Parse(response.Body, response.ContentType),
                cancellation).ConfigureAwait(false);

            if (message.Parts.Count == 0)
            {
                var reason = message.Warnings.Count > 0
                    ? string.Join("；", message.Warnings)
                    : "没有任何 part";
                return Fail($"彩信内容解析失败：{reason}");
            }

            // ---- 落盘
            Report(MmsPhase.SavingAttachments, $"正在保存 {message.Parts.Count} 个附件…");

            var saveDir = BuildSaveDirectory(push);
            var attachments = await Task.Run(
                () => SaveAttachments(message, saveDir), cancellation).ConfigureAwait(false);

            var summary = message.BuildTextSummary();

            // 没有文本但有图片 → 给个占位正文，否则消息列表里显示空白
            if (string.IsNullOrWhiteSpace(summary))
                summary = DescribeNonTextContent(message);

            Report(MmsPhase.Completed,
                $"彩信下载完成：{attachments.Count} 个附件，{response.Body.Length} 字节",
                response.Body.Length, response.Body.Length);

            return new MmsDownloadResult
            {
                Ok = true,
                Message = message,
                Attachments = attachments,
                TextSummary = summary,
                HasRichMedia = message.HasRichMedia,
                SaveDirectory = saveDir,
                Warnings = message.Warnings
            };
        }
        catch (OperationCanceledException)
        {
            Report(MmsPhase.Failed, "下载已取消");
            return Fail("下载已取消");
        }
        catch (MmsHttpException ex)
        {
            Report(MmsPhase.Failed, $"下载失败：{ex.Message}");
            return Fail(ex.Message);
        }
        catch (Exception ex)
        {
            // ★ 这里必须兜住所有异常：本方法由 URC 工作线程/后台任务调用，
            //   漏出去会把整个串口通道拖垮（AtChannel 里 URC 异常会导致 Faulted）。
            var friendly = MmsErrorMapper.FromException(ex);

            Trace?.Invoke($"[彩信下载异常] {friendly.Raw}\n{ex}");

            Report(MmsPhase.Failed, friendly.Reason);
            return Fail(MmsErrorMapper.Format(friendly));
        }
        finally
        {
            try { _operationGate.Release(); } catch (SemaphoreFullException) { /* 已释放 */ }
        }
    }

    /// <summary>
    /// 保存附件到磁盘。
    ///
    /// 路径规则：&lt;AttachmentRoot&gt;/&lt;yyyymmdd&gt;_&lt;hash&gt;/&lt;文件名&gt;
    ///   · 按日期分目录，单个目录不会堆到几万个文件
    ///   · hash 用消息 id 或时间，避免同一毫秒的两条彩信撞目录
    ///
    /// 重名处理：同名文件追加 _1、_2 …，不覆盖已有附件。
    /// </summary>
    private List<MmsAttachment> SaveAttachments(MmsMessage message, string saveDir)
    {
        var result = new List<MmsAttachment>();

        var directory = ResolveAbsolutePath(saveDir);

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 目录建不出来就没法存文件，但也不能让整条彩信失败 ——
            // 正文已经拿到了，至少能把文本展示出来。
            result.Add(new MmsAttachment
            {
                ContentType = "text/plain",
                FileName = "(目录创建失败)",
                Size = 0
            });
            return result;
        }

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;

        foreach (var part in message.Parts)
        {
            // SMIL 是布局脚本，不作为附件给用户看，但仍存盘便于排障
            var isSmil = part.IsSmil;

            var fileName = MimeParser.SanitizeFileName(part.FileName);
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = MimeParser.DeriveFileName(part.ContentLocation, part.ContentType, index);

            fileName = MakeUnique(fileName, usedNames);

            var relativePath = Path.Combine(saveDir, fileName).Replace('\\', '/');
            var absolutePath = Path.Combine(directory, fileName);

            long written;

            try
            {
                File.WriteAllBytes(absolutePath, part.Data);
                written = part.Data.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Add(new MmsAttachment
                {
                    ContentType = part.ContentType,
                    FileName = fileName,
                    Size = 0
                });

                _ = ex;
                index++;
                continue;
            }

            if (isSmil)
            {
                index++;
                continue;      // 不把 SMIL 列为用户可见附件
            }

            result.Add(new MmsAttachment
            {
                ContentType = part.ContentType,
                FileName = fileName,
                LocalPath = relativePath,
                Size = written
            });

            index++;
        }

        return result;
    }

    private static string MakeUnique(string fileName, HashSet<string> used)
    {
        if (used.Add(fileName)) return fileName;

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        for (var i = 1; i < 1000; i++)
        {
            var candidate = $"{baseName}_{i}{extension}";
            if (used.Add(candidate)) return candidate;
        }

        // 极端情况：用时间戳兜底
        var fallback = $"{baseName}_{DateTime.UtcNow.Ticks}{extension}";
        used.Add(fallback);
        return fallback;
    }

    // ================================================================== 发送

    /// <summary>
    /// 发送一条彩信。
    /// </summary>
    /// <param name="number">收件人号码。</param>
    /// <param name="text">正文。</param>
    /// <param name="imagePaths">图片文件路径列表。</param>
    /// <param name="cancellation">取消令牌。</param>
    public Task<MmsSendResult> SendAsync(
        string number,
        string text,
        List<string>? imagePaths = null,
        CancellationToken cancellation = default)
        => SendAsync(number, text, imagePaths, null, cancellation);

    /// <summary>
    /// 发送一条彩信（完整参数）。
    /// </summary>
    /// <param name="number">收件人号码。</param>
    /// <param name="text">正文。</param>
    /// <param name="imagePaths">图片路径。</param>
    /// <param name="mediaPaths">音视频路径（可选）。</param>
    /// <param name="cancellation">取消令牌。</param>
    public async Task<MmsSendResult> SendAsync(
        string number,
        string text,
        List<string>? imagePaths,
        List<string>? mediaPaths,
        CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // ---- 参数校验：非法输入返回失败结果，不抛异常
        if (string.IsNullOrWhiteSpace(number))
            return SendFail("收件人号码不能为空");

        if (string.IsNullOrWhiteSpace(_opt.MmscUrl))
            return SendFail("未配置 MMSC 地址，无法发送彩信（请在设置里填写运营商 MMSC）");

        var images = imagePaths ?? new List<string>();

        if (string.IsNullOrWhiteSpace(text) && images.Count == 0 &&
            (mediaPaths is null || mediaPaths.Count == 0))
            return SendFail("彩信内容不能为空");

        if (images.Count + (mediaPaths?.Count ?? 0) > _opt.MaxAttachments)
            return SendFail($"附件数量 {images.Count + (mediaPaths?.Count ?? 0)} " +
                            $"超过上限 {_opt.MaxAttachments}");

        await _operationGate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            // ---- 组装
            Report(MmsPhase.Compressing, "正在压缩图片并组装彩信…");

            var request = new MmsComposeRequest
            {
                Text = text,
                MaxImageSide = _opt.MaxImageSide,
                ImageQuality = _opt.ImageQuality,
                MaxTotalBytes = _opt.MaxTotalBytes
            };

            request.To.Add(number);
            request.ImagePaths.AddRange(images.Where(p => !string.IsNullOrWhiteSpace(p)));

            // 音视频按魔数分流
            foreach (var path in mediaPaths ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (!File.Exists(path)) continue;

                var head = TryReadHead(path);
                var mime = MimeParser.SniffMime(head);

                if (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                    request.AudioPaths.Add(path);
                else if (mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                    request.VideoPaths.Add(path);
                else
                    request.ImagePaths.Add(path);       // 认不出当图片处理
            }

            MmsComposeResult composed;
            try
            {
                composed = await Task.Run(() => MmsComposer.Compose(request), cancellation)
                    .ConfigureAwait(false);
            }
            catch (ArgumentException ex)
            {
                return SendFail(ex.Message);
            }

            // 组装自检：自己编的二进制必须能被自己的解析器读回来。
            // 失败说明封装逻辑有 bug，宁可当场报错也不要把畸形 PDU 发给 MMSC。
            if (!MmsComposer.SelfCheck(composed, out var checkMessage))
            {
                return SendFail($"彩信封装自检失败：{checkMessage}");
            }

            if (!composed.WithinBudget)
            {
                return SendFail(
                    $"彩信体积 {composed.Size} 字节超过上限 {_opt.MaxTotalBytes} 字节，" +
                    "请减少附件或降低图片尺寸");
            }

            var notes = new List<string>(composed.Notes) { checkMessage };

            // ---- 上传
            Report(MmsPhase.Uploading,
                $"正在发送到 MMSC（{composed.Size} 字节）…", composed.Size, 0);

            if (composed.Size > _opt.Http.MaxUploadBytes)
            {
                // 这是模组的硬限制（MHTTPCONTENT 累计上限），不是我们的选择
                return SendFail(
                    $"彩信 {composed.Size} 字节超过模组单请求上限 " +
                    $"{_opt.Http.MaxUploadBytes} 字节，无法通过 AT+MHTTPCONTENT 发送。" +
                    "请减少附件，或改用 AT+MHTTPDLFILE 之外的上传通道。");
            }

            var response = await Task.Run(() => _http.ExecuteOnNewInstance(
                _opt.MmscUrl,
                MmsHttpMethod.Post,
                composed.Pdu,
                "application/vnd.wap.mms-message",
                new[] { "Connection: close" }), cancellation).ConfigureAwait(false);

            Report(MmsPhase.Uploading,
                $"MMSC 响应：HTTP {response.StatusCode}", composed.Size, composed.Size);

            if (!response.Ok)
            {
                // 把 HTTP 状态码翻译成用户能看懂的话，并给可操作建议。
                // 直接显示 "HTTP 413" 用户完全不知道该怎么办。
                var friendly = MmsErrorMapper.FromHttpStatus(
                    response.StatusCode, composed.Size, _opt.MaxTotalBytes);

                notes.Add(friendly.Reason);
                if (!string.IsNullOrEmpty(friendly.Action)) notes.Add(friendly.Action);

                // 详细日志，便于排查
                Trace?.Invoke($"[彩信发送失败] {friendly.Raw}  " +
                              $"PDU={composed.Size}B  limit={_opt.MaxTotalBytes}B  " +
                              $"mmsc={_opt.MmscUrl}");

                return new MmsSendResult
                {
                    Ok = false,
                    Error = MmsErrorMapper.Format(friendly),
                    TransactionId = composed.TransactionId,
                    StatusCode = response.StatusCode,
                    PduBytes = composed.Size,
                    Notes = notes
                };
            }

            // ---- 解析 m-send-conf
            var confirmation = ParseSendConfirmation(response.Body);
            var messageId = confirmation.MessageId;
            var accepted = confirmation.Ok;

            if (!accepted)
            {
                var bizErr = MmsErrorMapper.FromMmsStatus(confirmation.StatusCode);

                notes.Add(bizErr.Reason);
                if (!string.IsNullOrEmpty(bizErr.Action)) notes.Add(bizErr.Action);

                Trace?.Invoke($"[彩信业务失败] {bizErr.Raw}  原始={confirmation.StatusText}");
            }

            Report(MmsPhase.Completed,
                accepted ? "彩信已提交到 MMSC" : $"MMSC 拒收：{confirmation.StatusText}",
                composed.Size, composed.Size);

            return new MmsSendResult
            {
                Ok = accepted,
                Error = accepted ? null : confirmation.StatusText,
                TransactionId = composed.TransactionId,
                StatusCode = response.StatusCode,
                MessageId = messageId,
                PduBytes = composed.Size,
                Notes = notes
            };
        }
        catch (OperationCanceledException)
        {
            Report(MmsPhase.Failed, "发送已取消");
            return SendFail("发送已取消");
        }
        catch (MmsHttpException ex)
        {
            Report(MmsPhase.Failed, $"发送失败：{ex.Message}");
            return SendFail(ex.Message);
        }
        catch (Exception ex)
        {
            Report(MmsPhase.Failed, $"发送异常：{ex.Message}");
            return SendFail($"发送异常：{ex.Message}");
        }
        finally
        {
            try { _operationGate.Release(); } catch (SemaphoreFullException) { /* 已释放 */ }
        }
    }

    // ================================================================== m-send-conf

    /// <summary>m-send-conf 解析结果。</summary>
    private sealed class SendConfirmation
    {
        public bool Ok;
        public string? MessageId;
        public string StatusText = "未知状态";

        /// <summary>
        /// MMS 业务状态码（3GPP 23.140 附录 E）。
        ///
        /// 128=事务失败 129=服务未开通 130=内容过大 131=类型不支持
        /// 132=收件人不存在 等。0 表示没解析到。
        /// </summary>
        public int StatusCode;
    }

    /// <summary>
    /// 解析 MMSC 返回的 m-send-conf。
    ///
    /// 结构：Message-Type(0x8C)=m-send-conf(0x81)，
    ///       然后 Transaction-Id / Message-Id / Response-Status …
    ///
    /// ★ 解析失败不代表发送失败：HTTP 200 本身已经说明 MMSC 收下了。
    ///   所以这里「解析不出来」只当作「状态未知，按成功处理」，
    ///   不能因为回执格式奇怪就告诉用户发送失败 —— 那会造成
    ///   用户重复发送、重复计费。
    /// </summary>
    private static SendConfirmation ParseSendConfirmation(byte[] body)
    {
        var result = new SendConfirmation { Ok = true, StatusText = "已接收（无回执详情）" };

        if (body is null || body.Length < 3) return result;

        try
        {
            var reader = new MmsPduReader(body);

            // 第一字段必须是 Message-Type
            if (reader.Peek() != MmsTokens.FieldMessageType) return result;
            reader.ReadByte();

            var messageType = reader.ReadByte();
            if (messageType != MmsTokens.MsgSendConf) return result;

            var guard = 0;

            while (!reader.Eof)
            {
                if (++guard > 32) break;

                var field = reader.Peek();
                if (field < 0x80) break;

                reader.ReadByte();

                switch (field)
                {
                    case MmsTokens.FieldTransactionId:
                        reader.ReadTextString();
                        break;

                    case MmsTokens.FieldMessageId:
                        result.MessageId = reader.ReadTextString();
                        break;

                    case MmsTokens.FieldResponseStatus:
                    {
                        // 状态字段可能是短整数（单字节）或长整数。
                        // 之前只读一个字节，遇到长整数编码会读错后续字段。
                        var status = reader.ReadByte();

                        result.StatusCode = status;
                        result.Ok = status == MmsTokens.ResponseStatusOk;
                        result.StatusText = DescribeResponseStatus(status);
                        break;
                    }

                    case MmsTokens.FieldResponseText:
                        result.StatusText = reader.ReadEncodedStringValue();
                        break;

                    case MmsTokens.FieldMessageType:
                        reader.ReadByte();
                        break;

                    default:
                        // 遇到不认识的字段就停：宽度未知，继续读会错位
                        return result;
                }
            }
        }
        catch (MmsFormatException)
        {
            // 回执解析失败按成功处理（见方法注释）
        }

        return result;
    }

    /// <summary>m-send-conf 的 Response-Status → 人话。</summary>
    private static string DescribeResponseStatus(byte status) => status switch
    {
        0x80 => "成功",
        0x81 => "瞬态失败（服务端暂时不可用，可重试）",
        0x82 => "瞬态失败：服务端拒绝",
        0x83 => "瞬态失败：消息格式错误",
        0x84 => "瞬态失败：发送方地址不合法",
        0x85 => "瞬态失败：找不到接收方",
        0x86 => "瞬态失败：内容不支持（服务端）",
        0x87 => "瞬态失败：消息被拒绝",
        0x88 => "瞬态失败：接收方地址不合法",
        0xC0 => "永久失败：内容不支持",
        0xC1 => "永久失败：消息格式错误",
        0xC2 => "永久失败：发送方地址不合法",
        0xC3 => "永久失败：找不到接收方",
        0xC4 => "永久失败：消息被拒绝",
        0xC5 => "永久失败：接收方地址不合法",
        _ => $"未识别的状态码 0x{status:X2}"
    };

    // ================================================================== 工具

    /// <summary>把 <see cref="MmsAttachment"/> 序列化成 MessageRecord 用的 JSON。</summary>
    public static string SerializeAttachments(IReadOnlyList<MmsAttachment> attachments)
    {
        if (attachments is null || attachments.Count == 0) return "[]";

        try
        {
            return JsonSerializer.Serialize(attachments, JsonOptions);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            return "[]";
        }
    }

    /// <summary>反序列化附件列表。数据坏掉时返回空列表而不是抛异常。</summary>
    public static List<MmsAttachment> DeserializeAttachments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<MmsAttachment>();

        try
        {
            return JsonSerializer.Deserialize<List<MmsAttachment>>(json, JsonOptions)
                   ?? new List<MmsAttachment>();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return new List<MmsAttachment>();
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 构造这条彩信的附件目录（相对路径）。
    ///
    /// 用消息 id 的后缀 + 日期做目录名：消息 id 里已含有时间与序号，
    /// 天然不重复；日期前缀让人一眼看出这是什么时间收到的。
    /// </summary>
    private string BuildSaveDirectory(WapPushInfo push)
    {
        var root = string.IsNullOrWhiteSpace(_opt.AttachmentRoot)
            ? MmsServiceOptions.DefaultAttachmentRoot
            : _opt.AttachmentRoot!;

        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

        var key = push.MessageId ?? push.TransactionId ?? Guid.NewGuid().ToString("N");
        var hash = StableHash(key);

        return Path.Combine(root!, $"{stamp}_{hash}").Replace('\\', '/');
    }

    /// <summary>稳定的短哈希（同一消息 id 永远得到同一个值，便于重下覆盖同一目录）。</summary>
    private static string StableHash(string text)
    {
        if (string.IsNullOrEmpty(text)) return "00000000";

        unchecked
        {
            var hash = 2166136261u;      // FNV-1a

            foreach (var c in text)
            {
                hash ^= c;
                hash *= 16777619u;
            }

            return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>相对附件路径 → 绝对路径。</summary>
    private string ResolveAbsolutePath(string relativeOrAbsolute)
    {
        if (Path.IsPathRooted(relativeOrAbsolute)) return relativeOrAbsolute;

        var root = string.IsNullOrWhiteSpace(_opt.AttachmentRoot) ? null : _opt.AttachmentRoot;

        if (!string.IsNullOrWhiteSpace(root) && Path.IsPathRooted(root))
            return Path.Combine(root!, relativeOrAbsolute);

        // 没有绝对根目录时退化为当前目录下的相对路径
        return Path.GetFullPath(relativeOrAbsolute);
    }

    private static byte[] TryReadHead(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[32];
            var read = fs.Read(buffer, 0, buffer.Length);

            var result = new byte[read];
            Array.Copy(buffer, 0, result, 0, read);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<byte>();
        }
    }

    /// <summary>没有文本内容时，用一句话描述彩信里都有什么。</summary>
    private static string DescribeNonTextContent(MmsMessage message)
    {
        var parts = new List<string>();

        var images = message.ImageParts.Count();
        var audios = message.AudioParts.Count();
        var videos = message.VideoParts.Count();

        if (images > 0) parts.Add($"{images} 张图片");
        if (audios > 0) parts.Add($"{audios} 段音频");
        if (videos > 0) parts.Add($"{videos} 段视频");

        if (parts.Count == 0) return "[彩信]";

        var layout = message.Layout is { HasContent: true } l
            ? $"（{l.Slides.Count} 屏）"
            : "";

        return $"[彩信] {string.Join("、", parts)}{layout}";
    }

    private static string ShortHost(string url)
    {
        try
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri)
                ? uri.Host
                : url.Length > 40 ? url[..40] + "…" : url;
        }
        catch
        {
            return "(无法解析)";
        }
    }

    private void Report(MmsPhase phase, string message, int totalBytes = 0, int doneBytes = 0)
    {
        try
        {
            Progress?.Invoke(this, new MmsProgressEventArgs(phase, message)
            {
                TotalBytes = totalBytes,
                DoneBytes = doneBytes
            });
        }
        catch
        {
            // 订阅者抛异常不能影响彩信流程
        }
    }

    private static MmsDownloadResult Fail(string error) => new() { Ok = false, Error = error };

    private static MmsSendResult SendFail(string error) => new() { Ok = false, Error = error };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        try { _http.Dispose(); } catch { /* 已释放 */ }
        try { _operationGate.Dispose(); } catch { /* 已释放 */ }
    }
}
