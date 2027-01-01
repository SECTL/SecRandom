using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer;
using SecRandom.Services.RosterTransfer;
using SecRandom.Shared.Abstraction;
using LR = SecRandom.Langs.SettingsPages.ListManagement.RollCallList.Resources;
using PickingResources = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

public partial class RosterRuleEditor : UserControl
{
    internal sealed record Method(string Id, string Label, bool IsPrize)
    {
        public bool Matches(RosterRules rules, bool? sourceIsPrize = null) =>
            string.Equals(Id, rules.AlgorithmId, StringComparison.OrdinalIgnoreCase) &&
            (sourceIsPrize.HasValue ? IsPrize == sourceIsPrize :
                !DrawModeCatalog.IsScheduled(Id) || IsPrize == rules.UsePrizeOrchestration);

        public override string ToString() => Label;
    }

    public string RepeatLabel => RosterTransferText.Get("C_RuleRepeat");

    public RosterRuleEditor()
    {
        DataContext = this;
        InitializeComponent();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // 预留表单完整宽度，避免切换规则时对话框左右跳动。窄窗口仍按实际可用空间布局。
        var formWidth = RuleForm.MaxWidth + RuleForm.Margin.Left + RuleForm.Margin.Right;
        var width = Math.Min(availableSize.Width, formWidth);
        return base.MeasureOverride(availableSize.WithWidth(width)).WithWidth(width);
    }

    internal static async Task<(DrawListKey Key, RosterRules Rules)?> ShowAsync(
        Control owner, DrawListKey? existing, string name, IEnumerable<DrawListKey> lists,
        RosterRuleService service, OfficialRoster? template = null)
    {
        var editor = new RosterRuleEditor();
        var initial = template?.InitialRules(service.GetDefaults(template.IsPrize))
            ?? (existing is { } key ? service.Get(key) : service.GetNewListDefaults());
        var dialog = editor.Configure(existing, name, lists, initial, service.GetDefaults, template?.IsPrize);
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(owner)) != FAContentDialogResult.Primary) return null;
        return editor.Draft;
    }

    internal (DrawListKey Key, RosterRules Rules) Draft =>
        (new DrawListKey(ListName, SelectedMethod.IsPrize), ReadRules(SelectedMethod));

    internal FAContentDialog Configure(DrawListKey? existing, string name, IEnumerable<DrawListKey> lists,
        RosterRules initial, Func<bool, RosterRules> defaults, bool? templateIsPrize = null)
    {
        var dialog = new FAContentDialog
        {
            Title = existing == null ? LR.M_ListNameDialogTitle_Add : RosterTransferText.Get("C_RuleEdit"),
            Content = this,
            PrimaryButtonText = existing == null ? LR.M_ListNameDialogPrimary_Add : LR.M_ListNameDialogPrimary_Rename,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        };
        var taken = lists.ToList();
        if (existing is { } original) taken.Remove(original);
        var sourceIsPrize = existing?.IsPrize ?? templateIsPrize;
        var methods = Methods(sourceIsPrize ?? initial.UsePrizeOrchestration).ToList();
        if (existing is { } saved && initial.AlgorithmId == DrawModeCatalog.OrchestratedOptionId)
            methods.Add(new(initial.AlgorithmId, RosterTransferText.Get("C_RuleLegacy"), saved.IsPrize));
        // 编辑旧名单时，即使对应插件未加载也不把保存的算法替换为第一项。
        var selected = methods.FindIndex(item => item.Matches(initial, sourceIsPrize));
        if (selected < 0 && existing is { } current)
        {
            selected = methods.Count;
            methods.Add(new Method(initial.AlgorithmId, initial.AlgorithmId, current.IsPrize));
        }
        ListNameBox.Text = name;
        AlgorithmPicker.ItemsSource = methods;
        AlgorithmPicker.SelectedIndex = Math.Max(0, selected);
        Apply(initial);
        // 新建时在两种字段布局间切换，保留已经填写的规则，不重置为另一份名单的值。
        var drafts = new Dictionary<bool, RosterRules>();
        var previous = SelectedMethod;
        AlgorithmPicker.SelectionChanged += (_, _) =>
        {
            if (AlgorithmPicker.SelectedItem is not Method method) return;
            if (existing == null && method.IsPrize != previous.IsPrize)
            {
                drafts[previous.IsPrize] = ReadRules(previous);
                Apply(drafts.TryGetValue(method.IsPrize, out var target) ? target : defaults(method.IsPrize));
            }
            previous = method;
            Update();
        };
        RepeatPicker.SelectionChanged += (_, _) => Update();
        ListNameBox.TextChanged += (_, _) => Update();
        Update();
        return dialog;

        void Update()
        {
            if (AlgorithmPicker.SelectedItem is not Method method) return;
            var switchingLayout = sourceIsPrize.HasValue && sourceIsPrize != method.IsPrize;
            var error = ListName.Length == 0 ? LR.M_ListNameEmpty
                : !ProfileConfigBase.IsValidProfileName(ListName) || !RosterSelection.IsUsable(ListName) ? LR.M_ListNameInvalid
                : taken.Any(item => item.IsPrize == method.IsPrize &&
                    string.Equals(item.Name, ListName, StringComparison.OrdinalIgnoreCase))
                    ? string.Format(LR.M_ListNameExists, ListName) : null;
            NameError.Text = error;
            NameError.IsVisible = error != null;
            dialog.IsPrimaryButtonEnabled = error == null;
            FairRow.IsVisible = method.Id == "builtin.fair";
            RepeatRow.IsVisible = method.Id != "builtin.inventory" && !DrawModeCatalog.IsScheduled(method.Id);
            ThresholdRow.IsVisible = RepeatRow.IsVisible && RepeatPicker.SelectedIndex == (int)DrawMode.HalfRepeat;
            var hint = method.Id switch
            {
                DrawModeCatalog.OrderId => RosterTransferText.Get("C_RuleOrderHint_D"),
                DrawModeCatalog.GuaranteeId => RosterTransferText.Get("C_RuleGuaranteeHint_D"),
                DrawModeCatalog.DeferId => RosterTransferText.Get("C_RuleDeferHint_D"),
                DrawModeCatalog.ExcludeId => RosterTransferText.Get("C_RuleExcludeHint_D"),
                DrawModeCatalog.OrchestratedOptionId => RosterTransferText.Get("C_RuleLegacyHint_D"),
                "builtin.inventory" => RosterTransferText.Get("C_RuleInventoryHint"),
                "builtin.weighted" => RosterTransferText.Get("C_RuleWeightHint"),
                _ => string.Empty
            };
            if (switchingLayout)
            {
                var transferHint = RosterTransferText.Get(method.IsPrize ? "C_RuleToStock" : "C_RuleToGroups");
                hint = string.IsNullOrEmpty(hint) ? transferHint : hint + Environment.NewLine + transferHint;
            }
            MethodHint.Text = hint;
            MethodHint.IsVisible = !string.IsNullOrEmpty(MethodHint.Text);
        }
    }

    private string ListName => ListNameBox.Text?.Trim() ?? string.Empty;
    private Method SelectedMethod => (Method)AlgorithmPicker.SelectedItem!;

    internal static IEnumerable<Method> Methods(bool isPrize = false)
    {
        yield return new("builtin.random", PickingResources.O_AlgorithmRandom, false);
        yield return new("builtin.fair", PickingResources.O_AlgorithmFair, false);
        yield return new("builtin.inventory", RosterTransferText.Get("C_RuleInventory"), true);
        yield return new("builtin.weighted", RosterTransferText.Get("C_RuleWeighted"), true);
        yield return new(DrawModeCatalog.OrderId, RosterTransferText.Get("C_RuleOrder"), isPrize);
        yield return new(DrawModeCatalog.GuaranteeId, RosterTransferText.Get("C_RuleGuarantee"), isPrize);
        yield return new(DrawModeCatalog.DeferId, RosterTransferText.Get("C_RuleDefer"), isPrize);
        yield return new(DrawModeCatalog.ExcludeId, RosterTransferText.Get("C_RuleExclude"), isPrize);
        foreach (var entry in RollCallAlgorithmRegistryService.RegisteredAlgorithms.Where(a => !a.Id.StartsWith("builtin.", StringComparison.OrdinalIgnoreCase)))
            yield return new(entry.Id, entry.Name, false);
        foreach (var entry in LotteryAlgorithmRegistryService.RegisteredAlgorithms.Where(a => !a.Id.StartsWith("builtin.", StringComparison.OrdinalIgnoreCase)))
            yield return new(entry.Id, entry.Name, true);
    }

    private void Apply(RosterRules rules)
    {
        FairPicker.SelectedIndex = (int)rules.FairMode;
        RepeatPicker.SelectedIndex = (int)rules.Repeat;
        ThresholdBox.Value = Math.Clamp(rules.HalfRepeat, 2, 100);
        ResetPicker.SelectedIndex = (int)rules.ClearRecord;
    }

    private RosterRules ReadRules(Method algorithm)
    {
        var repeat = (DrawMode)RepeatPicker.SelectedIndex;
        var limit = repeat switch
        {
            DrawMode.HalfRepeat => (int)Math.Clamp(Math.Round(ThresholdBox.Value ?? 2), 2, 100),
            _ => 1
        };
        return new RosterRules(algorithm.Id, repeat, limit, (FairDrawMode)FairPicker.SelectedIndex,
            (ClearRecordMode)ResetPicker.SelectedIndex);
    }
}
