using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;

namespace SecRandom.Views.SettingsPages.More;

public abstract class MoreSettingsPageBase : UserControl, INotifyPropertyChanged
{
    private readonly MainConfigHandler _handler = IAppHost.GetService<MainConfigHandler>();
    private readonly bool _shortcuts;
    private event PropertyChangedEventHandler? Changed;

    protected MoreSettingsPageBase(bool shortcuts = false)
    {
        _shortcuts = shortcuts;
        Settings = _handler.Data.MoreSettings;
        DataContext = this;
        Loaded += (_, _) =>
        {
            _handler.Reloaded += ConfigReloaded;
            BindSettings();
        };
        Unloaded += (_, _) =>
        {
            Settings.PropertyChanged -= SettingsChanged;
            _handler.Reloaded -= ConfigReloaded;
        };
    }

    public MoreSettingsConfig Settings { get; private set; }

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => Changed += value;
        remove => Changed -= value;
    }

    protected void Notify(string name) => Changed?.Invoke(this, new PropertyChangedEventArgs(name));

    private void ConfigReloaded(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (IsLoaded) BindSettings();
    });

    private void BindSettings()
    {
        Settings.PropertyChanged -= SettingsChanged;
        Settings = _handler.Data.MoreSettings;
        Settings.PropertyChanged += SettingsChanged;
        Notify(nameof(Settings));
        OnSettingsChanged(null);
    }

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _handler.Data.MoreSettings)) return;
        // 页面切换期间可能同时订阅同一份配置，每次变更只由对应的页面保存。
        if (e.PropertyName is { Length: > 0 } name && name.EndsWith("Shortcut", StringComparison.Ordinal) != _shortcuts) return;
        _handler.Save();
        OnSettingsChanged(e.PropertyName);
    }

    protected abstract void OnSettingsChanged(string? name);
}
