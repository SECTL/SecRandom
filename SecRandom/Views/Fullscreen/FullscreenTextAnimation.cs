using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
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
///     全屏结果文案的排版与打字机动画。
/// </summary>
/// <remarks>
///     <para>
///         打字机不是"边吐字边往文框里塞字符串"：整段文字在**第一帧就全部排进版式**，
///         每个文本元素独占一个 <see cref="Run" />，只是还没上色（透明前景）。
///         逐字显示做的事情是把字形染成正文色，所以换行、居中、行高从第一帧到最后一帧完全不变，
///         已经显示的字绝不会被后加的字推着左右乱走——这是旧实现"看起来一抖一抖"的主因。
///     </para>
///     <para>
///         吐字节奏由**渲染帧**驱动（见 <see cref="FrameTicker" />），不是 <see cref="Task.Delay(int)" />：
///         线程池定时器的 15.6ms 粒度会把"每字间隔"向上取整，实际节奏在 47ms/63ms 之间来回跳。
///     </para>
///     <para>
///         文本按 **grapheme**（文本元素）切分，避免拆坏 emoji、代理对与组合字符。
///         <see cref="FullscreenTextTemplate.ResultPlaceholder" /> 整体一次性出现，绝不逐字拆开。
///     </para>
///     <para>
///         吐字速度完全由设置里的"每秒字数"决定（每秒字数 → 每字间隔 = 1000 / 字数），
///         长文案就是慢慢吐完，**绝不**为了压时长而跳字或提前收尾。
///     </para>
/// </remarks>
internal static class FullscreenTextAnimation
{
    /// <summary>每秒字数下限，防止设置被写坏后间隔变成无穷大。</summary>
    private const int MinCharactersPerSecond = 1;

    /// <summary>每秒字数上限，防止设置被写坏后一帧吐完整句。</summary>
    private const int MaxCharactersPerSecond = 120;

    /// <summary>结果帧相对正文字号的倍率。</summary>
    private const double ResultFontScale = 1.6;

    /// <summary>结果文字列宽未知（调用方没给出舞台宽度）时的兜底：<c>0</c> 表示不做固定列宽。</summary>
    private const double NoColumnWidth = 0;

    /// <summary>
    ///     拿不到渲染帧时的兜底节拍（毫秒）：只有在宿主还没挂进窗口、或平台不给帧回调时才走这条路径。
    /// </summary>
    private const int FallbackTickMilliseconds = 16;

    /// <summary>
    ///     帧回调的兜底周期（毫秒）：窗口被遮住、渲染循环停摆时帧回调可能长时间不来，
    ///     这个慢速定时器负责让动画继续往前走，宁可节奏粗一点也不能永远卡住。
    /// </summary>
    private const int StallGuardMilliseconds = 100;

    /// <summary>还没上色的字形颜色：占位但不显形（不透明度 0 也照常参与排版）。</summary>
    private static readonly IBrush TransparentInk = Brushes.Transparent;

    /// <summary>结果之间的分隔符：全角空格，比逗号中性，也不会在结尾留下标点。</summary>
    private const string SeparatorText = "　　";

    /// <summary>
    ///     把快照渲染成一行行文案。多人结果时前段只出现在第一行、后段只出现在最后一行。
    /// </summary>
    /// <param name="snapshot">结果快照。</param>
    /// <param name="includeTemplate">
    ///     是否带上模板的前段/后段。只有打字机动画需要它；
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
    /// <remarks>
    ///     多人结果不再每人一行（用户 m03587）：整段文字按可用宽度自动换行，字号自适应之后
    ///     30 个人也能在一屏里排开。头像通过 <see cref="InlineUIContainer" /> 内联在该成员名字左侧。
    /// </remarks>
    /// <param name="textColumnWidth">
    ///     结果文字的固定列宽（由窗口按舞台宽度算出）。打字机与直接显示必须用同一个宽度，
    ///     否则换行结果会和动画结束时不一致；传 <c>0</c> 时退回按内容自适应。
    /// </param>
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

    /// <summary>
    ///     打字机：前段逐字、结果帧整体出现、后段逐字，返回时文本已经吐完。
    /// </summary>
    /// <param name="charactersPerSecond">
    ///     每秒吐出的字符数（来自全屏设置）。每秒字数越低吐得越慢，长文案就播得越久，
    ///     不会为了控制总时长而跳字。
    /// </param>
    /// <param name="textColumnWidth">
    ///     结果文字的固定列宽（由窗口按舞台宽度算出）。传 <c>0</c> 时退回按内容自适应。
    /// </param>
    public static async Task PlayAsync(
        StackPanel host,
        IReadOnlyList<FullscreenResultLine> lines,
        double bodyFontSize,
        Color bodyColor,
        Color accentColor,
        int charactersPerSecond,
        Action? completedCue,
        CancellationToken cancellationToken,
        IReadOnlyList<Control?>? avatars = null,
        double textColumnWidth = NoColumnWidth)
    {
        host.Children.Clear();
        var bodyBrush = new SolidColorBrush(bodyColor);
        var accentBrush = new SolidColorBrush(accentColor);
        var block = CreateFlowingBlock(bodyFontSize, bodyBrush, textColumnWidth);
        var cursors = new List<TypewriterCursor>(lines.Count * 3);

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            cursors.Add(AppendTypedText(block, line.Prefix, bodyFontSize, FontWeight.Normal, bodyBrush));

            // 头像先占位：整段文字连续排布，不能等吐完再插，否则会整段重排。
            AddAvatarInline(block, avatars, index);

            // 结果帧整体一次性出现，所以只占一个"字"的节奏。
            cursors.Add(AppendWholeText(
                block,
                BuildResultFrame(line.Result),
                bodyFontSize * ResultFontScale,
                FontWeight.SemiBold,
                accentBrush));

            if (index < lines.Count - 1)
                cursors.Add(AppendTypedText(block, SeparatorText, bodyFontSize * 0.9, FontWeight.Normal, bodyBrush));

            if (!string.IsNullOrEmpty(line.Suffix))
                cursors.Add(AppendTypedText(block, line.Suffix, bodyFontSize, FontWeight.Normal, bodyBrush));
        }

        // 整段文字一次性挂上去：版式（换行、行高、居中）立刻就是最终形态，动画期间不再变化。
        host.Children.Add(block);

        var totalUnits = 0;
        foreach (var cursor in cursors)
            totalUnits += cursor.Length;

        if (totalUnits == 0)
        {
            RevealAll(cursors);
            InvokeCue(completedCue);
            return;
        }

        var perSecond = Math.Clamp(charactersPerSecond, MinCharactersPerSecond, MaxCharactersPerSecond);
        var clock = Stopwatch.StartNew();
        var revealed = 0;
        var cursorIndex = 0;
        var finished = false;

        // 用真实经过的时间换算"应该已经吐了多少字"：帧间隔抖动不会累积成速度偏差。
        void RevealDue()
        {
            var due = Math.Min(totalUnits, (int)(clock.Elapsed.TotalSeconds * perSecond) + 1);
            while (revealed < due)
            {
                while (cursorIndex < cursors.Count && cursors[cursorIndex].Done)
                    cursorIndex++;
                if (cursorIndex >= cursors.Count)
                    break;

                cursors[cursorIndex].RevealNext();
                revealed++;
            }

            if (revealed >= totalUnits)
                finished = true;
        }

        var topLevel = TopLevel.GetTopLevel(host);
        using var ticker = topLevel is null ? null : new FrameTicker(topLevel);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                RevealDue();
                if (finished)
                    break;

                if (ticker is null)
                    await Task.Delay(FallbackTickMilliseconds, cancellationToken);
                else
                    await ticker.TickAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // 取消时立刻停帧并保留当前逐字画面，不补全文本。
            return;
        }

        if (cancellationToken.IsCancellationRequested)
            return;

        RevealAll(cursors);
        InvokeCue(completedCue);
    }

    /// <summary>整段连续文字的文本框：按固定列宽自动换行、居中排版（多人结果不再一人一行）。</summary>
    /// <remarks>
    ///     列宽固定是这套动画的性能前提：文本框尺寸不随吐字变化，父级不必重新测量/重新居中。
    /// </remarks>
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

    /// <summary>逐字显示的一段文本：每个文本元素一个 Run，先透明排进版式，显示时再染色。</summary>
    private static TypewriterCursor AppendTypedText(
        TextBlock block,
        string? text,
        double fontSize,
        FontWeight weight,
        IBrush ink)
    {
        var elements = SplitTextElements(text ?? string.Empty);
        if (elements.Length == 0)
            return TypewriterCursor.Empty;

        var runs = new List<Run>(elements.Length);
        foreach (var element in elements)
        {
            var run = CreateInkRun(fontSize, weight, element);
            block.Inlines?.Add(run);
            runs.Add(run);
        }

        return new TypewriterCursor(runs, ink);
    }

    /// <summary>整体一次性显示的一段文本（结果帧）：一个 Run 装整句，显示时整句一起上色。</summary>
    private static TypewriterCursor AppendWholeText(
        TextBlock block,
        string text,
        double fontSize,
        FontWeight weight,
        IBrush ink)
    {
        if (string.IsNullOrEmpty(text))
            return TypewriterCursor.Empty;

        var run = CreateInkRun(fontSize, weight, text);
        block.Inlines?.Add(run);
        return new TypewriterCursor([run], ink);
    }

    private static void InvokeCue(Action? cue)
    {
        try
        {
            cue?.Invoke();
        }
        catch
        {
            // 语音回调失败绝不能影响结果呈现。
        }
    }

    private static void RevealAll(List<TypewriterCursor> cursors)
    {
        foreach (var cursor in cursors)
            cursor.RevealAll();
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

    /// <summary>先不上色的 Run：文字已经在版式里占好位置，只是前景透明看不见。</summary>
    private static Run CreateInkRun(double fontSize, FontWeight weight, string text)
        => new()
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = weight,
            Foreground = TransparentInk
        };

    /// <summary>把一个字符串切成文本元素（grapheme），emoji/代理对/组合字符都不会被拆坏。</summary>
    private static string[] SplitTextElements(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var elements = new List<string>(text.Length);
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
            elements.Add(enumerator.GetTextElement());

        return elements.ToArray();
    }

    /// <summary>一段文本的逐字进度：每个文本元素一个透明 Run，显示即染色。</summary>
    /// <remarks>
    ///     只改前景色、不改文字，<see cref="TextBlock" /> 的重排版结果与上一帧完全相同，
    ///     所以已经出现的字不会移动，整个动画期间画面是"在原地一个个亮起来"。
    /// </remarks>
    private sealed class TypewriterCursor
    {
        public static readonly TypewriterCursor Empty = new([], Brushes.Transparent);

        private readonly IReadOnlyList<Run> _runs;
        private readonly IBrush _ink;

        public TypewriterCursor(IReadOnlyList<Run> runs, IBrush ink)
        {
            _runs = runs;
            _ink = ink;
        }

        /// <summary>这一段占多少个"吐字节奏"。</summary>
        public int Length => _runs.Count;

        public int Position { get; private set; }

        public bool Done => Position >= _runs.Count;

        public void RevealNext()
        {
            if (Done)
                return;

            _runs[Position].Foreground = _ink;
            Position++;
        }

        public void RevealAll()
        {
            for (var index = 0; index < _runs.Count; index++)
                _runs[index].Foreground = _ink;

            Position = _runs.Count;
        }
    }

    /// <summary>
    ///     按渲染帧推进的节拍器：每次 <see cref="TickAsync" /> 等到下一次绘制帧再返回。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         吐字必须对齐到真正的绘制帧：<see cref="Task.Delay(int, CancellationToken)" /> 依赖线程池定时器，
    ///         15.6ms 的粒度会把等待时间向上取整，每字间隔在 47ms / 63ms 之间来回跳，看起来就是"不顺"。
    ///         帧驱动之后，每个字落在帧边界上，节奏误差不超过一帧。
    ///     </para>
    ///     <para>
    ///         兜底：窗口被遮住时渲染循环可能停摆，帧回调迟迟不来，所以另挂一个慢速
    ///         <see cref="DispatcherTimer" />，它会把当前等待直接放行，动画绝不会永远停在半句上。
    ///     </para>
    /// </remarks>
    private sealed class FrameTicker : IDisposable
    {
        private readonly TopLevel _topLevel;
        private readonly DispatcherTimer _stallGuard;
        private TaskCompletionSource? _pending;

        public FrameTicker(TopLevel topLevel)
        {
            _topLevel = topLevel;
            _stallGuard = new DispatcherTimer(
                TimeSpan.FromMilliseconds(StallGuardMilliseconds),
                DispatcherPriority.Normal,
                (_, _) => _pending?.TrySetResult());
            _stallGuard.Start();
        }

        public async Task TickAsync(CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.None);
            _pending = completion;
            try
            {
                using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
                _topLevel.RequestAnimationFrame(_ => completion.TrySetResult());
                await completion.Task;
            }
            finally
            {
                _pending = null;
            }
        }

        public void Dispose() => _stallGuard.Stop();
    }
}
