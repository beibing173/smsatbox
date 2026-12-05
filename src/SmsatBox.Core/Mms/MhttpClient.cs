using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SmsatBox.Core.Atv;

namespace SmsatBox.Core.Mms;

/// <summary>
/// MHTTP 请求方法。
///
/// ★ 编号从 1 开始，不是 0 —— 手册 V6.1.4 明确 1=GET 2=POST 3=PUT 4=DELETE 5=HEAD。
///   实测踩过：AT+MHTTPREQUEST=0,0,"/" 直接 ERROR。
/// </summary>
public enum MmsHttpMethod
{
    /// <summary>GET，用于下载彩信正文。</summary>
    Get = 1,

    /// <summary>POST，用于提交 m-send-req。</summary>
    Post = 2,

    /// <summary>PUT。</summary>
    Put = 3,

    /// <summary>DELETE。</summary>
    Delete = 4,

    /// <summary>HEAD，只取响应头。</summary>
    Head = 5
}

/// <summary>
/// MHTTP 客户端参数。
/// </summary>
public sealed class MhttpOptions
{
    /// <summary>AT+MHTTPCREATE 的超时（含建链开销，给宽一点）。</summary>
    public int CreateTimeoutMs { get; set; } = 15000;

    /// <summary>发出请求后等「响应头」的时间。</summary>
    public int HeaderTimeoutMs { get; set; } = 30000;

    /// <summary>响应头到响应体收完的时间（彩信正文可能几百 KB，给足）。</summary>
    public int ContentTimeoutMs { get; set; } = 180000;

    /// <summary>连接超时秒数，写进 AT+MHTTPCFG="timeout"。</summary>
    public int ConnectTimeoutSec { get; set; } = 60;

    /// <summary>响应超时秒数，写进 AT+MHTTPCFG="timeout"。0 = 不超时（手册默认）。</summary>
    public int ResponseTimeoutSec { get; set; } = 30;

    /// <summary>数据输入超时秒数，写进 AT+MHTTPCFG="timeout"。</summary>
    public int InputTimeoutSec { get; set; } = 60;

    /// <summary>
    /// 是否用 HEX 编码收发数据（output_format / input_format = 1）。
    ///
    /// ★ 这个开关是本类最关键的设计点，默认必须为 true：
    ///   AtChannel 的读线程是「按行」切分的（见 AtChannel.Consume），
    ///   遇到 \n 就切成一行并 Trim('\r')。彩信正文是二进制，
    ///   里面必然出现 0x0D / 0x0A，走 ASCII 模式会被行切分撕碎，
    ///   拿到的字节流已经不完整，后期怎么修都修不回来。
    ///   手册 Note 7 明确：<c>output_format</c> 影响 +MHTTPURC "header"/"content"
    ///   以及 +MHTTPREAD 的数据输出。所以全部转成 HEX 再出去，
    ///   线上一律是可打印 ASCII，行切分就再也伤不到数据。
    /// </summary>
    public bool UseHexEncoding { get; set; } = true;

    /// <summary>
    /// 是否使用模组缓存模式（AT+MHTTPCFG="cached",id,1）。
    ///
    /// 缓存模式下响应不会以 URC 推送，而是等 +MHTTPURC: "recv" 之后
    /// 用 AT+MHTTPREAD 主动读。好处是可控；坏处是模组缓存只有
    /// 1~8192 字节（手册参数范围），彩信正文通常远超这个量，
    /// 会报 8「缓存空间不足」并且一个字节都不缓存。
    /// 因此下载默认走流式（非缓存），缓存模式留给 ReadHeader/ReadContent
    /// 这两个按手册要求实现的 API。
    /// </summary>
    public bool UseCachedMode { get; set; }

    /// <summary>模组缓存空间（字节），写进 AT+MHTTPCFG="cached"。范围 1~8192。</summary>
    public int CacheLength { get; set; } = 8192;

    /// <summary>单次响应体上限，超过就中止并报错，防止内存被异常响应打爆。</summary>
    public int MaxResponseBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// 单次 AT+MHTTPCONTENT 可发送的最大字节数。
    ///
    /// 手册：数据模式命令长度上限 4096；ML307X 系列总输入不超过 8192。
    /// 所以上行请求体不能一次塞完，必须用 &lt;eof&gt;=1 分片累加。
    /// </summary>
    public int MaxContentChunk { get; set; } = 4096;

    /// <summary>
    /// 上行请求体总字节上限。
    ///
    /// ML307A 手册没有给出 MHTTPCONTENT 的累计总上限（只写了单次 4096），
    /// 保守取 8192。这个值决定了「能不能发大彩信」，
    /// 高于它的彩信在组装阶段就要压下来（见 MmsComposer）。
    /// </summary>
    public int MaxUploadBytes { get; set; } = 8192;

    /// <summary>失败重试次数（仅建链与请求阶段，不含业务层重试）。</summary>
    public int RetryCount { get; set; } = 1;
}

/// <summary>一次 MHTTP 请求的结果。</summary>
public sealed class MmsHttpResponse
{
    /// <summary>实例 id。</summary>
    public int InstanceId { get; init; }

    /// <summary>HTTP 状态码（200 / 404 / …）。</summary>
    public int StatusCode { get; init; }

    /// <summary>响应头原文（可能为空）。</summary>
    public string HeaderText { get; init; } = "";

    /// <summary>响应头键值（键统一小写）。</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; }
        = new Dictionary<string, string>();

    /// <summary>响应体原始字节。</summary>
    public byte[] Body { get; init; } = Array.Empty<byte>();

    /// <summary>2xx 视为成功。</summary>
    public bool Ok => StatusCode is >= 200 and < 300;

    /// <summary>取某个响应头。</summary>
    public string? Header(string name)
        => Headers.TryGetValue(name.Trim().ToLowerInvariant(), out var v) ? v : null;

    /// <summary>响应的 Content-Type。</summary>
    public string? ContentType => Header("content-type");

    public override string ToString()
        => $"HTTP {StatusCode}, {Body.Length} 字节, Content-Type={ContentType ?? "(无)"}";
}

/// <summary>
/// MHTTP 层异常。
///
/// 单独一个异常类型是为了让上层（MmsService）能区分
/// 「网络/模组错误」和「协议解析错误」，前者可重试、后者不可。
/// </summary>
public class MmsHttpException : Exception
{
    public MmsHttpException(string message) : base(message) { }
    public MmsHttpException(string message, Exception inner) : base(message, inner) { }

    /// <summary>模组错误码（+CME ERROR 原文或 +MHTTPURC "err" 的编号），可能为空。</summary>
    public string? ModemError { get; init; }

    /// <summary>该异常是否值得重试。</summary>
    public bool Retryable { get; init; }
}

/// <summary>
/// ══════════════════════════════════════════════════════════════════
///  ML307A 的 AT 命令 HTTP 客户端（AT+MHTTP*）
/// ══════════════════════════════════════════════════════════════════
///
/// 为什么要有这一层：模组没有 MMS 专用命令（AT+MMSCFG / AT+MMSSEND 都 ERROR），
/// 彩信协议只能自己拿 HTTP 栈当承载。这一层把 AT+MHTTP* 的原始语义
/// （实例、URC 异步上报、缓存读）包装成「像 HttpClient 一样」的同步 API，
/// 上层的 WAP PUSH / MIME / SMIL 逻辑就不用再关心 AT 细节。
///
/// 三条与普通 HTTP 客户端完全不同的地方，务必理解：
///
///   1) 请求是「异步 + URC 推送」的。
///      AT+MHTTPREQUEST 只回 OK（表示命令受理），真正的响应头和响应体
///      是通过 +MHTTPURC 主动推上来的，而且没有「结束」的绝对信号：
///      普通模式靠 sum_len == content_len 判定，Chunked 模式靠 cur_len == 0。
///      本类用 per-instance 的状态机 + 超时来收敛这个过程。
///
///   2) 数据必须走 HEX 编码。
///      见 <see cref="MhttpOptions.UseHexEncoding"/> 的说明，这是被
///      AtChannel 行切分逼出来的硬要求，不是洁癖。
///
///   3) AtChannel 不认识 +MHTTPURC。
///      AtChannel.UrcPrefixes 里没有 MHTTP 前缀，这意味着「有命令在飞」时
///      到达的 URC 会被当成命令响应收进 AtResult.Lines。本类因此做了
///      「二次泵」：每条命令返回后都扫一遍 Lines，把里面的 +MHTTPURC 行
///      重新喂给自己的 URC 状态机。同时约定一条纪律：
///      **请求发出后必须先等它收敛，再发下一条命令**，避免响应期间发命令。
/// </summary>
public sealed class MhttpClient : IDisposable
{
    private const int MinInstanceId = 0;
    private const int MaxInstanceId = 3;

    private readonly AtChannel _at;
    private readonly MhttpOptions _opt;
    private readonly object _gate = new();
    private readonly Dictionary<int, HttpState> _states = new();
    private readonly HashSet<int> _created = new();
    private readonly object _execGate = new();
    private bool _disposed;

    /// <summary>调试跟踪：每一条与 HTTP 相关的原始行。</summary>
    public event Action<string>? Trace;

    public MhttpClient(AtChannel channel, MhttpOptions? options = null)
    {
        _at = channel ?? throw new ArgumentNullException(nameof(channel));
        _opt = options ?? new MhttpOptions();
        _at.UnsolicitedLine += OnLine;
    }

    /// <summary>当前已创建的实例 id。</summary>
    public IReadOnlyCollection<int> CreatedInstances
    {
        get { lock (_gate) return _created.ToArray(); }
    }

    // ================================================================== 实例管理

    /// <summary>
    /// 创建 HTTP 实例。
    /// </summary>
    /// <param name="url">
    /// 完整 URL，含协议和主机，例如 <c>http://mmsc.monternet.com</c>。
    /// ★ 实测：不带 <c>http://</c> 前缀时 AT+MHTTPCREATE 会「成功」但请求永远不通。
    /// </param>
    /// <returns>实例 id（0~3）。</returns>
    /// <exception cref="ArgumentException">URL 为空或不合法。</exception>
    /// <exception cref="MmsHttpException">模组拒绝创建。</exception>
    public int Create(string url)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("MMSC 地址不能为空", nameof(url));

        var host = NormalizeHostUrl(url);

        lock (_execGate)
        {
            var result = Send($"AT+MHTTPCREATE=\"{host}\"", _opt.CreateTimeoutMs);
            PumpResult(result);

            if (!result.Ok)
                throw new MmsHttpException(
                    $"创建 HTTP 实例失败：{result.Error ?? "无响应"}（host={host}）",
                    new AtException(result.Text))
                {
                    ModemError = result.Error,
                    Retryable = true
                };

            var value = result.ValueOf("+MHTTPCREATE");
            if (value is null || !int.TryParse(value.Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var id))
                throw new MmsHttpException(
                    $"AT+MHTTPCREATE 未返回实例 id：{result.Text}") { Retryable = true };

            if (id is < MinInstanceId or > MaxInstanceId)
                throw new MmsHttpException($"模组返回了非法实例 id {id}（应为 0~3）");

            lock (_gate)
            {
                _created.Add(id);
                _states[id] = new HttpState();
            }

            // 建完实例立刻把编码/超时配好，后面每个请求都靠它
            TryConfigure(id);

            return id;
        }
    }

    /// <summary>创建实例，失败不抛异常（适合 UI 先探测再提示）。</summary>
    public bool TryCreate(string url, out int id, out string? error)
    {
        try
        {
            id = Create(url);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            id = -1;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 写入实例参数：编码模式 + 超时（+ 可选缓存模式）。
    ///
    /// 这些都是「尽力而为」的配置：模组型号差异较大（手册列了一堆
    /// MN316/MN319/ML307G... 不支持项），配不上不影响主流程，
    /// 只是退回 ASCII 模式，由调用方自己承担二进制风险。
    /// 所以这里失败不抛异常，只回报 false。
    /// </summary>
    /// <param name="id">实例 id。</param>
    /// <returns>关键项（encoding）是否配置成功。</returns>
    public bool TryConfigure(int id)
    {
        ValidateId(id);

        var encodingOk = true;

        if (_opt.UseHexEncoding)
        {
            // input_format = 1 (HEX 输入)，output_format = 1 (HEX 输出)
            encodingOk = SendOk($"AT+MHTTPCFG=\"encoding\",{id},1,1", 5000);
        }
        else
        {
            encodingOk = SendOk($"AT+MHTTPCFG=\"encoding\",{id},0,0", 5000);
        }

        // 三种超时分开放顺序是 conn, rsp, input（手册：<conn_timeout>,<rsp_timeout>,<input_timeout>）
        SendOk($"AT+MHTTPCFG=\"timeout\",{id},{Clamp(_opt.ConnectTimeoutSec, 0, 180)}," +
               $"{Clamp(_opt.ResponseTimeoutSec, 0, 60)},{Clamp(_opt.InputTimeoutSec, 1, 120)}", 5000);

        if (_opt.UseCachedMode)
        {
            SendOk($"AT+MHTTPCFG=\"cached\",{id},1,{Clamp(_opt.CacheLength, 1, 8192)}", 5000);
        }

        return encodingOk;
    }

    /// <summary>
    /// 删除实例（AT+MHTTPDEL）。
    /// 删不掉不算错误：模组可能已被复位，实例本来就没了。
    /// </summary>
    public void Delete(int id)
    {
        ValidateId(id);

        lock (_execGate)
        {
            var result = Send($"AT+MHTTPDEL={id}", 5000);
            PumpResult(result);

            lock (_gate)
            {
                _created.Remove(id);
                _states.Remove(id);
            }

            if (!result.Ok)
                throw new MmsHttpException(
                    $"删除 HTTP 实例 {id} 失败：{result.Error ?? "无响应"}") { Retryable = false };
        }
    }

    /// <summary>尽力删除，不抛异常。</summary>
    public bool TryDelete(int id)
    {
        try
        {
            Delete(id);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 终止当前传输（AT+MHTTPTERM）。
    ///
    /// 与 Delete 的区别：Term 只中断本次请求，实例和配置都保留；
    /// Delete 才会清空实例。卡死时先用 Term 保住实例。
    /// </summary>
    public void Terminate(int? id = null)
    {
        lock (_execGate)
        {
            var cmd = id is null ? "AT+MHTTPTERM" : $"AT+MHTTPTERM={id.Value}";
            var result = Send(cmd, 5000);
            PumpResult(result);

            // 立刻把状态机全部标记为失败，避免还在等 URC 的线程干等到超时
            lock (_gate)
            {
                foreach (var st in _states.Values) st.Fail("传输已被 AT+MHTTPTERM 终止");
            }
        }
    }

    // ================================================================== 请求

    /// <summary>
    /// 发起请求并等待响应收敛（同步）。
    ///
    /// 流程（普通传输模式，手册 4.1）：
    ///   ① 有请求体 → AT+MHTTPCONTENT 分片写入
    ///   ② AT+MHTTPREQUEST=&lt;id&gt;,&lt;method&gt;,&lt;len&gt;,"&lt;path&gt;"
    ///   ③ 等 +MHTTPURC: "header" → 响应头
    ///   ④ 等 +MHTTPURC: "content" 的 sum_len == content_len → 响应体收完
    /// </summary>
    /// <param name="id">实例 id。</param>
    /// <param name="method">请求方法。</param>
    /// <param name="path">URL path，如 <c>/xxx/yyy</c>；空则用 <c>/</c>。</param>
    /// <param name="body">请求体；null 表示无请求体。</param>
    /// <param name="bodyContentType">请求体的 Content-Type（仅在有请求体时写）。</param>
    /// <param name="extraHeaders">额外请求头（每项一行，如 <c>"X-Mms-Message-Type: ..."</c>）。</param>
    /// <returns>响应。</returns>
    public MmsHttpResponse Execute(
        int id,
        MmsHttpMethod method,
        string path,
        byte[]? body = null,
        string? bodyContentType = null,
        IEnumerable<string>? extraHeaders = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateId(id);
        if (string.IsNullOrWhiteSpace(path)) path = "/";
        if (!path.StartsWith('/')) path = "/" + path;

        lock (_execGate)
        {
            var state = EnsureState(id);
            state.Reset();

            // ---- 请求头（单次有效，请求结束模组自动清空）
            foreach (var h in extraHeaders ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(h)) continue;
                if (h.Contains('"'))
                    throw new ArgumentException($"请求头里不能含双引号（模组限制）：{h}", nameof(extraHeaders));
                SendOk($"AT+MHTTPHEADER={id},0,0,\"{h}\"", 5000);
            }

            if (body is { Length: > 0 })
            {
                var ct = bodyContentType ?? "application/octet-stream";
                if (ct.Contains('"'))
                    throw new ArgumentException($"Content-Type 不能含双引号：{ct}", nameof(bodyContentType));
                SendOk($"AT+MHTTPHEADER={id},0,0,\"Content-Type: {ct}\"", 5000);

                UploadBody(id, body);
            }

            // ---- 发请求
            var bodyLen = body is { Length: > 0 } ? body.Length : 0;
            var cmd = $"AT+MHTTPREQUEST={id},{(int)method},{bodyLen},\"{EscapePath(path)}\"";
            var result = Send(cmd, _opt.HeaderTimeoutMs);
            PumpResult(result);

            if (!result.Ok)
                throw new MmsHttpException(
                    $"HTTP 请求失败：{result.Error ?? "无响应"}（{method} {path}）",
                    new AtException(result.Text))
                { ModemError = result.Error, Retryable = true };

            // ---- 等 URC 收敛
            WaitResponse(state, method);

            // ---- 响应头整理
            // HeaderLines 存的是「去掉 URC 前缀之后的原文行」。
            // HEX 输出模式下模组会把 header 数据也转成十六进制，
            // 所以这里逐行判定后解码（见 DecodeHeaderLines）。
            var headerText = DecodeHeaderLines(state.HeaderLines);

            return new MmsHttpResponse
            {
                InstanceId = id,
                StatusCode = state.StatusCode,
                HeaderText = headerText,
                Headers = ParseHeaders(headerText),
                Body = state.Body.ToArray()
            };
        }
    }

    /// <summary>
    /// 上传请求体。
    ///
    /// ★ 必须分片：手册限制单次 AT+MHTTPCONTENT 数据模式 4096 字节，
    ///   ML307X 全系列累计输入不超过 8192 字节。
    ///   分片靠 &lt;eof&gt; 参数：1 = 后面还有，0 = 这是最后一块。
    ///
    /// ★ HEX 模式下我们送出去的是「十六进制字符串」，即每个字节两个 ASCII 字符。
    ///   这样即使请求体里出现 0x1A(CTRL+Z) / 0x0D / 0x0A 也不会打断数据模式。
    ///   如果退回 ASCII 模式，只能用 CTRL+Z 结尾的写法，
    ///   而请求体里一旦有 0x1A 就会被模组当成提前结束 —— 所以默认不用 ASCII。
    /// </summary>
    private void UploadBody(int id, byte[] body)
    {
        if (body.Length > _opt.MaxUploadBytes)
            throw new MmsHttpException(
                $"请求体 {body.Length} 字节超过模组上限 {_opt.MaxUploadBytes} 字节")
                { Retryable = false };

        var offset = 0;
        while (offset < body.Length)
        {
            var take = Math.Min(_opt.MaxContentChunk, body.Length - offset);
            var slice = new byte[take];
            Array.Copy(body, offset, slice, 0, take);
            offset += take;

            var isLast = offset >= body.Length;
            var eof = isLast ? 0 : 1;

            var payload = _opt.UseHexEncoding
                ? Convert.ToHexString(slice)
                : Encoding.Latin1.GetString(slice);

            try
            {
                SendInteractive($"AT+MHTTPCONTENT={id},{eof}", payload, _opt.InputTimeoutSec * 1000);
            }
            catch (Exception ex)
            {
                throw new MmsHttpException(
                    $"写入请求体失败（偏移 {offset - take}/{body.Length}）：{ex.Message}", ex)
                    { Retryable = true };
            }
        }
    }

    /// <summary>
    /// 一次请求的完整「重试包装」：建实例 → 请求 → 保证删实例。
    ///
    /// 为什么把重试放在这一层而不是上层：彩信下载失败绝大多数是
    /// 网络抖动（错误码 1/2/3/5/6），重建实例比复用实例更可靠 ——
    /// 模组实例内部状态出错后，Term 不一定能救回来。
    /// </summary>
    /// <param name="url">完整目标 URL。</param>
    /// <param name="method">方法。</param>
    /// <param name="body">请求体。</param>
    /// <param name="bodyContentType">请求体 Content-Type。</param>
    /// <param name="extraHeaders">额外请求头。</param>
    public MmsHttpResponse ExecuteOnNewInstance(
        string url,
        MmsHttpMethod method,
        byte[]? body = null,
        string? bodyContentType = null,
        IEnumerable<string>? extraHeaders = null)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("URL 不能为空", nameof(url));

        var (host, path) = SplitUrl(url);
        var attempts = Math.Max(0, _opt.RetryCount) + 1;
        MmsHttpException? last = null;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var id = -1;
            try
            {
                id = Create(host);
                return Execute(id, method, path, body, bodyContentType, extraHeaders);
            }
            catch (MmsHttpException ex) when (ex.Retryable && attempt < attempts)
            {
                last = ex;
            }
            finally
            {
                if (id >= 0) TryDelete(id);
            }
        }

        throw last ?? new MmsHttpException("HTTP 请求失败（无详细原因）") { Retryable = true };
    }

    // ================================================================== 缓存读取

    /// <summary>
    /// 读取响应头（AT+MHTTPREAD，type=0）。
    ///
    /// ★ 前提：实例必须是缓存模式（<see cref="MhttpOptions.UseCachedMode"/>）。
    ///   非缓存模式下模组已经把数据以 URC 推完了，缓存里是空的，
    ///   此时调用会拿到 CME 错误。这里提前拦住并给出明确原因，
    ///   而不是让上层去猜一个裸的 "ERROR"。
    /// </summary>
    /// <param name="id">实例 id。</param>
    /// <param name="readLen">读取长度，null 或 0 表示读全部。</param>
    public string ReadHeader(int id, int? readLen = null)
    {
        ValidateId(id);
        EnsureCachedMode(nameof(ReadHeader));

        var text = Encoding.Latin1.GetString(ReadRaw(id, 0, readLen));
        return text;
    }

    /// <summary>
    /// 读取响应体（AT+MHTTPREAD，type=1）。
    /// </summary>
    /// <param name="id">实例 id。</param>
    /// <param name="maxLen">最多读取多少字节（防止一次拉爆内存），0 = 读全部。</param>
    public byte[] ReadContent(int id, int maxLen = 0)
    {
        ValidateId(id);
        EnsureCachedMode(nameof(ReadContent));

        if (maxLen < 0) throw new ArgumentOutOfRangeException(nameof(maxLen), "读取长度不能为负");

        var readLen = maxLen == 0 ? (int?)null : maxLen;
        return ReadRaw(id, 1, readLen);
    }

    /// <summary>查询缓存里还有多少未读字节。</summary>
    public int QueryUnread(int id, int type)
    {
        ValidateId(id);
        if (type is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(type), "type 只能是 0(header) 或 1(content)");

        lock (_execGate)
        {
            var result = Send($"AT+MHTTPREAD={id},{type}", 5000);
            PumpResult(result);
            if (!result.Ok)
                throw new MmsHttpException($"查询缓存失败：{result.Error ?? "无响应"}") { Retryable = true };

            var value = result.ValueOf("+MHTTPREAD");
            if (value is null) return 0;

            // +MHTTPREAD: <httpid>,<type>,<unread_length>
            var parts = value.Split(',');
            return parts.Length >= 3
                   && int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? n
                : 0;
        }
    }

    private byte[] ReadRaw(int id, int type, int? readLen)
    {
        // ★ 为什么不用 SendInteractive / 不靠行尾：
        //   +MHTTPREAD 的返回是多行的（+MHTTPREAD: ... 之后跟数据，数据里还可能有换行），
        //   我们靠「AT 命令的 OK 终态」界定整个响应，再把中间所有行按顺序拼回来。
        //   加上 HEX 编码，二进制内容不会因为行切分而损坏。
        lock (_execGate)
        {
            var cmd = readLen is null
                ? $"AT+MHTTPREAD={id},{type}"
                : $"AT+MHTTPREAD={id},{type},{Math.Clamp(readLen.Value, 1, 65535)}";

            var result = Send(cmd, Math.Max(_opt.ContentTimeoutMs, 15000));
            PumpResult(result);

            if (!result.Ok)
                throw new MmsHttpException($"读取缓存失败：{result.Error ?? "无响应"}") { Retryable = true };

            // +MHTTPREAD: <httpid>,<type>,<unread_length>[,<data_len>,<data>]
            // 前 4 个字段固定，第 5 个字段之后（含逗号）全部属于 <data>。
            const int LeadingFields = 4;

            var data = new StringBuilder();
            var sawDataLine = false;

            foreach (var line in result.Lines)
            {
                if (line.StartsWith("+MHTTPREAD", StringComparison.OrdinalIgnoreCase))
                {
                    var idx = line.IndexOf(':');
                    if (idx < 0) continue;

                    var rest = line[(idx + 1)..];
                    var comma = NthIndexOf(rest, ',', LeadingFields - 1);
                    if (comma < 0) continue;   // 只回了 unread_length，没有数据

                    var payload = rest[(comma + 1)..];
                    // 手册 Note：「冒号后均存在空格」，数据段前有一个分隔空格
                    if (payload.StartsWith(' ')) payload = payload[1..];

                    data.Append(payload);
                    sawDataLine = true;
                    continue;
                }

                // 数据续行：只有已经进入数据段才拼（查询形式没有数据，不能误拼）
                if (sawDataLine) data.Append(line.Trim());
            }

            return DecodeAsBytes(data.ToString());
        }
    }

    // ================================================================== URC 处理

    /// <summary>
    /// URC 行处理入口。
    ///
    /// 注意执行线程：AtChannel 在独立的 URC 工作线程上调用这里
    /// （只有 URC 队列派发这一条路），所以这里可以安全地做锁操作，
    /// 但**绝对不能调 Send** —— 那会回到 AtChannel 的发送锁，
    /// 和正在等响应头的线程互相等待（AtChannel 文件头写了这个坑）。
    /// 本方法只做状态记账 + 唤醒等待者。
    /// </summary>
    private void OnLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        Trace?.Invoke(line);

        var isMhttpUrc = line.StartsWith("+MHTTPURC", StringComparison.OrdinalIgnoreCase);
        var isOtherUrc = line[0] == '+' && !isMhttpUrc;

        if (!isMhttpUrc)
        {
            // 可能是响应头 / 响应体的续行
            AppendContinuation(line);
            return;
        }

        // +MHTTPURC: "kind",<id>,...
        var idx = line.IndexOf(':');
        if (idx < 0) return;

        var body = line[(idx + 1)..].Trim();
        var firstComma = body.IndexOf(',');
        if (firstComma < 0) return;

        var kind = body[..firstComma].Trim().Trim('"').ToLowerInvariant();
        var rest = body[(firstComma + 1)..];

        // "download" 型 URC 没有 httpid（下载到文件系统才用），本类不处理
        if (kind == "download") return;

        var fields = rest.Split(',');
        if (fields.Length == 0) return;

        if (!int.TryParse(fields[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var id))
        {
            AppendContinuation(line);
            return;
        }

        switch (kind)
        {
            case "header": HandleHeaderUrc(id, fields); break;
            case "content": HandleContentUrc(id, fields); break;
            case "recv": HandleRecvUrc(id, fields); break;
            case "err": HandleErrUrc(id, fields); break;
            case "ind": HandleIndUrc(id); break;
            default: AppendContinuation(line); break;
        }
    }

    /// <summary>
    /// +MHTTPURC: "header",&lt;id&gt;,&lt;code&gt;,&lt;header_len&gt;,&lt;data&gt;
    ///
    /// &lt;data&gt; 从第 4 个逗号之后开始，通常就是 "HTTP/1.1 200 OK"，
    /// 后续响应头字段以普通行继续上报，直到累计长度达到 header_len。
    /// </summary>
    private void HandleHeaderUrc(int id, string[] fields)
    {
        if (fields.Length < 3) return;

        var code = ParseInt(fields[1]);
        var headerLen = ParseInt(fields[2]);

        // fields[0]=id, [1]=code, [2]=header_len, [3]=数据（状态行，可能含逗号）
        var dataPart = fields.Length >= 4
            ? string.Join(",", fields.Skip(3))
            : null;

        var st = StateOf(id);
        lock (st.Gate)
        {
            st.StatusCode = code;
            st.DeclaredHeaderLen = headerLen;
            st.Phase = HttpPhase.Header;

            if (!string.IsNullOrWhiteSpace(dataPart))
                st.HeaderLines.Add(dataPart.Trim());

            st.Touch();
            st.HeaderComplete = true;
            st.Wake();
        }
    }

    /// <summary>
    /// +MHTTPURC: "content",&lt;id&gt;,&lt;content_len&gt;,&lt;sum_len&gt;,&lt;cur_len&gt;,&lt;data&gt;
    ///
    /// 完成判定（手册参数说明）：
    ///   · 普通模式：sum_len == content_len 即请求完成；
    ///   · Chunked 模式：content_len 恒为 0，靠 cur_len == 0 表示完成。
    /// </summary>
    private void HandleContentUrc(int id, string[] fields)
    {
        if (fields.Length < 4) return;

        var contentLen = ParseInt(fields[1]);
        var sumLen = ParseInt(fields[2]);
        var curLen = ParseInt(fields[3]);

        string? dataPart = fields.Length >= 5
            ? string.Join(",", fields.Skip(4))
            : null;

        var st = StateOf(id);
        lock (st.Gate)
        {
            st.Phase = HttpPhase.Content;
            st.DeclaredContentLen = contentLen;
            st.ReceivedSumLen = sumLen;
            st.LastChunkLen = curLen;

            // 有 content 了就说明头一定已经收完（哪怕 header URC 的长度判定没触发），
            // 否则 WaitResponse 会一直守着 HeaderComplete 干等到超时。
            st.HeaderComplete = true;

            AppendContentLocked(st, dataPart);

            if (IsContentCompleteLocked(st))
            {
                st.ContentComplete = true;
                st.Wake();
            }
        }
    }

    /// <summary>
    /// +MHTTPURC: "recv",&lt;id&gt;,&lt;code&gt;,&lt;header_len&gt;,&lt;content_len&gt;
    /// 仅缓存模式：表示请求结束、数据都在模组缓存里，可以 AT+MHTTPREAD 了。
    /// </summary>
    private void HandleRecvUrc(int id, string[] fields)
    {
        if (fields.Length < 1) return;

        var st = StateOf(id);
        lock (st.Gate)
        {
            st.StatusCode = fields.Length >= 2 ? ParseInt(fields[1]) : st.StatusCode;
            st.CachedHeaderLen = fields.Length >= 3 ? ParseInt(fields[2]) : 0;
            st.CachedContentLen = fields.Length >= 4 ? ParseInt(fields[3]) : 0;
            st.ReceiveComplete = true;
            st.HeaderComplete = true;
            st.ContentComplete = true;
            st.Phase = HttpPhase.Done;
            st.Wake();
        }
    }

    /// <summary>+MHTTPURC: "err",&lt;id&gt;,&lt;error_code&gt;</summary>
    private void HandleErrUrc(int id, string[] fields)
    {
        var code = fields.Length >= 2 ? fields[1].Trim() : "255";
        StateOf(id).Fail(DescribeErrorCode(code));
    }

    /// <summary>+MHTTPURC: "ind",&lt;id&gt; —— Chunked 模式下「可以发 content 了」。</summary>
    private void HandleIndUrc(int id)
    {
        var st = StateOf(id);
        lock (st.Gate)
        {
            st.ContentIndicated = true;
            st.Wake();
        }
    }

    /// <summary>
    /// 处理「不属于某条 URC 的独立行」：它们是响应头 / 响应体的续行。
    ///
    /// 判断归属：找到当前处于 Header/Content 阶段的实例。
    /// 正常情况下同一时刻只有一个实例在收数据（本类串行执行请求），
    /// 所以取「最近活跃」的那个就够；找不到就丢弃。
    /// </summary>
    private void AppendContinuation(string line)
    {
        HttpState? target;
        lock (_gate)
        {
            target = _states.Values
                .Where(s => s.Phase is HttpPhase.Header or HttpPhase.Content)
                .OrderByDescending(s => s.LastActivityUtc)
                .FirstOrDefault();
        }

        if (target is null) return;

        lock (target.Gate)
        {
            if (target.Phase == HttpPhase.Header)
            {
                // 响应头的续行：每行一个头部字段（或空行）。
                // ★ 不能直接和上一行拼接：行切分已经丢掉了 CRLF，
                //   再拼起来就再也分不开字段名和值了。
                //   所以按「行」存，最后再由 ParseHeaders 逐行解析。
                target.HeaderLines.Add(line.Trim());
                target.HeaderComplete = true;
                target.Touch();
            }
            else if (target.Phase == HttpPhase.Content)
            {
                AppendContentLocked(target, line);
                if (IsContentCompleteLocked(target))
                {
                    target.ContentComplete = true;
                    target.Wake();
                }
            }
        }
    }

    private void AppendContentLocked(HttpState st, string? data)
    {
        if (string.IsNullOrEmpty(data)) return;

        // URC 里数据前面补了一个空格（"content",0,145,..., {"args"...)；
        // HEX 编码下我们要的是纯十六进制串，空白一律去掉。
        var cleaned = _opt.UseHexEncoding
            ? RemoveWhitespace(data)
            : data;

        var bytes = DecodeAsBytes(cleaned);
        if (bytes.Length == 0) return;

        if (st.Body.Length + bytes.Length > _opt.MaxResponseBytes)
            st.Fail($"响应体超过上限 {_opt.MaxResponseBytes} 字节，已中止");

        st.Body.Write(bytes, 0, bytes.Length);
        st.Touch();
    }

    /// <summary>响应体是否已收完（普通模式比长度，Chunked 模式看 cur_len）。</summary>
    private bool IsContentCompleteLocked(HttpState st)
    {
        if (st.DeclaredContentLen > 0)
            return st.ReceivedSumLen >= st.DeclaredContentLen;

        // Chunked：content_len 恒 0，cur_len == 0 表示收完
        return st.LastChunkLen == 0 && st.ReceivedSumLen > 0;
    }

    // ================================================================== 等待

    /// <summary>
    /// 等一次请求收敛。
    ///
    /// 分两段超时：先等响应头，再等响应体。
    /// 这样「服务器连上了但一直不回」和「响应体很大下载慢」两种情况
    /// 可以用不同的耐心对待，不会因为一次大彩信下载被误判成失败。
    /// </summary>
    private void WaitResponse(HttpState st, MmsHttpMethod method)
    {
        if (_opt.UseCachedMode)
        {
            // 缓存模式：只等 "recv"，数据留给 ReadHeader/ReadContent
            if (!st.WaitFor(() => st.ReceiveComplete || st.Error is not null, _opt.ContentTimeoutMs))
                throw Timeout(st, "等待 +MHTTPURC \"recv\" 超时");

            if (st.Error is not null)
                throw new MmsHttpException($"HTTP 请求失败：{st.Error}") { Retryable = true };

            return;
        }

        // HEAD / DELETE 没有响应体，拿到头就够了
        var needBody = method is MmsHttpMethod.Get or MmsHttpMethod.Post or MmsHttpMethod.Put;

        if (!st.WaitFor(() => st.HeaderComplete || st.Error is not null, _opt.HeaderTimeoutMs))
            throw Timeout(st, "等待响应头超时");

        if (st.Error is not null)
            throw new MmsHttpException($"HTTP 请求失败：{st.Error}") { Retryable = true };

        if (!needBody) return;

        // Content-Length: 0 或 204 之类，模组可能根本不推 content URC
        if (st.DeclaredContentLen == 0 && st.Body.Length == 0)
        {
            // 再给一小段时间，防止 content URC 紧随其后
            st.WaitFor(() => st.ContentComplete || st.Error is not null, 1500);
            return;
        }

        if (!st.WaitFor(() => st.ContentComplete || st.Error is not null, _opt.ContentTimeoutMs))
            throw Timeout(st,
                $"等待响应体超时（已收 {st.Body.Length} 字节，声明 {st.DeclaredContentLen} 字节）");

        if (st.Error is not null)
            throw new MmsHttpException($"HTTP 请求失败：{st.Error}") { Retryable = true };
    }

    private MmsHttpException Timeout(HttpState st, string what)
        => new($"{what}（实例 {st.Id}，{what}，已收 {st.Body.Length} 字节）")
        {
            Retryable = true,
            ModemError = st.Error
        };

    // ================================================================== 内部工具

    /// <summary>
    /// 把一条命令的返回行里混着的 +MHTTPURC 重新喂给状态机。
    /// （AtChannel 的 UrcPrefixes 不含 +MHTTPURC，有命令在飞时 URC 会被收进 Lines。）
    /// </summary>
    private void PumpResult(AtResult result)
    {
        foreach (var line in result.Lines)
            if (line.StartsWith("+MHTTPURC", StringComparison.OrdinalIgnoreCase))
                OnLine(line);
    }

    private AtResult Send(string command, int timeoutMs)
    {
        try
        {
            return _at.Send(command, timeoutMs);
        }
        catch (AtException ex)
        {
            throw new MmsHttpException($"AT 命令失败：{ex.Message}", ex) { Retryable = true };
        }
    }

    private AtResult SendInteractive(string command, string payload, int timeoutMs)
    {
        try
        {
            return _at.SendInteractive(command, payload, Math.Min(timeoutMs, 30000), timeoutMs);
        }
        catch (AtException ex)
        {
            throw new MmsHttpException($"AT 交互命令失败：{ex.Message}", ex) { Retryable = true };
        }
    }

    private bool SendOk(string command, int timeoutMs)
    {
        try
        {
            var r = _at.Send(command, timeoutMs);
            PumpResult(r);
            return r.Ok;
        }
        catch
        {
            return false;
        }
    }

    private void ValidateId(int id)
    {
        if (id is < MinInstanceId or > MaxInstanceId)
            throw new ArgumentOutOfRangeException(nameof(id), id, "实例 id 必须是 0~3");

        lock (_gate)
        {
            if (!_created.Contains(id))
                throw new InvalidOperationException($"实例 {id} 尚未创建，请先调用 Create()");
        }
    }

    private void EnsureCachedMode(string caller)
    {
        if (!_opt.UseCachedMode)
            throw new InvalidOperationException(
                $"{caller} 需要缓存模式（MhttpOptions.UseCachedMode = true）。" +
                "非缓存模式下响应已经通过 +MHTTPURC 推送完毕，模组缓存是空的。");
    }

    private HttpState EnsureState(int id)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(id, out var st))
            {
                st = new HttpState { Id = id };
                _states[id] = st;
            }
            return st;
        }
    }

    private HttpState StateOf(int id) => EnsureState(id);

    /// <summary>
    /// 把 --host 部分的 URL 规范化：必须有 scheme，去掉 path。
    ///
    /// AT+MHTTPCREATE 接受的是 host（"http://domain.com:80"），
    /// 实测带 path 也能建，但请求 path 由 MHTTPREQUEST 另行给出，
    /// 这里统一裁掉，避免两处都有 path 造成歧义。
    /// </summary>
    internal static string NormalizeHostUrl(string url)
    {
        var trimmed = url.Trim();

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            trimmed = "http://" + trimmed;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            throw new ArgumentException($"MMSC 地址无法解析：{url}", nameof(url));

        return uri.Port is 80 or 443
            ? $"{uri.Scheme}://{uri.Host}"
            : $"{uri.Scheme}://{uri.Host}:{uri.Port}";
    }

    /// <summary>把完整 URL 拆成 host（给 Create）与 path（给 Request）。</summary>
    public static (string Host, string Path) SplitUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("URL 不能为空", nameof(url));

        var full = url.Trim();
        if (!full.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            full = "http://" + full;

        if (!Uri.TryCreate(full, UriKind.Absolute, out var uri))
            throw new ArgumentException($"URL 无法解析：{url}", nameof(url));

        var path = uri.PathAndQuery;
        if (string.IsNullOrEmpty(path)) path = "/";

        return (NormalizeHostUrl(full), path);
    }

    /// <summary>path 里的双引号会提前结束 AT 命令字符串，直接拒绝。</summary>
    private static string EscapePath(string path)
    {
        if (path.Contains('"'))
            throw new ArgumentException("URL path 不能含双引号", nameof(path));
        return path;
    }

    /// <summary>
    /// 响应头文本 → 字典。
    ///
    /// 状态行（HTTP/1.1 200 OK）跳过；同时兼容「行切分把 CRLF 吃掉」
    /// 和「老固件把两行粘在一起」两种情况 —— 后者很少见但见过，
    /// 用「行内含 key: value」的方式再拆一次。
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ParseHeaders(string headerText)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(headerText)) return map;

        foreach (var raw in headerText.Split('\n'))
        {
            var line = raw.Trim();

            if (line.Length == 0) continue;
            if (line.StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase)) continue;

            var colon = line.IndexOf(':');
            if (colon <= 0) continue;

            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();

            if (key.Length == 0) continue;

            // 同名头保留最后一个（够用，且避免 Set-Cookie 之类的合并烦恼）
            map[key] = value;
        }

        return map;
    }

    private static int ParseInt(string s)
        => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static int NthIndexOf(string s, char c, int n)
    {
        var idx = -1;
        for (var i = 0; i <= n; i++)
        {
            idx = s.IndexOf(c, idx + 1);
            if (idx < 0) return -1;
        }
        return idx;
    }

    private static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);

    private static string RemoveWhitespace(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (!char.IsWhiteSpace(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>
    /// 字符串 → 字节。
    ///
    /// HEX 模式下模组给的是十六进制 ASCII；但固件差异下也可能仍给原文，
    /// 所以先判定「是不是合法的偶数长度十六进制串」，是才按 HEX 解，
    /// 否则原样按 Latin1 取字节（Latin1 是 0~255 一一对应，不会丢字节）。
    /// </summary>
    private byte[] DecodeAsBytes(string s)
    {
        if (string.IsNullOrEmpty(s)) return Array.Empty<byte>();

        if (_opt.UseHexEncoding)
        {
            var hex = RemoveWhitespace(s);
            if (hex.Length > 0 && hex.Length % 2 == 0 && IsHex(hex))
            {
                try { return Convert.FromHexString(hex); }
                catch (FormatException) { /* 落到原文分支 */ }
            }
        }

        return Encoding.Latin1.GetBytes(s);
    }

    /// <summary>
    /// 把响应头各行组装成文本。
    ///
    /// HEX 输出模式下，固件会对 URC 里的 &lt;data&gt; 段做十六进制转换；
    /// 但「续行」是否也转换、以及 header 与 content 是否同规则，
    /// 各型号并不一致。所以这里对每行单独判断：
    /// 是合法十六进制串就解，否则当原文 —— 两种固件行为都能吃下，
    /// 且不会把 "HTTP/1.1 200 OK" 这种正常文本误解成十六进制
    /// （含空格和斜杠，必然不是 hex，判定天然安全）。
    /// </summary>
    private string DecodeHeaderLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return "";

        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (sb.Length > 0) sb.Append('\n');
            sb.Append(_opt.UseHexEncoding
                ? Encoding.Latin1.GetString(DecodeAsBytes(line))
                : line);
        }
        return sb.ToString();
    }

    private string DecodeAsText(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        return Encoding.Latin1.GetString(bytes);
    }

    private static bool IsHex(string s)
    {
        foreach (var c in s)
            if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    /// <summary>模组错误码（手册 3.10 参数说明）→ 可读原因。</summary>
    internal static string DescribeErrorCode(string code) => code.Trim() switch
    {
        "1" => "域名解析失败",
        "2" => "连接服务器失败",
        "3" => "连接服务器超时",
        "4" => "SSL 握手失败",
        "5" => "连接异常断开",
        "6" => "请求响应超时",
        "7" => "接收数据解析失败",
        "8" => "缓存空间不足",
        "9" => "数据丢包",
        "10" => "写文件失败",
        "255" => "未知错误",
        var other => $"未知错误码 {other}"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _at.UnsolicitedLine -= OnLine; } catch { /* 通道已释放 */ }

        lock (_gate)
        {
            foreach (var st in _states.Values) st.Fail("客户端已释放");
            _states.Clear();
            _created.Clear();
        }

        lock (_execGate) { /* 等正在进行的请求退出 */ }
    }

    // ================================================================== 内部类型

    private enum HttpPhase
    {
        Idle = 0,
        Header,
        Content,
        Done
    }

    /// <summary>
    /// 单个实例的接收状态机。
    ///
    /// 为什么按实例而不是按请求：+MHTTPURC 只带 httpid，不带请求序号。
    /// 模组同一实例串行处理请求，所以「实例状态」等价于「当前请求状态」；
    /// 每次 Execute 前 Reset 一次即可。
    /// </summary>
    private sealed class HttpState
    {
        public int Id { get; init; }

        public readonly object Gate = new();

        public HttpPhase Phase = HttpPhase.Idle;

        public int StatusCode;
        public int DeclaredHeaderLen;

        /// <summary>
        /// 响应头按「行」存储。
        ///
        /// 为什么不拼成一个大字符串：AtChannel 按 \n 切行时把 \r 去掉了，
        /// 拼接后各字段之间没有任何分隔符，无法再切回去。
        /// 按行存 = 保留原始结构，最后交给 ParseHeaders 逐行解析。
        /// </summary>
        public readonly List<string> HeaderLines = new();

        public bool HeaderComplete;

        public int DeclaredContentLen;
        public int ReceivedSumLen;
        public int LastChunkLen;
        public readonly MemoryStream Body = new();
        public bool ContentComplete;

        public bool ReceiveComplete;
        public int CachedHeaderLen;
        public int CachedContentLen;

        public bool ContentIndicated;
        public string? Error;
        public DateTime LastActivityUtc = DateTime.UtcNow;

        /// <summary>
        /// 响应头文本（已解码，行间用 \n 连接）。
        ///
        /// 之所以在这里也提供这个属性而不是只留 HeaderLines：
        /// <see cref="MmsHttpResponse.HeaderText"/> 对外承诺是「原文」，
        /// 上层要用它做日志和排障，行分隔符必须还在。
        /// </summary>
        public string HeaderText => string.Join("\n", HeaderLines);

        public void Touch() => LastActivityUtc = DateTime.UtcNow;

        public void Fail(string reason)
        {
            lock (Gate)
            {
                Error ??= reason;
                Phase = HttpPhase.Done;
                Monitor.PulseAll(Gate);
            }
        }

        public void Wake()
        {
            Touch();
            Monitor.PulseAll(Gate);
        }

        /// <summary>
        /// 等待条件成立。
        ///
        /// 不用 ManualResetEventSlim，因为我们需要「带超时的条件等待」，
        /// Monitor.Wait 的语义正好，而且天然和 Gate 锁配套，
        /// 不会出现「条件刚成立就被重置」的竞态。
        /// </summary>
        public bool WaitFor(Func<bool> condition, int timeoutMs)
        {
            var deadline = Environment.TickCount64 + Math.Max(1, timeoutMs);

            lock (Gate)
            {
                while (!condition())
                {
                    var left = deadline - Environment.TickCount64;
                    if (left <= 0) return false;

                    // 每 100ms 醒一次：URC 可能只更新了「进度」而没有 Pulse，
                    // 这样也能及时响应，不必每个字段都 Pulse。
                    Monitor.Wait(Gate, (int)Math.Min(left, 100));
                }

                return true;
            }
        }

        public void Reset()
        {
            lock (Gate)
            {
                Phase = HttpPhase.Idle;
                StatusCode = 0;
                DeclaredHeaderLen = 0;
                HeaderLines.Clear();
                HeaderComplete = false;
                DeclaredContentLen = 0;
                ReceivedSumLen = 0;
                LastChunkLen = 0;
                Body.SetLength(0);
                ContentComplete = false;
                ReceiveComplete = false;
                CachedHeaderLen = 0;
                CachedContentLen = 0;
                ContentIndicated = false;
                Error = null;
                LastActivityUtc = DateTime.UtcNow;
            }
        }
    }
}
