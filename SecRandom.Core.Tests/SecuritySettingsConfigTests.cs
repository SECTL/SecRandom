namespace SecRandom.Core.Tests;

using SecurityOperation = global::SecRandom.Core.Enums.Configs.SecurityOperation;
using SecuritySettingsConfig = global::SecRandom.Core.Models.SubConfigs.SecuritySettingsConfig;

public class SecuritySettingsConfigTests
{
    [Fact]
    public void UnifiedOperationsKeepTheStricterLegacyProtectionUntilExplicitlyChanged()
    {
        var options = SecRandom.Core.Abstraction.ConfigServiceBase.JsonOptions;
        var settings = System.Text.Json.JsonSerializer.Deserialize<SecuritySettingsConfig>("""
            {"protect_lottery_start":true,"protect_roll_call_reset":true,"protect_roll_call_start":false,
             "protect_lottery_reset":false,"verify_before_sensitive_operations":true,"protect_quick_draw_start":false}
            """, options)!;
        Assert.True(settings.ProtectDrawStart);
        Assert.True(settings.ProtectDrawReset);
        Assert.False(settings.ProtectQuickDrawStart);
        settings.ProtectDrawStart = false;
        var json = System.Text.Json.JsonSerializer.Serialize(settings, options);
        Assert.DoesNotContain("lottery", json);
        Assert.DoesNotContain("roll_call", json);
        Assert.DoesNotContain("verify_before", json);
        var saved = System.Text.Json.JsonSerializer.Deserialize<SecuritySettingsConfig>(json, options)!;
        Assert.False(saved.ProtectDrawStart);
        Assert.True(saved.ProtectDrawReset);
    }

    [Fact]
    public void Defaults_DoNotProtectOperationsBeforeCredentialsAreConfigured()
    {
        SecuritySettingsConfig settings = new();

        Assert.False(settings.SecurityEnabled);
        Assert.False(settings.PasswordEnabled);
        Assert.False(settings.TotpEnabled);
        Assert.False(settings.UsbBindingEnabled);
        Assert.False(settings.RequireAllSelectedFactors);
        Assert.False(settings.ProtectOpenSettings);
        Assert.False(settings.ProtectDrawStart);
        Assert.False(settings.ProtectDrawReset);
    }

    [Fact]
    public void Defaults_KeepEveryProtectedOperationDisabled()
    {
        SecuritySettingsConfig settings = new();

        Assert.False(settings.ProtectOpenSettings);
        Assert.False(settings.ProtectToggleMainWindow);
        Assert.False(settings.ProtectToggleFloatingWindow);
        Assert.False(settings.ProtectRestart);
        Assert.False(settings.ProtectExit);
        Assert.False(settings.ProtectDrawStart);
        Assert.False(settings.ProtectDrawReset);
        Assert.False(settings.ProtectQuickDrawStart);
        Assert.False(settings.ProtectQuickDrawReset);
        Assert.False(settings.ProtectControlSettings);
        Assert.False(settings.ProtectClearHistory);
        Assert.False(settings.ProtectClearOverview);
        Assert.False(settings.ProtectLinkage);
    }

    [Fact]
    public void PasswordFactor_CanBeSelectedWithoutEnablingProtectedOperations()
    {
        SecuritySettingsConfig settings = new();

        settings.PasswordEnabled = true;

        Assert.True(settings.PasswordEnabled);
        Assert.False(settings.SecurityEnabled);
        Assert.False(settings.ProtectOpenSettings);
        Assert.False(settings.ProtectToggleMainWindow);
    }

    [Fact]
    public void LegacyAggregateSwitchesAreReadOnlyMigrationInputs()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<SecuritySettingsConfig>("""
            {"verify_before_sensitive_operations":true,"verify_before_linkage_operations":true}
            """, SecRandom.Core.Abstraction.ConfigServiceBase.JsonOptions)!;
        Assert.True(settings.ProtectDrawStart);
        Assert.True(settings.ProtectQuickDrawStart);
        Assert.True(settings.ProtectLinkage);
    }

    [Fact]
    public void Operations_KeepWindowAndDrawActionsDistinct()
    {
        Assert.NotEqual(SecurityOperation.ToggleMainWindow, SecurityOperation.ToggleFloatingWindow);
        Assert.NotEqual(SecurityOperation.RollCallStart, SecurityOperation.RollCallReset);
        Assert.NotEqual(SecurityOperation.QuickDrawStart, SecurityOperation.QuickDrawReset);
        Assert.NotEqual(SecurityOperation.LotteryStart, SecurityOperation.LotteryReset);
    }
}
