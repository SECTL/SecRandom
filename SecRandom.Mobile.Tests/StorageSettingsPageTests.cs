using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Controls;
using SecRandom.Core.Services;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Desktop;
using SecRandom.Services.ImportExport;
using SecRandom.Services.Security;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.ViewModels;
using SecRandom.Views.SettingsPages.General;
using BackupResources = SecRandom.Langs.SettingsPages.General.Backup.Resources;
using LR = SecRandom.Langs.SettingsPages.General.Storage.Resources;

namespace SecRandom.Mobile.Tests;

public sealed class StorageSettingsPageTests
{
    [AvaloniaFact]
    public async Task StorageAndBackupPagesShowCategorizedUsageAndLegacyBackups()
    {
        var root = Directory.CreateTempSubdirectory("SecRandom.StoragePage-");
        var previous = IAppHost.Host;
        Window? window = null;
        SetRoot("ConfigureDataRoot", root.FullName);
        try
        {
            DataStorageLayout.Prepare(root.FullName);
            File.WriteAllBytes(Utils.GetFilePath("images", "test.png"), new byte[2048]);
            File.WriteAllBytes(Utils.GetFilePath("backup", "legacy.zip"), [1]);
            File.WriteAllBytes(Utils.GetFilePath("backup", "manual", "manual.zip"), [2, 3]);
            using var host = new HostBuilder().ConfigureServices(services => services.AddLogging()
                .AddCoreRuntimeServices().AddSecRandomSecurityServices()
                .AddSingleton<IRemovableStorageCatalog>(UnsupportedRemovableStorageCatalog.Instance)
                .AddSingleton<ViewModelBase>().AddSingleton<IExternalLauncher, NoLauncher>()
                .AddSingleton<IImportExportService, ImportExportService>()).Build();
            IAppHost.Host = host;
            var storage = new StorageSettingsPage();
            var toasts = new AppToastAdorner(storage);
            window = new Window { Width = 760, Height = 600, Content = new Grid { Children = { storage, toasts } } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await WaitForIdleAsync(storage);
            Assert.Equal("2 KiB", storage.ResourcesSize);
            Assert.Equal("3 B", storage.BackupsSize);
            Assert.Equal(root.FullName, storage.CurrentRoot);
            var usage = storage.FindControl<FASettingsExpander>("S_Usage")!;
            Assert.True(usage.IsExpanded);
            var rows = usage.Items.Select(item => Assert.IsType<FASettingsExpanderItem>(item)).ToArray();
            Assert.Equal(root.FullName, Assert.IsType<SelectableTextBlock>(rows[0].Footer).Text);
            Assert.Equal(new[] { storage.DatabaseSize, storage.ResourcesSize, storage.PluginsSize,
                    storage.BackupsSize, storage.RuntimeSize, storage.OtherSize },
                rows.Skip(1).Select(row => Assert.IsType<TextBlock>(row.Footer).Text));
            Assert.Empty(toasts.Messages);
            await CheckMaintenanceToastsAsync(storage, toasts);
            await CheckArchiveDatesAsync(storage, toasts);

            var backup = new BackupSettingsPage();
            window.Content = backup;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, backup.Backups.Count);
            Assert.Equal(new[] { BackupResources.S_Includes_Config, BackupResources.S_Includes_List,
                    BackupResources.S_Includes_History },
                backup.SelectedIncludeOptions.Select(option => option.Label));
            Assert.Equal(0, backup.Settings.AutoBackupMaxMiB);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previous;
            SetRoot("ResetDataRootForTests");
            root.Delete(true);
        }
    }

    private static async Task WaitForIdleAsync(StorageSettingsPage storage)
    {
        for (var i = 0; i < 100 && !storage.IsIdle; i++)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(storage.IsIdle);
        storage.UpdateLayout();
    }

    private static async Task CheckMaintenanceToastsAsync(StorageSettingsPage storage, AppToastAdorner toasts)
    {
        storage.FindControl<FASettingsExpander>("S_Maintain")!.IsExpanded = true;
        storage.FindControl<FASettingsExpanderItem>("S_Check")!.RaiseEvent(new RoutedEventArgs(FASettingsExpanderItem.ClickEvent));
        await WaitForIdleAsync(storage);
        var result = Assert.Single(toasts.Messages);
        Assert.Equal(FAInfoBarSeverity.Success, result.Severity);
        Assert.True(result.AutoClose);
        Assert.Equal(string.Format(LR.M_Done, 0, 0, "0 B"), result.Message);
        var panel = toasts.GetVisualDescendants().OfType<ItemsControl>().First();
        Assert.Equal(HorizontalAlignment.Right, panel.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Bottom, panel.VerticalAlignment);
        Assert.DoesNotContain(storage.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == result.Message);

        var invalid = Utils.GetFilePath("list", "roll_call.srl");
        File.WriteAllText(invalid, "invalid database");
        try
        {
            storage.FindControl<FASettingsExpanderItem>("S_Compact")!.RaiseEvent(new RoutedEventArgs(FASettingsExpanderItem.ClickEvent));
            await WaitForIdleAsync(storage);
            var warning = toasts.Messages[0];
            Assert.Equal(FAInfoBarSeverity.Warning, warning.Severity);
            Assert.False(warning.AutoClose);
            Assert.Contains(Path.GetFileName(invalid), warning.Message);
        }
        finally { File.Delete(invalid); }
    }

    private static async Task CheckArchiveDatesAsync(StorageSettingsPage storage, AppToastAdorner toasts)
    {
        storage.FindControl<FASettingsExpander>("S_Transfer")!.IsExpanded = true;
        var start = storage.FindControl<DatePicker>("ArchiveStart")!;
        var end = storage.FindControl<DatePicker>("ArchiveEnd")!;
        var export = storage.FindControl<Button>("ArchiveButton")!;
        Assert.Equal(LR.C_Archive, export.Content);
        start.SelectedDate = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(LR.M_SelectDates, toasts.Messages[0].Message);
        end.SelectedDate = start.SelectedDate.Value.AddDays(-1);
        export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(LR.M_InvalidRange, toasts.Messages[0].Message);
        end.SelectedDate = start.SelectedDate;
        export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForIdleAsync(storage);
        Assert.Equal(LR.M_Empty, toasts.Messages[0].Message);
    }

    private sealed class NoLauncher : IExternalLauncher
    {
        public bool TryOpenPath(string path) => throw new NotSupportedException();
        public bool TryOpenUri(string uri) => throw new NotSupportedException();
    }

    private static void SetRoot(string name, params object[] args) =>
        typeof(Utils).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
}
