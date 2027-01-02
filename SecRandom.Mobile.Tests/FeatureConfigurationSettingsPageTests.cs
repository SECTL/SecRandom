using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Extensions;
using SecRandom.Core.Extensions.Registry;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Views;
using SecRandom.Mobile;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Guide;
using SecRandom.Services.ViewEngine;
using SecRandom.Services.ControlNode;
using SecRandom.Services.Ipc;
using SecRandom.Services.FloatingWindow;
using SecRandom.Services.Desktop;
using SecRandom.Services.Music;
using SecRandom.Services.Draw;
using SecRandom.Services.Plugins;
using SecRandom.Services.Linkage;
using SecRandom.Services.Settings;
using SecRandom.Services.Updates;
using SecRandom.Shared.Models.Ipc;
using SecRandom.ViewModels;
using SecRandom.Views;
using SecRandom.Views.MainPages;
using SecRandom.Views.SettingsPages;
using SecRandom.Views.SettingsPages.ListManagement;
using SecRandom.Views.SettingsPages.Notification;
using SecRandom.Views.SettingsPages.Picking;
using SecRandom.Views.SettingsPages.More;
using SecRandom.Views.SettingsPages.Personalized;
using SecRandom.Views.SettingsPages.Tutorial;
using SecRandom.Views.SettingsPages.Update;
using SecRandom.Views.SettingsPages.General;

namespace SecRandom.Mobile.Tests;

public sealed class FeatureConfigurationSettingsPageTests
{
    [AvaloniaFact]
    public void ListManagementOpensDirectlyFromOneTopLevelItem()
    {
        var lists = typeof(RollCallListSettingsPage).GetCustomAttribute<PageInfo>()!;
        var legacy = typeof(LotteryListSettingsPage).GetCustomAttribute<PageInfo>()!;
        Assert.Null(lists.GroupId);
        Assert.Equal("settings.listManagement.rollCallList", lists.Id);

        var items = new[] { lists, legacy }.ToNavigationViewItems([]);
        var item = Assert.IsType<FANavigationViewItem>(Assert.Single(items));
        Assert.Same(lists, item.Tag);
        Assert.Empty(item.MenuItems);
    }

    [AvaloniaTheory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public async Task ResultPreviewOpensOnClickAndReservesPlaybackForFullscreen(bool fullscreen, int expectedButtons)
    {
        var previousHost = IAppHost.Host;
        var config = new MainConfigModel();
        config.DefaultDrawSettings.ResultContent = ResultContent.Number;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        using var provider = new ServiceCollection().AddSingleton(handler).BuildServiceProvider();
        var window = new Window { Width = 800, Height = 500 };
        try
        {
            IAppHost.Host = new TestHost(provider);
            var preview = new ResultPresentationPreview { FullscreenOnly = fullscreen };
            window.Content = preview;
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var flyout = Assert.IsType<Flyout>(preview.Flyout);
            var panel = Assert.IsType<StackPanel>(flyout.Content);
            var stage = panel.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "StageHost");
            Assert.False(flyout.IsOpen);
            Assert.Empty(stage.Children);
            Assert.DoesNotContain(preview.GetVisualDescendants(), visual => visual is ComboBox);
            Assert.InRange(preview.Bounds.Height, 1, 48);
            Assert.InRange(preview.Bounds.Width, 1, 48);
            Assert.NotNull(ToolTip.GetTip(preview));
            var point = preview.TranslatePoint(new Rect(preview.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            var controls = panel.GetVisualDescendants();
            Assert.Equal(expectedButtons, controls.OfType<Button>().Count(b => b.IsEffectivelyVisible && b.Content is string));
            await WaitForNumber("01");
            var count = Assert.Single(controls.OfType<ComboBox>());
            Assert.Equal([1, 2, 4, 9], count.Items.Cast<int>());
            count.SelectedItem = 4;
            await WaitForNumber("04");
            count.SelectedItem = 9;
            controls.OfType<Button>().Single(button => button.Name == "ClosePreview")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.Empty(stage.Children);
            window.Width = 360;
            window.Height = 320;
            Dispatcher.UIThread.RunJobs();
            flyout.ShowAt(preview);
            Dispatcher.UIThread.RunJobs();
            await WaitForNumber("09");
            Assert.InRange(panel.Bounds.Width, 1, window.ClientSize.Width);
            Assert.InRange(panel.Bounds.Height, 1, window.ClientSize.Height);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.Empty(stage.Children);
            flyout.ShowAt(preview);
            Dispatcher.UIThread.RunJobs();
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.Empty(stage.Children);

            async Task WaitForNumber(string number)
            {
                // 全屏预览延迟重建舞台，编号在结果文案的 Run 中。
                bool Matches(TextBlock block) => fullscreen
                    ? block.Inlines?.OfType<Run>().Any(run => run.Text == number) == true
                    : block.Text == number;
                for (var i = 0; i < 100; i++)
                {
                    if (stage.GetVisualDescendants().OfType<TextBlock>().Any(Matches)) return;
                    await Task.Delay(20);
                }
                Assert.Contains(stage.GetVisualDescendants().OfType<TextBlock>(), Matches);
            }
        }
        finally
        {
            window.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void CustomFloatingButtonsRespectDisabledFeaturesWithoutChangingConfiguration()
    {
        var previousHost = IAppHost.Host;
        using var provider = new ServiceCollection().AddSingleton(new FeatureRuntimeSnapshot([])).BuildServiceProvider();
        try
        {
            IAppHost.Host = new TestHost(provider);
            var quick = new FloatingWindowButtonConfig { ActionKind = FloatingWindowButtonActionKind.QuickDraw };
            var timer = new FloatingWindowButtonConfig { ActionKind = FloatingWindowButtonActionKind.Timer };
            var lottery = new FloatingWindowButtonConfig { ActionKind = FloatingWindowButtonActionKind.MainPage, ActionTarget = "main.lottery" };
            var rollCall = new FloatingWindowButtonConfig { ActionKind = FloatingWindowButtonActionKind.MainPage, ActionTarget = "main.rollCall" };
            Assert.False(FloatingWindowButtonActionRunner.IsFeatureAvailable(quick));
            Assert.False(FloatingWindowButtonActionRunner.IsFeatureAvailable(timer));
            Assert.False(FloatingWindowButtonActionRunner.IsFeatureAvailable(lottery));
            Assert.True(FloatingWindowButtonActionRunner.IsFeatureAvailable(rollCall));
            Assert.Equal("main.lottery", lottery.ActionTarget);
        }
        finally
        {
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void AudioLibraryBindsSoundsAndFloatingButtonsWithoutChangingBackgroundMusic()
    {
        var directory = Directory.CreateTempSubdirectory();
        var previousHost = IAppHost.Host;
        var config = new MainConfigModel();
        var store = new TestConfigService(config);
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, store);
        var library = new MusicLibraryService(handler, NullLogger<MusicLibraryService>.Instance,
            directory.FullName, effectDirectory: Path.Combine(directory.FullName, "effects"));
        using var audio = new DrawAudioService(library, NullLogger<DrawAudioService>.Instance, enableEffects: true);
        using var provider = new ServiceCollection().AddSingleton(handler).AddSingleton(library).AddSingleton(audio)
            .BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new MusicSettingsPage();
            window = new Window { Content = page, Width = 800, Height = 650 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var auto = page.FindControl<FASettingsExpander>("S_AutomaticEffects")!;
            Assert.False(page.AutomaticEffects);
            var clicks = page.FindControl<ComboBox>("ButtonClick")!;
            Assert.Equal(0, clicks.SelectedIndex);
            var before = store.SaveCount;
            clicks.SelectedIndex = 1;
            Assert.Equal("$click", config.SoundEffects.GetBinding(SoundEffectEvent.ButtonClick));
            Assert.True(store.SaveCount > before);
            Assert.Equal("$none", config.DefaultDrawSettings.ResultMusic);
            ((ToggleSwitch)auto.Footer!).IsChecked = true;
            Assert.True(config.SoundEffects.Enabled);
            Assert.True(auto.IsExpanded);
            var editor = new FloatingWindowButtonEditorView();
            window.Content = editor;
            var actions = editor.FindControl<ComboBox>("ActionBox")!;
            actions.SelectedItem = actions.Items.Cast<ButtonActionOption>()
                .Single(x => x.Kind == FloatingWindowButtonActionKind.SoundEffect);
            var target = editor.FindControl<ComboBox>("TargetBox")!;
            Assert.True(target.IsVisible);
            Assert.Equal(4, target.ItemCount);
            Assert.Equal("$click", Assert.IsType<ButtonTargetOption>(target.SelectedItem).Value);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
            directory.Delete(true);
        }
    }

    [AvaloniaFact]
    public async Task AudioFileButtonsNavigateToSeparateHiddenPagesAndRefreshOnReturn()
    {
        var directory = Directory.CreateTempSubdirectory();
        var previous = IAppHost.Host;
        var desktop = App.IsDesktop;
        var pages = PagesRegistryService.SettingsItems;
        var originalPages = pages.ToArray();
        var store = new TestConfigService(new MainConfigModel());
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, store);
        var library = new MusicLibraryService(handler, NullLogger<MusicLibraryService>.Instance,
            directory.FullName, effectDirectory: Path.Combine(directory.FullName, "effects"));
        using var audio = new DrawAudioService(library, NullLogger<DrawAudioService>.Instance, enableEffects: true);
        var window = new Window { Width = 960, Height = 680 };
        var hosts = new DesktopViewHostProvider();
        hosts.RegisterHost(new DesktopWindowViewHost(window, DesktopViewIds.Settings));
        var services = new ServiceCollection().AddLogging().AddSingleton(handler).AddSingleton(library).AddSingleton(audio)
            .AddSingleton<ConfigServiceBase>(store).AddSingleton<IGuideService, GuideService>()
            .AddSingleton<IPlatformServiceRoot>(PlatformServiceRootStub.Instance)
            .AddSingleton<IViewHostProvider>(hosts).AddSingleton<SettingsSearchService>().AddTransient<SettingsViewModel>();
        services.AddViewEngine().AddView<SettingsView>(DesktopViewIds.Settings);
        ServiceProvider? provider = null;
        try
        {
            pages.Clear();
            services.AddSettingsPage<MusicSettingsPage>("Audio").AddSettingsPage<SoundEffectsSettingsPage>("Sounds")
                .AddSettingsPage<MusicTracksSettingsPage>("Music");
            provider = services.BuildServiceProvider();
            IAppHost.Host = new TestHost(provider);
            App.IsDesktop = true;
            await provider.GetRequiredService<IViewEngine>().ShowAsync(DesktopViewIds.Settings,
                new ViewShowOptions { HostId = DesktopViewIds.Settings });
            var settings = Assert.IsType<SettingsView>(SettingsView.Current);
            settings.NavigateToPage("settings.personalized.music");
            Dispatcher.UIThread.RunJobs();
            var frame = settings.FindControl<FAFrame>("NavigationFrame")!;
            var back = settings.FindControl<Button>("BackButton")!;
            var overview = Assert.IsType<MusicSettingsPage>(frame.Content);
            Assert.Null(overview.FindControl<ComboBox>("EffectPicker"));
            Assert.Empty(overview.GetVisualDescendants().OfType<DataGrid>());
            Assert.Single(pages, p => !p.IsHide && p.Id == "settings.personalized.music");
            Assert.All(settings.ViewModel.SettingsMetadata, item => Assert.Equal("settings.personalized.music", item.PageId));

            static void Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }

            var effects = overview.FindControl<FASettingsExpander>("S_Effects")!;
            Assert.Empty(effects.Items);
            Click(Assert.IsType<Button>(effects.Footer));
            var page = Assert.IsType<SoundEffectsSettingsPage>(frame.Content);
            Assert.True(settings.ViewModel.SelectedPageInfo!.IsHide);
            Assert.Equal("settings.personalized.music", Assert.Single(settings.ViewModel.NavigationHistory));
            Assert.NotNull(page.FindControl<Button>("ImportEffect"));
            var picker = page.FindControl<ComboBox>("EffectPicker")!;
            Assert.Equal(4, picker.ItemCount);
            Assert.False(page.FindControl<Button>("DeleteEffect")!.IsEnabled);
            foreach (var item in picker.Items.Cast<MusicSelection>())
            {
                using var wav = library.OpenEffect(item.Id);
                Assert.NotNull(wav);
                Assert.Equal('R', (char)wav.ReadByte());
            }
            Directory.CreateDirectory(library.EffectDirectory);
            File.WriteAllBytes(Path.Combine(library.EffectDirectory, "bell.wav"), [1]);
            Click(back);
            overview = Assert.IsType<MusicSettingsPage>(frame.Content);
            var choices = overview.FindControl<ComboBox>("TimerEnd")!;
            Assert.Contains(choices.Items.Cast<MusicSelection>(), item => item.Id == "bell.wav");
            Assert.Empty(settings.ViewModel.NavigationHistory);

            var music = overview.FindControl<FASettingsExpander>("S_Library")!;
            Assert.Empty(music.Items);
            Click(Assert.IsType<Button>(music.Footer));
            var tracks = Assert.IsType<MusicTracksSettingsPage>(frame.Content);
            Assert.True(settings.ViewModel.SelectedPageInfo!.IsHide);
            Assert.Equal("settings.personalized.music", Assert.Single(settings.ViewModel.NavigationHistory));
            Assert.NotNull(tracks.FindControl<Button>("ImportMusic"));
            var grid = tracks.FindControl<DataGrid>("TracksGrid")!;
            Assert.False(grid.IsEffectivelyVisible);
            File.WriteAllBytes(Path.Combine(library.MusicDirectory, "song.wav"), [1]);
            library.Refresh();
            Dispatcher.UIThread.RunJobs();
            Assert.True(grid.IsEffectivelyVisible);
            Assert.Equal("song.wav", Assert.Single(grid.ItemsSource.Cast<MusicTrack>()).Id);
            Click(back);
            Assert.IsType<MusicSettingsPage>(frame.Content);
            Assert.Empty(settings.ViewModel.NavigationHistory);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            provider?.Dispose();
            IAppHost.Host = previous;
            App.IsDesktop = desktop;
            pages.Clear();
            foreach (var page in originalPages) pages.Add(page);
            directory.Delete(true);
        }
    }

    [AvaloniaFact]
    public void SearchExcludesDisabledFeatureSettings()
    {
        var previousHost = IAppHost.Host;
        var pages = PagesRegistryService.SettingsItems;
        var originalPages = pages.ToArray();
        using var provider = new ServiceCollection().AddSingleton(new FeatureRuntimeSnapshot([])).BuildServiceProvider();
        try
        {
            IAppHost.Host = new TestHost(provider);
            pages.Clear();
            new ServiceCollection().AddSettingsPage<DefaultDrawSettingsPage>("Draw")
                .AddSettingsPage<MoreSettingsPage>("More").AddSettingsPage<ShortcutSettingsPage>("Shortcuts")
                .AddSettingsPage<UpdateSettingsPage>("Update");
            var ids = new SettingsSearchService(NullLogger<SettingsSearchService>.Instance)
                .SettingsMetadata.Select(item => item.ControlId).ToHashSet();
            Assert.DoesNotContain("S_AnimationMusic", ids);
            Assert.DoesNotContain("S_VoiceAnnouncementEnabled", ids);
            Assert.DoesNotContain("S_LotteryEnabled", ids);
            Assert.DoesNotContain("S_Shortcut_QuickDraw", ids);
            Assert.Contains("S_Shortcut_StartRollCall", ids);
            Assert.DoesNotContain("S_Strategy_AutoUpdateMode", ids);
            Assert.DoesNotContain("S_DrawMode", ids);
            Assert.Contains("S_FontSize", ids);
        }
        finally
        {
            pages.Clear();
            foreach (var page in originalPages) pages.Add(page);
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void RemoteDrawVisibilityRemainsEditableWhenControlNodeIsDisabled()
    {
        var config = new MainConfigModel();
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var store = new TestControlNodeStore();
        var previousHost = IAppHost.Host;
        var previousDesktop = App.IsDesktop;
        using var provider = new ServiceCollection()
            .AddSingleton(handler)
            .AddSingleton(new ViewModelBase(handler))
            .AddSingleton(new FeatureRuntimeSnapshot([]))
            .AddSingleton<IControlNodeStateStore>(store)
            .BuildServiceProvider();
        try
        {
            App.IsDesktop = true;
            IAppHost.Host = new TestHost(provider);
            var page = new MoreSettingsPage();
            Assert.True(page.IsRemoteDrawControlAvailable);
            page.RemoteDrawPageEnabled = true;
            Assert.True(store.Current.RemoteDrawPageEnabled);
            Assert.True(page.RemoteDrawPageEnabled);
        }
        finally
        {
            IAppHost.Host = previousHost;
            App.IsDesktop = previousDesktop;
        }
    }

    [AvaloniaTheory]
    [InlineData(PlatformKind.Android, false)]
    [InlineData(PlatformKind.Ios, true)]
    [InlineData(PlatformKind.Unknown, false)]
    public void DebugPageKeepsReplayAndIntroOnDesktopOnly(PlatformKind kind, bool tablet)
    {
        var desktop = kind == PlatformKind.Unknown;
        IPlatformServiceRoot platform = desktop ? PlatformServiceRootStub.Instance
            : new MobilePlatformServiceRoot(kind) { UsesDesktopMainView = tablet };
        using var provider = new ServiceCollection().AddLogging()
            .AddSingleton(platform)
            .AddSingleton<ConfigServiceBase>(new TestConfigService(new MainConfigModel()))
            .AddSingleton<MainConfigHandler>()
            .AddSingleton(new FeatureRuntimeSnapshot([]))
            .AddSingleton<CourseLinkageService>()
            .AddSingleton<HttpClient>()
            .AddSingleton<UpdateCenterService>()
            .BuildServiceProvider();
        var previousHost = IAppHost.Host;
        var previousDesktop = App.IsDesktop;
        Window? window = null;
        try
        {
            // Even inside a desktop test window the injected single-view host must take precedence.
            App.IsDesktop = true;
            IAppHost.Host = new TestHost(provider);
            var page = new DebugSettingsPage();
            window = new Window { Content = page, Width = 390, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            foreach (var name in new[] { "ReplayOobeCard", "ReplaySplashCard", "CrashRecoveryCard" })
                Assert.Equal(desktop, page.FindControl<Control>(name)!.IsVisible);
            var panel = Assert.IsType<StackPanel>(Assert.IsType<ScrollViewer>(page.Content).Content);
            Assert.Equal(desktop, panel.Classes.Contains("animated-intro"));
            Assert.Contains(panel.Children.OfType<FASettingsExpander>(), card =>
                card.IsEffectivelyVisible && Equals(card.Header, page.Strings.S_UpdateDiagnostics));
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
            App.IsDesktop = previousDesktop;
        }
    }

    [AvaloniaTheory]
    [InlineData("v3.2.0", 960, true)]
    [InlineData("v3.0.0-beta.1", 390, true)]
    [InlineData("v99.0.0", 390, false)]
    public async Task UpdateNotesOpenInTheRightDrawerWithoutChecking(string version, int width, bool hasNotes)
    {
        var previous = IAppHost.Host;
        var originalVersion = SecRandom.Core.GlobalConstants.VersionSource;
        var pages = PagesRegistryService.SettingsItems;
        var originalPages = pages.ToArray();
        var store = new TestConfigService(new MainConfigModel());
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, store);
        var window = new Window { Width = width, Height = 720 };
        var baseUri = new Uri("avares://SecRandom.Core/");
        window.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(baseUri)
            { Source = new Uri(baseUri, "Controls/DrawerHost.axaml") });
        var hosts = new DesktopViewHostProvider();
        hosts.RegisterHost(new DesktopWindowViewHost(window, DesktopViewIds.Settings));
        var services = new ServiceCollection().AddLogging().AddSingleton(handler).AddSingleton(new ViewModelBase(handler))
            .AddSingleton<ConfigServiceBase>(store).AddSingleton<IGuideService, GuideService>()
            .AddSingleton<IPlatformServiceRoot>(PlatformServiceRootStub.Instance)
            .AddSingleton<IViewHostProvider>(hosts).AddTransient<SettingsViewModel>()
            .AddSingleton<HttpClient>().AddSingleton<UpdateCenterService>();
        services.AddViewEngine().AddView<SettingsView>(DesktopViewIds.Settings);
        ServiceProvider? provider = null;
        try
        {
            var assembly = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName($"SecRandom.Notes.{Guid.NewGuid():N}"), System.Reflection.Emit.AssemblyBuilderAccess.Run);
            var attribute = typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!;
            assembly.SetCustomAttribute(new System.Reflection.Emit.CustomAttributeBuilder(attribute, [version + "+build.1"]));
            SecRandom.Core.GlobalConstants.SetVersionAssembly(assembly);
            pages.Clear();
            services.AddSettingsPage<UpdateSettingsPage>("Update");
            provider = services.BuildServiceProvider();
            IAppHost.Host = new TestHost(provider);
            await provider.GetRequiredService<IViewEngine>().ShowAsync(DesktopViewIds.Settings,
                new ViewShowOptions { HostId = DesktopViewIds.Settings });
            var settings = Assert.IsType<SettingsView>(SettingsView.Current);
            settings.NavigateToPage("settings.update");
            Dispatcher.UIThread.RunJobs();
            var page = Assert.IsType<UpdateSettingsPage>(settings.FindControl<FAFrame>("NavigationFrame")!.Content);
            var card = page.FindControl<FASettingsExpander>("S_ReleaseNotes")!;
            Assert.True(card.IsVisible);
            Assert.Equal(version, card.Description);
            Assert.Empty(card.Items);
            page.FindControl<Button>("OpenReleaseNotesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var drawer = Assert.IsType<ReleaseNotesDrawer>(settings.ViewModel.DrawerContent);
            var host = Assert.Single(settings.GetVisualDescendants().OfType<SecRandom.Core.Controls.DrawerHost>());
            Assert.Equal(SecRandom.Core.Controls.DrawerHost.DrawerPlacementEnum.Right, host.DrawerPlacement);
            Assert.True(host.IsDrawerOpen);
            Assert.InRange(drawer.Bounds.Width, 1, Math.Min(520, host.Bounds.Width));
            Assert.Equal(version, drawer.FindControl<TextBlock>("NotesVersion")!.Text);
            var markdown = drawer.FindControl<LiveMarkdown.Avalonia.MarkdownRenderer>("NotesContent")!;
            Assert.Equal(hasNotes, markdown.IsVisible);
            if (hasNotes)
                Assert.NotNull(markdown.MarkdownBuilder);
            Assert.Equal(!hasNotes, drawer.FindControl<TextBlock>("EmptyNotes")!.IsVisible);
            Assert.Null(page.Settings.LastCheckTime);
            drawer.FindControl<Button>("CloseButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(settings.ViewModel.IsDrawerOpen);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            provider?.Dispose();
            IAppHost.Host = previous;
            SecRandom.Core.GlobalConstants.SetVersionAssembly(originalVersion);
            pages.Clear();
            foreach (var page in originalPages) pages.Add(page);
        }
    }

    [AvaloniaFact]
    public void DisabledAutomaticUpdatesKeepTheStoredPolicy()
    {
        var config = new MainConfigModel();
        config.UpdateSettings.AutoUpdateMode = 2;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var previousHost = IAppHost.Host;
        using var client = new HttpClient();
        using var provider = new ServiceCollection()
            .AddSingleton(handler)
            .AddSingleton(new ViewModelBase(handler))
            .AddSingleton(new FeatureRuntimeSnapshot([]))
            .AddSingleton(new UpdateCenterService(handler, NullLogger<UpdateCenterService>.Instance, client))
            .BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new UpdateSettingsPage();
            window = new Window { Content = page, Width = 800, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.FindControl<Control>("S_Strategy_AutoUpdateMode")!.IsVisible);
            Assert.Equal(2, config.UpdateSettings.AutoUpdateMode);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void DisabledFloatingButtonsKeepTheirStoredVisibility()
    {
        var config = new MainConfigModel();
        config.FloatingWindowSettings.ShowQuickDrawButton = true;
        config.FloatingWindowSettings.ShowTimerButton = true;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var previousHost = IAppHost.Host;
        using var provider = new ServiceCollection()
            .AddSingleton(handler)
            .AddSingleton(new ViewModelBase(handler))
            .AddSingleton(new FeatureRuntimeSnapshot([]))
            .AddSingleton<IFloatingWindowButtonRegistry, FloatingWindowButtonRegistry>()
            .AddSingleton(new DesktopIntegrationService(handler, NullLogger<DesktopIntegrationService>.Instance))
            .BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new FloatingWindowSettingsPage();
            window = new Window { Content = page, Width = 800, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(page.ButtonOptions);
            page.SelectedButtonOptions.Clear();
            Assert.True(config.FloatingWindowSettings.ShowQuickDrawButton);
            Assert.True(config.FloatingWindowSettings.ShowTimerButton);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void DrawPanelRowsSaveMovesAndVisibilityIndependently()
    {
        var model = new MainConfigModel();
        var settings = model.MoreSettings;
        var service = new TestConfigService(model);
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, service);
        var previous = IAppHost.Host;
        var desktop = App.IsDesktop;
        using var provider = new ServiceCollection().AddSingleton(handler).BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            App.IsDesktop = true;
            var page = new MoreSettingsPage();
            var controls = page.FindControl<FASettingsExpander>("S_RollCallControls")!;
            controls.IsExpanded = true;
            window = new Window { Content = page, Width = 780, Height = 940 };
            window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://SecRandom.Core/Controls/TouchDragThumb.axaml")));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var layout = Assert.IsType<ComboBox>(controls.Footer);
            Assert.Same(layout, page.FindControl<ComboBox>("S_DrawPanelLayout"));
            Assert.Equal(2, layout.ItemCount);
            Assert.Equal(0, layout.SelectedIndex);
            var rows = page.FindControl<StackPanel>("ControlRows")!.Children;
            DrawPanelItem[] defaults =
            [
                DrawPanelItem.Reset, DrawPanelItem.Quantity, DrawPanelItem.Start,
                DrawPanelItem.List, DrawPanelItem.Range, DrawPanelItem.Gender, DrawPanelItem.Tag, DrawPanelItem.HistoryGroup,
                DrawPanelItem.Remaining, DrawPanelItem.Summary
            ];
            Assert.Equal(defaults, rows.Select(DrawControlPanel.GetSlot));
            var reset = (DrawControlRow)rows[0];
            Assert.False(reset.FindControl<Button>("MoveUp")!.IsEnabled);
            var toggle = reset.FindControl<ToggleSwitch>("VisibilitySwitch")!;
            Assert.True(toggle.IsChecked);
            toggle.IsChecked = false;
            Assert.False(settings.RollCallResetButton);
            Assert.Equal(DrawPanelLayout.ActionsFirst, settings.DrawPanelLayout);
            reset.FindControl<Button>("MoveDown")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, layout.SelectedIndex);
            Assert.Same(reset, rows[1]);
            Assert.True(reset.FindControl<Button>("MoveUp")!.IsEnabled);
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Point HandleCenter(Control row)
            {
                var handle = row.GetVisualDescendants().OfType<ReorderDragHandle>().Single();
                return handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
            }
            var end = HandleCenter(rows[3]);
            window.MouseDown(HandleCenter(reset), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(reset, rows[3]);
            Assert.Equal(settings.CustomDrawPanelOrder, rows.Select(DrawControlPanel.GetSlot));

            controls.IsExpanded = false;
            Dispatcher.UIThread.RunJobs();
            Assert.True(layout.IsEffectivelyVisible);
            layout.SelectedIndex = 0;
            Assert.Same(reset, rows[0]);
            layout.SelectedIndex = 1;
            Assert.False(controls.IsExpanded);
            Assert.Same(reset, rows[3]);
            Assert.False(toggle.IsChecked);
            Assert.True(service.SaveCount > 0);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            App.IsDesktop = desktop;
        }
    }

    [AvaloniaFact]
    public async Task ShortcutManagementAndSearchUseTheSettingsFrameAndBackHistory()
    {
        var previous = IAppHost.Host;
        var desktop = App.IsDesktop;
        var pages = PagesRegistryService.SettingsItems;
        var originalPages = pages.ToArray();
        var config = new MainConfigModel();
        config.MoreSettings.EnableShortcut = true;
        var store = new TestConfigService(config);
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, store);
        var platform = new TestShortcuts();
        var shortcuts = new GlobalShortcutService(handler, null!, new DisabledFeatures(),
            NullLogger<GlobalShortcutService>.Instance, platform);
        var window = new Window { Width = 960, Height = 680 };
        var hosts = new DesktopViewHostProvider();
        hosts.RegisterHost(new DesktopWindowViewHost(window, DesktopViewIds.Settings));
        var services = new ServiceCollection().AddLogging().AddSingleton(handler).AddSingleton(shortcuts)
            .AddSingleton<ConfigServiceBase>(store).AddSingleton<IGuideService, GuideService>()
            .AddSingleton<IPlatformServiceRoot>(PlatformServiceRootStub.Instance)
            .AddSingleton<IViewHostProvider>(hosts).AddSingleton<SettingsSearchService>().AddTransient<SettingsViewModel>();
        services.AddViewEngine().AddView<SettingsView>(DesktopViewIds.Settings);
        ServiceProvider? provider = null;
        try
        {
            pages.Clear();
            services.AddSettingsPage<MoreSettingsPage>("More").AddSettingsPage<ShortcutSettingsPage>("Shortcuts");
            provider = services.BuildServiceProvider();
            IAppHost.Host = new TestHost(provider);
            App.IsDesktop = true;
            await shortcuts.StartAsync(TestContext.Current.CancellationToken);
            var engine = provider.GetRequiredService<IViewEngine>();
            await engine.ShowAsync(DesktopViewIds.Settings, new ViewShowOptions { HostId = DesktopViewIds.Settings });
            var settings = Assert.IsType<SettingsView>(SettingsView.Current);
            settings.NavigateToPage("settings.more");
            Dispatcher.UIThread.RunJobs();
            var frame = settings.FindControl<FAFrame>("NavigationFrame")!;
            var more = Assert.IsType<MoreSettingsPage>(frame.Content);
            var button = more.FindControl<Button>("OpenShortcuts")!;
            void Click(Button target)
            {
                target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }

            Click(button);
            var page = Assert.IsType<ShortcutSettingsPage>(frame.Content);
            Assert.Same(window, TopLevel.GetTopLevel(page));
            Assert.Equal(ShortcutSettingsPage.PageId, settings.ViewModel.SelectedPageInfo?.Id);
            Assert.Equal("settings.more", Assert.Single(settings.ViewModel.NavigationHistory));
            var back = settings.FindControl<Button>("BackButton")!;
            Assert.True(back.IsVisible);
            Assert.False(settings.HasPendingInteraction);
            var start = page.FindControl<ShortcutCard>("S_Shortcut_StartRollCall")!;
            var capture = start.FindControl<Button>("Capture")!;
            var saves = store.SaveCount;
            Click(capture);
            window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
            window.KeyReleaseQwerty(PhysicalKey.J, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Ctrl+J", config.MoreSettings.StartRollCallShortcut);
            Assert.Equal(saves + 1, store.SaveCount);
            Click(capture);
            Assert.Equal(platform.RegisterCount, platform.DisposedCount);
            Click(back);
            Assert.IsType<MoreSettingsPage>(frame.Content);
            Assert.Empty(settings.ViewModel.NavigationHistory);
            Assert.Equal(platform.DisposedCount + 1, platform.RegisterCount);

            var search = settings.FindControl<AutoCompleteBox>("SearchBox")!;
            search.SelectedItem = settings.ViewModel.SettingsMetadata.Single(x => x.Id == start.Name);
            Dispatcher.UIThread.RunJobs();
            var reopened = Assert.IsType<ShortcutSettingsPage>(frame.Content);
            Assert.Same(window, TopLevel.GetTopLevel(reopened));
            var restored = reopened.FindControl<ShortcutCard>(start.Name!)!;
            Assert.Equal("Ctrl+J", restored.Shortcut);
            Assert.True(restored.FindControl<Button>("Capture")!.IsFocused);
            Assert.Equal(platform.DisposedCount + 1, platform.RegisterCount);
            search.SelectedItem = settings.ViewModel.SettingsMetadata.Single(x => x.Id == "S_Shortcut_Enable");
            Dispatcher.UIThread.RunJobs();
            var enable = reopened.FindControl<FASettingsExpander>("S_Shortcut_Enable")!;
            Assert.True(Assert.IsType<ToggleSwitch>(enable.Footer).IsFocused);
            Assert.Equal("settings.more", Assert.Single(settings.ViewModel.NavigationHistory));
            Click(back);
            Assert.IsType<MoreSettingsPage>(frame.Content);

            settings.NavigateToPreviewPage(ShortcutSettingsPage.PageId);
            Dispatcher.UIThread.RunJobs();
            var preview = Assert.IsType<ShortcutSettingsPage>(frame.Content);
            Assert.False(preview.FindControl<ShortcutCard>(start.Name!)!.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            await shortcuts.StopAsync(TestContext.Current.CancellationToken);
            provider?.Dispose();
            IAppHost.Host = previous;
            App.IsDesktop = desktop;
            pages.Clear();
            foreach (var page in originalPages) pages.Add(page);
        }
    }

    [AvaloniaFact]
    public async Task ShortcutCardsRespectPartialRegistrationAndIgnoreOldSessions()
    {
        var config = new MainConfigModel();
        var settings = config.MoreSettings;
        settings.EnableShortcut = true;
        settings.OpenRollCallPageShortcut = "Ctrl+Alt+J";
        settings.StartRollCallShortcut = "Ctrl+F2";
        settings.QuickDrawShortcut = "Ctrl+Q";
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var platform = new TestShortcuts();
        var service = new GlobalShortcutService(handler, null!, new DisabledFeatures(),
            NullLogger<GlobalShortcutService>.Instance, platform);
        var previous = IAppHost.Host;
        using var provider = new ServiceCollection().AddSingleton(handler).AddSingleton(service)
            .AddSingleton(new FeatureRuntimeSnapshot([])).BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            await service.StartAsync(TestContext.Current.CancellationToken);
            var page = new ShortcutSettingsPage();
            window = new Window { Content = page, Width = 800, Height = 680 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var open = page.FindControl<ShortcutCard>("S_Shortcut_OpenRollCallPage")!;
            var start = page.FindControl<ShortcutCard>("S_Shortcut_StartRollCall")!;
            var openGesture = ShortcutKeys.Parse(open.Shortcut)!.Value;
            var startGesture = ShortcutKeys.Parse(start.Shortcut)!.Value;
            Assert.Equal(2, platform.Requested.Count);
            Assert.Null(service.LocalAction(openGesture));
            var previousReport = platform.Report;
            previousReport(new Dictionary<string, string?> { ["OpenRollCallPage"] = "Super+J" });
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Super+J", open.FindControl<TextBlock>("Status")!.Text);
            Assert.Equal("Ctrl+Alt+J", settings.OpenRollCallPageShortcut);
            Assert.Null(service.LocalAction(openGesture));
            Assert.Equal("StartRollCall", service.LocalAction(startGesture));
            Assert.Equal(Langs.SettingsPages.Shortcut.Resources.C_MainWindowOnly, start.FindControl<TextBlock>("Status")!.Text);
            settings.RollCallResetButton = !settings.RollCallResetButton;
            Assert.Equal(1, platform.RegisterCount);
            service.SetCapturing(true);
            Assert.Equal(1, platform.DisposedCount);
            Assert.Null(service.LocalAction(startGesture));
            service.SetCapturing(false);
            Assert.Equal(2, platform.RegisterCount);
            platform.Report(new Dictionary<string, string?>());
            previousReport(new Dictionary<string, string?> { ["OpenRollCallPage"] = "Super+J" });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("OpenRollCallPage", service.LocalAction(openGesture));
            settings.StartRollCallShortcut = "alt + ctrl + j";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(platform.Requested);
            Assert.True(open.FindControl<TextBlock>("Conflict")!.IsVisible);
            Assert.False(open.FindControl<TextBlock>("Status")!.IsVisible);
            settings.EnableShortcut = false;
            Assert.Null(service.LocalAction(openGesture));
            Assert.Equal(platform.RegisterCount, platform.DisposedCount);
        }
        finally
        {
            window?.Close();
            await service.StopAsync(TestContext.Current.CancellationToken);
            IAppHost.Host = previous;
        }
    }

    private sealed class TestShortcuts : IPlatformGlobalShortcuts
    {
        public IReadOnlyList<PlatformShortcut> Requested { get; private set; } = [];
        public Action<IReadOnlyDictionary<string, string?>> Report { get; private set; } = null!;
        public int RegisterCount { get; private set; }
        public int DisposedCount { get; private set; }

        public IDisposable Register(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
            Action<IReadOnlyDictionary<string, string?>> registered)
        {
            RegisterCount++;
            Requested = shortcuts;
            Report = registered;
            return new TestSession(this);
        }

        private sealed class TestSession(TestShortcuts owner) : IDisposable
        {
            public void Dispose() => owner.DisposedCount++;
        }
    }

    [AvaloniaFact]
    public void ShortcutCardsCaptureCancelAndClearConflictingKeys()
    {
        var model = new MainConfigModel();
        var service = new TestConfigService(model);
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, service);
        var previous = IAppHost.Host;
        using var provider = new ServiceCollection().AddSingleton(handler).BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new ShortcutSettingsPage();
            window = new Window { Content = page, Width = 880, Height = 780 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var cards = page.GetVisualDescendants().OfType<ShortcutCard>().ToArray();
            Assert.Equal(5, cards.Length);
            Assert.True(cards[1].Bounds.X > cards[0].Bounds.X);
            var open = page.FindControl<ShortcutCard>("S_Shortcut_OpenRollCallPage")!;
            var start = page.FindControl<ShortcutCard>("S_Shortcut_StartRollCall")!;
            void Capture(ShortcutCard card, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                card.FindControl<Button>("Capture")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                Dispatcher.UIThread.RunJobs();
            }
            Capture(open, PhysicalKey.J, RawInputModifiers.Control);
            Assert.Equal("Ctrl+J", model.MoreSettings.OpenRollCallPageShortcut);
            Assert.Equal(2, open.FindControl<ItemsControl>("Keycaps")!.ItemCount);
            Capture(open, PhysicalKey.Escape);
            Assert.Equal("Ctrl+J", open.Shortcut);
            Capture(start, PhysicalKey.J, RawInputModifiers.Control);
            Assert.True(open.FindControl<TextBlock>("Conflict")!.IsVisible);
            Assert.True(start.FindControl<TextBlock>("Conflict")!.IsVisible);
            Capture(start, PhysicalKey.Backspace);
            Assert.Empty(model.MoreSettings.StartRollCallShortcut);
            Assert.False(open.FindControl<TextBlock>("Conflict")!.IsVisible);
            open.FindControl<Button>("Clear")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(model.MoreSettings.OpenRollCallPageShortcut);
            Assert.True(service.SaveCount > 0);
            window.Width = 400;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(cards[0].Bounds.X, cards[1].Bounds.X);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
        }
    }

    [AvaloniaFact]
    public void DisabledDrawFeaturesHideSettingsWithoutChangingStoredChoices()
    {
        var config = new MainConfigModel();
        config.MoreSettings.LotteryEnabled = true;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var previousHost = IAppHost.Host;
        using var provider = new ServiceCollection()
            .AddSingleton(handler)
            .AddSingleton(new ViewModelBase(handler))
            .AddSingleton(new FeatureRuntimeSnapshot([]))
            .BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new MoreSettingsPage();
            window = new Window { Content = page, Width = 800, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(page.FindControl<Control>("S_LotteryEnabled"));
            Assert.NotNull(page.FindControl<Control>("S_RollCallControls"));
            Assert.Null(page.FindControl<Control>("S_Shortcut_QuickDraw"));
            var shortcuts = new ShortcutSettingsPage();
            window.Content = shortcuts;
            Dispatcher.UIThread.RunJobs();
            Assert.False(shortcuts.FindControl<Control>("S_Shortcut_QuickDraw")!.IsVisible);
            Assert.True(config.MoreSettings.LotteryEnabled);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void DisabledMusicDoesNotOverwriteStoredTracks()
    {
        var config = new MainConfigModel();
        config.DefaultDrawSettings.AnimationMusic = "existing-animation";
        config.DefaultDrawSettings.ResultMusic = "existing-result";
        var previousHost = IAppHost.Host;
        using var provider = new ServiceCollection().AddSingleton(new FeatureRuntimeSnapshot([])).BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var control = new DrawMusicSettingsExpander { Settings = config.DefaultDrawSettings, MusicSelections = [] };
            window = new Window { Content = control, Width = 800, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(control.IsVisible);
            Assert.Equal("existing-animation", config.DefaultDrawSettings.AnimationMusic);
            Assert.Equal("existing-result", config.DefaultDrawSettings.ResultMusic);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public async Task DisabledQuickDrawProtocolDoesNotResolveDrawViewModel()
    {
        var config = new MainConfigModel();
        config.General.Basic.AutomationIpcEnabled = true;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var availability = new DisabledFeatures();
        var router = new ProtocolCommandRouter(handler, null!,
            () => throw new InvalidOperationException("Lottery should remain unloaded"),
            () => throw new InvalidOperationException("Quick draw should remain unloaded"),
            null!, null!, availability, new PageRouteResolver(availability), new FeatureRuntimeSnapshot([]));
        var response = await router.HandleIpcAsync(
            new IpcRequestEnvelope(1, "request", new IpcRequestPayload("roll_call/quick_draw")),
            CancellationToken.None);
        Assert.True(response.Success);
        Assert.Equal("error", response.Result?.Status);
        Assert.Equal("feature_disabled", response.Result?.Code);
    }

    [AvaloniaFact]
    public void TutorialOptionsShowTheSelectedModeWhenCollapsed()
    {
        using var provider = new ServiceCollection().AddLogging()
            .AddSingleton<ConfigServiceBase>(new TestConfigService(new MainConfigModel()))
            .AddSingleton<GuideService>().BuildServiceProvider();
        var previousHost = IAppHost.Host;
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new TutorialSettingsPage();
            window = new Window { Content = page, Width = 760, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(page.FindControl<Control>("TaskButtons"));
            Assert.Null(page.FindControl<Control>("S_Practice"));
            Assert.NotNull(page.FindControl<TextBox>("LessonSearch"));
            var lesson = page.FindControl<StackPanel>("AppLessons")!.Children.OfType<FASettingsExpander>().First();
            var title = provider.GetRequiredService<GuideService>().GetLessons().First(item => !item.IsSettings).Title;
            var status = SecRandom.Langs.SettingsPages.Tutorial.Resources.C_New;
            Assert.Equal($"{title} | {status}", lesson.Header);
            var play = Assert.IsType<Button>(lesson.Footer);
            Assert.Equal($"{play.Content} {title} {status}", Avalonia.Automation.AutomationProperties.GetName(play));
            var options = page.FindControl<FASettingsExpander>("S_Options")!;
            Assert.False(options.IsExpanded);
            Assert.Equal(new[] { "S_MoreResources", "S_DisplayMode", "S_ResetProgress" },
                options.Items.Select(item => Assert.IsType<FASettingsExpanderItem>(item).Name));
            var picker = page.FindControl<ComboBox>("DisplayModeComboBox")!;
            Assert.Equal(Assert.IsType<ComboBoxItem>(picker.SelectedItem).Content, options.Description);
            options.IsExpanded = true;
            picker.SelectedIndex = 2;
            options.IsExpanded = false;
            Assert.True(provider.GetRequiredService<GuideService>().IsAutoPlayDisabled);
            Assert.Equal(Assert.IsType<ComboBoxItem>(picker.SelectedItem).Content, options.Description);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void SearchFindsTheNotificationRowInEachCollapsedChannelWithoutEnablingOverrides()
    {
        var config = new MainConfigModel();
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        using var provider = new ServiceCollection().AddSingleton(handler)
            .AddSingleton(new ViewModelBase(handler)).BuildServiceProvider();
        var previousHost = IAppHost.Host;
        var pages = PagesRegistryService.SettingsItems;
        var saved = pages.ToArray();
        try
        {
            IAppHost.Host = new TestHost(provider);
            pages.Clear();
            new ServiceCollection().AddSettingsPage<RollCallNotificationSettingsPage>("Draw")
                .AddSettingsPage<QuickDrawNotificationSettingsPage>("Quick Draw");
            var index = new SettingsSearchService(NullLogger<SettingsSearchService>.Instance).SettingsMetadata;
            var find = typeof(SettingsView).GetMethod("FindSettingsControl",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            foreach (var registration in pages)
            {
                var page = (NotificationChannelSettingsPageBase)Activator.CreateInstance(registration.SettingsPageType!)!;
                page.OverrideServiceSettings = false;
                var hit = Assert.Single(index, item => item.PageId == registration.Id &&
                    item.ControlId == "S_Default_NotificationServiceType");
                Assert.Equal(page.NotificationServiceTypeTitle, hit.Name);
                var card = Assert.IsType<FASettingsExpander>(find.Invoke(null, [page, hit.CategoryControlId]));
                card.IsExpanded = false;
                var row = Assert.IsType<FASettingsExpanderItem>(find.Invoke(null, [page, hit.ControlId]));
                Assert.Contains(row, card.Items);
                Assert.False(page.OverrideServiceSettings);
            }
        }
        finally
        {
            pages.Clear();
            foreach (var page in saved) pages.Add(page);
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public void DisabledFullscreenChannelDoesNotOverwriteStoredSelection()
    {
        var config = new MainConfigModel();
        config.NotificationSettings.Default.NotificationServiceType = 3;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var previousHost = IAppHost.Host;
        using var provider = new ServiceCollection()
            .AddSingleton(handler)
            .AddSingleton(new ViewModelBase(handler))
            .AddSingleton(new FeatureRuntimeSnapshot([StartupFeatureCatalog.Notifications]))
            .BuildServiceProvider();
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var page = new DefaultNotificationSettingsPage();
            window = new Window { Content = page, Width = 800, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(page.NotificationServiceOptions,
                option => option.Id == NotificationChannelSettings.FullscreenTarget);
            Assert.Equal(3, config.NotificationSettings.Default.NotificationServiceType);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
        }
    }

    [AvaloniaFact]
    public async Task DisabledRemoteDrawsAreRejectedWithoutCreatingDrawViewModels()
    {
        var previousHost = IAppHost.Host;
        using var provider = new ServiceCollection()
            .AddSingleton(new FeatureRuntimeSnapshot([]))
            .AddSingleton<IFeatureAvailabilityService, DisabledFeatures>()
            .BuildServiceProvider();
        try
        {
            IAppHost.Host = new TestHost(provider);
            var executor = new ControlPageDrawExecutor();
            var quick = await executor.DrawQuickAsync(CancellationToken.None);
            var lottery = await executor.DrawLotteryAsync(
                new ControlDrawTriggerRequest(ControlDrawTriggerRequest.TargetLottery, null, null, null, null),
                CancellationToken.None);
            Assert.False(quick.Succeeded);
            Assert.Equal("feature_disabled", quick.Reason);
            Assert.False(lottery.Succeeded);
            Assert.Equal("draw_denied", lottery.Reason);
        }
        finally
        {
            IAppHost.Host = previousHost;
        }
    }


    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public int SaveCount { get; private set; }
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) => SaveCount++;
        public override void DeleteConfig<T>(T value) { }
    }

    private sealed class DisabledFeatures : IFeatureAvailabilityService
    {
        public bool IsSimpleModeEnabled => false;
        public bool IsLotteryEnabled => false;
        public event EventHandler? Changed { add { } remove { } }
        public void Refresh() { }
    }

    private sealed class TestControlNodeStore : IControlNodeStateStore
    {
        public ControlNodeState Current { get; private set; } = new();
        public event EventHandler<ControlNodeState>? Changed;
        public void Update(Func<ControlNodeState, ControlNodeState> mutate)
        {
            Current = mutate(Current);
            Changed?.Invoke(this, Current);
        }
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services { get; } = services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
