using System.Collections.Generic;

namespace SmsatBox.Core.Atv;

/// <summary>
/// 一次 AT 交互的结果。
/// </summary>
public sealed class AtResult
{
    /// <summary>是否成功（收到 OK，或收到期望的提示符）。</summary>
    public bool Ok { get; init; }

    /// <summary>响应中的数据行（不含 OK / ERROR）。</summary>
    public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();

    /// <summary>失败时的错误码，例如 "+CME ERROR: 4"。成功为 null。</summary>
    public string? Error { get; init; }

    /// <summary>耗时。</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>全部响应拼成一行，便于做子串匹配。</summary>
    public string Text => string.Join("\n", Lines);

    /// <summary>取以某前缀开头的第一行。</summary>
    public string? LineStartingWith(string prefix)
    {
        foreach (var l in Lines)
            if (l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return l;
        return null;
    }

    /// <summary>取某前缀行的参数部分（冒号后去空格）。</summary>
    public string? ValueOf(string prefix)
    {
        var line = LineStartingWith(prefix);
        if (line is null) return null;
        var idx = line.IndexOf(':');
        return idx < 0 ? null : line[(idx + 1)..].Trim();
    }

    public override string ToString()
        => (Ok ? "OK" : "FAIL")
           + (Error is null ? "" : $" [{Error}]")
           + " :: " + (Lines.Count == 0 ? "(空)" : Text.Replace('\n', '|'));
}

/// <summary>AT 层抛出的异常。</summary>
public class AtException : Exception
{
    public AtException(string message) : base(message) { }
    public AtException(string message, Exception inner) : base(message, inner) { }
}
