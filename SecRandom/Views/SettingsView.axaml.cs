using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;
using DynamicData;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Extensions;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Logging;
using SecRandom.Core.Services.SimpleMode;
using SecRandom.Core.Views;
using SecRandom.Helpers;
using SecRandom.Models;
using SecRandom.Services.Desktop;
using SecRandom.Services.Auth;
using SecRandom.Core.Services.Archive;
using SecRandom.Mobile;
using SecRandom.Services.ImportExport;
using SecRandom.Services.RosterTransfer;
using SecRandom.Services.Security;
using SecRandom.Shared;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views.Mobile;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Views;

public partial class SettingsView : ViewBase, IFANavigationPageFactory, INotifyPropertyChanged
{
    private const string DefaultDesktopPageId = "settings.overview";
    private readonly ILogger<SettingsView>? _logger;
    private readonly bool _isMobile;
    private AppToastAdorner? _appToastAdorner;

    private Border? _currentHighlight;
    private Action? _highlightCleanup;
    private bool _isAdornerAdded;
    private bool _isShowingRestartDialog;
    private bool _isPreviewMode;
    private readonly List<(Control Control, bool IsEnabled)> _previewDisabledControls = [];
    private IPlatformServiceRoot _platformServiceRoot;
    private readonly SectlAuthService? _auth;
    private Bitmap? _accountAvatar;
    private bool _isAccountBusy;
    private int _pendingTransfers;
    
    public SettingsView()
    {
        _platformServiceRoot = IAppHost.GetService<IPlatformServiceRoot>();
        _isMobile = _platformServiceRoot.Capabilities.SupportsSingleView;
        if (_platformServiceRoot is MobilePlatformServiceRoot root)
        {
            _isMobile = _isMobile && !root.UsesDesktopMainView;
        }
        _logger = IAppHost.GetService<ILogger<SettingsView>>();
        ViewModel = IAppHost.GetService<SettingsViewModel>();
        ViewModel.PropertyChanged += ViewModel_OnPropertyChanged;
        _auth = IAppHost.TryGetService<SectlAuthService>();
        if (_auth is not null)
            _auth.StateChanged += AuthOnStateChanged;
        DataContext = this;
        InitializeComponent();
        RefreshAccountPresentation();

        NavigationFrame.NavigationPageFactory = this;
        NavigationFrame.Navigated += NavigationFrame_OnNavigated;
        Current = this;
        if (GlobalConstants.IsDevelopment)
            ShowDebugNavigationItem();
        BuildNavigationMenuItems();
        SelectNavigationItemById(_isMobile ? MobilePageIds.Settings : DefaultDesktopPageId);
        Closed += (_, _) =>
        {
            CloseShortcutSettings();
            ViewModel.PropertyChanged -= ViewModel_OnPropertyChanged;
            if (_auth is not null)
                _auth.StateChanged -= AuthOnStateChanged;
            _accountAvatar?.Dispose();
            _accountAvatar = null;
            _ = NotifyDrawerClosedAsync(ViewModel.DrawerContent);
            NavigationFrame.Navigated -= NavigationFrame_OnNavigated;
            RestorePreviewControls();
            if (_isMobile)
                RefreshMobileDrawSessions();
            IAppHost.TryGetService<ISecurityService>()?.DeactivateSettingsSudoMode();
            if (ReferenceEquals(Current, this))
                Current = null;
        };

        UiRenderQuality.Apply(this);
    }

    public static SettingsView? Current { get; private set; }
    public static AutoCompleteFilterPredicate<object?> SettingsFilterProperty => SearchFilter;

    public bool IsPreviewMode => _isPreviewMode;
    public SettingsViewModel ViewModel { get; }
    public bool IsMobile => _isMobile;
    public bool HomeButtonVisible => _platformServiceRoot.Capabilities.SupportsSingleView;
    private IImportExportService ImportExportService => IAppHost.GetService<IImportExportService>();
    private IExternalLauncher ExternalLauncher => IAppHost.GetService<IExternalLauncher>();
    public bool IsDesktop => App.IsDesktop;

    /// <summary>简洁模式：只保留基础/外观/名单等必要设置页，其余设置改用默认值运行。</summary>
    public bool IsSimpleMode => IAppHost.TryGetService<MainConfigHandler>()?.Data.General.SimpleMode.Enabled == true;

    /// <summary>简洁模式隐藏高级维护入口（日志/诊断/传输/公告/反馈），只保留数据导入导出。</summary>
    public bool IsAdvancedMenuVisible => !IsSimpleMode;
    public bool IsAccountVisible => _auth is not null && IsDesktop && !IsSimpleMode;
    public bool IsAccountSignedIn => _auth?.IsSignedIn == true;
    public string AccountDisplayName
    {
        get
        {
            if (!IsAccountSignedIn)
                return Langs.SettingsView.Resources.Account_NotSignedIn;

            return FirstNonBlank(_auth?.User?.ResolvedUserName, _auth?.User?.ResolvedUserId, _auth?.Token?.UserId)
                   ?? Langs.SettingsView.Resources.Account_SignedIn;
        }
    }
    public string AccountUserId => FirstNonBlank(_auth?.User?.ResolvedUserId, _auth?.Token?.UserId) ?? string.Empty;
    public string AccountEmail => _auth?.User?.ResolvedEmail ?? string.Empty;
    public bool HasAccountUserId => !string.IsNullOrWhiteSpace(AccountUserId);
    public bool HasAccountEmail => !string.IsNullOrWhiteSpace(AccountEmail);
    public bool ShowAccountInfoUnavailable => IsAccountSignedIn && _auth?.User is null;
    public string AccountInitial => SecRandom.Helpers.AvatarInitialResolver.Resolve(AccountDisplayName, null);
    public Bitmap? AccountAvatar => _accountAvatar;
    public bool HasAccountAvatar => _accountAvatar is not null;
    public bool ShowAccountInitial => IsAccountSignedIn && !HasAccountAvatar;
    public bool ShowAccountPlaceholder => !IsAccountSignedIn && !HasAccountAvatar;
    public bool IsAccountBusy
    {
        get => _isAccountBusy;
        private set
        {
            if (_isAccountBusy == value)
                return;

            _isAccountBusy = value;
            OnPropertyChanged();
        }
    }
    public new event PropertyChangedEventHandler? PropertyChanged;
    public bool CanOpenFileManagerDirectories => IsAdvancedMenuVisible && (IsDesktop ||
        _platformServiceRoot is MobilePlatformServiceRoot
        {
            Kind: PlatformKind.Android
        });

    #region Misc

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private void AuthOnStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(RefreshAccountPresentation);
    }

    private void RefreshAccountPresentation()
    {
        if (_auth is null)
            return;

        Bitmap? avatar = null;
        if (IsAccountSignedIn && _auth.AvatarBytes is { Length: > 0 } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                avatar = new Bitmap(stream);
            }
            catch
            {
                avatar = null;
            }
        }

        _accountAvatar?.Dispose();
        _accountAvatar = avatar;
        OnPropertyChanged(nameof(IsAccountSignedIn));
        OnPropertyChanged(nameof(AccountDisplayName));
        OnPropertyChanged(nameof(AccountUserId));
        OnPropertyChanged(nameof(AccountEmail));
        OnPropertyChanged(nameof(HasAccountUserId));
        OnPropertyChanged(nameof(HasAccountEmail));
        OnPropertyChanged(nameof(ShowAccountInfoUnavailable));
        OnPropertyChanged(nameof(AccountInitial));
        OnPropertyChanged(nameof(AccountAvatar));
        OnPropertyChanged(nameof(HasAccountAvatar));
        OnPropertyChanged(nameof(ShowAccountInitial));
        OnPropertyChanged(nameof(ShowAccountPlaceholder));
    }

    private async void AccountSignIn_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_auth is null || IsAccountBusy)
            return;

        IsAccountBusy = true;
        try
        {
            await _auth.SignInAsync();
        }
        catch (Exception exception)
        {
            this.ShowErrorToast(exception.Message);
        }
        finally
        {
            IsAccountBusy = false;
            RefreshAccountPresentation();
        }
    }

    private async void AccountSignOut_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_auth is null || IsAccountBusy)
            return;

        IsAccountBusy = true;
        try
        {
            await _auth.SignOutAsync();
        }
        finally
        {
            IsAccountBusy = false;
            RefreshAccountPresentation();
        }
    }

    private async void AccountCopyUserId_OnClick(object? sender, RoutedEventArgs e) =>
        await CopyAccountValueAsync(AccountUserId);

    private async void AccountCopyEmail_OnClick(object? sender, RoutedEventArgs e) =>
        await CopyAccountValueAsync(AccountEmail);

    private async Task CopyAccountValueAsync(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            this.ShowErrorToast(Langs.SettingsView.Resources.Account_CopyFailed);
            return;
        }

        try
        {
            await clipboard.SetTextAsync(value);
            this.ShowSuccessToast(Langs.SettingsView.Resources.Account_Copied);
        }
        catch
        {
            this.ShowErrorToast(Langs.SettingsView.Resources.Account_CopyFailed);
        }
    }

    private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void MobileHomeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var viewEngine = IAppHost.GetService<IViewEngine>();
        _ =  viewEngine.CloseAsync(MobilePageIds.Settings, ViewCloseReason.Back);
    }

    public static bool SearchFilter(string? search, object? item)
    {
        if (string.IsNullOrWhiteSpace(search) || item is not SettingsMetadata metadata) return false;

        var configHandler = IAppHost.TryGetService<MainConfigHandler>();
        if (configHandler?.Data.General.SimpleMode.Enabled == true &&
            !SimpleModePolicy.IsSettingsPageAllowed(metadata.PageId))
            return false;

        search = search.Trim();

        const StringComparison mode = StringComparison.OrdinalIgnoreCase;

        if (metadata.ToString().StartsWith(search, mode)) return true;

        // 按名称、说明或设置键搜索
        return metadata.PageName.Contains(search, mode) ||
               metadata.CategoryName.Contains(search, mode) ||
               metadata.Name.Contains(search, mode) ||
               metadata.Id.Contains(search, mode) ||
               metadata.Description.Contains(search, mode);
    }

    private void SearchBox_OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ExecuteSettingsSearch(ViewModel.SelectedSettings);
    }

    private void SearchBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is AutoCompleteBox { SelectedItem: SettingsMetadata settings })
            ExecuteSettingsSearch(settings);
    }

    private void SearchButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedSettings is { } settings)
        {
            ExecuteSettingsSearch(settings);
            return;
        }

        SearchBox.Focus();
        SearchBox.IsDropDownOpen = !string.IsNullOrWhiteSpace(ViewModel.SearchText);
    }

    private void ClearSearchButton_OnClick(object? sender, RoutedEventArgs e)
    {
        ClearSearch();
        SearchBox.Focus();
    }

    private async void ExecuteSettingsSearch(SettingsMetadata? settings)
    {
        if (settings == null) return;

        if (IsSimpleMode && !SimpleModePolicy.IsSettingsPageAllowed(settings.PageId)) return;

        _logger?.LogInformation("跳转到设置 [{PageId}] {Id}", settings.PageId, settings.Id);
        if (!await SelectNavigationItemByIdAsync(settings.PageId)) return;
        ClearSearch();

        if (settings.IsPage) return;

        if (settings.PageId == ShortcutSettingsView.Id)
        {
            ShortcutSettingsView.Current?.FocusSetting(settings.ControlId);
            return;
        }

        if (NavigationFrame.Content is not Control pageRoot) return;
        var settingsControl = FindSettingsControl(pageRoot, settings.ControlId);
        var categoryControl = settings.IsCategory ? null : FindSettingsControl(pageRoot, settings.CategoryControlId);
        // 嵌套行在折叠时可能还没有视觉父级。先展开所属卡片，布局完成后再定位。
        if ((categoryControl ?? settingsControl) is Expander expander) expander.IsExpanded = true;
        var card = FindSettingsExpander(settingsControl) ?? FindSettingsExpander(categoryControl);
        if (card is not null) card.IsExpanded = true;

        Dispatcher.UIThread.Post(() =>
        {
            if (NavigationFrame.Content != pageRoot) return;
            settingsControl ??= FindSettingsControl(pageRoot, settings.ControlId);
            var targetControl = settingsControl is { IsEffectivelyVisible: true } ? settingsControl : categoryControl;
            // 不自动切换语音引擎；未选中该引擎时定位到选择器。
            if (targetControl is not { IsEffectivelyVisible: true } && settings.PageId == "settings.notification.voiceMusic")
                targetControl = FindSettingsControl(pageRoot, "S_Playback_Engine");
            targetControl?.BringIntoView();
            targetControl?.Focus();

            HighlightControl(targetControl, TimeSpan.FromSeconds(3));
        }, DispatcherPriority.Render);
    }

    private static Control? FindSettingsControl(Control? pageRoot, string controlId)
    {
        if (pageRoot is null || string.IsNullOrWhiteSpace(controlId)) return null;

        var direct = pageRoot.FindControl<Control>(controlId);
        if (direct is not null) return direct;

        // 共享通知和音乐控件有独立的名称作用域，折叠时不能仅靠视觉树找到内部行。
        var shared = pageRoot switch
        {
            SettingsPages.Notification.RollCallNotificationSettingsPage => "S_RollCall",
            SettingsPages.Notification.QuickDrawNotificationSettingsPage => "S_QuickDraw",
            SettingsPages.Picking.DefaultDrawSettingsPage or SettingsPages.Picking.QuickDrawSettingsPage => "MusicSettingsExpander",
            _ => null
        };
        var scope = shared is null ? null : pageRoot.FindControl<Control>(shared);
        return scope?.FindControl<Control>(controlId) ?? pageRoot.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Name == controlId);
    }

    private static FASettingsExpander? FindSettingsExpander(Control? control) =>
        control switch
        {
            null => null,
            FASettingsExpander expander => expander,
            _ => control.GetVisualAncestors().OfType<FASettingsExpander>().FirstOrDefault()
        };

    private void ClearSearch()
    {
        SearchBox.IsDropDownOpen = false;
        ViewModel.SelectedSettings = null;
        ViewModel.SearchText = string.Empty;
    }

    public void HighlightControl(Control? target, TimeSpan? duration = null)
    {
        // Powered By DeepSeek V4

        RemoveHighlight();
        if (target == null) return;

        var controlRoot = FindControlRootPanel(target);
        if (controlRoot is not Panel panel) return;

        var overlay = panel.FindControl<Canvas>(@"__highlightOverlay");
        if (overlay == null)
        {
            overlay = new Canvas
            {
                Name = @"__highlightOverlay",
                ZIndex = 1000,
                IsHitTestVisible = false
            };
            panel.Children.Add(overlay);
        }

        var transform = target.TransformToVisual(overlay);
        if (transform == null) return;
        var position = transform.Value.Transform(new Point(0, 0));

        var color = IAppHost.GetService<MainConfigHandler>().Data.Appearance.ThemeColor;
        var highlight = new Border
        {
            Width = target.Bounds.Width,
            Height = target.Bounds.Height,
            Background = new SolidColorBrush(Color.FromArgb(32, color.R, color.G, color.B)),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(4),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false
        };

        Canvas.SetLeft(highlight, position.X);
        Canvas.SetTop(highlight, position.Y);
        overlay.Children.Add(highlight);
        _currentHighlight = highlight;

        void OnLayoutUpdated(object? s, EventArgs e)
        {
            if (target == null || highlight == null) return;

            var newTransform = target.TransformToVisual(overlay);
            if (newTransform == null) return;
            var newPos = newTransform.Value.Transform(new Point(0, 0));

            Canvas.SetLeft(highlight, newPos.X);
            Canvas.SetTop(highlight, newPos.Y);
            highlight.Width = target.Bounds.Width;
            highlight.Height = target.Bounds.Height;
        }

        target.LayoutUpdated += OnLayoutUpdated;

        if (duration.HasValue)
        {
            var timer = new System.Timers.Timer(duration.Value.TotalMilliseconds) { AutoReset = false };
            timer.Elapsed += (_, _) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_currentHighlight == highlight)
                        RemoveHighlight();
                });
            };
            timer.Start();
        }

        _highlightCleanup = () =>
        {
            target.LayoutUpdated -= OnLayoutUpdated;
            overlay.Children.Remove(highlight);
        };
    }

    private void RemoveHighlight()
    {
        _highlightCleanup?.Invoke();
        _currentHighlight = null;
    }

    private static Control? FindControlRootPanel(Control control)
    {
        var parent = control.Parent;
        while (parent != null)
        {
            if (parent is Panel panel)
                return panel;
            parent = parent.Parent;
        }

        return control.GetVisualParent() as Control;
    }

    #endregion

    #region Lifecycle

    internal bool HasPendingInteraction => ShortcutSettingsView.Current is not null ||
        ViewModel.IsDrawerOpen || IsAccountBusy || _pendingTransfers > 0 ||
        NavigationFrame.Content is SettingsPages.Notification.VoiceSettingsPage { IsBatchRunning: true }
            or SettingsPages.General.StorageSettingsPage { IsIdle: false }
            or SettingsPages.General.ControlSettingsPage { ViewModel.IsAccountBusy: true }
            or SettingsPages.General.ControlSettingsPage { ViewModel.IsEnrolling: true };

    // 系统文件选择器会让设置窗口失焦，且不一定出现在 Avalonia 的 OwnedWindows 中。
    private IDisposable TrackDataTransfer()
    {
        _pendingTransfers++;
        return System.Reactive.Disposables.Disposable.Create(() => _pendingTransfers--);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedPageInfo is null)
            SelectNavigationItemById(_isMobile ? MobilePageIds.Settings : DefaultDesktopPageId);

        if (Content is not Control element || _isAdornerAdded) return;

        var layer = AdornerLayer.GetAdornerLayer(element);
        var appToastAdorner = _appToastAdorner = new AppToastAdorner(this);
        layer?.Children.Add(appToastAdorner);
        AdornerLayer.SetAdornedElement(appToastAdorner, this);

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
        ++_navigationRevision;
        IAppHost.TryGetService<MainConfigHandler>()?.TrySave();
    }

    private static void RefreshMobileDrawSessions()
    {
        IAppHost.TryGetService<RollCallPageViewModel>()?.RefreshAfterProfileChange();
        IAppHost.TryGetService<LotteryPageViewModel>()?.RefreshAfterProfileChange();
    }

    #endregion

    #region Drawer

    public void OpenDrawer(object content)
    {
        if (ViewModel.IsDrawerOpen && !ReferenceEquals(ViewModel.DrawerContent, content))
            _ = NotifyDrawerClosedAsync(ViewModel.DrawerContent);
        ViewModel.DrawerContent = content;
        ViewModel.IsDrawerOpen = true;
    }

    public void CloseDrawer()
    {
        ViewModel.IsDrawerOpen = false;
    }

    private void ViewModel_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.IsDrawerOpen) && !ViewModel.IsDrawerOpen)
            _ = NotifyDrawerClosedAsync(ViewModel.DrawerContent);
    }

    private static async Task NotifyDrawerClosedAsync(object? content)
    {
        if (content is IDrawerCloseAware closeAware)
            await closeAware.OnDrawerClosedAsync();
    }

    #endregion

    #region Restart App

    public void RequestRestartApp()
    {
        ViewModel.IsRequestedRestart = true;
        _ = ShowRestartDialog();
    }

    /// <summary>
    ///     Follow-up an operation that replaced persisted data needs: the desktop restart dialog,
    ///     because only a desktop head can relaunch its own process, or a mobile view-tree reload,
    ///     because the mobile host must show the restored configuration without restarting.
    /// </summary>
    public void RequestRestartOrMobileReload()
    {
        if (App.IsDesktop)
        {
            RequestRestartApp();
            return;
        }

        if (IAppHost.TryGetService<IMobileRootViewReloader>() is { } reloader)
            _ = reloader.ReloadAsync();
    }

    private async Task ShowRestartDialog()
    {
        if (_isPreviewMode || _isShowingRestartDialog) return;
        _isShowingRestartDialog = true;
        try
        {
            await PromptForRestartAsync(this);
        }
        finally
        {
            _isShowingRestartDialog = false;
        }
    }

    internal static async Task PromptForRestartAsync(Control owner, string? description = null)
    {
        var r = await new FAContentDialog
        {
            Title = Langs.SettingsView.Resources.M_NeedsRestarting,
            Content = description ?? Langs.SettingsView.Resources.M_NeedsRestarting_D,
            PrimaryButtonText = Langs.SettingsView.Resources.M_NeedsRestarting_Primary,
            CloseButtonText = Langs.SettingsView.Resources.M_NeedsRestarting_Close,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(owner));

        if (r != FAContentDialogResult.Primary || owner is SettingsView { _isPreviewMode: true })
            return;

        await IAppHost.GetService<ISecurityService>().AuthorizeAsync(
            SecurityOperation.RestartApplication,
            () =>
            {
                App.Current.Restart();
                return Task.CompletedTask;
            });
    }

    private void ButtonRestartApp_OnClick(object? sender, RoutedEventArgs e)
    {
        _ = ShowRestartDialog();
    }

    private void LogViewerMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        SelectNavigationItemById("settings.logs");
    }

    private void OpenLogDirectoryMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenDirectory(FileLoggerProvider.LogDirectory);
    }

    private void OpenDataDirectoryMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenDirectory(Utils.DataRoot);
    }

    private void OpenAppDirectoryMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        OpenDirectory(Utils.PackageRoot);
    }

    internal void OpenDirectory(string path)
    {
        if (!ExternalLauncher.TryOpenPath(path))
            this.ShowErrorToast(GetResource("M_OpenDirectoryFailed"));
    }

    private async void ExportDiagnosticDataMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!CanTransferData())
            return;
        using var transfer = TrackDataTransfer();
        var includeExtendedData = await ConfirmDiagnosticExportAsync();
        if (includeExtendedData is null)
            return;
        var path = await PickSavePathAsync(
            GetResource("C_ExportDiagnosticDataFileTitle"),
            $"SecRandom_diagnostic_{DateTime.UtcNow:yyyyMMdd_HHmmss}.zip",
            "zip",
            GetResource("C_ZipFileType"));
        if (path is null)
            return;

        try
        {
            await ImportExportService.ExportDiagnosticAsync(path, includeExtendedData.Value);
            this.ShowSuccessToast(string.Format(GetResource("M_ExportSuccess"), Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "导出诊断数据失败。");
            this.ShowErrorToast(GetResource("M_ExportFailed"));
        }
    }

    private async void ExportSettingsMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!CanTransferData())
            return;
        using var transfer = TrackDataTransfer();
        var path = await PickSavePathAsync(
            GetResource("C_ExportSettingsFileTitle"),
            $"SecRandom_{GlobalConstants.Version}_settings.json",
            "json",
            GetResource("C_JsonFileType"));
        if (path is null)
            return;

        try
        {
            await ImportExportService.ExportSettingsAsync(path);
            this.ShowSuccessToast(string.Format(GetResource("M_ExportSuccess"), Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "导出设置失败。");
            this.ShowErrorToast(GetResource("M_ExportFailed"));
        }
    }

    private async void TransferMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!CanTransferData() || sender is not MenuItem { Tag: string tag })
            return;

        var parts = tag.Split(':');
        if (parts.Length != 3)
            return;

        var contentType = parts[0] switch
        {
            "settings" => SyncTransferContentType.Settings,
            "all-data" => SyncTransferContentType.AllData,
            _ => throw new InvalidOperationException("Unknown transfer content type.")
        };

        if (parts[2] == "file")
        {
            if (contentType == SyncTransferContentType.Settings)
            {
                if (parts[1] == "export")
                    ExportSettingsMenuItem_OnClick(sender, e);
                else if (parts[1] == "import")
                    ImportSettingsMenuItem_OnClick(sender, e);
            }
            else if (parts[1] == "export")
                ExportAllDataMenuItem_OnClick(sender, e);
            else if (parts[1] == "import")
                ImportAllDataMenuItem_OnClick(sender, e);
            return;
        }

        var mode = parts[2] switch
        {
            "quick" => RosterCloudTransferMode.QuickQr,
            "offline" => RosterCloudTransferMode.OfflineQr,
            "session" => RosterCloudTransferMode.SessionCode,
            _ => throw new InvalidOperationException("Unknown transfer mode.")
        };

        if (parts[1] == "export")
            await OpenTransferExportAsync(contentType, mode);
        else if (parts[1] == "import")
            OpenTransferImport(contentType, mode);
    }

    private async Task OpenTransferExportAsync(SyncTransferContentType contentType, RosterCloudTransferMode mode)
    {
        using var transfer = TrackDataTransfer();
        try
        {
            var package = await CreateTransferPackageAsync(contentType);
            OpenDrawer(new SettingsTransferExportView(package, mode, GetResource));
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "Unable to prepare a settings transfer export.");
            this.ShowErrorToast(string.Format(GetResource("M_TransferFailed"), exception.Message));
        }
    }

    private void OpenTransferImport(SyncTransferContentType contentType, RosterCloudTransferMode mode)
    {
        OpenDrawer(new SettingsTransferImportView(contentType, mode,
            package => ImportTransferredPackageAsync(contentType, package), GetResource));
    }

    private async Task<SyncTransferPackage> CreateTransferPackageAsync(SyncTransferContentType contentType)
    {
        var extension = contentType == SyncTransferContentType.Settings ? "json" : "zip";
        var fileName = contentType == SyncTransferContentType.Settings
            ? $"SecRandom_{GlobalConstants.Version}_settings.json"
            : $"SecRandom_{GlobalConstants.Version}_all_data.zip";
        var temporaryPath = Path.Combine(Path.GetTempPath(), $"secrandom-transfer-{Guid.NewGuid():N}.{extension}");
        try
        {
            if (contentType == SyncTransferContentType.Settings)
                await ImportExportService.ExportSettingsAsync(temporaryPath);
            else
                await ImportExportService.ExportAllDataAsync(temporaryPath);

            var size = new FileInfo(temporaryPath).Length;
            SyncTransferLimits.EnsurePayloadSize(size, "export file");
            return new SyncTransferPackage(contentType, fileName, await File.ReadAllBytesAsync(temporaryPath));
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private async Task<bool> ImportTransferredPackageAsync(SyncTransferContentType expectedContentType,
        SyncTransferPackage package)
    {
        if (package.ContentType != expectedContentType)
        {
            this.ShowErrorToast(GetResource("M_TransferWrongContent"));
            return false;
        }

        using var transfer = TrackDataTransfer();
        SyncTransferLimits.EnsurePayloadSize(package.Content.LongLength, "import file");
        var extension = expectedContentType == SyncTransferContentType.Settings ? "json" : "zip";
        var temporaryPath = Path.Combine(Path.GetTempPath(), $"secrandom-transfer-import-{Guid.NewGuid():N}.{extension}");
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, package.Content);
            var inspection = expectedContentType == SyncTransferContentType.Settings
                ? await ImportExportService.InspectSettingsAsync(temporaryPath)
                : await ImportExportService.InspectAllDataAsync(temporaryPath);
            if (!inspection.IsSupportedV3)
            {
                await ShowUnsupportedImportAsync(inspection);
                return false;
            }

            var confirmation = expectedContentType == SyncTransferContentType.Settings
                ? GetResource("M_ImportSettingsContent")
                : GetResource("M_ImportAllDataContent");
            if (!await ConfirmImportAsync(BuildImportConfirmation(confirmation, inspection)))
                return false;

            var result = expectedContentType == SyncTransferContentType.Settings
                ? await ImportExportService.ImportSettingsAsync(temporaryPath)
                : await ImportExportService.ImportAllDataAsync(temporaryPath);
            this.ShowSuccessToast(string.Format(GetResource("M_ImportSuccess"), Path.GetFileName(result.SnapshotPath)));
            RequestRestartApp();
            return true;
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "Unable to import a transferred settings package.");
            await ShowImportFailureAsync(exception);
            return false;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private async void ImportSettingsMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!CanTransferData())
            return;
        using var transfer = TrackDataTransfer();
        var path = await PickOpenPathAsync(
            GetResource("C_ImportSettingsFileTitle"),
            "*.json",
            GetResource("C_JsonFileType"));
        if (path is null)
            return;

        try
        {
            var inspection = await ImportExportService.InspectSettingsAsync(path);
            if (!inspection.IsSupportedV3)
            {
                await ShowUnsupportedImportAsync(inspection);
                return;
            }
            if (!await ConfirmImportAsync(BuildImportConfirmation(GetResource("M_ImportSettingsContent"), inspection)))
                return;
            var result = await ImportExportService.ImportSettingsAsync(path);
            this.ShowSuccessToast(string.Format(GetResource("M_ImportSuccess"), Path.GetFileName(result.SnapshotPath)));
            RequestRestartApp();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "导入设置失败。");
            await ShowImportFailureAsync(ex);
        }
    }

    private async void ExportAllDataMenuItem_OnClick(object? sender, RoutedEventArgs e) => await ExportAllDataAsync();

    internal async Task ExportAllDataAsync()
    {
        if (!CanTransferData())
            return;
        using var transfer = TrackDataTransfer();
        var path = await PickSavePathAsync(
            GetResource("C_ExportAllDataFileTitle"),
            $"SecRandom_{GlobalConstants.Version}_all_data.zip",
            "zip",
            GetResource("C_ZipFileType"));
        if (path is null)
            return;

        try
        {
            await ImportExportService.ExportAllDataAsync(path);
            this.ShowSuccessToast(string.Format(GetResource("M_ExportSuccess"), Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "导出全部数据失败。");
            this.ShowErrorToast(GetResource("M_ExportFailed"));
        }
    }

    private async void ImportAllDataMenuItem_OnClick(object? sender, RoutedEventArgs e) => await ImportAllDataAsync();

    internal async Task ImportAllDataAsync()
    {
        if (!CanTransferData())
            return;
        using var transfer = TrackDataTransfer();
        var path = await PickOpenPathAsync(
            GetResource("C_ImportAllDataFileTitle"),
            "*.zip",
            GetResource("C_ZipFileType"));
        if (path is null)
            return;

        try
        {
            var inspection = await ImportExportService.InspectAllDataAsync(path);
            if (!inspection.IsSupportedV3)
            {
                await ShowUnsupportedImportAsync(inspection);
                return;
            }
            if (!await ConfirmImportAsync(BuildImportConfirmation(GetResource("M_ImportAllDataContent"), inspection)))
                return;
            var result = await ImportExportService.ImportAllDataAsync(path);
            this.ShowSuccessToast(string.Format(GetResource("M_ImportSuccess"), Path.GetFileName(result.SnapshotPath)));
            RequestRestartApp();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "导入全部数据失败。");
            await ShowImportFailureAsync(ex);
        }
    }

    private async Task<string?> PickSavePathAsync(string title, string suggestedFileName, string extension, string fileType)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return null;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(fileType) { Patterns = [$"*.{extension}"] }]
        });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickOpenPathAsync(string title, string pattern, string fileType)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return null;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(fileType) { Patterns = [pattern] }]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<bool> ConfirmImportAsync(string content)
    {
        var result = await new FAContentDialog
        {
            Title = GetResource("M_ImportTitle"),
            Content = content,
            PrimaryButtonText = GetResource("C_Import"),
            CloseButtonText = GetResource("C_Cancel"),
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        return result == FAContentDialogResult.Primary;
    }

    private async Task ShowUnsupportedImportAsync(ImportInspection inspection)
    {
        var detectedVersion = string.IsNullOrWhiteSpace(inspection.ProducerVersion)
            ? GetResource("M_ImportUnsupportedUnknownVersion")
            : inspection.ProducerVersion;
        var details = inspection.Warnings.Count == 0
            ? GetResource("M_ImportUnsupportedContent")
            : string.Join(Environment.NewLine, inspection.Warnings);
        await new FAContentDialog
        {
            Title = GetResource("M_ImportUnsupportedTitle"),
            Content = string.Format(GetResource("M_ImportUnsupportedVersion"), detectedVersion, details),
            CloseButtonText = GetResource("C_Close"),
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
    }

    private async Task ShowImportFailureAsync(Exception exception)
    {
        await new FAContentDialog
        {
            Title = GetResource("M_ImportFailed"),
            Content = exception.Message,
            CloseButtonText = GetResource("C_Close"),
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
    }

    private async Task<bool?> ConfirmDiagnosticExportAsync()
    {
        var result = await new FAContentDialog
        {
            Title = GetResource("M_DiagnosticExportTitle"),
            Content = GetResource("M_DiagnosticExportContent"),
            PrimaryButtonText = GetResource("C_DiagnosticStandard"),
            SecondaryButtonText = GetResource("C_DiagnosticExtended"),
            CloseButtonText = GetResource("C_Cancel"),
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result switch
        {
            FAContentDialogResult.Primary => false,
            FAContentDialogResult.Secondary => true,
            _ => null
        };
    }

    private static string BuildImportConfirmation(string content, ImportInspection inspection)
    {
        var warningText = inspection.Warnings.Count == 0 ? string.Empty : $"\n\n{string.Join(Environment.NewLine, inspection.Warnings)}";
        return $"{content}\n\n来源版本：{inspection.ProducerVersion}\n将处理 {inspection.FileCount} 个文件。导入前会自动创建恢复快照，快照失败将取消导入。安全凭据不会导入。{warningText}";
    }

    private bool CanTransferData()
    {
        return true;
    }

    private static string GetResource(string key)
    {
        return Langs.SettingsView.Resources.ResourceManager.GetString(key) ?? key;
    }

    #endregion

    #region Navigation

    private void BuildNavigationMenuItems()
    {
        ViewModel.NavigationViewItems.Clear();
        ViewModel.NavigationViewFooterItems.Clear();
        ViewModel.FlattenNavigationItems.Clear();

        // 简洁模式下先过滤页面集合：分组头由子项决定，过滤后没有子项的分组会自然消失。
        var settingsPages = IsSimpleMode
            ? SimpleModePolicy.FilterSettingsPages(PagesRegistryService.SettingsItems, info => info.Id).ToList()
            : PagesRegistryService.SettingsItems.ToList();

        // 简洁模式不显示分组收纳，白名单页面直接平铺列出。
        var useFlatItems = IsSimpleMode;

        ViewModel.NavigationViewItems
            .AddRange(useFlatItems
                ? settingsPages
                    .Where(info => info.Location == PageLocation.Top)
                    .ToFlatNavigationViewItems(ViewModel.FlattenNavigationItems)
                : settingsPages
                    .Where(info => info.Location == PageLocation.Top)
                    .ToNavigationViewItems(ViewModel.FlattenNavigationItems));

        ViewModel.NavigationViewFooterItems
            .AddRange(useFlatItems
                ? settingsPages
                    .Where(info => info.Location == PageLocation.Bottom)
                    .ToFlatNavigationViewItems(ViewModel.FlattenNavigationItems)
                : settingsPages
                    .Where(info => info.Location == PageLocation.Bottom)
                    .ToNavigationViewItems(ViewModel.FlattenNavigationItems));
    }

    private const string ControlPageId = "settings.general.control";
    private int _navigationRevision;

    // 隐藏到后台时设置视图仍会驻留，不能在下次显示窗口时直接恢复受保护的页面。
    internal void OnHiddenForBackground()
    {
        ++_navigationRevision;
        CloseShortcutSettings();
        if (ViewModel.SelectedPageInfo?.Id != ControlPageId) return;
        if (IAppHost.TryGetService<ISecurityService>()?.RequiresVerification(SecurityOperation.OpenControlSettings) == false)
            return;
        SelectNavigationItemById(DefaultDesktopPageId, isBack: true);
    }

    private async Task<bool> CoreNavigateAsync(PageInfo info, bool isBack = false, bool updateNavigationSelection = true)
    {
        if (info.Id == ShortcutSettingsView.Id)
            return await OpenShortcutSettingsAsync();

        var revision = ++_navigationRevision;
        if (ViewModel.SelectedPageInfo?.Id == info.Id) return true;

        if (info.Id == ControlPageId)
        {
            var allowed = false;
            try
            {
                allowed = await IAppHost.GetService<ISecurityService>().AuthorizeAsync(
                    SecurityOperation.OpenControlSettings, () => Task.CompletedTask);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to authorize control settings navigation");
            }
            if (revision != _navigationRevision) return false;
            if (!allowed)
            {
                ViewModel.SelectedNavigationViewItem = ViewModel.FlattenNavigationItems
                    .FirstOrDefault(item => Equals(item.Tag, ViewModel.SelectedPageInfo));
                return false;
            }
        }

        if (ViewModel.SelectedPageInfo != null && !isBack)
        {
            ViewModel.NavigationHistory.Add(ViewModel.SelectedPageInfo.Id);
            ViewModel.CanGoBack = true;
        }

        try
        {
            var item = ViewModel.FlattenNavigationItems.FirstOrDefault(item => Equals(item.Tag, info));
            ViewModel.FrameContent = null;
            if (updateNavigationSelection)
                ViewModel.SelectedNavigationViewItem = item;
            ViewModel.SelectedPageInfo = info;
            UiMotion.NavigateFromObject(NavigationFrame, info);
        }
        catch (Exception e)
        {
            _logger?.LogError(e, "Failed navigating to page {PageId}", info.Id);
            UiMotion.NavigateFromObject(NavigationFrame, e);
        }

        CloseDrawer();
        if (!_isMobile)
        {
            var guide = IAppHost.TryGetService<SecRandom.Services.Guide.GuideService>();
            guide?.NotifySettingsPageChanged(info.Id);
            // 首次进入某个设置板块时自动播放对应引导章节（未完成且未全局禁用时）
            guide?.BeginGuideForSettingsPage(info.Id);
        }
        return true;
    }

    private async Task<bool> OpenShortcutSettingsAsync()
    {
        if (_isMobile || _isPreviewMode || IsSimpleMode || IsClosed) return false;
        try
        {
            var handle = await IAppHost.GetService<IViewEngine>().ShowAsync(ShortcutSettingsView.Id,
                new ViewShowOptions { ActivationPreference = ViewActivationPreference.NewHost });
            if (!_isPreviewMode && !IsClosed && !IsSimpleMode && IsEffectivelyVisible) return true;
            await handle.CloseAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to open shortcut settings");
        }
        return false;
    }

    private static void CloseShortcutSettings()
    {
        if (ShortcutSettingsView.Current is { } shortcuts)
            _ = shortcuts.CloseAsync();
    }

    public void SelectNavigationItemById(string id, bool isBack = false) =>
        _ = SelectNavigationItemByIdAsync(id, isBack);

    private Task<bool> SelectNavigationItemByIdAsync(string id, bool isBack = false)
    {
        if (IsSimpleMode && !SimpleModePolicy.IsSettingsPageAllowed(id))
            id = SimpleModePolicy.DefaultSettingsPageId;

        var info = PagesRegistryService.SettingsItems.FirstOrDefault(info => info.Id == id);

        return info is null ? Task.FromResult(false) : CoreNavigateAsync(info, isBack);
    }

    public void ShowDebugNavigationItem()
    {
        var debugPage = PagesRegistryService.SettingsItems.FirstOrDefault(info => info.Id == "settings.debug");
        if (debugPage is null || !debugPage.IsHide)
            return;

        debugPage.IsHide = false;
        var debugSeparator = PagesRegistryService.SettingsItems
            .TakeWhile(info => info != debugPage)
            .LastOrDefault(info => info.IsSeparator && info.Location == PageLocation.Bottom);
        if (debugSeparator is not null)
            debugSeparator.IsHide = false;
        BuildNavigationMenuItems();
    }

    public void HideDebugNavigationItem()
    {
        var debugPage = PagesRegistryService.SettingsItems.FirstOrDefault(info => info.Id == "settings.debug");
        if (debugPage is null || debugPage.IsHide)
            return;

        debugPage.IsHide = true;
        var debugSeparator = PagesRegistryService.SettingsItems
            .TakeWhile(info => info != debugPage)
            .LastOrDefault(info => info.IsSeparator && info.Location == PageLocation.Bottom);
        if (debugSeparator is not null)
            debugSeparator.IsHide = true;
        BuildNavigationMenuItems();
    }

    internal void OpenNavigationForGuide() => NavigationView.IsPaneOpen = true;

    public void NavigateToPage(string id)
    {
        ExitPreview();
        if (IsSimpleMode && !SimpleModePolicy.IsSettingsPageAllowed(id))
            id = SimpleModePolicy.DefaultSettingsPageId;

        var info = PagesRegistryService.SettingsItems.FirstOrDefault(item => item.Id == id);
        if (info is not null)
            _ = CoreNavigateAsync(info, updateNavigationSelection: !_isMobile);
    }

    public void NavigateToPreviewPage(string id)
    {
        if (id == ShortcutSettingsView.Id) id = "settings.more";
        if (IsSimpleMode && !SimpleModePolicy.IsSettingsPageAllowed(id))
            id = SimpleModePolicy.DefaultSettingsPageId;

        if (ViewModel.SelectedPageInfo?.Id != id)
        {
            var info = PagesRegistryService.SettingsItems.FirstOrDefault(item => item.Id == id);
            if (info is not null)
                _ = CoreNavigateAsync(info);
        }

        EnterPreview();
    }

    public void EnterPreview()
    {
        _isPreviewMode = true;
        CloseShortcutSettings();
        QueuePreviewPageDisable();
    }

    public void ExitPreview()
    {
        _isPreviewMode = false;
        RestorePreviewControls();
    }

    private void NavigationFrame_OnNavigated(object? sender, FANavigationEventArgs e)
    {
        if (_isPreviewMode)
            QueuePreviewPageDisable();
    }

    private void QueuePreviewPageDisable()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isPreviewMode || NavigationFrame.Content is not Control page)
                return;

            RestorePreviewControls();
            if (!_isMobile && ViewModel.SelectedPageInfo?.Id == "settings.about")
                return;

            Control[] targets = page is UserControl userControl
                && userControl.Content is ScrollViewer scrollViewer
                && scrollViewer.Content is Control content
                ? [content]
                : [page];
            foreach (var target in targets)
            {
                _previewDisabledControls.Add((target, target.IsEnabled));
                target.IsEnabled = false;
            }
        }, DispatcherPriority.Render);
    }

    private void RestorePreviewControls()
    {
        foreach (var (control, isEnabled) in _previewDisabledControls)
            control.IsEnabled = isEnabled;
        _previewDisabledControls.Clear();
    }

    private void TogglePaneButton_OnClick(object? sender, RoutedEventArgs e)
    {
        NavigationView.IsPaneOpen = !NavigationView.IsPaneOpen;
    }

    private async void BackButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var history = ViewModel.NavigationHistory;
        if (history.Any())
        {
            var item = history.Last();
            if (await SelectNavigationItemByIdAsync(item, true) && history.LastOrDefault() == item)
                history.RemoveAt(history.Count - 1);
        }

        if (!history.Any()) ViewModel.CanGoBack = false;
    }

    private void NavigationView_OnItemInvoked(object? sender, FANavigationViewItemInvokedEventArgs e)
    {
        PageInfo? info = null;

        if (e.InvokedItemContainer is FANavigationViewItem { Tag: PageInfo containerInfo })
            info = containerInfo;
        else if (e.InvokedItem is PageInfo invokedInfo)
            info = invokedInfo;

        if (info != null) _ = CoreNavigateAsync(info);
    }

    public Control? GetPage(Type srcType)
    {
        return Activator.CreateInstance(srcType) as Control;
    }

    public Control? GetPageFromObject(object target)
    {
        if (target is Exception exception)
        {
            return new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(8),
                Children =
                {
                    new FluentIcon
                    {
                        Glyph = FluentIcons.ErrorCircleFilled,
                        FontSize = 48
                    },
                    new TextBlock
                    {
                        Text = Langs.SettingsView.Resources.M_NavigateFailed,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBox
                    {
                        IsReadOnly = true,
                        Text = exception.ToString(),
                    }
                }
            };
        }
        
        if (target is not PageInfo info) return null;

        var page = IAppHost.Host!.Services.GetKeyedService<UserControl>(info.Id);
        if (page == null)
            // 如果页面未注册，返回一个占位符控件
            return new TextBlock { Text = string.Format(Langs.SettingsView.Resources.M_PageNotFound, info.Id) };

        return page;
    }

    #endregion
}
