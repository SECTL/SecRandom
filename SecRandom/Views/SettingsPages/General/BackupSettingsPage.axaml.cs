using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Archive;
using SecRandom.Models;
using SecRandom.Services.Desktop;
using SecRandom.Services.ImportExport;
using SecRandom.Shared;
using SecRandom.ViewModels;
using LR = SecRandom.Langs.SettingsPages.General.Backup.Resources;

namespace SecRandom.Views.SettingsPages.General;

[PageInfo("settings.general.backup", FluentIcons.ArchiveFilled, "settings.general")]
public partial class BackupSettingsPage : UserControl, INotifyPropertyChanged
{
    private const string BackupDirectoryName = "backup";

    private string _backupUsageText = FormatSize(0);
    private bool _isSubscribed;
    private bool _isIncludeOptionsSubscribed;
    private event PropertyChangedEventHandler? NotifyPropertyChanged;
    private readonly ILogger<BackupSettingsPage> _logger =
        IAppHost.GetService<ILogger<BackupSettingsPage>>();
    private readonly IImportExportService _importExportService = IAppHost.GetService<IImportExportService>();
    private readonly IProfileCatalogManager _profileCatalog = IAppHost.GetService<IProfileCatalogManager>();
    private IExternalLauncher ExternalLauncher { get; } = IAppHost.GetService<IExternalLauncher>();

    public BackupSettingsPage()
    {
        Settings = ViewModel.Config.Backup;
        IncludeOptions =
        [
            new(LR.S_Includes_Config, () => Settings.IncludeConfig,
                value => Settings.IncludeConfig = value),
            new(LR.S_Includes_List, () => Settings.IncludeList,
                value => Settings.IncludeList = value),
            new(LR.S_Includes_History, () => Settings.IncludeHistory,
                value => Settings.IncludeHistory = value),
            new(LR.S_Includes_Proofs, () => Settings.IncludeProofs,
                value => Settings.IncludeProofs = value),
            new(LR.S_Includes_Audio, () => Settings.IncludeAudio,
                value => Settings.IncludeAudio = value),
            new(LR.S_Includes_Cses, () => Settings.IncludeCses,
                value => Settings.IncludeCses = value),
            new(LR.S_Includes_Images, () => Settings.IncludeImages,
                value => Settings.IncludeImages = value),
            new(LR.S_Includes_Animations, () => Settings.IncludeAnimations,
                value => Settings.IncludeAnimations = value),
            new(LR.S_Includes_Logs, () => Settings.IncludeLogs,
                value => Settings.IncludeLogs = value)
        ];
        SelectedIncludeOptions = BuildSelectedOptions(IncludeOptions);
        DataContext = this;
        InitializeComponent();
        SubscribeSettings();
        RefreshBackups();
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public BackupConfig Settings { get; }
    public string RosterHistoryHeader => LR.S_RosterHistory;
    public string RosterHistoryDescription => LR.S_RosterHistory_D;
    public string RosterHistoryMaxCountHeader => LR.S_RosterHistory_MaxCount;
    public string RosterHistoryMaxCountDescription => LR.S_RosterHistory_MaxCount_D;
    public string RosterHistoryClearHeader => LR.S_RosterHistory_Clear;
    public string RosterHistoryClearDescription => LR.S_RosterHistory_Clear_D;
    public bool IsAutomaticBackupAvailable => IAppHost.TryGetService<FeatureRuntimeSnapshot>()
        ?.IsEnabled(StartupFeatureCatalog.AutomaticBackup) != false;
    public string BackupCardHeader => IsAutomaticBackupAvailable ? LR.S_AutoBackup : SecRandom.Langs.Common.Resources.Settings_Backup;
    public string BackupCardDescription => IsAutomaticBackupAvailable ? LR.S_AutoBackup_D : string.Empty;

    public ObservableCollection<BackupMetadata> Backups { get; } = [];
    public AvaloniaList<MultiSelectSettingOption> IncludeOptions { get; }
    public AvaloniaList<MultiSelectSettingOption> SelectedIncludeOptions { get; }

    public string AutomaticStatus => AutomaticBackupService.LastError is { } error
        ? $"{LR.M_BackupFailed} {error}" : LR.S_AutoBackup_Usage_D;

    public string BackupUsageText
    {
        get => _backupUsageText;
        private set
        {
            if (_backupUsageText == value)
                return;

            _backupUsageText = value;
            OnPropertyChanged();
        }
    }

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private SecRandom.Core.Services.Config.MainConfigHandler ConfigHandler { get; } =
        IAppHost.GetService<SecRandom.Core.Services.Config.MainConfigHandler>();

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        SubscribeSettings();
        RefreshBackups();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        UnsubscribeSettings();
        UnsubscribeIncludeOptions();
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ConfigHandler.Save();
    }

    private async void ClearRosterHistory_OnClick(object? sender, RoutedEventArgs e)
    {
        var result = await new FAContentDialog
        {
            Title = LR.S_RosterHistory_Clear,
            Content = LR.S_RosterHistory_Clear_Confirm,
            PrimaryButtonText = LR.S_RosterHistory_Clear,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result == FAContentDialogResult.Primary)
        {
            _profileCatalog.ClearAllRosterVersions();
            this.ShowSuccessToast(LR.S_RosterHistory_Clear_Done);
        }
    }

    private void SubscribeSettings()
    {
        if (!_isSubscribed)
        {
            Settings.PropertyChanged += SettingsOnPropertyChanged;
            _isSubscribed = true;
        }

        SubscribeIncludeOptions();
    }

    private void UnsubscribeSettings()
    {
        if (!_isSubscribed)
            return;

        Settings.PropertyChanged -= SettingsOnPropertyChanged;
        _isSubscribed = false;
    }

    private void SubscribeIncludeOptions()
    {
        if (_isIncludeOptionsSubscribed)
            return;

        SelectedIncludeOptions.CollectionChanged += IncludeOptionsOnCollectionChanged;
        _isIncludeOptionsSubscribed = true;
    }

    private void UnsubscribeIncludeOptions()
    {
        if (!_isIncludeOptionsSubscribed)
            return;

        SelectedIncludeOptions.CollectionChanged -= IncludeOptionsOnCollectionChanged;
        _isIncludeOptionsSubscribed = false;
    }

    private void RefreshBackups()
    {
        Backups.Clear();

        var backupDirectory = Utils.GetPath(BackupDirectoryName);
        OnPropertyChanged(nameof(AutomaticStatus));
        var totalBytes = 0L;

        foreach (var file in DataArchiveService.EnumerateBackups(backupDirectory).OrderByDescending(file => file.CreationTimeUtc))
        {
            totalBytes += file.Length;
            Backups.Add(new BackupMetadata
            {
                FileName = file.Name,
                FilePath = file.FullName,
                DateTime = file.CreationTime,
                Size = FormatSize(file.Length)
            });
        }

        BackupUsageText = FormatSize(totalBytes);
    }

    private void RefreshBackups_OnClick(object? sender, RoutedEventArgs e)
    {
        RefreshBackups();
    }

    private static AvaloniaList<MultiSelectSettingOption> BuildSelectedOptions(
        IEnumerable<MultiSelectSettingOption> options)
    {
        return new AvaloniaList<MultiSelectSettingOption>(options.Where(option => option.IsSelected));
    }

    private void IncludeOptionsOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs _) =>
        ApplyIncludeSelection(IncludeOptions, SelectedIncludeOptions);

    private void ApplyIncludeSelection(IEnumerable<MultiSelectSettingOption> options,
        IReadOnlyCollection<MultiSelectSettingOption> selected)
    {
        foreach (var option in options)
        {
            option.SetSelected(selected.Contains(option));
        }

        ConfigHandler.Save();
    }

    private async void ManualBackup_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var roots = DataArchiveService.GetBackupRoots(Settings);
            var path = await Task.Run(() => _importExportService.CreateManualBackup(roots));
            RefreshBackups();
            _logger.LogInformation("已创建手动备份：文件={FileName}。", Path.GetFileName(path));
            this.ShowSuccessToast(string.Format(LR.M_BackupCreated, Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "创建手动备份失败。");
            await ShowErrorDialogAsync(LR.M_BackupFailed, ex.Message);
        }
    }

    private void ViewBackupFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        var directory = GetBackupDirectory();
        if (!ExternalLauncher.TryOpenPath(directory))
            this.ShowErrorToast(LR.M_OpenFolderFailed);
        _logger.LogInformation("已请求打开备份目录：路径={Path}。", directory);
    }

    private async void RestoreBackup_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not BackupMetadata backup)
            return;

        if (!File.Exists(backup.FilePath))
        {
            this.ShowWarningToast(LR.M_BackupFileMissing);
            RefreshBackups();
            return;
        }

        try
        {
            var inspection = await _importExportService.InspectAllDataAsync(backup.FilePath);
            if (!inspection.IsSupportedV3)
            {
                var version = string.IsNullOrWhiteSpace(inspection.ProducerVersion)
                    ? Langs.SettingsView.Resources.M_ImportUnsupportedUnknownVersion
                    : inspection.ProducerVersion;
                var message = string.Format(LR.M_UnsupportedBackup, version);
                if (inspection.Warnings.FirstOrDefault() is { Length: > 0 } detail)
                    message += "\n" + detail;
                await ShowErrorDialogAsync(LR.M_RestoreFailed, message);
                return;
            }
        }
        catch (Exception ex)
        {
            await ShowErrorDialogAsync(LR.M_RestoreFailed, ex.Message);
            return;
        }

        if (!await ConfirmRestoreAsync(backup.FileName))
            return;

        try
        {
            await _importExportService.RestoreBackupAsync(backup.FilePath);
            RefreshBackups();
            SettingsView.Current?.RequestRestartOrMobileReload();
            _logger.LogInformation("已恢复备份：文件={FileName}。", backup.FileName);
            this.ShowSuccessToast(LR.M_RestoreSuccess);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "恢复备份失败：文件={FileName}。", backup.FileName);
            await ShowErrorDialogAsync(LR.M_RestoreFailed, ex.Message);
        }
    }

    private async void DeleteBackup_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not BackupMetadata backup)
            return;

        if (!await ConfirmDeleteAsync(backup.FileName))
            return;

        try
        {
            if (File.Exists(backup.FilePath))
                File.Delete(backup.FilePath);

            RefreshBackups();
            _logger.LogInformation("已删除备份：文件={FileName}。", backup.FileName);
            this.ShowSuccessToast(LR.M_DeleteSuccess);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "删除备份失败：文件={FileName}。", backup.FileName);
            await ShowErrorDialogAsync(LR.M_DeleteFailed, ex.Message);
        }
    }

    private async Task<bool> ConfirmRestoreAsync(string fileName)
    {
        var result = await new FAContentDialog
        {
            Title = LR.M_RestoreTitle,
            Content = string.Format(LR.M_RestoreContent, fileName),
            PrimaryButtonText = LR.M_RestorePrimary,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmDeleteAsync(string fileName)
    {
        var result = await new FAContentDialog
        {
            Title = LR.M_DeleteTitle,
            Content = string.Format(LR.M_DeleteContent, fileName),
            PrimaryButtonText = LR.M_DeletePrimary,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary;
    }

    private async Task ShowErrorDialogAsync(string title, string message)
    {
        await new FAContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = LR.C_Close,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
    }

    private static string GetBackupDirectory()
    {
        return Utils.GetDirectoryPath(BackupDirectoryName);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var size = (double)bytes;
        var unit = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} {units[unit]}"
            : $"{size.ToString("0.#", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
