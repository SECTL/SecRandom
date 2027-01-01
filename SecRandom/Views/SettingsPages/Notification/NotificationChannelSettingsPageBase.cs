using System.ComponentModel;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Services.Notification;
using SecRandom.Services.Integration;
using SecRandom.ViewModels;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

public abstract class NotificationChannelSettingsPageBase : UserControl, INotifyPropertyChanged
{
    private MultiComboBox? _notificationServiceSelector;
    private bool _refreshingNotificationTargets;
    private bool _savingNotificationTargets;

    protected NotificationChannelSettingsPageBase()
    {
        ChannelSettings = SelectChannelSettings(ViewModel.Config.NotificationSettings);
        ChannelSettings.PropertyChanged += SettingsOnPropertyChanged;
        NotificationServiceOptions = BuildNotificationServiceOptions();
        DataContext = this;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public NotificationChannelSettings ChannelSettings { get; }
    public IReadOnlyList<NotificationServiceOption> NotificationServiceOptions { get; private set; }
    public OverridableNotificationChannelSettings? OverrideSettings => ChannelSettings as OverridableNotificationChannelSettings;
    public bool CanOverride => OverrideSettings is not null;
    private event PropertyChangedEventHandler? NotifyPropertyChanged;
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }
    public bool OverrideServiceSettings
    {
        get => OverrideSettings?.OverrideServiceSettings ?? true;
        set
        {
            if (OverrideSettings is null || OverrideSettings.OverrideServiceSettings == value)
                return;

            OverrideSettings.OverrideServiceSettings = value;
            NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OverrideServiceSettings)));
        }
    }
    public virtual string BasicSettingsTitle => Text(nameof(BasicSettingsTitle), "S_Common_BasicSettings");
    public virtual string OverridableSettingsTitle => Text(nameof(OverridableSettingsTitle), "S_Common_OverridableSettings");
    public virtual string OverrideTitle => Text(nameof(OverrideTitle), "C_EnableOverride");
    public abstract string EnabledTitle { get; }
    public abstract string EnabledDescription { get; }
    public virtual string AnimationTitle => Text(nameof(AnimationTitle), "S_Default_Animation");
    public virtual string AnimationDescription => Text(nameof(AnimationDescription), "S_Default_Animation_D");
    public virtual string NotificationServiceTitle => Text(nameof(NotificationServiceTitle), "S_Common_NotificationService");
    public virtual string NotificationServiceTypeTitle => Text(nameof(NotificationServiceTypeTitle), "S_Common_NotificationServiceType");
    public virtual string NotificationServiceTypeDescription => Text(nameof(NotificationServiceTypeDescription), "S_Common_NotificationServiceType_D");
    public string NotificationServiceTargetsPlaceholder => Text("Select notification channels", "C_NotificationServiceTargets");
    public virtual string NotificationServiceFailureFallbackTitle => Text(
        nameof(NotificationServiceFailureFallbackTitle),
        "S_Common_NotificationServiceFailureFallback");
    public virtual string NotificationServiceFailureFallbackDescription => Text(
        nameof(NotificationServiceFailureFallbackDescription),
        "S_Common_NotificationServiceFailureFallback_D");
    public bool UsesExternalNotificationServiceOnly => ChannelSettings.UsesExternalNotificationService
        && !ChannelSettings.UsesBuiltInNotificationService && !ChannelSettings.UsesFullscreenNotificationService
        && !ChannelSettings.UsesCapsuleNotificationService;
    public virtual string DisplayDurationTitle => Text(nameof(DisplayDurationTitle), "S_Default_DisplayDuration");
    public virtual string DisplayDurationDescription => Text(nameof(DisplayDurationDescription), "S_Default_DisplayDuration_D");
    public virtual string UseMainWindowWhenExceedThresholdTitle => Text(nameof(UseMainWindowWhenExceedThresholdTitle), "S_Default_UseMainWindowWhenExceedThreshold");
    public virtual string UseMainWindowWhenExceedThresholdDescription => Text(nameof(UseMainWindowWhenExceedThresholdDescription), "S_Default_UseMainWindowWhenExceedThreshold_D");
    public virtual string MainWindowDisplayThresholdTitle => Text(nameof(MainWindowDisplayThresholdTitle), "S_Default_MainWindowDisplayThreshold");
    public virtual string MainWindowDisplayThresholdDescription => Text(nameof(MainWindowDisplayThresholdDescription), "S_Default_MainWindowDisplayThreshold_D");
    public virtual string TestTitle => Text("Test notification", "S_Common_Test");
    public virtual string TestDescription => LR.S_Common_Test_D;
    public virtual string TestButtonText => Text("Show test", "C_TestNotification");

    private MainConfigHandler ConfigHandler { get; } = IAppHost.GetService<MainConfigHandler>();

    protected abstract NotificationChannelSettings SelectChannelSettings(NotificationSettingsConfig settings);

    private IReadOnlyList<NotificationServiceOption> BuildNotificationServiceOptions()
    {
        List<NotificationServiceOption> options =
        [
            new(NotificationChannelSettings.BuiltInFloatingTarget,
                Text("SecRandom floating notification", "O_NotificationService_SecRandom")),
            new(NotificationChannelSettings.CapsuleTarget, LR.Page_Capsule),
        ];
        if (IAppHost.TryGetService<FeatureRuntimeSnapshot>()?.IsEnabled(StartupFeatureCatalog.FullscreenNotifications) != false)
        {
            options.Add(new NotificationServiceOption(
                NotificationChannelSettings.FullscreenTarget,
                Text("Fullscreen notification", "O_NotificationService_Fullscreen")));
        }

        options.AddRange(IAppHost.TryGetService<IntegrationChannelService>()?.Channels
            .Where(channel => channel.SupportsNotificationResults)
            .Select(channel => new NotificationServiceOption(
                NotificationChannelSettings.GetIntegrationNotificationTarget(channel.AppId),
                channel.EffectiveName)) ?? []);

        foreach (var target in ChannelSettings.EffectiveNotificationServiceTargets)
        {
            // A disabled built-in feature is hidden, not a missing external receiver.
            if (target == NotificationChannelSettings.FullscreenTarget || options.Any(option => option.Id == target))
                continue;

            if (NotificationChannelSettings.TryGetIntegrationAppId(target, out var appId))
                options.Add(new NotificationServiceOption(target, Format("O_NotificationService_Unavailable", appId)));
            else
                options.Add(new NotificationServiceOption(target, Format("O_NotificationService_Unavailable", target)));
        }

        return options;
    }

    public void AttachNotificationServiceSelector(MultiComboBox selector)
    {
        _notificationServiceSelector = selector;
        RefreshNotificationServiceSelector();
    }

    public void DetachNotificationServiceSelector(MultiComboBox selector)
    {
        if (ReferenceEquals(_notificationServiceSelector, selector))
            _notificationServiceSelector = null;
        if (selector.SelectedItems is INotifyCollectionChanged selected)
            selected.CollectionChanged -= NotificationTargets_OnChanged;
    }

    private void RefreshNotificationServiceSelector()
    {
        if (_notificationServiceSelector is not { } selector)
            return;

        if (selector.SelectedItems is INotifyCollectionChanged previous)
            previous.CollectionChanged -= NotificationTargets_OnChanged;

        NotificationServiceOptions = BuildNotificationServiceOptions();
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NotificationServiceOptions)));
        _refreshingNotificationTargets = true;
        var selectedTargets = ChannelSettings.EffectiveNotificationServiceTargets.ToHashSet(StringComparer.Ordinal);
        var selectedItems = new AvaloniaList<object>(NotificationServiceOptions
            .Where(option => selectedTargets.Contains(option.Id))
            .Cast<object>());
        selector.SelectedItems = selectedItems;
        selector.ItemsSource = NotificationServiceOptions;
        selectedItems.CollectionChanged += NotificationTargets_OnChanged;
        _refreshingNotificationTargets = false;
    }

    private void NotificationTargets_OnChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_refreshingNotificationTargets || sender is not System.Collections.IEnumerable selectedItems)
            return;

        var targets = selectedItems.OfType<NotificationServiceOption>()
            .Select(option => option.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        // Only edit visible destinations. A different startup profile can restore fullscreen later.
        if (ChannelSettings.UsesFullscreenNotificationService &&
            !NotificationServiceOptions.Any(option => option.Id == NotificationChannelSettings.FullscreenTarget))
            targets.Add(NotificationChannelSettings.FullscreenTarget);

        if (ChannelSettings.NotificationServiceTargets?.SequenceEqual(targets, StringComparer.Ordinal) == true)
            return;

        _savingNotificationTargets = true;
        try
        {
            ChannelSettings.NotificationServiceTargets = targets;
        }
        finally
        {
            _savingNotificationTargets = false;
        }
    }

    private static string Text(string fallback, string key)
    {
        return LR.ResourceManager.GetString(key, LR.Culture) ?? fallback;
    }

    private static string Format(string key, params object?[] values) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Text(key, key), values);

    protected void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        ChannelSettings.PropertyChanged -= SettingsOnPropertyChanged;
        if (IAppHost.TryGetService<IntegrationChannelService>() is { } integration)
            integration.Changed -= IntegrationService_OnChanged;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        ChannelSettings.PropertyChanged -= SettingsOnPropertyChanged;
        ChannelSettings.PropertyChanged += SettingsOnPropertyChanged;
        if (IAppHost.TryGetService<IntegrationChannelService>() is { } integration)
        {
            integration.Changed -= IntegrationService_OnChanged;
            integration.Changed += IntegrationService_OnChanged;
        }
        RefreshNotificationServiceSelector();
    }

    private void IntegrationService_OnChanged() => Dispatcher.UIThread.Post(RefreshNotificationServiceSelector);

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 目标列表和旧版渠道值会同时通知这些只读属性，只在实际配置项变化时写盘。
        if (e.PropertyName is nameof(NotificationChannelSettings.EffectiveNotificationServiceTargets)
            or nameof(NotificationChannelSettings.HasIntegrationNotificationTargets)
            or nameof(NotificationChannelSettings.UsesBuiltInNotificationService)
            or nameof(NotificationChannelSettings.UsesExternalNotificationService)
            or nameof(NotificationChannelSettings.UsesCapsuleNotificationService)
            or nameof(NotificationChannelSettings.UsesFullscreenNotificationService))
            return;

        if ((e.PropertyName is nameof(NotificationChannelSettings.Enabled) or nameof(NotificationChannelSettings.Animation))
            && OverrideSettings is { OverrideBasicSettings: false } settings)
        {
            // 覆盖开关自身的变更通知会将两个值一起保存。
            settings.OverrideBasicSettings = true;
            return;
        }

        if (e.PropertyName is nameof(NotificationChannelSettings.NotificationServiceType)
            or nameof(NotificationChannelSettings.NotificationServiceTargets))
        {
            NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UsesExternalNotificationServiceOnly)));
            if (!_savingNotificationTargets)
                RefreshNotificationServiceSelector();
        }

        if (!ConfigHandler.TrySave())
            this.ShowErrorToast(LR.M_NotificationSaveFailed);
    }

    internal async void HandleTestNotificationAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var notificationService = IAppHost.GetService<NotificationService>();
            var settings = ViewModel.Config.NotificationSettings;
            if (ReferenceEquals(ChannelSettings, settings.Default))
            {
                var shownDefault = await notificationService.ShowTestNotificationAsync(
                    NotificationSettingsType.QuickDraw,
                    ChannelSettings);
                if (!shownDefault)
                    this.ShowWarningToast(Text("This notification channel is not available", "M_NotificationTestUnavailable"));
                return;
            }

            var type = ReferenceEquals(ChannelSettings, settings.RollCall)
                ? NotificationSettingsType.RollCall
                : NotificationSettingsType.QuickDraw;
            var shown = await notificationService.ShowTestNotificationAsync(type);
            if (!shown)
                this.ShowWarningToast(Text("This notification channel is not available", "M_NotificationTestUnavailable"));
        }
        catch (Exception ex)
        {
            this.ShowErrorToast(Text("The notification test is not available", "M_NotificationTestUnavailable"), ex);
        }
    }
}

public sealed record NotificationServiceOption(string Id, string Label)
{
    public override string ToString() => Label;
}
