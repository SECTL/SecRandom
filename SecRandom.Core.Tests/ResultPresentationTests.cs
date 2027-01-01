using System.Text.Json;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Draw;
using SecRandom.Services.Notification;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.MainPages;

namespace SecRandom.Core.Tests;

public sealed class ResultPresentationTests
{
    [Theory]
    [InlineData("A组", "07 阿·明 | A组")]
    [InlineData("", "07 阿·明")]
    public void MemberIdentityKeepsNamePunctuationAndSeparatesOnlyPresentGroups(string group, string expected)
    {
        var content = ResultContent.Number | ResultContent.Name | ResultContent.Group;
        Assert.Equal(expected, ResultPresentation.Format(content, "阿·明", "07", group));
    }

    [Fact]
    public void ImageOnlyIsAValidSelectionAndDoesNotFallBackToText()
    {
        var config = new MainConfigModel();
        config.DefaultDrawSettings.ResultContent = ResultContent.Image;

        Assert.Equal(ResultContent.Image, ResultPresentation.Resolve(config, NotificationSettingsType.RollCall));
        Assert.Equal(string.Empty, ResultPresentation.Format(ResultContent.Image, "Alice", "01", tags: "captain"));
    }

    [Fact]
    public void QuickDrawFloatingAndFullscreenOverridesAreIndependent()
    {
        var config = new MainConfigModel();
        config.DefaultDrawSettings.ResultContent = ResultContent.Name;
        config.QuickDrawSettings.ContentOverride = new(true, ResultContent.Number);
        config.NotificationSettings.Default.ContentOverride = new(true, ResultContent.Image);
        config.NotificationSettings.Fullscreen.ContentOverride = new(true, ResultContent.Tags);

        Assert.Equal(ResultContent.Number, ResultPresentation.Resolve(config, NotificationSettingsType.QuickDraw));
        Assert.Equal(ResultContent.Image, ResultPresentation.Resolve(config, NotificationSettingsType.RollCall, floating: true));
        Assert.Equal(ResultContent.Tags, ResultPresentation.Resolve(config, NotificationSettingsType.RollCall, fullscreen: true));
        Assert.Equal(ResultContent.Name, ResultPresentation.Resolve(config, NotificationSettingsType.RollCall));
    }

    [Fact]
    public void FollowingRestoresDefaultAndKeepsTheSavedOverrideSelection()
    {
        var config = new MainConfigModel();
        config.DefaultDrawSettings.ResultContent = ResultContent.Group | ResultContent.Member;
        config.QuickDrawSettings.ContentOverride = new(true, ResultContent.Number);

        ResultPresentation.SetFollowing(config, NotificationSettingsType.QuickDraw, follow: true);

        Assert.True(ResultPresentation.IsFollowing(config, NotificationSettingsType.QuickDraw));
        Assert.Equal(ResultContent.Group | ResultContent.Member,
            ResultPresentation.Resolve(config, NotificationSettingsType.QuickDraw));
        Assert.Equal(ResultContent.Number, config.QuickDrawSettings.ContentOverride!.Value.Selection);
    }

    [Theory]
    [InlineData(false, true, false, ResultContent.Number)]
    [InlineData(true, false, false, ResultContent.Name)]
    [InlineData(false, false, true, ResultContent.Image)]
    public void LegacyFullscreenSelectionMigratesEvenWhenItWasOnlyNameOrImage(
        bool showName, bool showNumber, bool showImage, ResultContent expected)
    {
        var json = $$"""
                   {
                     "notification_settings": {
                       "fullscreen": {
                         "show_result_name": {{showName.ToString().ToLowerInvariant()}},
                         "show_result_number": {{showNumber.ToString().ToLowerInvariant()}},
                         "show_result_avatar": {{showImage.ToString().ToLowerInvariant()}}
                       }
                     }
                   }
                   """;

        var config = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(config);
        Assert.True(config.NotificationSettings.Fullscreen.ContentOverride!.Value.Enabled);
        Assert.Equal(expected, config.NotificationSettings.Fullscreen.ContentOverride.Value.Selection);
    }

    [Fact]
    public void MultiListRowsKeepColumnIdentityAndImageOnlyDoesNotRestoreNames()
    {
        var columns = new[]
        {
            new DrawColumn(new DrawListKey("A班", false), [new Student { Name = "甲", Id = "01" }], []),
            new DrawColumn(new DrawListKey("奖品", true), [], [new Prize { Name = "奖品一", Id = "P1" }])
        };

        var rows = RollCallPageViewModel.MapResultRows(columns, count: 1);
        var projected = FullscreenNotificationComposer.Project(rows, ResultContent.Image, separateLines: true);

        Assert.Equal(2, projected.Count);
        Assert.Equal("student:A班", projected[0].SourceKey);
        Assert.Equal("prize:奖品", projected[1].SourceKey);
        Assert.All(projected, item => Assert.Equal(2, item.ColumnCount));
        Assert.All(projected, item => Assert.Equal(string.Empty, item.DisplayText));
    }
}
