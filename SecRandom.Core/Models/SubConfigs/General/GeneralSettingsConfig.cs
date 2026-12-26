using CommunityToolkit.Mvvm.ComponentModel;

namespace SecRandom.Core.Models.SubConfigs.General;

public partial class GeneralSettingsConfig : ObservableObject
{
    [ObservableProperty] private BasicSettingsConfig _basic = new();
    [ObservableProperty] private BackupConfig _backup = new();
    [ObservableProperty] private PrivacySettingsConfig _privacySettings = new();
    [ObservableProperty] private CrashRecoverySettingsConfig _crashRecovery = new();
    [ObservableProperty] private ProofRetentionConfig _proofRetention = new();
    [ObservableProperty] private VerificationSettingsConfig _verification = new();
    [ObservableProperty] private PerformanceSettingsConfig _performanceSettings = new();
    [ObservableProperty] private SimpleModeSettingsConfig _simpleMode = new();
}
