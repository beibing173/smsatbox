using System.Collections.Concurrent;
using SmsatBox.Core.Pdu;

namespace SmsatBox.Core.Storage;

/// <summary>
/// 长短信重组器。
///
/// ══════════════════════════════════════════════════════════════
///  要解决的问题
/// ══════════════════════════════════════════════════════════════
///
/// 一条超长短信在网络上被拆成多个分段（UDH 里带：
///   参考号 ConcatReference、总段数 ConcatTotal、当前段 ConcatSequence）。
///
/// 这些分段的到达顺序是**不确定的**：
///   · 可能 1-2-3 顺序到达
///   · 可能 2-1-3 乱序到达
///   · 可能第 2 段丢了，只有 1 和 3
///
/// 必须等所有段到齐才能拼成完整消息。
///
/// ══════════════════════════════════════════════════════════════
///  设计要点
/// ══════════════════════════════════════════════════════════════
///
///   · 按 (号码, 参考号, 总段数) 分组，不同消息不会混
///   · 段到齐立即合并并返回
///   · 超时（默认 5 分钟）未到齐就丢弃，避免内存无限增长
///   · 线程安全：短信从 URC 线程来，清理可能从定时器来
///
/// 为什么键里要带总段数：
///   参考号只有 0-255 且会循环使用。同一号码短时间内可能存在
///   两个不同的长短信共用一个 refNum，加上总段数能进一步降低误合并概率。
/// </summary>
public sealed class ConcatAssembler : IDisposable
{
    /// <summary>一个等待组装的长短信。</summary>
    private sealed class Pending
    {
        public string Sender { get; init; } = "";
        public int RefNum { get; init; }
        public int Total { get; init; }

        /// <summary>已收到的段：序号 → 短信。</summary>
        public ConcurrentDictionary<int, IncomingSms> Parts { get; } = new();

        /// <summary>最近一次收到段的时间，用于超时判断。</summary>
        public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.Now;

        /// <summary>第一段的到达时间（合并后用它当消息时间）。</summary>
        public DateTimeOffset FirstSeen { get; init; } = DateTimeOffset.Now;

        public bool IsComplete => Parts.Count >= Total;

        /// <summary>按序号拼出完整内容。</summary>
        public string Assemble()
        {
            var sb = new System.Text.StringBuilder();

            for (var i = 1; i <= Total; i++)
            {
                if (Parts.TryGetValue(i, out var p))
                    sb.Append(p.Text);
            }

            return sb.ToString();
        }
    }

    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private readonly object _gate = new();

    /// <summary>超时时间：超过这么久还没到齐就丢弃。</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>分段到齐后的回调（参数是合并后的完整消息）。</summary>
    public event Action<IncomingSms>? Assembled;

    /// <summary>
    /// 单个分段到达的回调：(已收段数, 总段数, 发送方)。
    /// 可用于 UI 显示「接收中 2/3」。
    /// </summary>
    public event Action<int, int, string>? PartReceived;

    /// <summary>
    /// 投递一个分段。
    /// </summary>
    /// <returns>
    /// 单段短信或已到齐 → 返回可入库的消息；
    /// 还没到齐 → 返回 null（调用方不要入库）。
    /// </returns>
    public IncomingSms? Offer(IncomingSms sms)
    {
        // 单段短信直接放行
        if (!sms.IsMultipart) return sms;

        var refNum = sms.ConcatReference ?? 0;
        var total = sms.ConcatTotal ?? 1;
        var seq = sms.ConcatSequence ?? 1;

        var key = MakeKey(sms.Sender, refNum, total);

        Pending pending;

        lock (_gate)
        {
            if (!_pending.TryGetValue(key, out pending!))
            {
                pending = new Pending
                {
                    Sender = sms.Sender,
                    RefNum = refNum,
                    Total = total
                };

                _pending[key] = pending;
            }

            pending.LastSeen = DateTimeOffset.Now;
            pending.Parts[seq] = sms;
        }

        PartReceived?.Invoke(pending.Parts.Count, total, sms.Sender);

        if (!pending.IsComplete) return null;

        // 到齐了，合并并从缓存移除
        lock (_gate) _pending.TryRemove(key, out _);

        var first = pending.Parts.Values
            .OrderBy(p => p.Timestamp)
            .FirstOrDefault();

        var merged = new IncomingSms
        {
            Sender = sms.Sender,
            Text = pending.Assemble(),
            ServiceCenter = sms.ServiceCenter,
            Timestamp = first?.Timestamp ?? sms.Timestamp,
            Coding = sms.Coding,

            // 合并后不再标记为分段 —— 否则上层会当成新分片重复处理
            ConcatReference = null,
            ConcatTotal = null,
            ConcatSequence = null,

            RawHex = sms.RawHex
        };

        Assembled?.Invoke(merged);
        return merged;
    }

    /// <summary>
    /// 清理超时的缓存。
    ///
    /// 应该定期调用（比如每分钟一次）。
    /// 不清理的话，如果某条长短信永久缺段，内存会一直涨。
    /// </summary>
    /// <returns>清理掉的条目数。</returns>
    public int Cleanup()
    {
        var now = DateTimeOffset.Now;
        var removed = 0;

        lock (_gate)
        {
            foreach (var kv in _pending.ToList())
            {
                if (now - kv.Value.LastSeen <= Timeout) continue;

                _pending.TryRemove(kv.Key, out _);
                removed++;
            }
        }

        return removed;
    }

    /// <summary>当前等待中的条目数（调试/诊断用）。</summary>
    public int PendingCount => _pending.Count;

    private static string MakeKey(string sender, int refNum, int total)
        => $"{sender}|{refNum}|{total}";

    public void Dispose()
    {
        lock (_gate) _pending.Clear();
    }
}
