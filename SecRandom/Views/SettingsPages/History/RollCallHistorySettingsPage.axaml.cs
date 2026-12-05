using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Icons;
using SecRandom.Models;
using SecRandom.ViewModels.SettingsPages.History;
using SR = SecRandom.Langs.MainPages.History.Resources;

namespace SecRandom.Views.SettingsPages.History;

[PageInfo("settings.history.rollCall", FluentIcons.PersonFilled, "settings.history")]
public partial class RollCallHistorySettingsPage : UserControl
{
    private bool _showHistoryGroupMigration = true;
    private bool _isInitialized;

    public RollCallHistorySettingsPage()
    {
        ViewModel = IAppHost.GetService<RollCallHistoryViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        _isInitialized = true;
        ApplyHistoryGroupMigrationVisibility();
    }

    public RollCallHistoryViewModel ViewModel { get; }

    /// <summary>
    ///     The main history surface is read-only for record-group organization; settings keeps the migration command.
    /// </summary>
    public bool ShowHistoryGroupMigration
    {
        get => _showHistoryGroupMigration;
        set
        {
            if (_showHistoryGroupMigration == value)
                return;

            _showHistoryGroupMigration = value;
            if (_isInitialized)
                ApplyHistoryGroupMigrationVisibility();
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += ViewModelOnPropertyChanged;
        ViewModel.Config.LinkageSettings.PropertyChanged += LinkageSettingsOnPropertyChanged;
        ViewModel.RefreshSubjectFiltering();
        UpdateColumns();
        ApplyHistoryGroupMigrationVisibility();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModelOnPropertyChanged;
        ViewModel.Config.LinkageSettings.PropertyChanged -= LinkageSettingsOnPropertyChanged;
        DataContext = null;
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RollCallHistoryViewModel.SelectedMode)
                           or nameof(RollCallHistoryViewModel.HasWeightRows)
                           or nameof(RollCallHistoryViewModel.ShouldShowSubjectColumn)
                           or nameof(RollCallHistoryViewModel.ShouldShowHistoryGroupColumn)
                           or nameof(RollCallHistoryViewModel.HasMoveStatus))
        {
            UpdateColumns();
            ApplyHistoryGroupMigrationVisibility();
        }
    }

    private void LinkageSettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "SubjectHistoryFilterEnabled" or "DataSource")
            ViewModel.RefreshSubjectFiltering();
    }

    /// <summary>表格选中项变化 → 同步给 ViewModel，作为「移到另一组」的作用对象。</summary>
    private void OnHistoryGridSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        ViewModel.Pagination.Sort(e.Column.SortMemberPath);
    }

    private void OnPageInputLostFocus(object? sender, RoutedEventArgs e)
    {
        ViewModel.Pagination.CommitPageInput();
    }

    private void OnHistoryGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ViewModel.SetSelectedRows(HistoryGrid.SelectedItems.OfType<HistoryDisplayRow>());
    }

    private void OnConfirmMoveHistoryGroup(object? sender, RoutedEventArgs e)
    {
        // 命令已由 Command 绑定执行，这里只负责收起 Flyout
        MoveHistoryGroupButton.Flyout?.Hide();
    }

    private void ApplyHistoryGroupMigrationVisibility()
    {
        MoveHistoryGroupButton.IsVisible = ShowHistoryGroupMigration;
        HistoryGroupMoveStatus.IsVisible = ShowHistoryGroupMigration && ViewModel.HasMoveStatus;
    }

    /// <summary>
    ///     列可见性按索引设置，所以列的增删必须同步改索引：
    ///     0..12 是「点名时间/学号/姓名/学生性别/学生小组/点名次数/点名模式/点名人数/选择性别/选择小组/科目/记录组/权重」，
    ///     13 是「对象」（学生/小组），14 是「组内人数」（小组总览专用）。
    ///     小组不是名单成员，所以它在总览里没有位置，只在「小组总览」里占一行、在逐条记录里靠「对象」列区分。
    /// </summary>
    private void UpdateColumns()
    {
        var cols = HistoryGrid.Columns;
        if (cols.Count < 15) return;

        var mode       = ViewModel.SelectedMode;
        var isOverview = mode == HistoryMode.Overview;
        var isRecords  = mode == HistoryMode.Records;
        var isGroups   = mode == HistoryMode.Groups;
        var isPersonal = !isOverview && !isRecords && !isGroups;

        cols[0].IsVisible = isRecords || isPersonal || isGroups; // 点名时间（小组总览=最近一次）
        cols[1].IsVisible = isOverview || isRecords;             // 学号
        cols[2].IsVisible = isOverview || isRecords || isPersonal; // 姓名（小组总览用「小组」列）
        cols[3].IsVisible = isOverview || isRecords || isPersonal; // 学生性别
        cols[4].IsVisible = true;                                // 学生小组（小组总览=小组名）
        cols[5].IsVisible = isOverview || isGroups;              // 点名次数
        cols[6].IsVisible = isPersonal;                          // 点名模式
        cols[7].IsVisible = isPersonal;                          // 点名人数
        cols[8].IsVisible = isPersonal;                          // 选择性别
        cols[9].IsVisible = isPersonal;                          // 选择小组
        cols[10].IsVisible = ViewModel.ShouldShowSubjectColumn;  // 科目
        cols[11].IsVisible = ViewModel.ShouldShowHistoryGroupColumn; // 记录组
        cols[12].IsVisible = ViewModel.HasWeightRows;            // 权重
        cols[13].IsVisible = isRecords;                          // 对象（学生/小组）
        cols[14].IsVisible = isGroups;                           // 组内人数
    }
}
