using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using SecRandom.Services.Security;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Archive;
using SecRandom.Core.Services.Profiles;
using SecRandom.Helpers;
using SecRandom.Services.FirstRun;
using SecRandom.Services.ImportExport;
using SecRandom.Shared.Abstraction;
using SecRandom.ViewModels;
using SecRandom.Views.SettingsPages.ListManagement;
using LR = SecRandom.Langs.FirstRunOobe.Resources;

namespace SecRandom.Views;

public partial class FirstRunOobeWindow : FAAppWindow
{
    private bool _canClose;
    private bool _isDevelopmentAdornerAdded;
    private bool _isLanguageSelectionReady;
    private bool _refreshLanguageWhenDrawerCloses;

    public FirstRunOobeWindow()
    {
        DataContext = this;
        InitializeComponent();
        
        TitleBar.Height = 32;
        TitleBar.ExtendsContentIntoTitleBar = true;
        
        // 覆盖标题栏按钮颜色
        TitleBar.ButtonHoverBackgroundColor = Color.FromArgb(23, 0, 0, 0);
        TitleBar.ButtonPressedBackgroundColor = Color.FromArgb(52, 0, 0, 0);
        TitleBar.ButtonInactiveForegroundColor = Colors.Gray;

        Loaded += OnLoaded;
        Closed += WindowOnClosed;
        Opened += WindowOnOpened;
        ImportDrawerHost.PropertyChanged += ImportDrawerHost_OnPropertyChanged;
    }

    public FirstRunOobeViewModel ViewModel { get; } = IAppHost.GetService<FirstRunOobeViewModel>();
    public bool IsCompleted { get; private set; }
    public bool IsReplacingForLanguageChange { get; private set; }

    /// <summary>
    ///     是否为调试页发起的"重播"实例。重播时窗口只是叠在已运行的应用上，
    ///     关闭窗口只关掉引导自身，既不弹退出确认，也绝不能调用 <c>App.Stop()</c>。
    /// </summary>
    public bool IsReplay { get; init; }
    public event EventHandler? Completed;
    public event EventHandler? LanguageChanged;
    private IImportExportService ImportExportService { get; } = IAppHost.GetService<IImportExportService>();
    public bool IsHostWindows => OperatingSystem.IsWindows();

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (App.IsMicaSupported && UiMotion.UseWindowCompositionEffects)
        {
            TransparencyLevelHint = [WindowTransparencyLevel.Mica];
            Background = Brushes.Transparent;
        }
    }

    private void WindowOnOpened(object? sender, EventArgs e)
    {
        _isLanguageSelectionReady = true;

        if (!GlobalConstants.IsDevelopment || _isDevelopmentAdornerAdded || Content is not Control element)
            return;

        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer is null)
            return;

        var adorner = new DevelopmentBuildAdorner();
        layer.Children.Add(adorner);
        AdornerLayer.SetAdornedElement(adorner, this);
        _isDevelopmentAdornerAdded = true;
    }

    private void Previous_OnClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.Previous();
    }

    private void Start_OnClick(object? sender, RoutedEventArgs e)
    {
        _ = AdvanceAsync();
    }

    /// <summary>
    ///     欢迎页上的「跳过」：不逐页配置，直接结束引导进入应用。
    /// </summary>
    /// <remarks>
    ///     跳过必须走 <see cref="FirstRunOobeViewModel.SkipAsync" />，它会落盘条款版本与
    ///     <c>GuideCompleted</c>；否则下次启动 <c>FirstRunOobeService.IsRequired()</c> 仍然为真，
    ///     整个流程会原样再弹一遍。跳过不写桌面集成（开机启动 / URL 协议），
    ///     免得用户没点过任何开关却已经改了开机启动项。
    /// </remarks>
    private async void Skip_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ViewModel.SkipAsync())
            return;

        IsCompleted = true;
        Completed?.Invoke(this, EventArgs.Empty);
        _canClose = true;
        Close();
    }

    /// <summary>
    ///     欢迎页上的条款入口：条款正文只放在官网，这里直接打开政策页，
    ///     三份文档（隐私政策 / GNU GPLv3 说明 / 可验证抽取须知）由页面内的切换控件选择，
    ///     应用里不再内嵌条款正文、也不再单独占一页。
    /// </summary>
    private void WelcomePolicy_OnClick(object? sender, RoutedEventArgs e)
    {
        var url = PolicyLinks.ResolvePage();
        if (IAppHost.GetService<Services.Desktop.IExternalLauncher>().TryOpenUri(url))
            return;

        _ = ShowDialogAsync(LR.M_OpenPolicyFailed, url);
    }

    private void Next_OnClick(object? sender, RoutedEventArgs e)
    {
        _ = AdvanceAsync();
    }

    /// <summary>
    ///     欢迎页的「开始」和底栏的「下一步/完成」是同一条推进路径：
    ///     欢迎页按下即视为已阅读并同意合并后的条款，进入第一步；走到最后一页则确认并关闭。
    /// </summary>
    private async Task AdvanceAsync()
    {
        if (!ViewModel.IsFinalStep)
        {
            ViewModel.Next();
            return;
        }

        if (!await ViewModel.FinishAsync())
            return;

        IsCompleted = true;
        Completed?.Invoke(this, EventArgs.Empty);
        _canClose = true;
        Close();
    }

    private void Language_OnChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isLanguageSelectionReady)
            return;

        if (sender is not ComboBox { SelectedIndex: >= 0 } selector ||
            !ViewModel.SetLanguage((LanguageMode)selector.SelectedIndex))
            return;

        var culture = ViewModel.Basic.Language switch
        {
            LanguageMode.ChineseSimplified => "zh-Hans",
            LanguageMode.English => "en-US",
            LanguageMode.Japanese => "ja-JP",
            _ => "zh-Hans"
        };

        App.InitializeLanguages(new CultureInfo(culture));
        ViewModel.RefreshLocalizedText();
        if (ImportDrawerHost.IsDrawerOpen)
        {
            _refreshLanguageWhenDrawerCloses = true;
            return;
        }

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CloseForLanguageChange()
    {
        IsReplacingForLanguageChange = true;
        _canClose = true;
        Close();
    }

    private void OpenLink_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string url })
            return;

        IAppHost.GetService<Services.Desktop.IExternalLauncher>().TryOpenUri(url);
    }

    private void ImportRoster_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedRoster is not { } roster) return;

        // 同名旧名单可以共存。打开抽屉时固定目标，确认和保存都沿用该键，不从显示文本推断。
        var key = roster.Key;
        OpenImportDrawer(key.IsPrize
            ? new LotteryListImportView(key.Name, rows =>
                _ = ImportRosterAsync(roster, rows.Count, () => ViewModel.DataSetup.Replace(key, rows)))
            : new RollCallListImportView(key.Name, rows =>
                _ = ImportRosterAsync(roster, rows.Count, () => ViewModel.DataSetup.Replace(key, rows))));
    }

    private void RefreshLists_OnClick(object? sender, RoutedEventArgs e) => ViewModel.RefreshRosters();

    private async void AddList_OnClick(object? sender, RoutedEventArgs e)
    {
        var lists = ViewModel.Rosters.Select(item => item.Key).ToArray();
        var names = lists.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = LR.C_DefaultListName;
        for (var suffix = 2; names.Contains(name); suffix++)
            name = $"{LR.C_DefaultListName} {suffix}";

        var draft = await RosterRuleEditor.ShowAsync(this, null, name, lists, IAppHost.GetService<RosterRuleService>());
        if (draft is not { } list) return;
        if (!ViewModel.DataSetup.Create(list.Key, list.Rules))
        {
            await ShowDialogAsync(LR.C_ListNameTitle, LR.M_ListNameExists);
            return;
        }
        ViewModel.RefreshRosters(list.Key);
    }

    private async void RenameList_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedRoster is not { } roster) return;
        var key = roster.Key;
        var input = new TextBox { Text = key.Name, PlaceholderText = LR.C_ListNamePlaceholder, MinWidth = 320 };
        var result = await new FAContentDialog
        {
            Title = LR.C_RenameListTitle,
            Content = input,
            PrimaryButtonText = LR.C_RenameList,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(this);
        if (result != FAContentDialogResult.Primary) return;

        var name = input.Text?.Trim() ?? string.Empty;
        if (name == key.Name) return;
        if (!RosterSelection.IsUsable(name) || !ProfileConfigBase.IsValidProfileName(name))
        {
            await ShowDialogAsync(LR.C_ListNameTitle, name.Length == 0 ? LR.M_ListNameEmpty : LR.M_ListNameInvalid);
            return;
        }
        if (ViewModel.Rosters.Any(item => item.Key != key && string.Equals(item.Key.Name, name, StringComparison.OrdinalIgnoreCase)) ||
            !ViewModel.DataSetup.Rename(key, name))
        {
            await ShowDialogAsync(LR.C_ListNameTitle, LR.M_ListNameExists);
            return;
        }
        ViewModel.RefreshRosters(key with { Name = name });
    }

    private async void DeleteList_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedRoster is not { } roster || !await ConfirmDeleteListAsync(roster.Label)) return;
        if (!await IAppHost.GetService<ISecurityService>().AuthorizeAsync(
                [SecurityOperation.ClearHistory, SecurityOperation.ClearOverview], () => System.Threading.Tasks.Task.CompletedTask)) return;
        if (!ViewModel.DataSetup.Delete(roster.Key))
            await ShowDialogAsync(LR.C_DeleteListTitle, LR.M_ListUnavailable);
        ViewModel.RefreshRosters();
    }

    private async Task<bool> ConfirmDeleteListAsync(string listName)
    {
        // 名单可以全部删除，这里不再设置"至少保留一份"的拦截。
        var result = await new FAContentDialog
        {
            Title = LR.C_DeleteListTitle,
            Content = string.Format(LR.M_DeleteListContent, listName),
            PrimaryButtonText = LR.C_DeleteList,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(this);
        return result == FAContentDialogResult.Primary;
    }

    private async Task ImportRosterAsync(RosterChoice roster, int count, Func<bool> replace)
    {
        var currentCount = ViewModel.DataSetup.GetCount(roster.Key);
        if (currentCount is null)
        {
            await ShowDialogAsync(LR.M_ImportFailed, LR.M_ListUnavailable);
            return;
        }
        if (!await ConfirmListOverwriteAsync(roster.Label, currentCount.Value, count)) return;
        if (!replace())
        {
            await ShowDialogAsync(LR.M_ImportFailed, LR.M_ListUnavailable);
            return;
        }
        ViewModel.RefreshRosters(roster.Key);
        ViewModel.StatusMessage = string.Format(LR.M_RosterImported, count);
        CloseImportDrawer();
    }

    private async Task<bool> ConfirmListOverwriteAsync(string listName, int currentCount, int importCount)
    {
        if (currentCount == 0)
            return true;

        var result = await new FAContentDialog
        {
            Title = LR.C_OverwriteTitle,
            Content = string.Format(LR.M_OverwriteListContent, listName, currentCount, importCount),
            PrimaryButtonText = LR.C_Overwrite,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(this);
        return result == FAContentDialogResult.Primary;
    }

    private void OpenImportDrawer(Control importView)
    {
        switch (importView)
        {
            case RollCallListImportView rollCallImport:
                rollCallImport.CloseHandler = CloseImportDrawer;
                break;
            case LotteryListImportView lotteryImport:
                lotteryImport.CloseHandler = CloseImportDrawer;
                break;
        }

        ImportDrawerHost.DrawerContent = importView;
        ImportDrawerHost.IsDrawerOpen = true;
    }

    private void CloseImportDrawer()
    {
        ImportDrawerHost.IsDrawerOpen = false;
        ImportDrawerHost.DrawerContent = null;
        if (!_refreshLanguageWhenDrawerCloses)
            return;

        _refreshLanguageWhenDrawerCloses = false;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ImportDrawerHost_OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == DrawerHost.IsDrawerOpenProperty && !ImportDrawerHost.IsDrawerOpen)
            _ = NotifyImportDrawerClosedAsync(ImportDrawerHost.DrawerContent);
    }

    private static async Task NotifyImportDrawerClosedAsync(object? content)
    {
        if (content is IDrawerCloseAware closeAware)
            await closeAware.OnDrawerClosedAsync();
    }

    private async void ImportSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        var path = await PickPathAsync(LR.C_ImportSettingsTitle, "*.json", LR.C_JsonFileType);
        if (path is not null)
            await ImportAsync(path, isAllData: false);
    }

    private async void ImportAllData_OnClick(object? sender, RoutedEventArgs e)
    {
        var path = await PickPathAsync(LR.C_ImportAllDataTitle, "*.zip", LR.C_ZipFileType);
        if (path is not null)
            await ImportAsync(path, isAllData: true);
    }

    private async Task ImportAsync(string path, bool isAllData)
    {
        try
        {
            var inspection = isAllData
                ? await ImportExportService.InspectAllDataAsync(path)
                : await ImportExportService.InspectSettingsAsync(path);
            if (!inspection.IsSupportedV3)
            {
                await ShowDialogAsync(LR.M_UnsupportedImportTitle, BuildUnsupportedMessage(inspection));
                return;
            }

            var confirmed = await new FAContentDialog
            {
                Title = LR.C_ImportTitle,
                Content = string.Format(LR.M_ImportConfirmation, inspection.ProducerVersion, inspection.FileCount),
                PrimaryButtonText = LR.C_Import,
                CloseButtonText = LR.C_Cancel,
                DefaultButton = FAContentDialogButton.Close
            }.ShowAsync(this);
            if (confirmed != FAContentDialogResult.Primary)
                return;

            if (isAllData)
                await ImportExportService.ImportAllDataAsync(path);
            else
                await ImportExportService.ImportSettingsAsync(path);

            ViewModel.RefreshFromConfig();
            ViewModel.StatusMessage = LR.M_ImportCompleted;
        }
        catch (Exception ex)
        {
            await ShowDialogAsync(LR.M_ImportFailed, ex.Message);
        }
    }

    private async Task<string?> PickPathAsync(string title, string pattern, string fileType)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(fileType) { Patterns = [pattern] }]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task ShowDialogAsync(string title, string content)
    {
        await new FAContentDialog
        {
            Title = title,
            Content = content,
            CloseButtonText = LR.C_Close,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(this);
    }

    private static string BuildUnsupportedMessage(ImportInspection inspection)
    {
        var version = string.IsNullOrWhiteSpace(inspection.ProducerVersion) ? LR.M_UnknownVersion : inspection.ProducerVersion;
        var details = inspection.Warnings.Count == 0 ? LR.M_UnsupportedImportDetail : string.Join(Environment.NewLine, inspection.Warnings);
        return string.Format(LR.M_UnsupportedImport, version, details);
    }

    private void Window_OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // 重播模式下关闭引导就只是关闭这个窗口：应用已经在运行，不能被引导退出逻辑带走。
        if (IsReplay)
            return;

        if (_canClose || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            return;

        e.Cancel = true;
        _ = ConfirmExitAsync();
    }

    private void WindowOnClosed(object? sender, EventArgs e)
    {
        Closed -= WindowOnClosed;
        ImportDrawerHost.PropertyChanged -= ImportDrawerHost_OnPropertyChanged;
        _ = NotifyImportDrawerClosedAsync(ImportDrawerHost.DrawerContent);
    }

    private async Task ConfirmExitAsync()
    {
        var result = await new FAContentDialog
        {
            Title = LR.C_ExitTitle,
            Content = LR.C_ExitDescription,
            PrimaryButtonText = LR.C_Exit,
            CloseButtonText = LR.C_ContinueSetup,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(this);
        if (result != FAContentDialogResult.Primary)
            return;

        _canClose = true;
        App.Current.Stop();
        Close();
    }
}
