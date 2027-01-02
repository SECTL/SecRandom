using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;
using LR = SecRandom.Langs.SettingsPages.ListManagement.RollCallList.Resources;
using PR = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

public partial class RollCallListSettingsPage
{
    private readonly List<DataGridColumn> _ruleColumns = [];
    private DataGrid? _ruleGrid;
    private Dictionary<Guid, int> _positions = [];
    private RosterOrderDrag? _orderDrag;
    private RosterSchedule? _schedule;
    private string _method = string.Empty;
    private int _round = 1;
    private bool _updatingRounds;
    private bool _compactRoundLabel;

    public string MethodLabel { get; private set; } = string.Empty;

    private void ConfigureColumns()
    {
        ManageRoundsButton.Flyout?.Hide();
        _schedule = null;
        MethodBar.IsVisible = RoundFields.IsVisible = OrderActions.IsVisible = false;
        _guaranteeRanks.Clear();
        MemberTableBorder.CornerRadius = new CornerRadius(4, 4, 0, 0);
        _inventoryTable?.SetRoundBarVisible(false);
        if (CurrentChoice is not { } choice || !HasSelectedList)
        {
            SetMethodLabel(string.Empty);
            return;
        }

        var key = choice.Key;
        var settings = _rules.Get(key);
        _method = settings.AlgorithmId;
        var label = _method == DrawModeCatalog.OrchestratedOptionId ? Get("C_RuleLegacy") :
            RosterRuleEditor.Methods(key.IsPrize).FirstOrDefault(m => m.Id == _method && m.IsPrize == key.IsPrize)?.Label ?? _method;
        if (_method == "builtin.fair")
            label += " · " + (settings.FairMode == FairDrawMode.RandomFirst ? PR.O_FairDrawModeRandom : PR.O_FairDrawModeUniform);
        SetMethodLabel(label);
        if (!DrawModeCatalog.IsScheduled(_method)) return;
        _schedule = _rules.GetSchedule(key);
        if (_schedule is null) return;
        _ruleGrid = key.IsPrize ? _inventoryTable!.EntryGrid : MemberGrid;
        var rules = _schedule.RulesFor(_method);
        var perRound = rules.Order || rules.Guarantee || rules.Defer || rules.Weight;
        MethodBar.IsVisible = RoundFields.IsVisible = perRound;
        if (perRound)
        {
            if (key.IsPrize) _inventoryTable!.SetRoundBarVisible(true);
            else MemberTableBorder.CornerRadius = new CornerRadius(0);
            OrderActions.IsVisible = rules.Order;
            _round = RuntimeRound(key);
            RefreshRounds();
        }
        else RefreshRuleColumns();
    }

    private void SetMethodLabel(string label)
    {
        MethodLabel = label;
        OnPropertyChanged(nameof(MethodLabel));
        var description = label.Length == 0 ? EditLabel : $"{EditLabel} · {label}";
        ToolTip.SetTip(TutRosterRules, description);
        AutomationProperties.SetName(TutRosterRules, description);
    }

    private int RuntimeRound(DrawListKey key) => IAppHost.GetService<IOrchestrationStore>()
        .GetRuntime(_schedule!.ForDraw(_method, key)).Round;

    private void InitializeRoundControls()
    {
        ManageRoundsLabel.Text = Get("C_ManageRounds");
        AutomationProperties.SetName(ManageRoundsButton, ManageRoundsLabel.Text);
        ResetOrderButton.Content = Get("C_RuleResetOrder");
        RoundCountPicker.ItemsSource = Enumerable.Range(1, OrchestrationProfile.MaxRounds).ToArray();
        var editing = Get("C_EditingRound");
        AutomationProperties.SetName(RoundTabs, editing);
        AutomationProperties.SetName(RoundPicker, editing);
        ToolTip.SetTip(ProgressIndicator, Get("C_RoundProgressHint_D"));
    }

    private static string RoundLabel(int round) => string.Format(Get("C_RoundLabel"), round);

    private void RosterSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (e.PreviousSize.Width == width) return;
        // 名单和编辑入口常驻，给右侧命令栏的更多按钮留出空间。
        RosterActions.MaxWidth = Math.Max(0, width - 56);
        TutRosterCurrentList.MaxWidth = Math.Clamp(width * 0.30, 76, 220);
        RefreshListText.IsVisible = width >= 560;
        EditListText.IsVisible = width >= 440;
        UpdateRoundLayout(width);
    }

    private void UpdateRoundLayout(double width)
    {
        if (_schedule is null || !MethodBar.IsVisible) return;
        var count = _schedule.RoundCount;
        var compact = width < 340;
        if (_compactRoundLabel != compact || RoundPicker.ItemCount != count || RoundPicker.ItemTemplate is null)
        {
            _compactRoundLabel = compact;
            var format = compact ? "{0} / {1}" : Get("C_EditingRoundOf");
            RoundPicker.ItemTemplate = new FuncDataTemplate<int>((round, _) => new TextBlock
            {
                Text = string.Format(format, round, count)
            });
        }
        var showShuffle = OrderActions.IsVisible && (width >= 560 || (count == 1 && width >= 410));
        var useTabs = count is >= 2 and <= 5 && width >= 310 + 86 * count + (showShuffle ? 100 : 0);
        RoundTabs.IsVisible = useTabs;
        RoundPicker.IsVisible = count > 1 && !useTabs;
        SingleRound.IsVisible = count == 1;
        ProgressIndicator.IsVisible = count > 1;
        ShuffleButton.IsVisible = showShuffle;
        MenuShuffleButton.IsVisible = OrderActions.IsVisible && !showShuffle;
        // 窄窗优先保留可操作的轮次入口，进度单独靠左显示。
        var below = width < 480;
        Grid.SetRow(ProgressIndicator, below ? 1 : 0);
        Grid.SetColumn(ProgressIndicator, below ? 0 : 1);
        Grid.SetColumnSpan(ProgressIndicator, below ? 4 : 1);
        ProgressIndicator.Margin = below ? new Thickness(4, 5, 0, 0) : new Thickness(4, 0);
    }

    private void RefreshRounds()
    {
        if (_schedule is null || CurrentChoice is null) return;
        _updatingRounds = true;
        try
        {
            var count = _schedule.RoundCount;
            _round = Math.Clamp(_round, 1, count);
            RoundCountPicker.SelectedItem = count;
            var rounds = Enumerable.Range(1, count).ToArray();
            RoundTabs.ItemsSource = count is >= 2 and <= 5 ? rounds.Select(RoundLabel).ToArray() : Array.Empty<string>();
            UpdateRoundLayout(MethodBar.Bounds.Width > 0 ? MethodBar.Bounds.Width : Bounds.Width);
            RoundPicker.ItemsSource = rounds;
            SingleRound.Text = Get("C_SingleRound");
            CopyOrderButton.IsEnabled = count > 1;
            SyncRoundSelection();
        }
        finally { _updatingRounds = false; }
        RefreshRuleColumns();
    }

    private void SyncRoundSelection()
    {
        if (RoundTabs.ItemCount > 0) RoundTabs.SelectedIndex = _round - 1;
        RoundPicker.SelectedItem = _round;
        OrderRoundLabel.Text = string.Format(Get("C_OrderRound"), _round);
        RefreshDrawProgress();
    }

    private void RefreshDrawProgress()
    {
        if (_schedule is { RoundCount: > 1 } && MethodBar.IsVisible && CurrentChoice is { } choice)
            RoundProgress.Text = string.Format(Get("C_DrawProgress"), RuntimeRound(choice.Key));
    }

    private void RoundChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingRounds || _schedule is null || !MethodBar.IsVisible) return;
        var round = sender == RoundTabs ? RoundTabs.SelectedIndex + 1 : RoundPicker.SelectedIndex + 1;
        if (round < 1 || round > _schedule.RoundCount || round == _round) return;
        _round = round;
        _updatingRounds = true;
        try { SyncRoundSelection(); }
        finally { _updatingRounds = false; }
        RefreshRuleColumns();
        IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.roster.round");
    }

    private void RoundCountChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingRounds || !MethodBar.IsVisible || _schedule is null || RoundCountPicker.SelectedItem is not int count || count == _schedule.RoundCount) return;
        SaveRules(_schedule with { RoundCount = count });
        RefreshRounds();
    }

    private bool SaveRules(RosterSchedule draft)
    {
        if (SettingsView.Current?.IsPreviewMode == true || CurrentChoice is null) return false;
        try
        {
            _rules.SaveSchedule(CurrentChoice.Key, _method, draft);
            _schedule = draft;
            return true;
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "保存名单抽取规则失败。");
            this.ShowWarningToast(Get("M_RuleSaveFailed"));
            return false;
        }
    }

    private void RemoveRuleColumns()
    {
        if (_ruleGrid is null) return;
        if (_orderDrag is { } drag)
        {
            // 卸下输入框也会失焦，先使旧列的提交失效。
            _orderDrag = null;
            drag.Cancel();
            _ruleGrid.FrozenColumnCount = 0;
            _ruleGrid.CanUserSortColumns = true;
            _ruleGrid.CollectionView.SortDescriptions.Clear();
            _positions.Clear();
        }
        foreach (var column in _ruleColumns) _ruleGrid.Columns.Remove(column);
        _ruleColumns.Clear();
    }

    // 未指定位次的条目按编号和名称排序。等表格完成提交再刷新，避免在编辑事件里移除列。
    private void OrderFieldEdited(object? sender, DataGridCellEditEndedEventArgs e)
    {
        if (sender != _ruleGrid || _schedule is null || !_schedule.RulesFor(_method).Order) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (sender != _ruleGrid || _schedule is null || !_schedule.RulesFor(_method).Order) return;
            if (OrderedIds().Where((id, index) => _positions.GetValueOrDefault(id) != index + 1).Any())
                RefreshRuleColumns();
        });
    }

    private void RefreshRuleColumns()
    {
        RemoveRuleColumns();
        if (_ruleGrid is null || _schedule is null) return;
        var rules = _schedule.RulesFor(_method);
        if (rules.Order)
        {
            _ruleGrid.CanUserSortColumns = false;
            var drag = new RosterOrderDrag(_ruleGrid, MoveEntry);
            _orderDrag = drag;
            ApplyPositions(_ruleGrid, OrderedIds(), initialize: true);
            var label = Get("C_RulePosition");
            var column = new DataGridTemplateColumn
            {
                Header = label, HeaderTemplate = (IDataTemplate)Resources["RuleColumnHeader"]!,
                MinWidth = 176, IsReadOnly = true, CanUserSort = false, CanUserReorder = false,
                CellTemplate = new FuncDataTemplate<object>((item, _) => PositionCell(item, label, drag))
            };
            _ruleGrid.Columns.Insert(0, column);
            _ruleColumns.Add(column);
            _ruleGrid.FrozenColumnCount = 1;
        }
        if (rules.Guarantee)
        {
            UpdateGuaranteeRanks();
            AddColumn(PR.C_Rule_ToggleGuarantee, OrchestrationRuleKind.Guarantee);
        }
        if (rules.Defer) AddColumn(PR.C_Rule_ToggleDefer, OrchestrationRuleKind.Defer);
        if (rules.Exclude) AddColumn(PR.C_Rule_ToggleExclude, OrchestrationRuleKind.Exclude);
        if (rules.Weight) AddColumn(Get("C_RuleMultiplier"), OrchestrationRuleKind.Weight);

        void AddColumn(string label, OrchestrationRuleKind kind)
        {
            var column = new DataGridTemplateColumn
            {
                Header = label, HeaderTemplate = (IDataTemplate)Resources["RuleColumnHeader"]!,
                MinWidth = kind == OrchestrationRuleKind.Guarantee ? 118 : 105,
                Width = DataGridLength.SizeToHeader, IsReadOnly = true, CanUserSort = false,
                CellTemplate = new FuncDataTemplate<object>((item, _) => RuleCell(item, label, kind))
            };
            // 其他规则仍放在移动端编辑、启用、编号和名称之后。
            _ruleGrid.Columns.Insert(4 + _ruleColumns.Count, column);
            _ruleColumns.Add(column);
        }
    }

    // 只重排表格视图，原始名单和其他轮次的顺序保持不变。
    private void ApplyPositions(DataGrid grid, List<Guid> order, bool initialize = false)
    {
        _positions = order.Select((id, index) => (id, index)).ToDictionary(row => row.id, row => row.index + 1);
        var view = grid.CollectionView;
        if (!initialize)
        {
            view.Refresh();
            return;
        }
        using var refresh = view.DeferRefresh();
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(DataGridSortDescription.FromComparer(Comparer<object>.Create((a, b) =>
            _positions.GetValueOrDefault(RowId(a)).CompareTo(_positions.GetValueOrDefault(RowId(b)))),
            ListSortDirection.Ascending));
    }

    private static Guid RowId(object? item) => item switch
    {
        Student student => student.RecordId,
        Prize prize => prize.RecordId,
        _ => Guid.Empty
    };

    private List<Guid> ListOrder() => IsInventory
        ? _inventoryTable!.SelectedPrizeList!.Prizes.OrderForList().Select(p => p.RecordId).ToList()
        : SelectedStudentList!.Students.OrderForList().Select(s => s.RecordId).ToList();

    private List<Guid> OrderedIds()
    {
        var ids = ListOrder();
        var known = ids.ToHashSet();
        return _schedule!.Round(_round).Order.Where(known.Contains).Concat(ids).Distinct().ToList();
    }

    private static List<Guid> Flags(RosterSchedule rules, int round, OrchestrationRuleKind kind) => kind switch
    {
        OrchestrationRuleKind.Exclude => rules.Excluded,
        OrchestrationRuleKind.Defer => rules.Round(round).Skipped,
        OrchestrationRuleKind.Guarantee => rules.Round(round).Guaranteed,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private Dictionary<Guid, int> _guaranteeRanks = [];
    private event Action? GuaranteeRanksChanged;

    // 从名单中移除的条目不占位次，表格排序和行复用都不改变勾选顺序。
    private void UpdateGuaranteeRanks()
    {
        var known = IsInventory ? _inventoryTable!.SelectedPrizeList!.Prizes.Select(p => p.RecordId).ToHashSet()
            : SelectedStudentList!.Students.Select(s => s.RecordId).ToHashSet();
        _guaranteeRanks = _schedule!.Round(_round).Guaranteed.Where(known.Contains).Distinct()
            .Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index + 1);
    }

    private Control RuleCell(object? item, string label, OrchestrationRuleKind kind)
    {
        Control cell = kind == OrchestrationRuleKind.Weight
            ? new Button { MinWidth = 70, HorizontalContentAlignment = HorizontalAlignment.Center }
            : new CheckBox();
        cell.HorizontalAlignment = HorizontalAlignment.Center;
        cell.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(cell, label);
        if (cell is CheckBox priority && kind == OrchestrationRuleKind.Guarantee)
        {
            // 固定勾选框的左边距，位次只向右展开。虚拟化行只在挂载期间接收刷新。
            priority.HorizontalAlignment = HorizontalAlignment.Left;
            priority.Margin = new Thickness(12, 0, 0, 0);
            priority.Padding = new Thickness(8, 0, 0, 0);
            priority.VerticalContentAlignment = VerticalAlignment.Center;
            priority.Content = new TextBlock { Classes = { "priority" }, VerticalAlignment = VerticalAlignment.Center };
            void RefreshRank() => Display(RowId(priority.DataContext));
            priority.AttachedToVisualTree += (_, _) =>
            {
                GuaranteeRanksChanged += RefreshRank;
                RefreshRank();
            };
            priority.DetachedFromVisualTree += (_, _) => GuaranteeRanksChanged -= RefreshRank;
        }
        void Display(Guid id)
        {
            if (_schedule is null || id == Guid.Empty) return;
            if (cell is CheckBox box && kind == OrchestrationRuleKind.Guarantee)
            {
                var rank = _guaranteeRanks.GetValueOrDefault(id);
                box.IsChecked = rank > 0;
                var text = rank > 0 ? string.Format(Get("C_GuaranteeRank"), rank) : string.Empty;
                ((TextBlock)box.Content!).Text = text;
                AutomationProperties.SetName(box, rank > 0 ? $"{label} · {text}" : label);
            }
            else if (cell is CheckBox toggle) toggle.IsChecked = Flags(_schedule, _round, kind).Contains(id);
            else if (cell is Button button)
                button.Content = _schedule.Round(_round).Weights.GetValueOrDefault(id, 1d);
        }
        Display(RowId(item));
        cell.DataContextChanged += (_, _) => Display(RowId(cell.DataContext));
        if (cell is CheckBox check)
            check.Click += (_, _) =>
            {
                var id = RowId(check.DataContext);
                if (_schedule is null || id == Guid.Empty) return;
                var draft = _schedule.Copy();
                var flags = Flags(draft, _round, kind);
                flags.Remove(id);
                if (check.IsChecked == true) flags.Add(id);
                if (!SaveRules(draft)) Display(id);
                else if (kind == OrchestrationRuleKind.Guarantee)
                {
                    UpdateGuaranteeRanks();
                    GuaranteeRanksChanged?.Invoke();
                }
            };
        else if (cell is Button button)
            button.Click += async (_, _) => await EditWeightAsync(RowId(button.DataContext), label);
        return cell;
    }

    private Control PositionCell(object? item, string label, RosterOrderDrag drag)
    {
        var input = new NumericUpDown
        {
            Minimum = 1, Maximum = _positions.Count, Increment = 1, FormatString = "0",
            ParsingNumberStyle = NumberStyles.Integer, ClipValueToMinMax = true,
            Width = 136, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center, IsEnabled = SettingsView.Current?.IsPreviewMode != true
        };
        AutomationProperties.SetName(input, label);
        void Display(object? row)
        {
            if (_positions.TryGetValue(RowId(row), out var position))
            {
                input.Value = position;
                input.Text = position.ToString(CultureInfo.CurrentCulture);
            }
        }

        // 输入多位数时等回车或失焦再移动，避免第一位数字让整行跳走。
        void Commit()
        {
            if (drag != _orderDrag || input.DataContext is not { } entry ||
                !_positions.TryGetValue(RowId(entry), out var position)) return;
            if (int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) && value != position)
                MoveEntry(entry, Math.Clamp(value, 1, _positions.Count) - 1);
            Display(input.DataContext);
        }

        Display(item);
        input.DataContextChanged += (_, _) => Display(input.DataContext);
        input.GotFocus += (_, e) =>
        {
            if (e.Source is TextBox field)
                Dispatcher.UIThread.Post(() =>
                {
                    if (field.IsFocused) field.SelectAll();
                }, DispatcherPriority.Input);
        };
        input.Spinned += (_, _) => Commit();
        input.LostFocus += (_, _) =>
        {
            if (!input.IsKeyboardFocusWithin) Commit();
        };
        input.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Enter) Commit();
            else Display(input.DataContext);
        }, RoutingStrategies.Tunnel);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { drag.CreateHandle(), input }
        };
    }

    private void MoveEntry(object entry, int targetIndex)
    {
        if (_schedule is null || _ruleGrid is null || SettingsView.Current?.IsPreviewMode == true) return;
        var order = OrderedIds();
        var id = RowId(entry);
        var from = order.IndexOf(id);
        if (from < 0 || from == targetIndex || targetIndex < 0 || targetIndex >= order.Count) return;
        order.RemoveAt(from);
        order.Insert(targetIndex, id);
        var draft = _schedule.Copy();
        draft.Round(_round).Order = order;
        if (!SaveRules(draft)) return;
        ApplyPositions(_ruleGrid, order);
        _ruleGrid.ScrollIntoView(entry, null);
        _ruleGrid.SelectedItem = entry;
    }

    private async Task EditWeightAsync(Guid id, string label)
    {
        if (_schedule is null || id == Guid.Empty || SettingsView.Current?.IsPreviewMode == true) return;
        var original = _schedule;
        var round = _round;
        var input = new NumericUpDown
        {
            Minimum = 0, Maximum = 100, Value = (decimal)original.Round(round).Weights.GetValueOrDefault(id, 1d),
            Increment = 0.1m, FormatString = "0.###"
        };
        AutomationProperties.SetName(input, label);
        if (!await ConfirmRuleChangeAsync(label, input) || original != _schedule || round != _round || input.Value is not { } value) return;
        var draft = original.Copy();
        draft.Round(round).Weights[id] = (double)value;
        if (SaveRules(draft)) RefreshRuleColumns();
    }

    private async Task<bool> ConfirmRuleChangeAsync(string title, object content) => await new FAContentDialog
    {
        Title = title, Content = content, PrimaryButtonText = PR.C_Rule_Continue,
        CloseButtonText = LR.C_Cancel, DefaultButton = FAContentDialogButton.Close
    }.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary;

    private void ShuffleOrder(object? sender, RoutedEventArgs e) => ChangeOrder("Shuffle");
    private void ResetOrder(object? sender, RoutedEventArgs e) => ChangeOrder("Clear");
    private void CopyOrder(object? sender, RoutedEventArgs e) => ChangeOrder("Copy");

    private async void ChangeOrder(string action)
    {
        ManageRoundsButton.Flyout?.Hide();
        if (_schedule is null || !_schedule.RulesFor(_method).Order || SettingsView.Current?.IsPreviewMode == true ||
            (action == "Copy" && _schedule.RoundCount == 1)) return;
        var original = _schedule;
        var round = _round;
        var prompt = string.Format(Get($"C_Rule{action}Confirm_D"), round, original.RoundCount - 1);
        if (!await ConfirmRuleChangeAsync(OrderRoundLabel.Text!, prompt) ||
            original != _schedule || round != _round) return;
        var draft = original.Copy();
        switch (action)
        {
            case "Copy":
                var order = OrderedIds();
                for (var index = 1; index <= draft.RoundCount; index++)
                    if (index != round) draft.Round(index).Order = [.. order];
                break;
            case "Shuffle":
                var ids = ListOrder().ToArray();
                RandomNumberGenerator.Shuffle<Guid>(ids);
                draft.Round(round).Order = [.. ids];
                break;
            case "Clear":
                draft.Round(round).Order.Clear();
                break;
        }
        if (SaveRules(draft)) RefreshRuleColumns();
    }
}
