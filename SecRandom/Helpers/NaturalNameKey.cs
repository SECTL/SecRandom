using System.Globalization;

namespace SecRandom.Helpers;

/// <summary>只用于显示排序。每个名称拆分一次，原文仍是筛选和保存时的唯一标识。</summary>
internal sealed class NaturalNameKey : IComparable
{
    private readonly record struct Part(string Value, bool Numeric);
    private readonly List<Part> _parts = [];
    private readonly string _name;

    private NaturalNameKey(string name)
    {
        _name = name;
        var textStart = 0;
        for (var i = 0; i < name.Length;)
        {
            var start = i;
            if (!TryReadNumber(name, ref i, out var number)) continue;

            var prefix = name.AsSpan(textStart, start - textStart).Trim();
            if (prefix.EndsWith("第", StringComparison.Ordinal)) prefix = prefix[..^1].TrimEnd();
            if (!prefix.IsEmpty) _parts.Add(new(prefix.ToString(), false));
            _parts.Add(new(number, true));
            textStart = i;
        }

        var tail = name.AsSpan(textStart).Trim();
        if (!tail.IsEmpty) _parts.Add(new(tail.ToString(), false));
    }

    public static NaturalNameKey Create(string? name) => new(name ?? string.Empty);

    public int CompareTo(object? obj)
    {
        if (obj is null) return 1;
        var other = (NaturalNameKey)obj;
        for (var i = 0; i < Math.Min(_parts.Count, other._parts.Count); i++)
        {
            var left = _parts[i];
            var right = other._parts[i];
            if (left.Numeric != right.Numeric) return left.Numeric ? -1 : 1;
            if (left.Numeric && left.Value.Length != right.Value.Length)
                return left.Value.Length.CompareTo(right.Value.Length);
            var order = left.Numeric
                ? string.CompareOrdinal(left.Value, right.Value)
                : CultureInfo.CurrentCulture.CompareInfo.Compare(left.Value, right.Value,
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth);
            if (order != 0) return order;
        }

        // 「０２班3组」应在「二班10组」之前，所有段都相同后才用原始写法打破平局。
        var count = _parts.Count.CompareTo(other._parts.Count);
        if (count != 0) return count;
        var length = _name.Length.CompareTo(other._name.Length);
        return length != 0 ? length : string.CompareOrdinal(_name, other._name);
    }

    // 每次至少前进一位。无法解释的片段仍属于原文，不妨碍后面有效的编号。
    private static bool TryReadNumber(string text, ref int index, out string number)
    {
        var start = index++;
        var first = text[start];
        var symbol = NumberSymbol(first);
        number = string.Empty;
        // 「队伍」的末字是名词的一部分，不能和后面的「十」连读成五十。
        if (first == '伍' && start > 0 && text[start - 1] is '队' or '隊') return false;
        if (symbol < 0)
        {
            // 带圈、带括号和罗马数字等单字符编号由 Unicode 提供数值，分数仍按文字处理。
            if (!char.IsNumber(first)) return false;
            var numeric = char.GetNumericValue(first);
            if (numeric < 0 || numeric != Math.Truncate(numeric)) return false;
            number = numeric.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        var hasUnits = symbol >= 10;
        while (index < text.Length)
        {
            var next = NumberSymbol(text[index]);
            if (next < 0) break;
            // 「高一10班」中年级和班号相邻，而「2十3」中的单位连接两边。
            if (symbol < 10 && next < 10 && char.IsDigit(text[index - 1]) != char.IsDigit(text[index])) break;
            hasUnits |= next >= 10;
            symbol = next;
            index++;
        }

        var run = text.AsSpan(start, index - start);
        if (hasUnits)
        {
            if (!TryReadUnits(run, out var value)) return false;
            number = value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            // 逐位编号（如二〇二六）去掉前导零后按长度、字面值比较，避免整数溢出。
            while (run.Length > 1 && NumberSymbol(run[0]) == 0) run = run[1..];
            number = string.Create(run.Length, run, static (buffer, digits) =>
            {
                for (var j = 0; j < digits.Length; j++) buffer[j] = (char)('0' + NumberSymbol(digits[j]));
            });
        }
        return true;
    }

    private static int NumberSymbol(char ch) => ch switch
    {
        '零' or '〇' => 0,
        '一' or '壹' => 1,
        '二' or '贰' or '貳' or '两' or '兩' or '弐' => 2,
        '三' or '叁' or '參' or '叄' => 3,
        '四' or '肆' => 4,
        '五' or '伍' => 5,
        '六' or '陆' or '陸' => 6,
        '七' or '柒' => 7,
        '八' or '捌' => 8,
        '九' or '玖' => 9,
        '十' or '拾' => 10,
        '廿' => 20,
        '卅' => 30,
        '卌' => 40,
        '百' or '佰' => 100,
        '千' or '仟' => 1000,
        '万' or '萬' => 10000,
        '亿' or '億' => 100000000,
        _ => CharUnicodeInfo.GetDecimalDigitValue(ch)
    };

    // 万、亿分节，节内单位递减。
    private static bool TryReadUnits(ReadOnlySpan<char> text, out long value)
    {
        value = 0;
        var section = 0;
        var pending = 0;
        var lastUnit = 10000;
        var lastSection = int.MaxValue;
        foreach (var ch in text)
        {
            var symbol = NumberSymbol(ch);
            if (symbol < 10)
            {
                pending = pending * 10 + symbol;
                if (pending >= lastUnit) return false;
            }
            else if (symbol < 10000)
            {
                var unit = symbol < 100 ? 10 : symbol;
                if (unit >= lastUnit) return false;
                if (symbol != unit)
                {
                    if (pending != 0) return false;
                    section += symbol;
                }
                else
                {
                    if (pending == 0 && symbol == 10 && section == 0) pending = 1;
                    if (pending == 0 || pending > 9) return false;
                    section += pending * symbol;
                }
                pending = 0;
                lastUnit = unit;
            }
            else
            {
                if (symbol >= lastSection || section + pending == 0) return false;
                value += (long)(section + pending) * symbol;
                lastSection = symbol;
                lastUnit = 10000;
                section = pending = 0;
            }
        }
        value += section + pending;
        return true;
    }
}
