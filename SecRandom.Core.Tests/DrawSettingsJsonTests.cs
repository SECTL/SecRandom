using System.Text.Json;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Stats;

namespace SecRandom.Core.Tests;

public sealed class DrawSettingsJsonTests
{
    private static readonly JsonSerializerOptions Options = ConfigServiceBase.JsonOptions;

    [Theory]
    [InlineData("""{"default_list":{"name":"B","is_prize":true},"default_class":"A"}""")]
    [InlineData("""{"default_class":"A","default_list":{"name":"B","is_prize":true}}""")]
    public void QuickDrawFullKeyWinsOverLegacyName(string settings)
    {
        var config = JsonSerializer.Deserialize<MainConfigModel>("{\"quick_draw_settings\":" + settings + "}", Options)!;
        var quick = config.QuickDrawSettings;
        Assert.Equal(new DrawListKey("B", true), quick.DefaultList);
        Assert.Equal(string.Empty, quick.DefaultClass);
        Assert.DoesNotContain("default_class", JsonSerializer.Serialize(quick, Options));
        quick.DefaultClass = "C";
        Assert.Equal(new DrawListKey("C", false), quick.DefaultList);
    }

    [Fact]
    public void ImagePositionPreservesExistingIndexesAndRoundTripsQuickDrawOverride()
    {
        Assert.Equal(0, (int)StudentImagePositionMode.Left);
        Assert.Equal(1, (int)StudentImagePositionMode.Top);
        Assert.Equal(2, (int)StudentImagePositionMode.Right);
        Assert.Equal(3, (int)StudentImagePositionMode.Bottom);
        Assert.Equal(4, (int)StudentImagePositionMode.CardBackground);

        var config = new MainConfigModel();
        config.DefaultDrawSettings.StudentImagePosition = StudentImagePositionMode.Bottom;
        config.QuickDrawSettings.OverrideStudentImageSettings = true;
        config.QuickDrawSettings.StudentImagePosition = StudentImagePositionMode.CardBackground;
        var restored = JsonSerializer.Deserialize<MainConfigModel>(JsonSerializer.Serialize(config, Options), Options)!;
        var quick = restored.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.StudentImage);
        Assert.Equal(StudentImagePositionMode.CardBackground, quick.StudentImagePosition);
        Assert.Equal(StudentImagePositionMode.Bottom, restored.DefaultDrawSettings.StudentImagePosition);
    }

    [Fact]
    public void LegacySettingsKeepBothRuleSetsAndWriteOnlyUnifiedKeys()
    {
        var model = JsonSerializer.Deserialize<MainConfigModel>("""
            {
              "default_draw_settings":{"display_style":1},
              "roll_call_settings":{"half_repeat":4,"display_style":1},
              "lottery_settings":{"half_repeat":7,"lottery_image":true,"lottery_image_size":128},
              "more_settings":{"lottery_reset_button":true,"roll_call_reset_button":false,"start_lottery_shortcut":"Ctrl+J"},
              "random_number_settings":{"roll_call_range_start":5,"lottery_range_start":2,"lottery_range_end":70},
              "linkage_settings":{"course_roster_bindings":[{"course_name":"Math","roll_call_student_list_name":"A",
                  "lottery_prize_list_name":"A","quick_draw_student_list_name":"B"}]},
              "floating_window_settings":{"show_roll_call_button":false,"show_lottery_button":true},
              "notification_settings":{"lottery":{"enabled":true,"display_duration":11}}
            }
            """, Options)!;
        var json = JsonSerializer.Serialize(model, Options);
        Assert.DoesNotContain("roll_call", json);
        Assert.DoesNotContain("lottery", json);
        Assert.DoesNotContain("\"display_style\"", json);
        Assert.Contains("member_draw_settings", json);
        Assert.Contains("inventory_draw_settings", json);
        var restored = JsonSerializer.Deserialize<MainConfigModel>(json, Options)!;
        Assert.Equal(4, restored.RollCallSettings.HalfRepeat);
        Assert.Equal(7, restored.LotterySettings.HalfRepeat);
        Assert.True(restored.LotterySettings.LotteryImage);
        Assert.Equal(128, restored.LotterySettings.LotteryImageSize);
        Assert.False(restored.MoreSettings.RollCallResetButton);
        Assert.Equal("Ctrl+J", restored.MoreSettings.StartRollCallShortcut);
        Assert.Equal(5, restored.RandomNumberSettings.RollCallRangeStart);
        Assert.Equal(70, restored.RandomNumberSettings.RollCallRangeEnd);
        var binding = Assert.Single(restored.LinkageSettings.CourseRosterBindings);
        Assert.Equal("A", binding.RollCallStudentListName);
        Assert.Equal("A", binding.LotteryPrizeListName);
        Assert.Equal("B", binding.QuickDrawStudentListName);
        Assert.False(restored.FloatingWindowSettings.ShowRollCallButton);
        Assert.True(restored.NotificationSettings.RollCall.Enabled);
        Assert.Equal(11, restored.NotificationSettings.RollCall.DisplayDuration);
    }

    [Theory]
    [InlineData("""{"range_end":30,"roll_call_range_end":99,"lottery_range_end":80}""")]
    [InlineData("""{"lottery_range_end":80,"roll_call_range_end":99,"range_end":30}""")]
    public void UnifiedValueAlwaysWins(string range)
    {
        var model = JsonSerializer.Deserialize<MainConfigModel>("{\"random_number_settings\":" + range + "}", Options)!;
        Assert.Equal(30, model.RandomNumberSettings.RollCallRangeEnd);
    }

    [Fact]
    public void MigrationSeparatesSameNameStatisticsAndRespectsClearedData()
    {
        var overview = JsonSerializer.Deserialize<OverviewStatistics>("""
            {"legacy_history_migrated":true,"roll_call":{"A":{"total_rounds":4}},"lottery":{"A":{"total_rounds":9}}}
            """, Options)!;
        var json = JsonSerializer.Serialize(overview, Options);
        Assert.DoesNotContain("roll_call", json);
        Assert.DoesNotContain("lottery", json);
        var restored = JsonSerializer.Deserialize<OverviewStatistics>(json, Options)!;
        Assert.Equal(4, restored.RollCall["A"].TotalRounds);
        Assert.Equal(9, restored.Lottery["A"].TotalRounds);
        Assert.True(restored.LegacyHistoryMigrated);
        var cleared = JsonSerializer.Deserialize<OverviewStatistics>("""{"members":{},"roll_call":{"A":{}}}""", Options)!;
        Assert.Empty(cleared.RollCall);
    }
}
