using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SecRandom.Core.Models.SubConfigs;

public partial class SecuritySettingsConfig : ObservableObject, IJsonOnDeserialized
{
    [ObservableProperty] private bool _securityEnabled;
    [ObservableProperty] private bool _passwordEnabled = false;
    [ObservableProperty] private bool _totpEnabled = false;
    [ObservableProperty] private bool _usbBindingEnabled = false;
    [ObservableProperty] private bool _requireAllSelectedFactors;
    [ObservableProperty] private bool _allowSettingsPreview;

    [ObservableProperty] private bool _protectOpenSettings;
    [ObservableProperty] private bool _protectToggleMainWindow;
    [ObservableProperty] private bool _protectToggleFloatingWindow;
    [ObservableProperty] private bool _protectRestart;
    [ObservableProperty] private bool _protectExit;
    [ObservableProperty] private bool _protectDrawStart;
    [ObservableProperty] private bool _protectDrawReset;
    [ObservableProperty] private bool _protectQuickDrawStart;
    [ObservableProperty] private bool _protectQuickDrawReset;
    [ObservableProperty] private bool _protectControlSettings;
    [ObservableProperty] private bool _protectClearHistory;
    [ObservableProperty] private bool _protectClearOverview;
    [ObservableProperty] private bool _protectLinkage;

    /// <summary>
    ///     Sudo 模式总开关。关闭后每一次受保护操作都要重新验证。
    /// </summary>
    [ObservableProperty] private bool _sudoModeEnabled = true;

    [ObservableProperty] private int _sudoModeDurationSeconds = 20;
}
