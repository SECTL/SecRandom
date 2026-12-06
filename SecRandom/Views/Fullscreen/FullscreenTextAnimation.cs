using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SecRandom.Core.Models.Notification;

namespace SecRandom.Views.Fullscreen;

/// <summary>
///     全屏结果的一行文案：占位符之前的前段、结果帧、占位符之后的后段。
/// </summary>
/// <remarks>
///     结果帧就是结果文本本身（例如 <c>张三</c>），用强调色、1.6 倍字号、SemiBold 高亮，
///     不再额外包一层大括号：<c>{result}</c> 只是模板占位符语法，不是要展示给用户的内容。
/// </remarks>
internal readonly record struct FullscreenResultLine(string Prefix, string Result, string Suffix);

/// <summary>
///     全屏结果文案的排版。逐字打字机动画已按用户反馈移除，只剩静态终帧渲染。
/// </summary>
internal static class FullscreenTextAnimation
{
    /// <summary>结果帧相对正文字号的倍率。</summary>
    private const double ResultFontScale = 1.6;

    /// <summary>结果文字列宽未知（调用方没给出舞台宽度）时的兜底：<c>0</c> 表示不做固定列宽。</summary>
    private const double NoColumnWidth = 0;

    /// <summary>结果之间的分隔符：全角空格，比逗号中性，也不会在结尾留下标点。</summary>
    private const string SeparatorText = "　　";

    /// <summary>
    ///     把快照渲染成一行行文案。多人结果时前段只出现在第一行、后段只出现在最后一行。
    /// </summary>
    /// <param name="snapshot">结果快照。</param>
    /// <param name="includeTemplate">
    ///     是否带上模板的前段/后段。只有打字机样式（直接呈现完整文案）需要它；
    ///     直接显示、网格都只看自己的画面，传入 <c>false</c> 只留结果帧。
    /// </param>
    public static IReadOnlyList<FullscreenResultLine> BuildLines(
        FullscreenResultSnapshot snapshot,
        bool includeTemplate = true)
    {
        var texts = (snapshot.Results ?? Array.Empty<FullscreenResultItem>())
            .Select(item => item.DisplayText ?? string.Empty)
            .ToList();
        if (texts.Count == 0)
            texts.Add(string.Empty);

        var template = snapshot.TemplateText ?? string.Empty;
        var prefix = string.Empty;
        var suffix = string.Empty;
        if (includeTemplate && snapshot.ShowText)
        {
            if (FullscreenTextTemplate.HasSinglePlaceholder(template))
            {
                (prefix, suffix) = FullscreenTextTemplate.Split(template);
            }
            else if (!string.IsNullOrEmpty(template)
                     && !template.Contains(FullscreenTextTemplate.ResultPlaceholder, StringComparison.Ordinal))
            {
                // 模板里没有占位符时退化成"整句前缀 + 结果帧"，绝不显示 {result} 字面量。
                prefix = template;
            }
        }

        var lines = new List<FullscreenResultLine>(texts.Count);
        if (texts.Count == 1)
        {
            lines.Add(new FullscreenResultLine(prefix, texts[0], suffix));
            return lines;
        }

        for (var index = 0; index < texts.Count; index++)
        {
            lines.Add(new FullscreenResultLine(
                index == 0 ? prefix : string.Empty,
                texts[index],
                index == texts.Count - 1 ? suffix : string.Empty));
        }

        return lines;
    }

    /// <summary>结果帧文本：就是结果本身（高亮由 Run 的字号/字重/颜色负责）。</summary>
    public static string BuildResultFrame(string? result) => result ?? string.Empty;

    /// <summary>
    ///     直接在 <paramref name="host" /> 里铺成**一段连续文字**（Direct），或作为网格的兜底结果。
    /// </summary>
    public static void FillStatic(
        StackPanel host,
        IReadOnlyList<FullscreenResultLine> lines,
        double bodyFontSize,
        Color bodyColor,
        Color accentColor,
        IReadOnlyList<Control?>? avatars = null,
        double textColumnWidth = NoColumnWidth)
    {
        host.Children.Clear();
        var bodyBrush = new SolidColorBrush(bodyColor);
        var accentBrush = new SolidColorBrush(accentColor);
        var block = CreateFlowingBlock(bodyFontSize, bodyBrush, textColumnWidth);

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var prefixRun = CreateRun(bodyFontSize, FontWeight.Normal, bodyBrush);
            prefixRun.Text = line.Prefix;
            block.Inlines?.Add(prefixRun);

            // 头像紧挨在名字左侧：夹在模板前段与结果帧之间，"恭喜 头像 张三" 才读得顺。
            AddAvatarInline(block, avatars, index);

            var resultRun = CreateRun(bodyFontSize * ResultFontScale, FontWeight.SemiBold, accentBrush);
            resultRun.Text = BuildResultFrame(line.Result);
            block.Inlines?.Add(resultRun);

            if (index < lines.Count - 1)
                block.Inlines?.Add(CreateSeparatorRun(bodyFontSize, bodyBrush));

            if (!string.IsNullOrEmpty(line.Suffix))
            {
                var suffixRun = CreateRun(bodyFontSize, FontWeight.Normal, bodyBrush);
                suffixRun.Text = line.Suffix;
                block.Inlines?.Add(suffixRun);
            }
        }

        host.Children.Add(block);
    }

    /// <summary>整段连续文字的文本框：按固定列宽自动换行、居中排版（多人结果不再一人一行）。</summary>
    private static TextBlock CreateFlowingBlock(
        double bodyFontSize,
        IBrush bodyBrush,
        double textColumnWidth = NoColumnWidth)
    {
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = bodyFontSize,
            Foreground = bodyBrush
        };

        if (double.IsFinite(textColumnWidth) && textColumnWidth > 0)
            block.Width = textColumnWidth;

        return block;
    }

    /// <summary>每个成员的分隔符：小一号的正文色，只负责把相邻结果拉开。</summary>
    private static Run CreateSeparatorRun(double bodyFontSize, IBrush bodyBrush)
    {
        var run = CreateRun(bodyFontSize * 0.9, FontWeight.Normal, bodyBrush);
        run.Text = SeparatorText;
        return run;
    }

    /// <summary>把头像内联到该成员名字左侧（没有头像的成员直接跳过）。</summary>
    private static void AddAvatarInline(
        TextBlock block,
        IReadOnlyList<Control?>? avatars,
        int index)
    {
        if (avatars is null || index >= avatars.Count)
            return;

        var avatar = avatars[index];
        if (avatar is null)
            return;

        block.Inlines?.Add(new InlineUIContainer
        {
            Child = avatar,
            BaselineAlignment = BaselineAlignment.Center
        });
    }

    private static Run CreateRun(double fontSize, FontWeight weight, IBrush foreground)
        => new()
        {
            Text = string.Empty,
            FontSize = fontSize,
            FontWeight = weight,
            Foreground = foreground
        };
}
