using System.Text.Json;

namespace SecRandom.Core.Tests;

/// <summary>
///     引导包的闸门控件静态校验。
///     <para>
///         <c>GuideStep.GateControls</c> 里的控件名会按名字到视觉树里找控件，找不到就等于
///         这个放行没有生效——教学会停在"点这个按钮"，而按钮怎么都点不动。名字写错时编译期
///         没有任何提示，所以这里用静态检查兜住。
///     </para>
/// </summary>
public class GuideGateControlMarkupTests
{
    private const string GuidePackPath = "SecRandom/Assets/Guides/secrandom.onboarding.json";

    [Fact]
    public void GateControlsPointAtControlsThatExist()
    {
        var gateControls = ReadGateControls();
        Assert.NotEmpty(gateControls);

        var declaredNames = ReadDeclaredControlNames();
        foreach (var gateControl in gateControls)
        {
            if (!gateControl.StartsWith('#'))
                continue;

            var controlName = gateControl[1..];
            Assert.True(declaredNames.Contains(controlName),
                $"引导包引用了不存在的闸门控件 {gateControl}；请在 XAML 里给它声明 Name");
        }
    }

    [Fact]
    public void HandsOnStepsDeclareTheControlsTheyUnlock()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(GetRepositoryPath(GuidePackPath)));
        var topics = document.RootElement.GetProperty("topics");
        var events = new HashSet<string>(StringComparer.Ordinal);

        foreach (var topic in topics.EnumerateArray())
        {
            foreach (var step in topic.GetProperty("steps").EnumerateArray())
            {
                var protectedStep = step.TryGetProperty("barrier", out var barrier) && barrier.GetBoolean();
                foreach (var line in step.GetProperty("lines").EnumerateArray())
                {
                    if (!line.TryGetProperty("waitEvent", out var wait) || string.IsNullOrWhiteSpace(wait.GetString()))
                        continue;

                    // 设置页另有无需屏障的自由操作课；只校验明示启用屏障的步骤。
                    if (!protectedStep) continue;
                    var id = wait.GetString()!;
                    events.Add(id);
                    Assert.True(step.TryGetProperty("gateControls", out var defaults) && defaults.GetArrayLength() > 0,
                        $"{id}: 实操章节缺少步骤级 gateControls");
                    Assert.False(step.TryGetProperty("gateTags", out var tags) &&
                                 tags.EnumerateArray().Any(tag => tag.GetString() == id), $"{id}: 禁止整窗放行");
                    var selectors = line.TryGetProperty("gateControls", out var gates) ? gates : defaults;
                    Assert.True(selectors.EnumerateArray().Any(gate => !string.IsNullOrWhiteSpace(gate.GetString())),
                        $"{id}: 等待操作时没有可用控件");
                }
            }
        }

        foreach (var id in new[] { "tut.rollcall.start", "tut.rollcall.numbers", "tut.roster.created",
                                  "tut.roster.import.preview", "tut.roster.import.done" })
            Assert.Contains(id, events);
    }

    [Fact]
    public void IntroLessonsAllowOnlyTheIntendedActionsAtEachStage()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(GetRepositoryPath(GuidePackPath)));
        var topics = document.RootElement.GetProperty("topics");

        JsonElement FindLine(string topicId, string key, string value) => topics.EnumerateArray()
            .Single(t => t.GetProperty("id").GetString() == topicId).GetProperty("steps")[0].GetProperty("lines")
            .EnumerateArray().First(l => l.TryGetProperty(key, out var property) && property.GetString() == value);

        static string[] Gates(JsonElement line) => line.GetProperty("gateControls").EnumerateArray()
            .Select(x => x.GetString()!).ToArray();

        const string prefix = "#TutRollCall";
        const string topicId = "rollCall";
        var step = topics.EnumerateArray().Single(topic => topic.GetProperty("id").GetString() == topicId)
            .GetProperty("steps")[0];
        Assert.Equal("main.rollCall", step.GetProperty("page").GetString());
        foreach (var suffix in new[] { "ListSelector", "Count" })
        {
            var setup = Gates(FindLine(topicId, "anchor", prefix + suffix));
            Assert.Contains(prefix + suffix, setup);
            Assert.Contains("#TutMultiListButton", setup);
            Assert.DoesNotContain(prefix + "Start", setup);
            Assert.DoesNotContain(prefix + "Reset", setup);
        }

        var action = Gates(FindLine(topicId, "waitEvent", "tut.rollcall.start"));
        Assert.Contains("#TutMultiListButton", action);
        Assert.Contains(prefix + "Start", action);
        Assert.DoesNotContain(prefix + "Reset", action);

        var chooseNumbers = FindLine("numberDraw", "anchor", prefix + "ListSelector");
        Assert.Equal(prefix + "ListSelector", Assert.Single(Gates(chooseNumbers)));
        foreach (var suffix in new[] { "Range", "Start" })
        {
            var numbers = Gates(FindLine("numberDraw", "anchor", prefix + suffix));
            Assert.Contains(prefix + "ListSelector", numbers);
            Assert.Contains(prefix + "Range", numbers);
            Assert.Equal(suffix == "Start", numbers.Contains(prefix + "Start"));
            Assert.DoesNotContain("#TutMultiListButton", numbers);
            Assert.DoesNotContain(prefix + "Reset", numbers);
        }

        Assert.Contains("#TutRosterChoices", Gates(FindLine("rosters", "anchor", "#TutRosterCurrentList")));
        Assert.Equal("#TutRosterAddMember", Assert.Single(Gates(FindLine("rosters", "anchor", "#TutRosterAddMember"))));
        var create = Gates(FindLine("rosters", "waitEvent", "tut.roster.created"));
        Assert.Contains("#TutRosterCurrentList", create);
        Assert.Contains("#TutRosterAddList", create);
        Assert.DoesNotContain("#TutRosterToolbar", create);
        Assert.DoesNotContain("#PART_DrawerContentBorder", create);

        var preview = Gates(FindLine("rosterImport", "waitEvent", "tut.roster.import.preview"));
        var mapping = Gates(FindLine("rosterImport", "anchor", "#TutRosterImportMapping"));
        var submit = Gates(FindLine("rosterImport", "waitEvent", "tut.roster.import.done"));
        foreach (var gates in new[] { preview, mapping, submit })
        {
            Assert.Contains("#TutRosterImportButton", gates);
            Assert.Contains("#TutRosterImportBody", gates);
            Assert.Contains("#TutRosterImportCancel", gates);
        }

        Assert.DoesNotContain("#TutRosterImportConfirmButton", preview);
        Assert.DoesNotContain("#TutRosterImportConfirmButton", mapping);
        Assert.Contains("#TutRosterImportConfirmButton", submit);
    }

    [Theory]
    [InlineData("RollCallList")]
    [InlineData("LotteryList")]
    public void BothImportDrawersSupportTheSameLesson(string view)
    {
        var prefix = GetRepositoryPath("SecRandom/Views/SettingsPages/ListManagement/" + view);
        var markup = File.ReadAllText(prefix + "ImportView.axaml");
        foreach (var suffix in new[] { "Body", "Mapping", "Cancel", "ConfirmButton" })
            Assert.Contains($"Name=\"TutRosterImport{suffix}\"", markup);
        Assert.Contains("PushEvent(\"tut.roster.import.preview\")", File.ReadAllText(prefix + "ImportView.axaml.cs"));
        Assert.Contains("PushEvent(\"tut.roster.import.done\")", File.ReadAllText(prefix + "SettingsPage.axaml.cs"));
    }

    private static IReadOnlyCollection<string> ReadGateControls()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(GetRepositoryPath(GuidePackPath)));
        var result = new List<string>();
        foreach (var topic in document.RootElement.GetProperty("topics").EnumerateArray())
        {
            foreach (var step in topic.GetProperty("steps").EnumerateArray())
            {
                foreach (var item in step.GetProperty("lines").EnumerateArray().Prepend(step))
                {
                    if (!item.TryGetProperty("gateControls", out var gateControls))
                        continue;

                    foreach (var gateControl in gateControls.EnumerateArray())
                    {
                        var value = gateControl.GetString();
                        Assert.False(string.IsNullOrWhiteSpace(value), "gateControls 不应包含空白选择器");
                        result.Add(value!);
                    }
                }
            }
        }

        return result;
    }

    private static HashSet<string> ReadDeclaredControlNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relativeDirectory in new[] { "SecRandom", "SecRandom.Core" })
        {
            var directory = GetRepositoryPath(relativeDirectory);
            if (!Directory.Exists(directory))
                continue;

            foreach (var file in Directory.EnumerateFiles(directory, "*.axaml", SearchOption.AllDirectories))
            {
                var markup = File.ReadAllText(file);
                foreach (System.Text.RegularExpressions.Match match in
                         System.Text.RegularExpressions.Regex.Matches(markup, "(?:x:Name|Name)\\s*=\\s*\"([^\"]+)\""))
                {
                    names.Add(match.Groups[1].Value);
                }
            }
        }

        return names;
    }

    private static string GetRepositoryPath(string relativePath) => Path.Combine(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..")),
        relativePath);
}
