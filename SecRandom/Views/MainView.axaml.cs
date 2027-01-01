using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using DynamicData;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Extensions;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.UI;
using SecRandom.Core.Services;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.SimpleMode;
using SecRandom.Core.Views;
using SecRandom.Helpers;
using SecRandom.Mobile;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services;
using SecRandom.Services.Desktop;
using SecRandom.Services.Mobile;
using SecRandom.ViewModels;
using SecRandom.Views.Mobile;

namespace SecRandom.Views;

public partial class MainView : ViewBase, IFANavigationPageFactory
{
    private const string DefaultMainPageId = "main.rollCall";
    private const string LotteryPageId = "main.lottery";
    private const string RemoteDrawPageId = MobilePageIds.RemoteDraw;

    private readonly FAFrame? _navigationFrame;
    private readonly FANavigationView? _navigationView;

    private AppToastAdorner? _appToastAdorner;
    private bool _isAdornerAdded;
    private bool _isFeatureAvailabilitySubscribed;
    private bool _isNodeStateSubscribed;
    private IControlNodeStateStore? _nodeStateStore;
    private bool _isNodeStateStoreResolved;
    private readonly IFeatureAvailabilityService _featureAvailability = IAppHost.GetService<IFeatureAvailabilityService>();

    /// <summary>
    ///     本机集控状态存储。手机没有集控节点，因此这里**允许为 null**（解析一次后缓存）。
    /// </summary>
    private IControlNodeStateStore? NodeStateStore
    {
        get
        {
            if (!_isNodeStateStoreResolved)
            {
                _nodeStateStore = IAppHost.TryGetService<IControlNodeStateStore>();
                _isNodeStateStoreResolved = true;
            }

            return _nodeStateStore;
        }
    }

    public MainView()
    {
        Current = this;
        DataContext = this;
        InitializeComponent();

        _navigationFrame = this.FindControl<FAFrame>("NavigationFrame");
        _navigationView = this.FindControl<FANavigationView>("NavigationView");

        _navigationFrame?.NavigationPageFactory = this;
        if (IAppHost.TryGetService<GlobalShortcutService>() is { } shortcuts)
            AttachLocalShortcuts(shortcuts);
        BuildNavigationMenuItems();
        SelectNavigationItemById(DefaultMainPageId);
        Closed += (_, _) =>
        {
            if (ReferenceEquals(Current, this))
                Current = null;
        };

        UiRenderQuality.Apply(this);
    }

    private void AttachLocalShortcuts(GlobalShortcutService shortcuts)
    {
        var pressed = new HashSet<Key>();
        KeyDown += (_, e) =>
        {
            if (e.Handled || e.Source is TextBox || e.Source is Control source && source.FindAncestorOfType<TextBox>() != null ||
                ShortcutKeys.FromEvent(e) is not { } gesture || shortcuts.LocalAction(gesture) is not { } action) return;
            e.Handled = true;
            if (pressed.Add(e.Key)) shortcuts.Execute(action);
        };
        AddHandler(KeyUpEvent, (_, e) => pressed.Remove(e.Key), RoutingStrategies.Tunnel, handledEventsToo: true);
        LostFocus += (_, _) => { if (!IsKeyboardFocusWithin) pressed.Clear(); };
        DetachedFromVisualTree += (_, _) => pressed.Clear();
    }

    public static MainView? Current { get; private set; }
    public MainViewModel ViewModel { get; } = IAppHost.GetService<MainViewModel>();
    public Control? ActivePage => _navigationFrame?.Content as Control;
    public bool IsMacOs => OperatingSystem.IsMacOS();
    public bool IsDesktop => App.IsDesktop;
    public bool UseDesktopUI =>
        (IAppHost.TryGetService<IPlatformServiceRoot>() as MobilePlatformServiceRoot)?.UsesDesktopMainView ?? IsDesktop;

    public static void ShowSuccessToast(string message) => ShowToast(message, FAInfoBarSeverity.Success);

    public static void ShowToast(string message, FAInfoBarSeverity severity)
    {
        var view = Current;
        if (view is null)
            return;

        void Show()
        {
            view.ShowToast(new ToastMessage(message)
            {
                Severity = severity
            });
        }

        if (Dispatcher.UIThread.CheckAccess())
            Show();
        else
            Dispatcher.UIThread.Post(Show);
    }

    public Control? GetPage(Type srcType)
    {
        return Activator.CreateInstance(srcType) as Control;
    }

    public Control? GetPageFromObject(object target)
    {
        if (target is not PageInfo info) return null;

        var page = IAppHost.Host!.Services.GetKeyedService<UserControl>(info.Id);
        if (page == null)
            // 如果页面未注册，返回一个占位符控件
            return new TextBlock { Text = string.Format(Langs.SettingsView.Resources.M_PageNotFound, info.Id) };

        return page;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!_isFeatureAvailabilitySubscribed)
        {
            _featureAvailability.Changed += FeatureAvailabilityOnChanged;
            _isFeatureAvailabilitySubscribed = true;
        }

        SubscribeNodeStateStore();

        if (ViewModel.SelectedPageInfo is null) SelectNavigationItemById(DefaultMainPageId);

        if (Content is not Control element || _isAdornerAdded) return;

        var layer = AdornerLayer.GetAdornerLayer(element);
        _appToastAdorner = new AppToastAdorner(this);
        layer?.Children.Add(_appToastAdorner);
        AdornerLayer.SetAdornedElement(_appToastAdorner, this);

        if (GlobalConstants.IsDevelopment)
        {
            var adorner = new DevelopmentBuildAdorner();
            layer?.Children.Add(adorner);
            AdornerLayer.SetAdornedElement(adorner, this);
        }

        _isAdornerAdded = true;
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_isFeatureAvailabilitySubscribed)
        {
            _featureAvailability.Changed -= FeatureAvailabilityOnChanged;
            _isFeatureAvailabilitySubscribed = false;
        }

        if (_isNodeStateSubscribed)
        {
            NodeStateStore?.Changed -= NodeStateOnChanged;
            _isNodeStateSubscribed = false;
        }
    }

    /// <summary>
    ///     订阅本机集控状态：用户在设置页拨动"远程抽取"开关后，侧栏项要**立刻**显隐，不需要重启。
    /// </summary>
    private void SubscribeNodeStateStore()
    {
        var store = NodeStateStore;
        if (store is null || _isNodeStateSubscribed)
            return;

        store.Changed += NodeStateOnChanged;
        _isNodeStateSubscribed = true;
    }

    private void BuildNavigationMenuItems()
    {
        var isSimpleMode = IsSimpleMode;
        var applySampleNav = App.IsDesktop || OperatingSystem.IsBrowser() || UseDesktopUI;

        var mainPages = isSimpleMode
            ? PagesRegistryService.MainItems.Where(info => SimpleModePolicy.IsMainPageAllowed(info.Id)).ToList()
            : PagesRegistryService.MainItems.ToList();

        ViewModel.NavigationViewItems.Clear();
        ViewModel.NavigationViewFooterItems.Clear();
        ViewModel.FlattenNavigationItems.Clear();

        // 运行时能力开关不得增删导航项：FluentAvalonia 在 FooterMenuItemsSource 集合变化时会重建
        // 内部选择源，从而丢弃页脚选中项并以 null 触发 ItemInvoked，最终在 RaiseItemInvoked 抛
        // NullReferenceException。因此抽奖入口始终存在，只由 ApplyFeatureAvailability 控制显隐。
        // 简洁模式是需要重启才生效的固定形态，重建导航本身是安全的，因此在那里按白名单过滤页面。
        ViewModel.NavigationViewItems
            .AddRange(mainPages
                .Where(info => info.Location == PageLocation.Top)
                .ToNavigationViewItems(ViewModel.FlattenNavigationItems)
                .Select(x =>
                {
                    if (applySampleNav)
                    {
                        x.Classes.Add(@"SampleAppNav");
                    }

                    return x;
                }));

        ViewModel.NavigationViewFooterItems
            .AddRange(mainPages
                .Where(info => info.Location == PageLocation.Bottom)
                .ToNavigationViewItems(ViewModel.FlattenNavigationItems)
                .Select(x =>
                {
                    if (applySampleNav)
                    {
                        x.Classes.Add(@"SampleAppNav");
                    }

                    return x;
                }));

        var settingsItem = CreateSettingsNavigationItem();
        if (applySampleNav)
        {
            settingsItem.Classes.Add(@"SampleAppNav");
        }

        ViewModel.NavigationViewFooterItems.Add(settingsItem);

        ApplyFeatureAvailability();

        if (applySampleNav)
        {
            _navigationView?.Classes.Add(@"SampleAppNav");
        }
        else
        {
            _navigationView?.PaneDisplayMode = FANavigationViewPaneDisplayMode.LeftMinimal;
            ViewModel.IsNavPaneToggleButtonVisible = true;
        }
    }

    /// <summary>
    /// 应用运行时入口可用性。统一抽取始终可见，远程抽取入口只切换可见性，
    /// 避免运行时改动导航集合导致选中态丢失。旧抽奖页本身带有隐藏标记，不进入导航集合。
    /// </summary>
    private void ApplyFeatureAvailability()
    {
        var isRemoteDrawVisible = IsRemoteDrawEntryVisible();

        foreach (var item in ViewModel.NavigationViewItems.Concat(ViewModel.NavigationViewFooterItems))
        {
            SetPageItemVisibility(item, RemoteDrawPageId, isRemoteDrawVisible);
        }
    }

    /// <summary>
    ///     "远程抽取"入口此刻该不该显示。
    /// </summary>
    /// <remarks>
    ///     规则本体在 <see cref="AppHostShape.IsRemoteDrawEntryVisible(bool, bool)" />（可单测的纯函数）：
    ///     只有桌面受集控页的开关约束并**默认隐藏**，平板与手机维持原样。桌面拿不到状态存储时按"隐藏"处理——
    ///     少显示一个入口是保守方向，反过来会让一个本该默认关着的入口冒出来。
    /// </remarks>
    private bool IsRemoteDrawEntryVisible()
    {
        if (!App.IsDesktop)
            return true;

        return AppHostShape.IsRemoteDrawEntryVisible(isDesktop: true, NodeStateStore?.Current.RemoteDrawPageEnabled == true);
    }

    private static void SetPageItemVisibility(object item, string pageId, bool isVisible)
    {
        if (item is not FANavigationViewItem navigationItem)
            return;

        if (navigationItem.Tag is PageInfo info && info.Id == pageId)
            navigationItem.IsVisible = isVisible && !info.IsHide;

        foreach (var child in navigationItem.MenuItems)
            SetPageItemVisibility(child, pageId, isVisible);
    }

    /// <summary>
    /// 构建设置入口。该入口打开独立设置窗口（桌面）或独立移动端设置视图，而不是本框架内的页面，
    /// 因此它不能参与导航选中，否则左侧高亮会离开仍然可见的当前页面。
    /// </summary>
    public static FANavigationViewItemBase CreateSettingsNavigationItem()
    {
        var settingsPageInfo = new PageInfo(@"settings", FluentIcons.SettingsFilled, null, PageLocation.Bottom)
        {
            Name = Langs.Common.Resources.Feat_Settings
        };

        var settingsItem = settingsPageInfo.ToNavigationViewItemBase();
        if (settingsItem is FANavigationViewItem navigationItem)
            navigationItem.SelectsOnInvoked = false;

        return settingsItem;
    }

    internal void OpenNavigationForGuide()
    {
        if (_navigationView is not null)
            _navigationView.IsPaneOpen = true;
    }

    public void SelectNavigationItemById(string id)
    {
        if (IsSimpleMode && !SimpleModePolicy.IsMainPageAllowed(id))
            id = SimpleModePolicy.DefaultMainPageId;

        var info = PagesRegistryService.MainItems.FirstOrDefault(info => info.Id == id);

        if (info != null && IsPageAvailable(info)) CoreNavigate(info);
    }

    private bool IsPageAvailable(PageInfo info)
    {
        if (IsSimpleMode)
            return SimpleModePolicy.IsMainPageAllowed(info.Id);

        if (info.Id == RemoteDrawPageId && !IsRemoteDrawEntryVisible())
            return false;

        return info.Id != LotteryPageId || _featureAvailability.IsLotteryEnabled;
    }

    /// <summary>简洁模式：只保留点名，其余功能默认隐藏。</summary>
    private bool IsSimpleMode => _featureAvailability.IsSimpleModeEnabled;

    private void FeatureAvailabilityOnChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ApplyFeatureAvailability();
            if (ViewModel.SelectedPageInfo?.Id == LotteryPageId && !_featureAvailability.IsLotteryEnabled)
                SelectNavigationItemById(DefaultMainPageId);
        });
    }

    /// <summary>
    ///     本机集控状态变化（用户拨了"远程抽取"开关）：立刻重算侧栏显隐，不需要重启。
    /// </summary>
    private void NodeStateOnChanged(object? sender, ControlNodeState state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ApplyFeatureAvailability();

            // 关掉开关时如果正停在这一页上，就退回主抽取页，避免保留看不见的当前页面。
            if (ViewModel.SelectedPageInfo?.Id == RemoteDrawPageId && !IsRemoteDrawEntryVisible())
                SelectNavigationItemById(DefaultMainPageId);
        });
    }

    private void SelectNavigationItem(PageInfo info)
    {
        var item = ViewModel.FlattenNavigationItems.FirstOrDefault(item => Equals(item.Tag, info));

        // 不向 FANavigationView 写入 null 选中项：该过渡在 FluentAvalonia 的待触发标志仍置位时会以
        // null 触发 ItemInvoked 并抛 NullReferenceException。找不到入口时保留原高亮。
        if (item is not null)
            ViewModel.SelectedNavigationViewItem = item;
    }

    public void OpenDrawer(object content)
    {
        ViewModel.DrawerContent = content;
        ViewModel.IsDrawerOpen = true;
    }

    public void CloseDrawer()
    {
        ViewModel.IsDrawerOpen = false;
    }

    private void CoreNavigate(PageInfo info)
    {
        if (info.Id == "settings")
        {
            if (!App.IsDesktop && IAppHost.TryGetService<IMobileSettingsNavigator>() is { } mobileSettings)
                _ = mobileSettings.OpenAsync();
            else
                App.ShowSettingsWindow();
            return;
        }

        if (IsSimpleMode && !SimpleModePolicy.IsMainPageAllowed(info.Id))
            return;

        ViewModel.FrameContent = null;
        SelectNavigationItem(info);
        ViewModel.SelectedPageInfo = info;
        if (_navigationFrame is not null)
            UiMotion.NavigateFromObject(_navigationFrame, info);
        CloseDrawer();

        // 导航感知：引导步骤绑定了页面而用户切到别页时，引导自动结束（气泡不滞留）
        if (App.IsDesktop)
            IAppHost.TryGetService<IGuideService>()?.NotifyMainPageChanged(info.Id);

        // 只在可见的抽取和历史页自动教学，避免旧抽奖入口触发统一抽取教学并切走回放页面。
        if (App.IsDesktop && !App.IsMainWindowInProofPlayback &&
            IAppHost.TryGetService<IGuideService>() is { } guide &&
            guide.GetIsGuideCompleted("welcome/ask"))
        {
            var guidePath = info.Id switch
            {
                DefaultMainPageId => "rollCall/basics",
                "main.history" => "rollHistory/basics",
                _ => null
            };
            if (guidePath is not null)
                guide.BeginNotCompletedGuides(guidePath);
        }
    }

    private void NavigationView_OnItemInvoked(object? sender, FANavigationViewItemInvokedEventArgs e)
    {
        PageInfo? info = null;

        if (e.InvokedItemContainer is FANavigationViewItem { Tag: PageInfo containerInfo })
            info = containerInfo;
        else if (e.InvokedItem is PageInfo invokedInfo) info = invokedInfo;

        if (info != null) CoreNavigate(info);
    }

    private void TogglePaneButton_OnClick(object? sender, RoutedEventArgs e)
    {
        _navigationView?.IsPaneOpen = !_navigationView.IsPaneOpen;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
