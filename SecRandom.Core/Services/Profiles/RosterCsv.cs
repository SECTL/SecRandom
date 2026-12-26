using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace SecRandom.Core.Services.Profiles;

/// <summary>两个名单布局共用的 CSV 读写。先识别表格分隔符，再由列映射解析标签。</summary>
public static class RosterCsv
{
    private static readonly string[] Delimiters = [",", "\t", ";", "|", "，", "；", "｜"];

    public static string Write(IReadOnlyList<Dictionary<string, object?>> rows)
    {
        static string Quote(object? value) => $"\"{Convert.ToString(value, CultureInfo.InvariantCulture)?.Replace("\"", "\"\"")}\"";
        var headers = rows.FirstOrDefault()?.Keys.ToArray() ?? [];
        var lines = rows.Select(row => string.Join(',', headers.Select(header => Quote(row[header]))));
        return string.Join(Environment.NewLine, lines.Prepend(string.Join(',', headers.Select(Quote))));
    }

    public static IReadOnlyList<IReadOnlyList<string?>> Read(string path, IReadOnlyList<string> keywords,
        IReadOnlyList<string> tagHeaders)
    {
        var headers = keywords.ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var stream = File.OpenRead(path);
        var delimiter = Delimiters.MaxBy(candidate => Score(stream, candidate, headers))!;
        var rows = ReadRows(stream, delimiter).ToList();
        if (rows.Count == 0) return rows;

        // 手工编写的 CSV 常把标签写成未加引号的 a,b。仅在明确识别到标签表头时吸收多余列。
        var index = RosterImportRegionBuilder.DetectHeaderRow(rows, keywords) - 1;
        var header = rows[index];
        var tag = Array.FindIndex(header, cell => tagHeaders.Contains(cell.Trim(), StringComparer.OrdinalIgnoreCase));
        if (tag < 0 || header.Length < 2) return rows;
        for (var i = index + 1; i < rows.Count; i++)
        {
            var row = rows[i];
            var extra = row.Length - header.Length;
            if (extra <= 0) continue;
            var end = tag + extra + 1;
            rows[i] = [.. row[..tag], string.Join(delimiter, row[tag..end]), .. row[end..]];
        }
        return rows;
    }

    // 表头精确命中优先，避免把标签中的逗号当成制表符表格的列分隔符。
    private static (int Headers, int ConsistentRows) Score(Stream stream, string delimiter, HashSet<string> headers)
    {
        try
        {
            var sample = ReadRows(stream, delimiter).Take(RosterImportRegionBuilder.HeaderScanRowLimit).ToList();
            var matches = sample.Select(row => row.Count(cell => headers.Contains(cell.Trim()))).DefaultIfEmpty().Max();
            var consistent = sample.Where(row => row.Length > 1).GroupBy(row => row.Length)
                .Select(group => group.Count()).DefaultIfEmpty().Max();
            return (matches, consistent);
        }
        catch (MalformedLineException)
        {
            return (-1, 0);
        }
    }

    private static IEnumerable<string[]> ReadRows(Stream stream, string delimiter)
    {
        stream.Position = 0;
        using var reader = new TextFieldParser(stream, Encoding.UTF8, detectEncoding: true, leaveOpen: true)
        {
            TrimWhiteSpace = false,
            HasFieldsEnclosedInQuotes = true
        };
        reader.SetDelimiters(delimiter);
        while (reader.ReadFields() is { } fields) yield return fields;
    }
}
