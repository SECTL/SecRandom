using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums.Guide;
using SecRandom.Core.Models.Guide;
using SecRandom.Models.Guide;
using SecRandom.Services.Guide;

namespace SecRandom.Core.Tests;

/// <summary>按运行时模型读取所有内置课程；不同包共用同一组主题路径和完成记录。</summary>
public class GuidePackContractTests
{
    private static readonly string AppRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../SecRandom"));
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] Files = Directory.GetFiles(Path.Combine(AppRoot, "Assets/Guides"), "secrandom.*.json");
    private static readonly GuidePack[] Packs = Files
        .Select(file => JsonSerializer.Deserialize<GuidePack>(File.ReadAllText(file), Options)
                        ?? throw new InvalidDataException(file)).ToArray();

    private static IEnumerable<GuideTopic> Topics => Packs.SelectMany(pack => pack.Topics);
    private static IEnumerable<(string Path, GuideStep Step)> Steps => Topics.SelectMany(topic =>
        topic.Steps.Select(step => ($"{topic.Id}/{step.Id}", step)));

    [Fact]
    public void PacksAndStepsHaveUnambiguousPaths()
    {
        Assert.NotEmpty(Packs);
        var registered = Assert.IsType<Uri[]>(typeof(GuideService)
            .GetField("GuidePackUris", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null));
        Assert.Equal(Files.Select(file => "/Assets/Guides/" + Path.GetFileName(file)).Order(StringComparer.Ordinal),
            registered.Select(uri => uri.AbsolutePath).Order(StringComparer.Ordinal));
        Assert.Distinct(Packs.Select(pack => pack.Id));
        Assert.Distinct(Topics.Select(topic => topic.Id));
        Assert.Distinct(Steps.Select(entry => entry.Path));
        foreach (var pack in Packs)
        {
            Assert.False(string.IsNullOrWhiteSpace(pack.Id));
            Assert.NotEmpty(pack.Topics);
        }

        foreach (var topic in Topics)
        {
            Assert.False(string.IsNullOrWhiteSpace(topic.Id));
            Assert.DoesNotContain('/', topic.Id);
            Assert.NotEmpty(topic.Steps);
            foreach (var step in topic.Steps)
            {
                Assert.False(string.IsNullOrWhiteSpace(step.Id));
                Assert.DoesNotContain('/', step.Id);
                Assert.NotEmpty(step.Lines);
            }
        }
    }

    [Theory]
    [InlineData("zh")]
    [InlineData("en")]
    [InlineData("ja")]
    public void EachLanguageHasCompleteCopyAndDistinctInstructionsWithinAStep(string language)
    {
        foreach (var topic in Topics)
        {
            var copy = language == "zh"
                ? new GuideLineLocalization { Title = topic.Title, Text = topic.Description }
                : topic.Localizations.GetValueOrDefault(language);
            Assert.True(!string.IsNullOrWhiteSpace(copy?.Title) && !string.IsNullOrWhiteSpace(copy.Text),
                $"{topic.Id} 缺少 {language} 章节标题或简介");
            Assert.False(LocalizationHygieneTests.FullStop.IsMatch(copy.Text),
                $"{topic.Id} 的 {language} 章节简介含句号：{copy.Text}");
        }

        foreach (var (path, step) in Steps)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (index, line) in step.Lines.Index())
            {
                var at = $"{path} 第 {index + 1} 条 ({language})";
                var copy = language == "zh"
                    ? new GuideLineLocalization { Title = line.Title, Text = line.Text }
                    : line.Localizations.GetValueOrDefault(language);
                Assert.True(!string.IsNullOrWhiteSpace(copy?.Text), $"{at} 缺少正文");
                Assert.True(seen.Add(copy.Text.Trim()), $"{at} 正文与本步骤前面的提示重复");
                if (language == "zh") continue;

                // 纯正文提示允许无标题；无标签的续接命令也必须保留空位，否则后面的按钮会错位。
                Assert.True(string.IsNullOrWhiteSpace(line.Title) == string.IsNullOrWhiteSpace(copy.Title),
                    $"{at} 标题与原文不对应");
                Assert.True(copy.CommandLabels.Count == line.Commands.Count, $"{at} 按钮翻译数量错误");
                foreach (var (i, command) in line.Commands.Index())
                    Assert.True(string.IsNullOrWhiteSpace(command.Label) == string.IsNullOrWhiteSpace(copy.CommandLabels[i]),
                        $"{at} 第 {i + 1} 个按钮的翻译缺失或错位");
            }
        }
    }

    [Fact]
    public void CommandsHaveValidTargetsAndEveryPromptCanAdvance()
    {
        var destinations = Steps.Select(entry => entry.Path).Concat(Topics.Select(topic => topic.Id)).ToHashSet();
        foreach (var (path, step) in Steps)
        {
            foreach (var line in step.Lines)
            {
                Assert.True(line.Commands.Count > 0 && !string.IsNullOrWhiteSpace(line.Commands[0].Label),
                    $"{path}「{line.Title}」缺少按钮或首个命令是无法执行的续接命令");
                Assert.True(line.Commands.Any(c => c.Kind is not (GuideCommandKind.Previous or GuideCommandKind.Open)),
                    $"{path}「{line.Title}」无法继续或结束");
            }

            foreach (var command in step.Enter.Concat(step.Lines.SelectMany(line => line.Enter.Concat(line.Commands))))
            {
                Assert.True(Enum.IsDefined(command.Kind) && command.Kind != GuideCommandKind.None,
                    $"{path} 无效命令 {command.Kind}");
                switch (command.Kind)
                {
                    case GuideCommandKind.Jump:
                        Assert.True(destinations.Contains(command.Target), $"{path} 跳转目标不存在：{command.Target}");
                        break;
                    case GuideCommandKind.Route:
                        Assert.True(command.Target is "draw" or "quick" or "numbers",
                            $"{path} 未知任务路线：{command.Target}");
                        break;
                    case GuideCommandKind.Navigate:
                        Assert.True(Pages.ContainsKey(command.Page), $"{path} 导航页面不存在：{command.Page}");
                        break;
                    case GuideCommandKind.Open:
                        Assert.True(Uri.TryCreate(command.Uri, UriKind.Absolute, out _), $"{path} 无效地址：{command.Uri}");
                        break;
                }
            }
        }
    }

    [Fact]
    public void UnifiedLessonsKeepExistingProgressAndPreferCompletionOverResumeAndSkip()
    {
        var state = new GuideStateConfig
        {
            CompletedSteps = ["lottery/basics", "rollHistory/basics"],
            ResumeLines = new() { ["rollCall/basics"] = 1, ["lotNotice/basics"] = 2, ["prizeSetup/basics"] = 2 },
            SkippedSteps = ["lotHistory/basics", "rollNotice/basics", "auditPrize/basics"]
        };
        GuideService.MergeLessonProgress(state);
        GuideService.MergeLessonProgress(state);

        Assert.Equal(2, state.CompletedSteps.Count);
        Assert.Contains("rollCall/basics", state.CompletedSteps);
        Assert.Contains("rollHistory/basics", state.CompletedSteps);
        Assert.Equal(2, state.ResumeLines.Count);
        Assert.Equal(2, state.ResumeLines["rollNotice/basics"]);
        Assert.Equal(0, state.ResumeLines["rosters/basics"]);
        Assert.Equal("auditClass/basics", Assert.Single(state.SkippedSteps));
        var lessons = Steps.Select(entry => entry.Path).ToHashSet();
        foreach (var path in state.CompletedSteps.Concat(state.ResumeLines.Keys).Concat(state.SkippedSteps))
            Assert.Contains(path, lessons);
    }

    [Fact]
    public void LessonsUseOnlyActiveDrawPages()
    {
        string[] retired = ["main.lottery", "settings.picking.rollCall", "settings.picking.lottery",
            "settings.history.lottery", "settings.notification.lottery", "settings.listManagement.lotteryList"];
        foreach (var (_, step) in Steps)
        {
            Assert.DoesNotContain(step.Page, retired);
            foreach (var command in step.Enter.Concat(step.Lines.SelectMany(line => line.Enter.Concat(line.Commands))))
                if (command.Kind == GuideCommandKind.Navigate) Assert.DoesNotContain(command.Page, retired);
        }
    }

    [Fact]
    public void MultiListLessonWaitsForConfirmedSelectionWithoutStartingADraw()
    {
        var step = Steps.Single(entry => entry.Path == "multiList/basics").Step;
        Assert.True(step.ManualOnly);
        Assert.True(step.Barrier);
        Assert.Equal("main.rollCall", step.Page);
        var select = Assert.Single(step.Lines, line => line.WaitEvent.Length > 0);
        Assert.Equal("tut.rollcall.lists", select.WaitEvent);
        Assert.Equal("#TutMultiListButton", Assert.Single(select.GateControls ?? step.GateControls));
        foreach (var line in step.Lines)
        {
            var gates = line.GateControls ?? step.GateControls;
            Assert.DoesNotContain("#TutRollCallStart", gates);
            Assert.DoesNotContain("#TutRollCallReset", gates);
        }
    }

    [Fact]
    public void HistoryLessonsUseTheReadOnlyMainPageAndProjectorPreviewWaitsForTheButton()
    {
        foreach (var path in new[] { "rollHistory/basics", "auditClass/basics" })
        {
            var step = Steps.Single(entry => entry.Path == path).Step;
            Assert.Equal("MainWindow", step.Host);
            Assert.Equal("main.history", step.Page);
        }
        var preview = Steps.Single(entry => entry.Path == "projectorCheck/basics").Step;
        Assert.Equal("#TutFullscreenPreview", Assert.Single(preview.Lines, line => line.WaitEvent == "ui.click").Anchor);
    }

    [Fact]
    public void HandsOnPromptsHaveAnEventSourceAndCanBeSkipped()
    {
        // 业务事件也可能先按抽取方式选择字符串，再调用 PushEvent；不限制为直接调用字面量。
        var sources = new[] { "Views", "ViewModels", "Controls/Guide", "Services/Guide" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(AppRoot, dir), "*.cs", SearchOption.AllDirectories))
            .Select(File.ReadAllText).Where(code => code.Contains("PushEvent") || code.Contains("ui.")).ToArray();
        var prompts = Steps.SelectMany(entry => entry.Step.Lines.Where(line => line.WaitEvent.Length > 0)
            .Select(line => (entry.Path, entry.Step, Line: line))).ToArray();
        Assert.NotEmpty(prompts);
        foreach (var (path, step, line) in prompts)
        {
            var at = $"{path}「{line.Title}」等待 {line.WaitEvent}";
            Assert.True(sources.Any(code => code.Contains($"\"{line.WaitEvent}\"", StringComparison.Ordinal)),
                $"{at}，但业务代码或引导引擎中没有此事件");
            Assert.True(line.Commands.Any(c => !string.IsNullOrWhiteSpace(c.Label) &&
                c.Kind is GuideCommandKind.Next or GuideCommandKind.Stop), $"{at}，但缺少可见的跳过按钮");
            if (line.WaitEvent.StartsWith("ui.", StringComparison.Ordinal))
                Assert.True(!string.IsNullOrWhiteSpace(line.Anchor), $"{at}，但没有监听目标");
            if (step.Barrier)
                Assert.True((line.GateControls ?? step.GateControls).Count > 0 || step.GateTags.Contains(line.WaitEvent),
                    $"{at}，但屏障没有放行任何控件");
        }
    }

    private static readonly Dictionary<string, Type> Pages = typeof(GuideService).Assembly.GetTypes()
        .Where(type => type.Namespace is "SecRandom.Views.MainPages" ||
                       type.Namespace?.StartsWith("SecRandom.Views.SettingsPages", StringComparison.Ordinal) == true)
        .Select(type => (Type: type, Page: type.GetCustomAttribute<PageInfo>(inherit: false)))
        .Where(entry => entry.Page != null).ToDictionary(entry => entry.Page!.Id, entry => entry.Type);

    [Fact]
    public void NamedAnchorsBelongToTheirOwnPageOrHost()
    {
        var views = Path.Combine(AppRoot, "Views");
        var files = new[] { "MainPages", "SettingsPages" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(views, dir), "*.axaml", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(views, "*.axaml"))
            .ToDictionary(file => Path.GetFileNameWithoutExtension(file), StringComparer.Ordinal);

        foreach (var (path, step) in Steps)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            Collect(step.Host == "MainWindow" ? "MainView" : step.Host);
            if (step.Page.Length > 0)
            {
                Assert.True(Pages.TryGetValue(step.Page, out var page), $"{path} 绑定了未知页面 {step.Page}");
                Collect(page.Name);
            }

            foreach (var line in step.Lines)
            {
                if (line.Anchor.StartsWith('#'))
                {
                    Assert.True(names.TryGetValue(line.Anchor[1..], out var type),
                        $"{path} 的 {step.Host}/{step.Page} 中没有 {line.Anchor}");
                    // 预览区域等自定义控件可能包含按钮，但区域本身不能监听 ui.click。
                    var control = string.IsNullOrEmpty(type) ? null : typeof(Control).Assembly.GetType("Avalonia.Controls." + type);
                    if (control is null && line.WaitEvent.StartsWith("ui.", StringComparison.Ordinal))
                        control = typeof(GuideService).Assembly.GetTypes().FirstOrDefault(t =>
                            t.Name == type && typeof(Control).IsAssignableFrom(t));
                    if (line.WaitEvent.StartsWith("ui.", StringComparison.Ordinal))
                    {
                        Assert.True(control != null, $"{path} 无法确定 {line.Anchor} 对应的控件类型 {type}");
                        var compatible = line.WaitEvent switch
                        {
                            "ui.click" => typeof(Button).IsAssignableFrom(control),
                            "ui.selection" => typeof(SelectingItemsControl).IsAssignableFrom(control),
                            "ui.value" => control == typeof(NumericUpDown) || control == typeof(Slider),
                            _ => true
                        };
                        Assert.True(compatible, $"{path} 的 {line.Anchor} 是 {type}，不支持 {line.WaitEvent}");
                    }
                }
                if (line.Anchor.StartsWith("nav:", StringComparison.Ordinal) && line.Anchor != "nav:settings")
                    Assert.True(Pages.ContainsKey(line.Anchor[4..]), $"{path} 绑定了未知导航项 {line.Anchor}");
            }

            // 只跟随该页嵌入的子视图和代码创建的抽屉，不能用另一设置页的同名控件兜底。
            void Collect(string view)
            {
                if (!files.TryGetValue(view, out var file) || !visited.Add(view)) return;
                var elements = XDocument.Load(file).Descendants().ToArray();
                foreach (var name in elements.Attributes().Where(a => a.Name.LocalName == "Name"))
                    names[name.Value] = name.Parent!.Name.LocalName;
                foreach (var child in elements.Select(e => e.Name.LocalName).Distinct()) Collect(child);
                var directory = Path.GetDirectoryName(file)!;
                foreach (var source in Directory.EnumerateFiles(directory, $"{view}.*.cs")
                             .Concat(Directory.EnumerateFiles(directory, $"{view}.cs")))
                {
                    var code = File.ReadAllText(source);
                    foreach (Match match in Regex.Matches(code, @"\bnew\s+(\w+)\s*\{\s*Name\s*=\s*""(\w+)"""))
                        names.TryAdd(match.Groups[2].Value, match.Groups[1].Value);
                    // Lazy child views can be constructed with an object initializer and no parentheses.
                    foreach (Match match in Regex.Matches(code, @"\bnew\s+(\w+)\s*[(\{]")) Collect(match.Groups[1].Value);
                    foreach (Match match in Regex.Matches(code, "\\b(?:Name|\\w+ButtonName)\\s*=\\s*\"(\\w+)\""))
                        names.TryAdd(match.Groups[1].Value, string.Empty);
                }
            }
        }
    }
}
