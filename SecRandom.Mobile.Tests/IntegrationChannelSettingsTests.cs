using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Icons;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.UI;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Messaging;
using SecRandom.Services.Draw;
using SecRandom.Services.Integration;
using SecRandom.Services.Linkage;
using SecRandom.Services.Notification;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views;
using SecRandom.Views.MainPages;
using SecRandom.Views.SettingsPages.Linkage;
using SecRandom.Views.SettingsPages.Notification;
using SecRandom.Views.SettingsPages.Personalized;
using NotificationResources = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Mobile.Tests;

public sealed class IntegrationChannelSettingsTests
{
    [AvaloniaTheory]
    [InlineData(DrawPresentationChannel.RollCall, "roll_call")]
    [InlineData(DrawPresentationChannel.QuickDraw, "quick")]
    [InlineData(DrawPresentationChannel.Lottery, "lottery")]
    public async Task CommittedDrawIncludesAutomationChannelWithoutAnimation(DrawPresentationChannel channel, string wireName)
    {
        var received = new List<JsonElement>();
        await using var scope = new SettingsScope((_, payload) =>
        {
            received.Add(payload);
            return Task.FromResult(true);
        });
        await scope.StartAsync();
        var settings = IAppHost.GetService<MainConfigHandler>().Data.NotificationSettings;
        settings.RollCall.Enabled = settings.QuickDraw.Enabled = true;
        settings.RollCall.Animation = settings.QuickDraw.Animation = false;
        settings.RollCall.OverrideServiceSettings = settings.QuickDraw.OverrideServiceSettings = false;
        settings.Default.NotificationServiceTargets = [NotificationChannelSettings.GetIntegrationNotificationTarget("notify")];
        var completed = new HostEvents.DrawCompleted(channel, [new() { Name = "学生" }], [new() { Name = "奖项" }],
            "班级", "奖池", "round-1", DateTime.Now, 1);
        Assert.True(await scope.Service.ForwardDrawCompletedAsync(completed));
        Assert.Equal(wireName, Assert.Single(received).GetProperty("draw_channel").GetString());
    }

    [AvaloniaTheory]
    [InlineData("default", ResultContent.Image)]
    [InlineData("rollCall", ResultContent.Number)]
    [InlineData("quickDraw", ResultContent.Name)]
    public async Task ShowTestSendsTheSameTwoResultsToBothWindowsAndEverySelectedReceiver(
        string pageName, ResultContent fullscreenContent)
    {
        var received = new List<(string App, JsonElement Payload)>();
        var bothReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scope = new SettingsScope((channel, payload) =>
        {
            lock (received)
            {
                received.Add((channel.AppId, payload));
                if (received.Count == 2) bothReceived.TrySetResult();
            }
            return Task.FromResult(true);
        });
        await scope.StartAsync();
        var settings = IAppHost.GetService<MainConfigHandler>().Data.NotificationSettings;
        settings.Default.AdaptiveForeground = false;
        settings.Fullscreen.ContentOverride = new ResultContentOverride(true, fullscreenContent);
        settings.Fullscreen.AnimationStyle = FullscreenAnimationStyle.Typewriter;
        settings.Fullscreen.ShowText = true;
        settings.QuickDraw.OverrideServiceSettings = true;
        settings.QuickDraw.NotificationServiceTargets = [];
        settings.RollCall.OverrideServiceSettings = false;
        settings.RollCall.NotificationServiceTargets = [];
        settings.RollCall.Enabled = settings.QuickDraw.Enabled = false;
        var selection = pageName == "quickDraw" ? settings.QuickDraw : settings.Default;
        selection.Enabled = false;
        selection.MainWindowDisplayThreshold = 1;
        selection.UseMainWindowWhenExceedThreshold = true;
        selection.NotificationServiceTargets = [NotificationChannelSettings.BuiltInFloatingTarget,
            NotificationChannelSettings.FullscreenTarget,
            NotificationChannelSettings.GetIntegrationNotificationTarget("notify"),
            NotificationChannelSettings.GetIntegrationNotificationTarget("dual")];
        NotificationChannelSettingsPageBase page = pageName switch
        {
            "rollCall" => new RollCallNotificationSettingsPage(),
            "quickDraw" => new QuickDrawNotificationSettingsPage(),
            _ => new DefaultNotificationSettingsPage()
        };
        scope.Show(page);
        var opened = new List<FullscreenNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<FullscreenNotificationWindow>(
            (window, _) => opened.Add(window));
        try
        {
            var button = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                b => b.Name is "TutDefaultTest" or "TutChannelTest");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await bothReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

            string[] expected = [NotificationResources.M_NotificationTestStudent1, NotificationResources.M_NotificationTestStudent2];
            Assert.Equal(expected, IAppHost.GetService<QuickDrawPageViewModel>().ResultItems.Select(i => i.DisplayText));
            var host = Assert.Single(opened).FindControl<Panel>("ResultHost")!;
            var text = Assert.IsType<TextBlock>(Assert.Single(host.Children));
            Assert.Equal(expected, text.Inlines!.OfType<Run>().Select(r => r.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
            Assert.Equal(["dual", "notify"], received.Select(r => r.App).Order());
            Assert.Equal(received[0].Payload.GetRawText(), received[1].Payload.GetRawText());
            var result = received[0].Payload.Deserialize<IntegrationResult>(IntegrationJson.Options)!;
            Assert.StartsWith("test-", result.RoundId);
            Assert.Equal("test", result.DrawChannel);
            Assert.Equal(NotificationResources.M_NotificationTestClass, result.RosterId);
            Assert.Equal(expected, result.Members.Select(m => m.Name));
        }
        finally
        {
            App.HideQuickDrawNotificationWindow();
            foreach (var window in opened) window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TestDeliverySkipsUnselectedAndDisabledReceiversAndContinuesAfterFailure()
    {
        var received = new List<string>();
        var bothReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowReceiver = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scope = new SettingsScope((channel, _) =>
        {
            lock (received)
            {
                received.Add(channel.AppId);
                if (received.Count == 2) bothReceived.TrySetResult();
            }
            return channel.AppId == "dual" ? slowReceiver.Task : Task.FromResult(true);
        });
        await scope.StartAsync();
        var notifications = IAppHost.GetService<NotificationService>();
        var settings = new NotificationChannelSettings { UseBuiltInOnServiceFailure = false };
        var notify = NotificationChannelSettings.GetIntegrationNotificationTarget("notify");
        var dual = NotificationChannelSettings.GetIntegrationNotificationTarget("dual");
        settings.NotificationServiceTargets = [notify];
        Assert.True(await notifications.ShowTestNotificationAsync(NotificationSettingsType.RollCall, settings));
        Assert.Equal(["notify"], received);
        received.Clear();
        settings.NotificationServiceTargets = [dual, notify, notify, NotificationChannelSettings.GetIntegrationNotificationTarget("button")];
        var delivery = notifications.ShowTestNotificationAsync(NotificationSettingsType.RollCall, settings);
        // 第二个渠道已经收到了测试，不需要等第一个渠道超时。
        await bothReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["dual", "notify"], received.Order());
        slowReceiver.SetException(new IOException());
        Assert.True(await delivery);
        received.Clear();
        Assert.True(scope.Service.SetEnabled("notify", false));
        settings.NotificationServiceTargets = [notify];
        Assert.False(await notifications.ShowTestNotificationAsync(NotificationSettingsType.RollCall, settings));
        settings.NotificationServiceTargets = [];
        Assert.False(await notifications.ShowTestNotificationAsync(NotificationSettingsType.RollCall, settings));
        Assert.Empty(received);
    }

    [AvaloniaTheory]
    [InlineData("default")]
    [InlineData("rollCall")]
    [InlineData("quickDraw")]
    public async Task NotificationPickerSavesMultipleDeclaredReceiversAndKeepsSelectionOnRename(string channel)
    {
        await using var scope = new SettingsScope();
        await scope.StartAsync();
        NotificationChannelSettingsPageBase page = channel switch
        {
            "rollCall" => new RollCallNotificationSettingsPage(),
            "quickDraw" => new QuickDrawNotificationSettingsPage(),
            _ => new DefaultNotificationSettingsPage()
        };
        page.OverrideServiceSettings = true;
        scope.Show(page);
        var box = Assert.Single(page.GetVisualDescendants().OfType<MultiComboBox>());
        var notify = NotificationChannelSettings.GetIntegrationNotificationTarget("notify");
        var dual = NotificationChannelSettings.GetIntegrationNotificationTarget("dual");
        Assert.Equal([dual, notify], page.NotificationServiceOptions.Select(o => o.Id)
            .Where(id => id.StartsWith(NotificationChannelSettings.IntegrationNotificationTargetPrefix)));
        Assert.DoesNotContain(page.NotificationServiceOptions, o => o.Id == "external.classisland");
        var saves = scope.Store.SaveCount;
        box.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        Option(notify).IsSelected = true;
        Assert.Equal(saves + 1, scope.Store.SaveCount);
        Option(dual).IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(saves + 2, scope.Store.SaveCount);
        Assert.Equal([NotificationChannelSettings.BuiltInFloatingTarget, notify, dual],
            page.ChannelSettings.NotificationServiceTargets);
        Assert.True(scope.Service.SetCustomName("dual", "Renamed"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(Option(dual).IsSelected);
        Assert.True(Option(notify).IsSelected);
        Assert.Equal("Renamed", Assert.IsType<NotificationServiceOption>(Option(dual).DataContext).Label);
        saves = scope.Store.SaveCount;
        box.Remove(Option(notify).DataContext!);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(saves + 1, scope.Store.SaveCount);
        Assert.Equal([NotificationChannelSettings.BuiltInFloatingTarget, dual], page.ChannelSettings.NotificationServiceTargets);
        box.IsDropDownOpen = false;
        scope.Show(new Border());
        scope.Show(page);
        Assert.Equal([NotificationChannelSettings.BuiltInFloatingTarget, dual],
            box.SelectedItems!.OfType<NotificationServiceOption>().Select(option => option.Id));
        Assert.True(scope.Service.Remove("dual"));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(page.NotificationServiceOptions, option => option.Id == dual && option.Label != "Renamed");

        MultiComboBoxItem Option(string id) => box.Presenter!.Panel!.Children.OfType<MultiComboBoxItem>()
            .Single(c => c.DataContext is NotificationServiceOption option && option.Id == id);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NotificationPickerReportsFailedSaveOnceAndKeepsSelectionForNextSave(bool accessDenied)
    {
        await using var scope = new SettingsScope();
        await scope.StartAsync();
        var page = new DefaultNotificationSettingsPage();
        scope.Show(page);
        var messages = new List<ToastMessage>();
        page.AddHandler(AppToastAdorner.ShowToastEvent, (_, args) => messages.Add(args.Message));
        var box = Assert.Single(page.GetVisualDescendants().OfType<MultiComboBox>());
        var option = page.NotificationServiceOptions.Single(o => o.Id == NotificationChannelSettings.GetIntegrationNotificationTarget("notify"));
        var saves = scope.Store.SaveCount;
        var saved = 0;
        IAppHost.GetService<MainConfigHandler>().Saved += (_, _) => saved++;
        scope.Store.SaveFailure = accessDenied ? new UnauthorizedAccessException() : new IOException();

        box.SelectedItems!.Add(option);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(saves + 1, scope.Store.SaveCount);
        Assert.Equal(0, saved);
        var error = Assert.Single(messages);
        Assert.Equal(FAInfoBarSeverity.Error, error.Severity);
        Assert.NotEmpty(error.Message);
        Assert.Contains(option, box.SelectedItems.OfType<NotificationServiceOption>());
        Assert.Contains(option.Id, page.ChannelSettings.EffectiveNotificationServiceTargets);
        scope.Store.SaveFailure = null;
        page.ChannelSettings.DisplayDuration++;
        Assert.Equal(saves + 2, scope.Store.SaveCount);
        Assert.Equal(1, saved);
        Assert.Single(messages);
    }

    [AvaloniaFact]
    public async Task NotificationChangesSaveLegacyTargetsAndBasicOverridesOnce()
    {
        await using var scope = new SettingsScope();
        await scope.StartAsync();
        var page = new RollCallNotificationSettingsPage();
        scope.Show(page);
        var settings = Assert.IsType<OverridableNotificationChannelSettings>(page.ChannelSettings);
        var saves = scope.Store.SaveCount;

        settings.NotificationServiceTargets = [NotificationChannelSettings.GetIntegrationNotificationTarget("notify")];
        Assert.True(page.UsesExternalNotificationServiceOnly);
        Assert.Equal(saves + 1, scope.Store.SaveCount);
        Assert.False(settings.OverrideBasicSettings);
        settings.Enabled = true;
        Assert.True(settings.OverrideBasicSettings);
        Assert.Equal(saves + 2, scope.Store.SaveCount);
        settings.Animation = false;
        Assert.Equal(saves + 3, scope.Store.SaveCount);
    }

    [AvaloniaFact]
    public async Task FloatingButtonEditorKeepsTheChosenAppAcrossChangesAndSavesItsId()
    {
        await using var scope = new SettingsScope();
        await scope.StartAsync();
        FloatingWindowButtonConfig? saved = null;
        var editor = new FloatingWindowButtonEditorView(new FloatingWindowButtonConfig
        {
            Label = "Test", IconGlyph = FluentIcons.PlugConnectedFilled
        }, true, config => saved = config, _ => false);
        scope.Show(editor);
        var box = editor.FindControl<ComboBox>("ActionBox")!;
        var apps = box.Items.OfType<ButtonActionOption>()
            .Where(option => option.Kind == FloatingWindowButtonActionKind.Integration).ToList();
        Assert.Equal(["button", "dual"], apps.Select(option => option.Target));
        box.SelectedItem = apps[1];
        Assert.True(scope.Service.SetCustomName("dual", "Renamed"));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Renamed", Assert.IsType<ButtonActionOption>(box.SelectedItem).Label);
        editor.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("accent"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(saved);
        Assert.Equal(FloatingWindowButtonActionKind.Integration, saved.ActionKind);
        Assert.Equal("dual", saved.ActionTarget);
        var settings = IAppHost.GetService<MainConfigHandler>().Data.FloatingWindowSettings;
        settings.ShowRollCallButton = settings.ShowQuickDrawButton = settings.ShowTimerButton = false;
        settings.CustomButtons = [saved];
        var floating = new FloatingWindow { CanClose = true };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var buttons = floating.FindControl<WrapPanel>("ButtonsPanel")!.Children;
            Assert.IsType<Button>(Assert.Single(buttons));
            Assert.True(scope.Service.Remove("dual"));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(buttons);
            Assert.Same(saved, Assert.Single(settings.CustomButtons));
        }
        finally
        {
            floating.Close();
        }
        var removed = Assert.IsType<ButtonActionOption>(box.SelectedItem);
        Assert.Equal("dual", removed.Target);
        Assert.DoesNotContain("Renamed", removed.Label);
    }

    [AvaloniaFact]
    public async Task PairingCardsShowOnlyApplicablePermissionsAndStayExpandedOnToggle()
    {
        await using var scope = new SettingsScope();
        await scope.StartAsync();
        var page = new IntegrationChannelsSettingsPage();
        scope.Show(page);
        var cards = page.GetVisualDescendants().OfType<FASettingsExpander>()
            .Where(card => card.DataContext is IntegrationChannelRow).ToArray();
        Assert.Equal(4, cards.Length);
        foreach (var card in cards)
        {
            var row = Assert.IsType<IntegrationChannelRow>(card.DataContext);
            Assert.Equal(row.Channel.DisplayName, card.Header);
            Assert.Equal(row.Features, card.Description);
            card.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            var items = card.Items.OfType<FASettingsExpanderItem>().ToList();
            Assert.Equal(row.Channel.AppId is "notify" or "dual", items[0].IsVisible);
            Assert.Equal(row.Channel.AppId == "dual", items[1].IsVisible);
            if (row.Channel.AppId != "dual") continue;
            var toggle = Assert.IsType<ToggleSwitch>(items[0].Footer);
            Assert.True(toggle.IsChecked);
            toggle.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsExpanded);
            var updated = scope.Service.Channels.Single(c => c.AppId == "dual");
            Assert.False(updated.Enabled);
            Assert.True(updated.LinkageEnabled);
        }
    }

    private sealed class SettingsScope : IAsyncDisposable
    {
        private readonly IHost? _previous = IAppHost.Host;
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
        private readonly Window _window = new() { Width = 950, Height = 800 };
        private readonly ServiceProvider _provider;
        public TestConfigService Store { get; } = new(new MainConfigModel());
        public IntegrationChannelService Service { get; }

        public SettingsScope(Func<IntegrationChannel, JsonElement, Task<bool>>? resultSender = null)
        {
            var resources = Application.Current!.Resources;
            if (!resources.TryGetResource(typeof(MultiComboBox), null, out _))
                resources.MergedDictionaries.Add((ResourceDictionary)AvaloniaXamlLoader.Load(
                    new Uri("avares://SecRandom.Core/Styles/MultiComboBox.axaml")));
            var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, Store);
            var path = Path.Combine(_root.FullName, "channels.json");
            IntegrationChannel[] channels =
            [
                Paired("button", "floating.button.invoke"),
                Paired("dual", "notification.result", "floating.button.invoke", "linkage.acquire", "linkage.release"),
                Paired("empty"),
                Paired("notify", "notification.result")
            ];
            File.WriteAllText(path, JsonSerializer.Serialize(channels, IntegrationJson.Options));
            Service = new IntegrationChannelService(new PluginEventBus(), NullLogger<IntegrationChannelService>.Instance,
                handler, Path.Combine(_root.FullName, "discovery"), path, resultSender);
            var features = new FeatureRuntimeSnapshot([StartupFeatureCatalog.Integrations, StartupFeatureCatalog.FullscreenNotifications]);
            _provider = new ServiceCollection().AddSingleton(handler).AddSingleton(new ViewModelBase(handler))
                .AddSingleton(features).AddSingleton<IFeatureAvailabilityService, TestFeatures>()
                .AddLogging().AddSingleton<NotificationService>().AddSingleton<FullscreenNotificationPresenter>()
                .AddSingleton(_ => new DrawAudioService(null, NullLogger<DrawAudioService>.Instance))
                .AddSingleton(sp => new QuickDrawPageViewModel(handler, null!, null!, sp.GetRequiredService<DrawAudioService>(),
                    NullLogger<QuickDrawPageViewModel>.Instance, null!, null!, null!))
                .AddTransient<QuickDrawPage>()
                .AddSingleton(new CourseLinkageService(handler, NullLogger<CourseLinkageService>.Instance, features))
                .AddSingleton(Service).BuildServiceProvider();
            IAppHost.Host = new TestHost(_provider);
        }

        private static IntegrationChannel Paired(string id, params string[] capabilities) =>
            new(id, id, "1.0", "endpoint", 0, id, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)
                { Capabilities = capabilities };

        public Task StartAsync() => Service.StartAsync(TestContext.Current.CancellationToken);

        public void Show(Control page)
        {
            _window.Content = page;
            if (!_window.IsVisible) _window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public async ValueTask DisposeAsync()
        {
            _window.Close();
            IAppHost.Host = _previous;
            await Service.StopAsync(CancellationToken.None);
            Service.Dispose();
            await _provider.DisposeAsync();
            _root.Delete(true);
        }
    }

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public int SaveCount { get; private set; }
        public Exception? SaveFailure { get; set; }
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value)
        {
            SaveCount++;
            if (SaveFailure is { } error)
                throw error;
        }
        public override void DeleteConfig<T>(T value) { }
    }

    private sealed class TestFeatures : IFeatureAvailabilityService
    {
        public bool IsSimpleModeEnabled => false;
        public bool IsLotteryEnabled => false;
        public event EventHandler? Changed { add { } remove { } }
        public void Refresh() { }
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services => services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
