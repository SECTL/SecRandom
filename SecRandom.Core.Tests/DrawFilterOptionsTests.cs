using System.Globalization;
using SecRandom.Helpers;
using SecRandom.Services.Draw;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed class DrawFilterOptionsTests
{
    [Theory]
    [InlineData("一组 二组 九组 十组 十一组 十二组 十九组 二十组 廿一组 卅组 四十组 一百零三组")]
    [InlineData("第２组 ③组 第拾组 ⑪组 第十二组 第2十3组 第貳拾肆组")]
    [InlineData("高一2班 高一10班 高二1班 高十一1班")]
    [InlineData("高一（2）班第3组 高一（２）班第十一组 高一（十）班第1组 高二（1）班第2组")]
    [InlineData("A02-第2队 a二-10队 A10-1队 B1-1队")]
    [InlineData("分队〇 分队零一 分队两 分队壹拾 分队一〇一 分队二〇二六 分队兩千零三十 分队一万零三 分队壹億零貳萬")]
    [InlineData("小队② 小队Ⅳ 小队⑩ 小队⑳ 小队㊿")]
    [InlineData("T9 T１０ T999999999999999999999999 T1000000000000000000000000")]
    [InlineData("队伍一 队伍２ 队伍十 队伍十一 队伍20 队伍二十一")]
    [InlineData("蓝隊伍第二 蓝隊伍３ 蓝隊伍十 蓝隊伍拾壹")]
    [InlineData("第肆组 第伍组 第陆组 第拾组 第伍拾组")]
    [InlineData("十十队-2 十十队-10 十十队-11")]
    public void NumbersCanAppearAnywhereInTheName(string sequence)
    {
        var expected = sequence.Split(' ');
        Assert.Equal(expected, DrawFilterOptions.Names(expected.Reverse()));
    }

    [Fact]
    public void OnlyIdenticalTrimmedNamesAreMerged()
    {
        string?[] input = [null, "第2组", " 2组 ", "二组", "  ", "２组", "02组", "2组", "第10组"];
        var names = DrawFilterOptions.Names(input).ToArray();
        Assert.Equal(["2组", "二组", "２组", "02组", "第2组", "第10组"], names);
        Assert.Equal(names, DrawFilterOptions.Names(input.Reverse()));
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    [InlineData("ja-JP")]
    public void TextUsesLocalCollationAndMixedKeysRemainConsistent(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            string[] words = ["彩虹", "青竹", "星光", "山海", "Orchid"];
            Assert.Equal(words.Order(StringComparer.CurrentCulture), DrawFilterOptions.Names(words));
            string[] mixed = [.. words, "A2", "a10", "２组", "十组", "第九组", "组２", "组十", "组①", "Ⅱ", "⅓", "十十组", "♧", "组"];
            var sorted = mixed.Select(NaturalNameKey.Create).Order().ToList();
            for (var i = 0; i < sorted.Count; i++)
            for (var j = 0; j < sorted.Count; j++)
                Assert.Equal(i.CompareTo(j), Math.Sign(sorted[i].CompareTo(sorted[j])));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}

public sealed partial class MultiListDrawServiceTests
{
    [Fact]
    public void GroupOptionsSortIndependentlyOfCandidateOrderAndFilterByOriginalName()
    {
        var list = AddStudents("Z");
        var prizes = AddPrizes("A");
        string[] groups = ["十组", "二组", "2组", "第3组", "二组"];
        var students = groups.Select((group, i) => new Student { Name = $"S{i}", Group = group }).ToList();
        students.Add(new Student { Name = "Hidden", Group = "一组", Exists = false });
        Assert.True(_catalog.ReplaceStudents(list.Name, students));
        var roll = Roll.GetSnapshot("", "", listName: list.Name);
        Assert.Equal(["2组", "二组", "第3组", "十组"], roll.Groups);
        Assert.Equal(roll.Groups, Lottery.GetSnapshot(list.Name, "", "", prizePoolName: prizes.Name).Groups);
        Assert.Equal(groups, roll.Candidates.Select(student => student.Group));
        Assert.Equal(2, Roll.GetSnapshot("二组", "", listName: list.Name).RemainingCount);
        Assert.Equal(1, Roll.GetSnapshot("2组", "", listName: list.Name).RemainingCount);
    }
}
