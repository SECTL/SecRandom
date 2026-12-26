using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Platforms.Abstractions;
using SecRandom.ViewModels.MainPages;
using LR = SecRandom.Langs.SettingsPages.Shortcut.Resources;

namespace SecRandom.Services.Desktop;

public sealed class GlobalShortcutService(
    MainConfigHandler configHandler,
    RollCallPageViewModel rollCall,
    IFeatureAvailabilityService featureAvailability,
    ILogger<GlobalShortcutService> logger,
    IPlatformGlobalShortcuts? platform = null) : IHostedService
{
    private MoreSettingsConfig? _settings;
    private PlatformShortcut[] _bindings = [];
    private IReadOnlyDictionary<string, string?>? _registered;
    private IDisposable? _session;
    private int _generation;
    private bool _started;
    private bool _capturing;
    internal event Action? StatusChanged;

    public Task StartAsync(CancellationToken cancellationToken) => OnUIThread(() =>
    {
        if (_started) return;
        _started = true;
        configHandler.Reloaded += ConfigurationChanged;
        featureAvailability.Changed += ConfigurationChanged;
        Refresh();
    }, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => OnUIThread(() =>
    {
        if (!_started) return;
        _started = false;
        configHandler.Reloaded -= ConfigurationChanged;
        featureAvailability.Changed -= ConfigurationChanged;
        if (_settings != null) _settings.PropertyChanged -= SettingsChanged;
        _settings = null;
        _capturing = false;
        ReplaceBindings([]);
    }, cancellationToken);

    private static Task OnUIThread(Action action, CancellationToken cancellationToken)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken).GetTask();
        action();
        return Task.CompletedTask;
    }

    private void ConfigurationChanged(object? sender, EventArgs e) => Refresh();
    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName.EndsWith("Shortcut", StringComparison.Ordinal))
            Refresh();
    }

    public void Refresh()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Refresh);
            return;
        }
        if (!_started) return;
        if (!ReferenceEquals(_settings, configHandler.Data.MoreSettings))
        {
            if (_settings != null) _settings.PropertyChanged -= SettingsChanged;
            _settings = configHandler.Data.MoreSettings;
            _settings.PropertyChanged += SettingsChanged;
        }
        var effective = configHandler.Data.EffectiveMoreSettings;
        var bindings = _capturing || !effective.EnableShortcut ? [] : CreateBindings(effective);
        if (!_bindings.SequenceEqual(bindings)) ReplaceBindings(bindings);
    }

    // Let the recorder receive even a combination that is already bound to another action.
    internal void SetCapturing(bool capturing)
    {
        _capturing = capturing;
        Refresh();
    }

    private static PlatformShortcut[] CreateBindings(MoreSettingsConfig settings)
    {
        var bindings = new List<PlatformShortcut>();
        var used = new HashSet<ShortcutGesture>();
        void Add(string id, string value, string title)
        {
            if (ShortcutKeys.Parse(value) is { } gesture && used.Add(gesture))
                bindings.Add(new(id, gesture, title));
        }
        Add("OpenRollCallPage", settings.OpenRollCallPageShortcut, LR.S_Shortcut_OpenRollCallPage);
        Add("IncreaseRollCallCount", settings.IncreaseRollCallCountShortcut, LR.S_Shortcut_IncreaseRollCallCount);
        Add("DecreaseRollCallCount", settings.DecreaseRollCallCountShortcut, LR.S_Shortcut_DecreaseRollCallCount);
        Add("StartRollCall", settings.StartRollCallShortcut, LR.S_Shortcut_StartRollCall);
        if (IAppHost.TryGetService<FeatureRuntimeSnapshot>()?.IsEnabled(StartupFeatureCatalog.QuickDraw) != false)
            Add("QuickDraw", settings.QuickDrawShortcut, LR.S_Shortcut_QuickDraw);
        return bindings.ToArray();
    }

    private void ReplaceBindings(PlatformShortcut[] bindings)
    {
        var generation = ++_generation;
        _session?.Dispose();
        _session = null;
        _bindings = bindings;
        _registered = null;
        if (bindings.Length > 0 && platform != null)
        {
            try
            {
                _session = platform.Register(bindings,
                    id => Dispatcher.UIThread.Post(() =>
                    {
                        if (generation == _generation && _registered?.ContainsKey(id) == true &&
                            _bindings.Any(binding => binding.Id == id)) Execute(id);
                    }),
                    registered => Dispatcher.UIThread.Post(() =>
                    {
                        if (generation != _generation) return;
                        _registered = registered;
                        StatusChanged?.Invoke();
                    }));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "系统快捷键注册失败，将在主窗口处理快捷键。");
            }
        }
        if (_session == null) _registered = new Dictionary<string, string?>();
        StatusChanged?.Invoke();
    }

    internal string? GetStatus(ShortcutGesture gesture)
    {
        var binding = _bindings.FirstOrDefault(item => item.Gesture == gesture);
        if (binding == null) return null;
        if (_registered == null) return LR.C_Registering;
        if (!_registered.TryGetValue(binding.Id, out var trigger)) return LR.C_MainWindowOnly;
        return string.IsNullOrWhiteSpace(trigger) ? LR.C_Global : string.Format(LR.C_SystemBinding, trigger);
    }

    internal string? LocalAction(ShortcutGesture gesture)
    {
        if (_capturing || !_started || _registered == null) return null;
        var binding = _bindings.FirstOrDefault(item => item.Gesture == gesture);
        return binding != null && !_registered.ContainsKey(binding.Id) ? binding.Id : null;
    }

    internal async void Execute(string id)
    {
        if (!_started || _capturing || !configHandler.Data.EffectiveMoreSettings.EnableShortcut) return;
        try
        {
            switch (id)
            {
                case "OpenRollCallPage": App.ToggleMainWindow("main.rollCall"); break;
                case "QuickDraw": App.ShowQuickDrawWindow(); break;
                case "IncreaseRollCallCount": rollCall.IncreaseCountFromShortcut(); break;
                case "DecreaseRollCallCount": rollCall.DecreaseCountFromShortcut(); break;
                case "StartRollCall": await rollCall.ToggleDrawFromShortcutAsync(); break;
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "快捷键执行失败：{ShortcutAction}。", id);
        }
    }
}
