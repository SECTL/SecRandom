using System;
using SecRandom.Shared.Updates;

namespace SecRandom.Core.Tests;

public sealed class ReleaseNotesSanitizerTests
{
    private const string ReleaseChangelog = """
        <img width="1800" height="766" alt="新版本" src="https://example.com/banner.png" />

        > [!note]
        >
        > # v3.3.0 正式版发布
        >
        > 感谢您一路以来的等待与支持，**v3.3.0 正式版**现已发布，可直接用于日常教学等正式场景。
        >
        > **📣 我们需要您**：如果发现任何 Bug，或有功能改进建议，欢迎随时前往 **GitHub Issues** 提交反馈。
        >
        > 感谢您陪伴 SecRandom 一路走到这里！


        # v3.3.0 - Nonomi (十六夜野宫)

        ## 🚀 主要更新



        ## 💡 功能优化

        - 优化 **全屏通知-文案库**，迁移到 SQLite
        - 优化 **插件**，插件安装安全确认


        ## 🐛 修复问题

        - 修复 **本地证明回放**，将学号位显示为名称的问题

        ---

        💝 **感谢所有贡献者为 SecRandom 项目付出的努力！**
        """;

    [Fact]
    public void Sanitize_StripsBannerAlertBlockTitleAndFooter()
    {
        var result = ReleaseNotesSanitizer.Sanitize(ReleaseChangelog);

        Assert.NotNull(result);
        Assert.DoesNotContain("<img", result);
        Assert.DoesNotContain("[!note]", result);
        Assert.DoesNotContain("抢先体验", result);
        Assert.DoesNotContain("# v3.3.0 -", result);
        Assert.DoesNotContain("感谢所有贡献者", result);
        Assert.DoesNotContain("---", result);
    }

    [Fact]
    public void Sanitize_KeepsFilledSectionsAndDropsEmptyOnes()
    {
        var result = ReleaseNotesSanitizer.Sanitize(ReleaseChangelog)!;

        Assert.Contains("## 💡 功能优化", result);
        Assert.Contains("优化 **插件**，插件安装安全确认", result);
        Assert.Contains("## 🐛 修复问题", result);
        Assert.Contains("修复 **本地证明回放**", result);
        Assert.DoesNotContain("## 🚀 主要更新", result);
    }

    [Fact]
    public void Sanitize_CollapsesRedundantBlankLines()
    {
        var result = ReleaseNotesSanitizer.Sanitize(ReleaseChangelog)!;

        Assert.DoesNotContain("\n\n\n", result);
        Assert.Equal(result.TrimEnd(), result);
        Assert.StartsWith("## 💡 功能优化", result);
        Assert.EndsWith("修复 **本地证明回放**，将学号位显示为名称的问题", result);
    }

    [Fact]
    public void Sanitize_TemplateOnlyChangelogBecomesNull()
    {
        const string template = """
            <img width="1800" height="766" alt="新版本" src="https://example.com/banner.png" />

            > [!caution]
            >
            > # 抢先体验 Beta 版
            """;

        Assert.Null(ReleaseNotesSanitizer.Sanitize(template));
    }

    [Fact]
    public void Sanitize_ReturnsNullForEmptyInput()
    {
        Assert.Null(ReleaseNotesSanitizer.Sanitize(null));
        Assert.Null(ReleaseNotesSanitizer.Sanitize(string.Empty));
        Assert.Null(ReleaseNotesSanitizer.Sanitize("   \r\n  \n"));
    }

    [Fact]
    public void Sanitize_TruncatesOverlongChangelog()
    {
        var longBody = "- " + new string('很', 100) + "\n";
        var changelog = "# v9.9.9 - Long\n\n## 💡 功能优化\n\n" + string.Concat(Enumerable.Repeat(longBody, 1000));

        var result = ReleaseNotesSanitizer.Sanitize(changelog);

        Assert.NotNull(result);
        Assert.True(result.Length <= 64 * 1024 + 64);
        Assert.EndsWith("…（内容过长，已截断）", result);
    }
}
