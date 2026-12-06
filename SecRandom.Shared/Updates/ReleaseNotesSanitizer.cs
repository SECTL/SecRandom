using System;
using System.Text;

namespace SecRandom.Shared.Updates;

/// <summary>
/// 将 CHANGELOG.md（GitHub Release 正文）清洗为适合在更新页展示的纯 Markdown。
/// 清洗目标：顶部横幅图片、GitHub alert 模板块（note/caution）、一级版本标题、
/// 空板块、结尾固定感谢行与分隔线、多余空行。
/// </summary>
public static class ReleaseNotesSanitizer
{
    private const int MaxLength = 64 * 1024;
    private const string TruncationMarker = "\n\n…（内容过长，已截断）";

    public static string? Sanitize(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return null;

        var kept = new List<string>();
        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();

            // 顶部横幅 / 嵌入 HTML（整行都是标签，如 <img ... />）。
            if (trimmed.StartsWith('<') && trimmed.EndsWith('>'))
                continue;

            // GitHub Release 模板统一用块引用承载（note/caution 与其中的标题正文）。
            if (trimmed.StartsWith('>'))
                continue;

            // 一级标题 "# vX.Y.Z - 代号"：版本号由 UI 展示，标题行丢弃。
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                continue;

            // 结尾固定感谢行与水平分隔线。
            if (trimmed.Contains("感谢所有贡献者", StringComparison.Ordinal))
                continue;
            if (trimmed.All(c => c is '-' or ' ' or '*' or '_') && trimmed.Length > 0)
                continue;

            kept.Add(line);
        }

        // 去掉空板块：标题之后到下一个标题之间没有任何正文。
        var result = new List<string>(kept.Count);
        for (var i = 0; i < kept.Count; i++)
        {
            var trimmed = kept[i].Trim();
            var isHeading = trimmed.StartsWith('#');
            if (!isHeading)
            {
                result.Add(kept[i]);
                continue;
            }

            var sectionEnd = i + 1;
            while (sectionEnd < kept.Count && !kept[sectionEnd].TrimStart().StartsWith('#'))
                sectionEnd++;

            var hasContent = false;
            for (var j = i + 1; j < sectionEnd; j++)
            {
                if (kept[j].Trim().Length > 0)
                {
                    hasContent = true;
                    break;
                }
            }

            if (hasContent)
            {
                for (var j = i; j < sectionEnd; j++)
                    result.Add(kept[j]);
            }
            i = sectionEnd - 1;
        }

        // 折叠连续空行并裁掉首尾空行。
        var builder = new StringBuilder();
        var pendingBlank = false;
        var wroteContent = false;
        foreach (var line in result)
        {
            if (line.Trim().Length == 0)
            {
                pendingBlank = wroteContent;
                continue;
            }
            if (pendingBlank)
            {
                builder.AppendLine();
                pendingBlank = false;
            }
            builder.AppendLine(line);
            wroteContent = true;
        }

        var text = builder.ToString().TrimEnd('\r', '\n');
        if (text.Length == 0)
            return null;

        if (text.Length > MaxLength)
            text = text[..MaxLength] + TruncationMarker;
        return text;
    }
}
