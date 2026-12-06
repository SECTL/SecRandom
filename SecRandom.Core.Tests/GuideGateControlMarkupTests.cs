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

        foreach (var topic in topics.EnumerateArray())
        {
            foreach (var step in topic.GetProperty("steps").EnumerateArray())
            {
                if (!step.TryGetProperty("gateControls", out var gateControls))
                    continue;

                var count = gateControls.GetArrayLength();
                Assert.True(count > 0, $"{topic.GetProperty("id")} 的步骤声明了空的 gateControls");
            }
        }
    }

    private static IReadOnlyCollection<string> ReadGateControls()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(GetRepositoryPath(GuidePackPath)));
        var result = new List<string>();
        foreach (var topic in document.RootElement.GetProperty("topics").EnumerateArray())
        {
            foreach (var step in topic.GetProperty("steps").EnumerateArray())
            {
                if (!step.TryGetProperty("gateControls", out var gateControls))
                    continue;

                foreach (var gateControl in gateControls.EnumerateArray())
                {
                    var value = gateControl.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        result.Add(value);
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
