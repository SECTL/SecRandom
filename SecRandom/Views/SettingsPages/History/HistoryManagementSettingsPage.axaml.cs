using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using SecRandom.Services.Security;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Views.SettingsPages.ListManagement;
using LR = SecRandom.Langs.SettingsPages.HistoryManagement.Resources;

namespace SecRandom.Views.SettingsPages.History;

[PageInfo("settings.history.management", FluentIcons.HistoryFilled, "settings.history")]
public partial class HistoryManagementSettingsPage : UserControl
{
    private const string RangeAll = "all";
    private const string RangeLast7Days = "7";
    private const string RangeLast30Days = "30";
    private const string RangeCustom = "custom";
    private const string FormatCsv = "csv";
    private const string SortAscending = "asc";
    private const string BreakCourseMarker = "__break__";

    public HistoryManagementSettingsPage()
    {
        DataContext = this;
        InitializeComponent();
        InitializeExportOptions();
        RefreshCombos();
        Unloaded += (_, _) => SubscribeToSelection(false);
        Loaded += (_, _) => SubscribeToSelection(true);
    }

    /// <summary>
    ///     记录组的增删改在独立的记录组页里用表格完成，这里只负责把用户送过去。
    /// </summary>
    private void ManageHistoryGroups_OnClick(object? sender, RoutedEventArgs e) =>
        SettingsView.Current?.NavigateToPage("settings.history.groups");

    private void RefreshCombos()
    {
        // 名单删除时可以保留历史；先统一消歧，再筛出可清除的条目，两处显示相同的标签。
        var choices = HistoryRosterChoices.Load(out var histories);
        var previous = (ClearProfile.SelectedItem as RosterChoice)?.Key;
        var clearable = choices.Where(choice => histories.Contains(choice.Key)).ToArray();
        ClearProfile.ItemsSource = clearable;
        ClearProfile.SelectedItem = clearable.FirstOrDefault(choice => choice.Key == previous) ?? clearable.FirstOrDefault();

        var selected = ExportProfiles.ItemsSource is null ? null : GetSelectedLists().Select(list => list.Key).ToHashSet();
        SubscribeToSelection(false);
        ExportProfiles.ItemsSource = choices;
        ExportProfiles.SelectedItems = new AvaloniaList<object>(choices.Where(choice => selected?.Contains(choice.Key) ?? true));
        SubscribeToSelection(true);
        ReloadExportOptions();
    }

    // ============ 导出选项 ============

    private void InitializeExportOptions()
    {
        var ranges = new List<ExportOption>
        {
            new(RangeAll, LR.O_TimeAll),
            new(RangeLast7Days, LR.O_TimeLast7Days),
            new(RangeLast30Days, LR.O_TimeLast30Days),
            new(RangeCustom, LR.O_TimeCustom)
        };
        var sorts = new List<ExportOption>
        {
            new("desc", LR.O_SortTimeDesc),
            new(SortAscending, LR.O_SortTimeAsc)
        };
        var formats = new List<ExportOption>
        {
            new("xlsx", LR.O_FormatXlsx),
            new(FormatCsv, LR.O_FormatCsv)
        };

        PopulateOptionCombo(ExportRollCallRange, ranges);
        PopulateOptionCombo(ExportSort, sorts);
        PopulateOptionCombo(ExportRollCallFormat, formats);
    }

    private static void PopulateOptionCombo(ComboBox combo, IReadOnlyList<ExportOption> options)
    {
        combo.ItemsSource = options;
        combo.SelectedIndex = 0;
    }

    /// <summary>
    ///     名单勾选变化后重建课程下拉。MultiComboBox 直接改写绑定集合，
    ///     所以先退订再换集合，避免一次勾选触发多次重建。
    /// </summary>
    private void SubscribeToSelection(bool subscribe)
    {
        if (ExportProfiles.SelectedItems is not INotifyCollectionChanged selected) return;
        selected.CollectionChanged -= ExportProfiles_OnChanged;
        if (subscribe) selected.CollectionChanged += ExportProfiles_OnChanged;
    }

    private void ExportProfiles_OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => ReloadExportOptions();

    private void ReloadExportOptions()
    {
        var selected = GetSelectedKey(ExportSubject);
        var service = IAppHost.GetService<IHistoryExportService>();
        var subjects = new List<ExportOption> { new(string.Empty, LR.O_AllSubjects) };
        // 旧查询 API 的空名单表示该存储的全部名单，因此只能传入非空分组。
        subjects.AddRange(GetSelectedLists()
            .GroupBy(list => list.Key.IsPrize ? HistoryExportKind.Lottery : HistoryExportKind.RollCall)
            .SelectMany(group => service.GetSubjectOptions(group.Key, group.Select(list => list.Key.Name).ToArray()))
            .Distinct(StringComparer.Ordinal).OrderBy(subject => subject, StringComparer.CurrentCulture)
            .Select(subject => new ExportOption(subject, FormatSubject(subject))));

        ExportSubject.ItemsSource = subjects;
        ExportSubject.SelectedItem = subjects.FirstOrDefault(option => option.Key == selected) ?? subjects[0];
        ExportSubjectRow.IsVisible = subjects.Count > 1;
    }

    private void ExportRange_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var isCustom = GetSelectedKey(ExportRollCallRange) == RangeCustom;
        ExportFromRow.IsVisible = isCustom;
        ExportToRow.IsVisible = isCustom;
    }

    private IReadOnlyList<HistoryExportList> GetSelectedLists() =>
        ExportProfiles.SelectedItems?.OfType<RosterChoice>()
            .Select(choice => new HistoryExportList(choice.Key, choice.Label)).ToArray() ?? [];

    private static string GetSelectedKey(ComboBox combo) =>
        (combo.SelectedItem as ExportOption)?.Key ?? string.Empty;

    private static string FormatSubject(string subject) =>
        subject == BreakCourseMarker ? LR.E_BreakSubject : subject;

    // ============ 导出 ============

    private async void ExportHistory_OnClick(object? sender, RoutedEventArgs e)
    {
        var lists = GetSelectedLists();
        if (lists.Count == 0)
        {
            this.ShowWarningToast(LR.M_SelectExportProfiles);
            return;
        }

        if (!TryBuildTimeRange(out var from, out var to))
        {
            this.ShowWarningToast(LR.M_ExportInvalidRange);
            return;
        }

        var format = GetSelectedKey(ExportRollCallFormat) == FormatCsv
            ? HistoryExportFormat.Csv
            : HistoryExportFormat.Xlsx;
        var sort = GetSelectedKey(ExportSort) == SortAscending
            ? HistoryExportSort.TimeAscending
            : HistoryExportSort.TimeDescending;

        var subject = GetSelectedKey(ExportSubject);
        var filter = new HistoryExportFilter(
            string.IsNullOrWhiteSpace(subject) ? null : subject,
            from,
            to);

        // 单个名单直接给一个文件，多个名单按约定打包成 ZIP。
        var multiple = lists.Count > 1;
        var extension = multiple ? "zip" : format == HistoryExportFormat.Csv ? "csv" : "xlsx";

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = LR.C_Export,
            SuggestedFileName = BuildSuggestedFileName(lists, extension),
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }]
        });
        if (file is null)
            return;

        var localPath = file.TryGetLocalPath();
        var temporaryPath = localPath ?? Path.Combine(Path.GetTempPath(), $"SecRandom-{Guid.NewGuid():N}.{extension}");

        try
        {
            HistoryExportResult result;
            await using (var output = File.Create(temporaryPath))
            {
                result = await IAppHost.GetService<IHistoryExportService>().ExportAsync(
                    output,
                    new HistoryListExportRequest(lists, filter, format, sort),
                    BuildExportLabels());
            }

            if (localPath is null)
            {
                await using var source = File.OpenRead(temporaryPath);
                await using var destination = await file.OpenWriteAsync();
                await source.CopyToAsync(destination);
            }

            if (result.FileCount == 0)
            {
                RemoveEmptyExportFile(localPath);
                this.ShowWarningToast(LR.M_NoHistoryToExport);
                return;
            }

            this.ShowSuccessToast(string.Format(LR.M_ExportSuccess, result.RecordCount, result.ProfileCount));
        }
        catch (Exception ex)
        {
            // 目标文件已被本操作创建/截断，失败时清掉半成品，不留下无法打开的文件。
            if (localPath is not null && File.Exists(localPath))
                File.Delete(localPath);

            this.ShowErrorToast(string.Format(LR.M_ExportFailed, ex.Message));
        }
        finally
        {
            if (localPath is null && File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private bool TryBuildTimeRange(out DateTime? from, out DateTime? to)
    {
        from = null;
        to = null;

        switch (GetSelectedKey(ExportRollCallRange))
        {
            case RangeLast7Days:
                from = DateTime.Now.Date.AddDays(-6);
                return true;
            case RangeLast30Days:
                from = DateTime.Now.Date.AddDays(-29);
                return true;
            case RangeCustom:
                var start = ExportFrom.SelectedDate?.Date;
                var end = ExportTo.SelectedDate?.Date;
                if (start is null || end is null || start > end)
                    return false;

                from = start;
                to = end.Value.AddDays(1).AddTicks(-1);
                return true;
            default:
                return true;
        }
    }

    private static string BuildSuggestedFileName(
        IReadOnlyList<HistoryExportList> lists,
        string extension)
    {
        var scope = lists.Count == 1 ? $"-{lists[0].Label}" : string.Empty;
        var name = $"SecRandom-{LR.C_ExportRollCallName}{scope}-{DateTime.Now:yyyyMMdd-HHmmss}";
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');

        return $"{name}.{extension}";
    }

    private static void RemoveEmptyExportFile(string? localPath)
    {
        // 保存框可能已经建出空文件；确认是本次生成且仍为 0 字节时才清理。
        if (localPath is null || !File.Exists(localPath))
            return;

        if (new FileInfo(localPath).Length == 0)
            File.Delete(localPath);
    }

    internal static HistoryExportLabels BuildExportLabels() => new()
    {
        RollCallProfileName = LR.E_ProfileRollCall,
        LotteryProfileName = LR.E_ProfileRollCall,
        RollCallFileName = LR.C_ExportRollCallName,
        LotteryFileName = LR.C_ExportRollCallName,
        DrawTime = LR.E_DrawTime,
        RecordNumber = LR.E_RecordNumber,
        RecordName = LR.E_RecordName,
        Gender = LR.E_Gender,
        Group = LR.E_Group,
        HistoryGroup = LR.E_HistoryGroup,
        DrawMethod = LR.E_DrawMethod,
        DrawCount = LR.E_DrawCount,
        DrawGender = LR.E_DrawGender,
        DrawGroup = LR.E_DrawGroup,
        Subject = LR.E_Subject,
        Weight = LR.E_Weight,
        TotalCount = LR.E_TotalCount,
        LastDrawTime = LR.E_LastDrawTime,
        MethodRandom = LR.E_MethodRandom,
        MethodWeight = LR.E_MethodWeight,
        AllGenders = LR.E_AllGenders,
        AllGroups = LR.E_AllGroups,
        BreakSubject = LR.E_BreakSubject,
        RollCallRecordsSheet = LR.E_SheetRollCallRecords,
        RollCallSummarySheet = LR.E_SheetRollCallSummary,
        LotteryRecordsSheet = LR.E_SheetRollCallRecords,
        LotterySummarySheet = LR.E_SheetRollCallSummary
    };

    // ============ 清除历史记录 ============

    private async void ClearHistory_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ClearProfile.SelectedItem is not RosterChoice choice)
        {
            this.ShowWarningToast(LR.M_SelectFirst);
            return;
        }

        try
        {
            if (!await ConfirmClearAsync(choice)) return;
            if (!await IAppHost.GetService<ISecurityService>().AuthorizeAsync(SecurityOperation.ClearHistory,
                    () => System.Threading.Tasks.Task.CompletedTask)) return;
            var catalog = IAppHost.GetService<IProfileCatalogManager>();
            var cleared = choice.Key.IsPrize
                ? catalog.ClearPrizeHistory(choice.Key.Name)
                : catalog.ClearStudentHistory(choice.Key.Name);
            RefreshCombos();
            if (cleared)
                this.ShowSuccessToast(string.Format(LR.M_ClearSuccess, choice.Label));
            else
                this.ShowWarningToast(LR.M_ClearUnavailable);
        }
        catch (Exception ex)
        {
            this.ShowErrorToast(string.Format(LR.M_ClearFailed, ex.Message));
        }
    }

    private async System.Threading.Tasks.Task<bool> ConfirmClearAsync(RosterChoice choice)
    {
        var historyQueryService = IAppHost.GetService<IHistoryQueryService>();
        string rounds;
        string recordCount;
        if (!choice.Key.IsPrize)
        {
            var history = historyQueryService.LoadStudentHistory(choice.Key.Name);
            rounds = history?.TotalRounds.ToString() ?? "—";
            recordCount = history is null
                ? "—"
                : history.Students.Values.Sum(record => (long)(record?.Histories?.Count ?? 0))
                    .ToString("N0");
        }
        else
        {
            var history = historyQueryService.LoadPrizeHistory(choice.Key.Name);
            rounds = history?.TotalRounds.ToString() ?? "—";
            recordCount = history is null
                ? "—"
                : history.Prizes.Values.Sum(record => (long)(record?.Histories?.Count ?? 0))
                    .ToString("N0");
        }
        var request = new DestructiveActionConfirmRequest(
            LR.S_ClearHistory_RollCall,
            choice.Label,
            [
                new DestructiveActionMetric(LR.M_ClearConfirm_MetricRounds, rounds),
                new DestructiveActionMetric(LR.M_ClearConfirm_MetricRecords, recordCount)
            ],
            LR.M_ClearConfirm_ImpactTitle,
            LR.M_ClearConfirm_RollCallImpact,
            LR.M_ClearConfirm_Irreversible,
            LR.M_ClearConfirm_Advice);
        var result = await new FAContentDialog
        {
            Title = LR.M_ClearConfirm_Title,
            Content = new ScrollViewer
            {
                MaxHeight = 540,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new DestructiveActionConfirmView(request)
            },
            PrimaryButtonText = LR.C_Clear,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary;
    }

    private sealed class ExportOption(string key, string displayName)
    {
        public string Key { get; } = key;
        public string DisplayName { get; } = displayName;

        public override string ToString() => DisplayName;
    }

}
