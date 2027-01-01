using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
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
    private RosterSchedule? _schedule;
    private string _method = string.Empty;
    private int _round = 1;
    private bool _updatingRounds;

    private void ConfigureColumns()
    {
        RemoveRuleColumns();
        _ruleGrid = null;
        MethodBar.IsVisible = HasSelectedList;
        RoundFields.IsVisible = OrderActions.IsVisible = false;
        _schedule = null;
        if (CurrentChoice is not { } choice || !HasSelectedList) return;
        var key = choice.Key;
        _method = _rules.Get(key).AlgorithmId;
        CurrentMethod.Text = _method == DrawModeCatalog.OrchestratedOptionId ? Get("C_RuleLegacy") :
            RosterRuleEditor.Methods(key.IsPrize).FirstOrDefault(m => m.Id == _method && m.IsPrize == key.IsPrize)?.Label ?? _method;
        if (!DrawModeCatalog.IsScheduled(_method)) return;
        _schedule = _rules.GetSchedule(key);
        if (_schedule is null) return;
        _ruleGrid = key.IsPrize ? _inventoryTable!.EntryGrid : MemberGrid;
        _round = RuntimeRound(key);
        RefreshRounds();
    }

    private int RuntimeRound(DrawListKey key) => IAppHost.GetService<IOrchestrationStore>()
        .GetRuntime(_schedule!.ForDraw(_method, key)).Round;

    private void RefreshRounds()
    {
        if (_schedule is null || CurrentChoice is null) return;
        _updatingRounds = true;
        try
        {
            _round = Math.Clamp(_round, 1, _schedule.RoundCount);
            RoundFields.IsVisible = _method != DrawModeCatalog.ExcludeId;
            RoundCountPicker.ItemsSource = Enumerable.Range(1, OrchestrationProfile.MaxRounds).ToArray();
            RoundCountPicker.SelectedItem = _schedule.RoundCount;
            RoundPicker.ItemsSource = Enumerable.Range(1, _schedule.RoundCount).ToArray();
            RoundPicker.SelectedItem = _round;
            RoundProgress.Text = string.Format(PR.S_Orchestration_Progress, RuntimeRound(CurrentChoice.Key));
            OrderActions.IsVisible = _schedule.RulesFor(_method).Order;
            CopyOrderButton.IsEnabled = _schedule.RoundCount > 1;
            ResetOrderButton.Content = Get("C_RuleResetOrder");
        }
        finally { _updatingRounds = false; }
        RefreshRuleColumns();
    }

    private void RoundChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingRounds || _schedule is null || RoundPicker.SelectedItem is not int round) return;
        _round = round;
        RefreshRuleColumns();
    }

    private void RoundCountChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingRounds || _schedule is null || RoundCountPicker.SelectedItem is not int count || count == _schedule.RoundCount) return;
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
        _positions = rules.Order ? OrderedIds().Select((id, index) => (id, index))
            .ToDictionary(row => row.id, row => row.index + 1) : [];
        if (rules.Order) AddColumn(Get("C_RulePosition"), OrchestrationRuleKind.Order);
        if (rules.Guarantee) AddColumn(PR.C_Rule_ToggleGuarantee, OrchestrationRuleKind.Guarantee);
        if (rules.Defer) AddColumn(PR.C_Rule_ToggleDefer, OrchestrationRuleKind.Defer);
        if (rules.Exclude) AddColumn(PR.C_Rule_ToggleExclude, OrchestrationRuleKind.Exclude);
        if (rules.Weight) AddColumn(Get("C_RuleMultiplier"), OrchestrationRuleKind.Weight);

        void AddColumn(string label, OrchestrationRuleKind kind)
        {
            var column = new DataGridTemplateColumn
            {
                Header = label, MinWidth = 105, IsReadOnly = true, CanUserSort = false,
                CellTemplate = new FuncDataTemplate<object>((item, _) => RuleCell(item, label, kind))
            };
            // 两种表格的前四列依次为移动编辑、启用、编号和名称。
            _ruleGrid.Columns.Insert(4 + _ruleColumns.Count, column);
            _ruleColumns.Add(column);
        }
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

    private Control RuleCell(object? item, string label, OrchestrationRuleKind kind)
    {
        var numeric = kind is OrchestrationRuleKind.Order or OrchestrationRuleKind.Weight;
        Control cell = numeric ? new Button { MinWidth = 70, HorizontalContentAlignment = HorizontalAlignment.Center } : new CheckBox();
        cell.HorizontalAlignment = HorizontalAlignment.Center;
        cell.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(cell, label);
        void Display(Guid id)
        {
            if (_schedule is null || id == Guid.Empty) return;
            if (cell is CheckBox box) box.IsChecked = Flags(_schedule, _round, kind).Contains(id);
            else if (cell is Button button)
                button.Content = kind == OrchestrationRuleKind.Order ? _positions.GetValueOrDefault(id) :
                    _schedule.Round(_round).Weights.GetValueOrDefault(id, 1d);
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
            };
        else if (cell is Button button)
            button.Click += async (_, _) => await EditPositionAsync(RowId(button.DataContext), label, kind);
        return cell;
    }

    private async Task EditPositionAsync(Guid id, string label, OrchestrationRuleKind kind)
    {
        if (_schedule is null || id == Guid.Empty || SettingsView.Current?.IsPreviewMode == true) return;
        var original = _schedule;
        var round = _round;
        var order = OrderedIds();
        var position = order.IndexOf(id);
        if (position < 0) return;
        var isPosition = kind == OrchestrationRuleKind.Order;
        var input = new NumericUpDown
        {
            Minimum = isPosition ? 1 : 0, Maximum = isPosition ? order.Count : 100,
            Value = isPosition ? position + 1 : (decimal)original.Round(round).Weights.GetValueOrDefault(id, 1d),
            Increment = isPosition ? 1 : 0.1m, FormatString = isPosition ? "0" : "0.###"
        };
        AutomationProperties.SetName(input, label);
        if (!await ConfirmRuleChangeAsync(label, input) || original != _schedule || round != _round || input.Value is not { } value) return;
        var draft = original.Copy();
        if (isPosition)
        {
            order.RemoveAt(position);
            order.Insert(Math.Clamp((int)decimal.Round(value) - 1, 0, order.Count), id);
            draft.Round(round).Order = order;
        }
        else draft.Round(round).Weights[id] = (double)value;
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
        if (_schedule is null || SettingsView.Current?.IsPreviewMode == true) return;
        var original = _schedule;
        var round = _round;
        if (!await ConfirmRuleChangeAsync(Get("C_RulePosition"), Get($"C_Rule{action}Confirm_D")) ||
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
