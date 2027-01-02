using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Linkage;
using SecRandom.Core.Services.Linkage;
using SecRandom.Core.Services.Profiles;
using SecRandom.Views.SettingsPages.Linkage;

namespace SecRandom.Core.Tests;

public sealed class CourseRosterBindingResolverTests
{
    [Fact]
    public void UnifiedPickerKeepsLegacyBindingsUntilEditedAndSelectsByFullKey()
    {
        var binding = new CourseRosterBinding
        {
            DataSource = LinkageDataSource.Cses, CourseName = "Math", RollCallStudentListName = "A",
            LotteryPrizeListName = "B", QuickDrawStudentListName = "A"
        };
        var fallback = new CourseRosterListOption(null, "Default");
        var ordinary = new CourseRosterListOption(new DrawListKey("A", false), "A1");
        var stock = new CourseRosterListOption(new DrawListKey("A", true), "A2");
        var writes = 0;
        var row = new CourseRosterRow(binding, [fallback, ordinary, stock], [fallback, ordinary, stock], true, () => writes++);
        DrawListKey? Resolve() => CourseRosterBindingResolver.ResolveDrawList([binding], LinkageDataSource.Cses, "Math");
        Assert.Equal(ordinary.Key, Resolve());
        row.SelectedDrawList = null!; // transient ComboBox write on rebind
        row.SelectedDrawList = ordinary;
        Assert.Equal(0, writes);
        Assert.Equal("B", binding.LotteryPrizeListName);
        row.SelectedDrawList = stock;
        Assert.Equal(stock.Key, Resolve());
        Assert.Equal(stock, row.SelectedDrawList);
        Assert.Null(CourseRosterBindingResolver.ResolveDrawList([binding], LinkageDataSource.ClassIsland, "Math"));
        row.SelectedDrawList = fallback;
        Assert.Null(Resolve());
        Assert.Equal(ordinary, row.SelectedQuickDrawStudentList);
        Assert.Equal(2, writes);
        row.SelectedQuickDrawStudentList = stock;
        Assert.Equal(stock.Key, CourseRosterBindingResolver.ResolveQuickDrawList([binding], LinkageDataSource.Cses, "Math"));
        Assert.Empty(binding.QuickDrawStudentListName);
        Assert.Null(Resolve());
        row.SelectedQuickDrawStudentList = fallback;
        Assert.Null(binding.QuickDrawList);
        Assert.Equal(4, writes);
    }

    [Theory]
    [InlineData(CourseDrawChannel.RollCall, "roll-call")]
    [InlineData(CourseDrawChannel.QuickDraw, "quick-draw")]
    [InlineData(CourseDrawChannel.Lottery, "lottery")]
    public void Resolve_ReturnsTheChannelSpecificList(CourseDrawChannel channel, string expected)
    {
        var binding = new CourseRosterBinding
        {
            DataSource = LinkageDataSource.ClassIsland,
            CourseName = "Math",
            RollCallStudentListName = "roll-call",
            QuickDrawStudentListName = "quick-draw",
            LotteryPrizeListName = "lottery"
        };

        var result = CourseRosterBindingResolver.Resolve(
            [binding], LinkageDataSource.ClassIsland, "Math", channel);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Resolve_ReturnsNullForDifferentSourceCourseOrEmptyMapping()
    {
        var binding = new CourseRosterBinding
        {
            DataSource = LinkageDataSource.Cses,
            CourseName = "Math",
            RollCallStudentListName = "class-a"
        };

        Assert.Null(CourseRosterBindingResolver.Resolve([binding], LinkageDataSource.ClassIsland, "Math", CourseDrawChannel.RollCall));
        Assert.Null(CourseRosterBindingResolver.Resolve([binding], LinkageDataSource.Cses, "English", CourseDrawChannel.RollCall));
        Assert.Null(CourseRosterBindingResolver.Resolve([binding], LinkageDataSource.Cses, "Math", CourseDrawChannel.QuickDraw));
    }
}
