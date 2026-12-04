using System.Collections.Generic;
using System.Linq;

namespace SmsatBox.Core.Contacts;

/// <summary>一个联系人。</summary>
public sealed class Contact
{
    public int Id { get; set; }

    /// <summary>显示名，例如「张三」。</summary>
    public string Name { get; set; } = "";

    /// <summary>号码，建议存规范化后的形式（见 <see cref="PhoneNumber"/>）。</summary>
    public string Number { get; set; } = "";

    /// <summary>备注 / 分组，例如「家人」「同事」。</summary>
    public string? Group { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>号码匹配结果。</summary>
public sealed record ContactMatch(Contact Contact, string MatchedNumber);

/// <summary>
/// 电话号码规范化与匹配。
///
/// 为什么必须规范化：
///   同一条短信的发送方可能是 "+8613800138000"（SMS-DELIVER 带国际前缀），
///   也可能是 "13800138000"（国内格式，或从 +CNUM 读到的本地格式）。
///   不统一就没法跟通讯录对上，会出现「同一个人显示成两个」。
///
/// 策略：内部一律存「国内 11 位纯数字」，
///   匹配时用后 11 位比对，忽略 +86 / 0086 / 空格 / 横线。
/// </summary>
public static class PhoneNumber
{
    /// <summary>只留数字，去掉 +、空格、括号、横线。</summary>
    public static string Digits(string? raw)
        => raw is null ? "" : new string(raw.Where(char.IsDigit).ToArray());

    /// <summary>
    /// 规范化成可比较的形式。
    /// 中国号码统一成 11 位（去掉 86 前缀）；其他国家的保持国际格式（带前导 +）。
    /// </summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var s = raw.Trim();
        var digits = Digits(s);

        if (digits.Length == 0) return s;      // 短号 / 特殊码（如 10086）原样返回

        // 去掉 0086 / 86 前缀
        if (digits.StartsWith("0086")) digits = digits[4..];
        else if (digits.Length == 13 && digits.StartsWith("86")) digits = digits[2..];

        // 中国手机号 11 位
        if (digits.Length == 11 && digits[0] == '1') return digits;

        // 中国固话带区号（如 01012345678）
        if (digits.Length is >= 10 and <= 12 && raw.Contains('+') == false) return digits;

        // 其它情况保留带 + 的国际形式
        return s.StartsWith('+') ? "+" + digits : digits;
    }

    /// <summary>
    /// 两个号码是否指向同一个人。
    /// 比较依据是「末 11 位」——能兼容 +86 前缀、本地格式、以及运营商补零差异。
    /// </summary>
    public static bool SameNumber(string? a, string? b)
    {
        var na = Digits(Normalize(a));
        var nb = Digits(Normalize(b));

        if (na.Length == 0 || nb.Length == 0) return false;
        if (na == nb) return true;

        // 短号码（10086 之类）不做后缀匹配，防误判
        if (na.Length < 7 || nb.Length < 7) return false;

        return na.Length >= 11 && nb.Length >= 11 && na[^11..] == nb[^11..];
    }

    /// <summary>号码脱敏显示（中间四位打码）。</summary>
    public static string Mask(string? raw)
    {
        var n = Digits(raw);
        if (n.Length < 7) return raw ?? "";
        if (n.Length == 11) return $"{n[..3]}****{n[7..]}";
        return n.Length > 8 ? $"{n[..4]}****{n[^4..]}" : n;
    }
}

/// <summary>
/// 通讯录。
///
/// 关键能力：给一条短信 / 来电的来源号码打上联系人标签。
/// 匹配不到时返回 null，界面上就显示原始号码。
/// </summary>
public sealed class ContactBook
{
    private readonly List<Contact> _contacts = new();
    private readonly object _gate = new();

    /// <summary>内部索引：规范化号码 → 联系人。加速查找。</summary>
    private readonly Dictionary<string, Contact> _byNumber = new(StringComparer.Ordinal);

    public IReadOnlyList<Contact> All
    {
        get { lock (_gate) return _contacts.ToList(); }
    }

    public int Count { get { lock (_gate) return _contacts.Count; } }

    public void Add(Contact contact)
    {
        var key = PhoneNumber.Normalize(contact.Number);

        lock (_gate)
        {
            contact.Number = key;
            contact.UpdatedAt = DateTimeOffset.Now;

            if (contact.Id == 0)
                contact.Id = _contacts.Count == 0 ? 1 : _contacts.Max(c => c.Id) + 1;

            // 同号码已存在则更新，避免重复
            var existing = _contacts.FirstOrDefault(c => c.Id == contact.Id)
                           ?? _contacts.FirstOrDefault(c => PhoneNumber.SameNumber(c.Number, key));

            if (existing is not null)
            {
                existing.Name = contact.Name;
                existing.Number = key;
                existing.Group = contact.Group;
                existing.UpdatedAt = DateTimeOffset.Now;
                _byNumber[key] = existing;
            }
            else
            {
                _contacts.Add(contact);
                _byNumber[key] = contact;
            }
        }
    }

    public bool Remove(int id)
    {
        lock (_gate)
        {
            var c = _contacts.FirstOrDefault(x => x.Id == id);
            if (c is null) return false;

            _contacts.Remove(c);
            _byNumber.Remove(PhoneNumber.Normalize(c.Number));
            return true;
        }
    }

    /// <summary>
    /// 按号码找联系人。命中返回联系人与规范化号码，否则 null。
    /// </summary>
    public ContactMatch? Match(string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return null;

        var key = PhoneNumber.Normalize(number);

        lock (_gate)
        {
            // 1) 直接命中
            if (_byNumber.TryGetValue(key, out var direct))
                return new ContactMatch(direct, key);

            // 2) 逐个用 SameNumber 比（处理 +86 等差异）
            foreach (var c in _contacts)
            {
                if (PhoneNumber.SameNumber(c.Number, number))
                    return new ContactMatch(c, key);
            }
        }

        return null;
    }

    /// <summary>号码 → 显示名。找不到就返回原号码（或脱敏）。</summary>
    public string DisplayName(string? number, bool maskIfUnknown = false)
    {
        var m = Match(number);
        if (m is not null) return m.Contact.Name;
        return maskIfUnknown ? PhoneNumber.Mask(number) : (number ?? "");
    }

    /// <summary>搜索引擎：按姓名或号码模糊查。</summary>
    public IReadOnlyList<Contact> Search(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return All;

        var k = keyword.Trim();
        var kd = PhoneNumber.Digits(k);

        lock (_gate)
        {
            return _contacts.Where(c =>
                    c.Name.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                    (c.Group?.Contains(k, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (kd.Length > 0 && PhoneNumber.Digits(c.Number).Contains(kd)))
                .ToList();
        }
    }
}
