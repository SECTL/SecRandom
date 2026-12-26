using System.Text.Json;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;

namespace SecRandom.Core.Tests;

public class BasicSettingsConfigTests
{
    [Fact]
    public void MainConfig_DefaultBasicWindowSettingsAreUsable()
    {
        MainConfigModel config = new();

        Assert.True(config.General.Basic.ShowStartupWindow);
        Assert.True(config.General.Basic.AutoSaveWindowSize);
        Assert.True(config.General.Basic.BackgroundResident);
        Assert.Equal(5, config.General.Basic.WindowReclaimMinutes);
        Assert.Equal(1200, config.General.Basic.MainWindowWidth);
        Assert.Equal(800, config.General.Basic.MainWindowHeight);
        Assert.False(config.General.Basic.MainWindowMaximized);
        Assert.Equal(1000, config.General.Basic.SettingsWindowWidth);
        Assert.Equal(720, config.General.Basic.SettingsWindowHeight);
        Assert.False(config.General.Basic.SettingsWindowMaximized);
        Assert.Equal(TopmostMode.None, config.General.Basic.MainWindowTopmostMode);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(8, 8)]
    [InlineData(61, 60)]
    public void MainConfig_WindowReclaimDelayIsBoundedAndPersisted(int input, int expected)
    {
        MainConfigModel config = new();
        config.General.Basic.WindowReclaimMinutes = input;
        var json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        var restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);
        Assert.Equal(expected, restored!.General.Basic.WindowReclaimMinutes);
    }

    [Fact]
    public void MainConfig_BasicWindowSettingsRoundTripThroughJson()
    {
        MainConfigModel config = new();
        config.General.Basic.MainWindowWidth = 1440;
        config.General.Basic.MainWindowHeight = 900;
        config.General.Basic.MainWindowMaximized = true;
        config.General.Basic.SettingsWindowWidth = 1280;
        config.General.Basic.SettingsWindowHeight = 840;
        config.General.Basic.SettingsWindowMaximized = true;
        config.General.Basic.MainWindowTopmostMode = TopmostMode.Topmost;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(1440, restored.General.Basic.MainWindowWidth);
        Assert.Equal(900, restored.General.Basic.MainWindowHeight);
        Assert.True(restored.General.Basic.MainWindowMaximized);
        Assert.Equal(1280, restored.General.Basic.SettingsWindowWidth);
        Assert.Equal(840, restored.General.Basic.SettingsWindowHeight);
        Assert.True(restored.General.Basic.SettingsWindowMaximized);
        Assert.Equal(TopmostMode.Topmost, restored.General.Basic.MainWindowTopmostMode);
    }

    [Fact]
    public void MainConfig_PreservesMaximizedStateWithSeparateNormalWindowSizes()
    {
        MainConfigModel config = new();
        config.General.Basic.MainWindowWidth = 1366;
        config.General.Basic.MainWindowHeight = 768;
        config.General.Basic.MainWindowMaximized = true;
        config.General.Basic.SettingsWindowWidth = 1024;
        config.General.Basic.SettingsWindowHeight = 700;
        config.General.Basic.SettingsWindowMaximized = true;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(1366, restored.General.Basic.MainWindowWidth);
        Assert.Equal(768, restored.General.Basic.MainWindowHeight);
        Assert.True(restored.General.Basic.MainWindowMaximized);
        Assert.Equal(1024, restored.General.Basic.SettingsWindowWidth);
        Assert.Equal(700, restored.General.Basic.SettingsWindowHeight);
        Assert.True(restored.General.Basic.SettingsWindowMaximized);
    }

    [Fact]
    public void MainConfig_PersistsMergedTermsAcceptance()
    {
        MainConfigModel config = new();
        config.General.Basic.GuideCompleted = true;
        config.General.Basic.AcceptedTermsVersion = 2;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.True(restored.General.Basic.GuideCompleted);
        Assert.Equal(2, restored.General.Basic.AcceptedTermsVersion);
    }

    [Fact]
    public void MainConfig_MergesLegacyPolicyAcceptancesIntoSingleTermsVersion()
    {
        // 旧版分别记录三份文档的确认版本，升级后合并成一份并取最小值：
        // 只要有一份没确认到当前版本，用户就会再被要求确认一次。
        const string json = """
                            {"general":{"basic":{"guide_completed":true,"accepted_eula_version":2,"accepted_privacy_policy_version":3,"accepted_gpl_version":1,"accepted_verification_notice_version":2}}}
                            """;

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(1, restored.General.Basic.AcceptedTermsVersion);

        string serialized = JsonSerializer.Serialize(restored, ConfigServiceBase.JsonOptions);
        Assert.Contains("accepted_terms_version", serialized);
        Assert.DoesNotContain("accepted_privacy_policy_version", serialized);
        Assert.DoesNotContain("accepted_gpl_version", serialized);
        Assert.DoesNotContain("accepted_verification_notice_version", serialized);
    }

    [Fact]
    public void MainConfig_KeepsNewTermsVersionOverLegacyFields()
    {
        const string json = """
                            {"general":{"basic":{"guide_completed":true,"accepted_terms_version":5,"accepted_privacy_policy_version":1,"accepted_gpl_version":1,"accepted_verification_notice_version":1}}}
                            """;

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(5, restored.General.Basic.AcceptedTermsVersion);
    }

    [Fact]
    public void MainConfig_LeavesTermsUnacceptedWhenLegacyFileIsIncomplete()
    {
        // 旧文件缺任何一份确认都不算确认过合并条款，全新安装也保持 0 以便进入引导。
        const string json = """
                            {"general":{"basic":{"guide_completed":true,"accepted_privacy_policy_version":1}}}
                            """;

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(0, restored.General.Basic.AcceptedTermsVersion);
    }

    [Fact]
    public void MainConfig_LegacyOfflineUserIdIsReadButNotWritten()
    {
        const string legacyUuid = "12345678-1234-1234-1234-123456789abc";
        string json = $"{{\"general\":{{\"basic\":{{\"offline_user_id\":\"{legacyUuid}\"}}}}}}";

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(Guid.Parse(legacyUuid), restored.General.Basic.LegacyOfflineUserId);
        Assert.DoesNotContain("offline_user_id", JsonSerializer.Serialize(restored, ConfigServiceBase.JsonOptions));
    }

    [Fact]
    public void MainConfig_MigratesLegacyDeviceUuidWithoutSerializingItAgain()
    {
        var deviceUuid = Guid.NewGuid();
        var json = $"{{\"general\":{{\"basic\":{{\"offline_user_id\":\"{deviceUuid:D}\"}}}}}}";

        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(deviceUuid, restored.General.Basic.LegacyOfflineUserId);
        Assert.DoesNotContain("offline_user_id", JsonSerializer.Serialize(restored, ConfigServiceBase.JsonOptions));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MainConfig_WindowSizeAcceptsLegacyValuesWithoutBreakingDeserialization(double width)
    {
        MainConfigModel config = new();
        config.General.Basic.MainWindowWidth = width;
        config.General.Basic.SettingsWindowHeight = width;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(width, restored.General.Basic.MainWindowWidth);
        Assert.Equal(width, restored.General.Basic.SettingsWindowHeight);
    }
}
