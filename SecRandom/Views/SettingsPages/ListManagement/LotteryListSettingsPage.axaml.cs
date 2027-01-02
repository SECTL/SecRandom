using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Services.Security;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Enums;
using SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer;
using SecRandom.Shared.Models.Profile;
using SecRandom.Views.SettingsPages;
using ProfileHistory = SecRandom.Shared.Models.Profile.History;
using LR = SecRandom.Langs.SettingsPages.ListManagement.LotteryList.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

[PageInfo("settings.listManagement.lotteryList", FluentIcons.LotteryFilled, isHide: true)]
public partial class LotteryListSettingsPage : UserControl, INotifyPropertyChanged
{
    private string _selectedPrizeListName = string.Empty;
    private event PropertyChangedEventHandler? NotifyPropertyChanged;
    private readonly ILogger<LotteryListSettingsPage> _logger =
        IAppHost.GetService<ILogger<LotteryListSettingsPage>>();
    private readonly IProfileCatalogManager _catalogManager =
        IAppHost.GetService<IProfileCatalogManager>();
    private readonly IHistoryQueryService _historyQueryService =
        IAppHost.GetService<IHistoryQueryService>();
    private readonly IRosterEligibilityGuard _eligibilityGuard =
        IAppHost.GetService<IRosterEligibilityGuard>();

    public bool IsDesktop => App.IsDesktop;
    public string ExportListLabel => RosterTransferText.Get("C_Export");

    public string VersionsLabel => RosterTransferText.Get("C_RosterVersions");

    public LotteryListSettingsPage() : this(embedded: false) { }

    // 旧路由仍可直接打开；统一名单页只复用表格和条目操作，选择与保存由外层管理。
    internal LotteryListSettingsPage(bool embedded)
    {
        DataContext = this;
        InitializeComponent();
        if (!embedded)
        {
            RefreshPrizeLists();
            return;
        }

        Unloaded -= OnUnloaded;
        StandaloneToolbar.IsVisible = false;
        TableLayout.RowSpacing = 0;
        TableLayout.Classes.Remove("page-container");
        TableLayout.Classes.Remove("animated-intro");
    }

    internal event Action? EntriesChanged;
    internal DataGrid EntryGrid => PrizeGrid;
    internal void SetRoundBarVisible(bool visible) =>
        PrizeTableBorder.CornerRadius = visible ? new Avalonia.CornerRadius(0) : new Avalonia.CornerRadius(4, 4, 0, 0);
    public bool ShowWeight { get; private set; } = true;
    public bool ShowCount { get; private set; } = true;

    private void UpdateFields()
    {
        var id = SelectedPrizeList == null ? null : IAppHost.GetService<RosterRuleService>()
            .Get(new DrawListKey(SelectedPrizeListName, true)).AlgorithmId;
        var scheduled = id is not null && DrawModeCatalog.IsScheduled(id) && id != DrawModeCatalog.OrchestratedOptionId;
        ShowWeight = !scheduled && id != "builtin.inventory";
        ShowCount = !scheduled && id != "builtin.weighted";
        OnPropertyChanged(nameof(ShowWeight));
        OnPropertyChanged(nameof(ShowCount));
    }

    internal void SetEmbeddedList(string name)
    {
        SelectedPrizeListName = name;
        SelectedPrizeList = name.Length == 0 ? null : _catalogManager.LoadPrizeList(name);
        UpdateFields();
        OnPropertyChanged(nameof(SelectedPrizeList));
        OnPropertyChanged(nameof(HasAnyList));
        OnPropertyChanged(nameof(HasSelectedList));
    }

    public ObservableCollection<string> PrizeListNames { get; } = [];

    public string SelectedPrizeListName
    {
        get => _selectedPrizeListName;
        set
        {
            if (_selectedPrizeListName == value)
                return;

            _selectedPrizeListName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentListLabel));
        }
    }

    public PrizeList? SelectedPrizeList { get; private set; }

    /// <summary>没有奖品池是合法状态：界面据此显示"还没有名单"而不是一张空表。</summary>
    public bool HasAnyList => PrizeListNames.Count > 0 || SelectedPrizeList != null;

    public bool HasSelectedList => SelectedPrizeList != null;

    /// <summary>命令栏上显示的当前奖品池名；没有奖品池时显示说明文案而不是空白按钮。</summary>
    public string CurrentListLabel =>
        string.IsNullOrWhiteSpace(SelectedPrizeListName) ? LR.C_NoList : SelectedPrizeListName;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private void RefreshPrizeLists()
    {
        RefreshPrizeLists(SelectedPrizeListName);
    }

    private void RefreshPrizeLists(string selectedName)
    {
        PrizeListNames.Clear();

        foreach (var name in _catalogManager.GetPrizeListNames())
            PrizeListNames.Add(name);

        // 奖品池不再必须存在：删掉最后一份后这里就是空集合，绝不再凭空补建 default。
        SelectedPrizeListName = PrizeListNames.Contains(selectedName)
            ? selectedName
            : PrizeListNames.FirstOrDefault() ?? string.Empty;
        OnPropertyChanged(nameof(HasAnyList));
        LoadSelectedPrizeList();
    }

    private void LoadSelectedPrizeList()
    {
        if (SelectedPrizeList != null)
            _catalogManager.SavePrizeList(SelectedPrizeList);

        // 没有选中奖品池（例如刚删掉最后一份）时必须把缓存一并清空，
        // 否则界面还挂着已删除奖品池的奖品，编辑保存还会把文件写回来。
        SelectedPrizeList = string.IsNullOrWhiteSpace(SelectedPrizeListName)
            ? null
            : _catalogManager.LoadPrizeList(SelectedPrizeListName);

        UpdateFields();
        OnPropertyChanged(nameof(SelectedPrizeList));
        OnPropertyChanged(nameof(HasSelectedList));
    }

    internal bool SaveSelectedPrizeList()
    {
        return SelectedPrizeList == null || _catalogManager.SavePrizeList(SelectedPrizeList);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        SaveSelectedPrizeList();
    }

    private void AttachedSettings_OnSettingsChanged(object? sender, EventArgs e)
    {
        SaveSelectedPrizeList();
    }

    private void PrizeListListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        LoadSelectedPrizeList();
    }

    private void RefreshButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RefreshPrizeLists();
    }

    /// <summary>
    ///     奖品池里的「启用」勾选：先按历史记录体检（剩余数量 / 重复上限），通过才写回
    ///     <see cref="Prize.Exists" />；取消时把勾还原，模型不会被误改。
    /// </summary>
    private async void ExistsCheckBox_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.DataContext is not Prize prize || SelectedPrizeList == null)
            return;

        var enable = box.IsChecked == true;
        if (prize.Exists == enable)
            return;

        if (!await ConfirmRosterChangeAsync(prize, enable ? RosterChangeKind.Enable : RosterChangeKind.Disable))
        {
            box.IsChecked = prize.Exists;
            return;
        }

        prize.Exists = enable;
        SaveSelectedPrizeList();
        OnPropertyChanged(nameof(SelectedPrizeList));
    }

    private async Task<bool> ConfirmRosterChangeAsync(Prize prize, RosterChangeKind change)
    {
        if (SelectedPrizeList == null)
            return true;

        var assessment = _eligibilityGuard.AssessPrizes(SelectedPrizeListName, SelectedPrizeList, change, prize);

        switch (assessment.Status)
        {
            case EligibilityStatus.Allow:
                return true;

            case EligibilityStatus.Block:
                this.ShowWarningToast(LR.M_PrizeEligibilityNoCandidate);
                return false;

            default:
                var result = await new FAContentDialog
                {
                    Title = LR.M_PrizeEligibilityTitle,
                    Content = BuildPrizeEligibilityContent(assessment, prize),
                    PrimaryButtonText = LR.C_PrizeEligibilityContinue,
                    CloseButtonText = LR.C_Cancel,
                    DefaultButton = FAContentDialogButton.Close
                }.ShowAsync(TopLevel.GetTopLevel(this));
                return result == FAContentDialogResult.Primary;
        }
    }

    private static string BuildPrizeEligibilityContent(RosterEligibilityResult assessment, Prize prize)
    {
        var lines = new List<string>();
        var name = string.IsNullOrWhiteSpace(prize.Name) ? prize.Id : prize.Name;
        if (assessment.TargetHistoryCount > 0)
            lines.Add(string.Format(LR.M_PrizeEligibilityTargetCount, name, assessment.TargetHistoryCount));

        if (assessment.HasBlockedMembers)
        {
            var names = string.Join("、", assessment.BlockedNames);
            lines.Add(assessment.Reason == EligibilityReason.PrizeExhausted
                ? string.Format(LR.M_PrizeEligibilityExhausted, names)
                : string.Format(LR.M_PrizeEligibilityRepeat, assessment.Threshold, names));
        }

        if (!assessment.ListIsActive)
            lines.Add(LR.M_PrizeEligibilityInactive);

        return string.Join(Environment.NewLine, lines);
    }

    private async void EditTagsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: Prize entry }) await EditTagsAsync(entry);
    }

    private async void BatchTagsButton_OnClick(object? sender, RoutedEventArgs e) => await EditTagsAsync();

    internal Task EditTagsAsync(Prize? entry = null)
    {
        var list = SelectedPrizeList;
        if (list == null) return Task.CompletedTask;
        return RosterTagDialog.ShowAsync(this, list.Prizes.Select(item => new RosterTagRow(item)).ToArray(),
            entry, () => ReferenceEquals(list, SelectedPrizeList), SaveSelectedPrizeList, _logger);
    }

    private async void EditPrizeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Prize prize } || SelectedPrizeList == null)
            return;

        var form = new StackPanel { Spacing = 8 };
        var exists = new CheckBox { IsChecked = prize.Exists, Content = LR.C_Exists };
        form.Children.Add(exists);
        var id = AddInputField(form, LR.C_PrizeId, prize.Id);
        var name = AddInputField(form, LR.C_Name, prize.Name);
        var weight = AddInputField(ShowWeight ? form : null, LR.C_Weight, prize.Weight.ToString(System.Globalization.CultureInfo.CurrentCulture));
        var count = AddInputField(ShowCount ? form : null, LR.C_Count, prize.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
        var tags = RosterTagEditor.AppendTo(form, SelectedPrizeList.Prizes.Select(item => item.Tags), prize.Tags);

        var result = await new FAContentDialog
        {
            Title = LR.C_Edit,
            Content = new ScrollViewer
            {
                MaxHeight = 420, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = form
            },
            PrimaryButtonText = LR.M_ListNameDialogPrimary_Rename,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return;

        var prizeId = id.Text?.Trim() ?? string.Empty;
        var prizeName = name.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(prizeId) && string.IsNullOrWhiteSpace(prizeName))
        {
            this.ShowWarningToast(LR.M_AddPrizeRequired);
            return;
        }

        if (!double.TryParse(weight.Text, out var prizeWeight) || prizeWeight < 0 ||
            !int.TryParse(count.Text, out var prizeCount) || prizeCount < 0)
        {
            this.ShowWarningToast(LR.M_AddPrizeInvalidValues);
            return;
        }

        var nextExists = exists.IsChecked == true;
        if (nextExists != prize.Exists && !await ConfirmRosterChangeAsync(prize,
                nextExists ? RosterChangeKind.Enable : RosterChangeKind.Disable))
            return;

        prize.Exists = nextExists;
        prize.Id = prizeId;
        prize.Name = prizeName;
        prize.Weight = prizeWeight;
        prize.Count = prizeCount;
        prize.Tags = tags.Value;
        SaveSelectedPrizeList();
        OnPropertyChanged(nameof(SelectedPrizeList));
        EntriesChanged?.Invoke();
    }

    private async void DeletePrizeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Prize prize } || SelectedPrizeList == null)
            return;

        var displayName = string.IsNullOrWhiteSpace(prize.Name) ? prize.Id : prize.Name;
        var prizes = SelectedPrizeList.Prizes;
        var removal = ProfileSequenceNumbering.AnalyzeRemoval(
            prizes.Select(item => item.Id).ToList(), prizes.IndexOf(prize));
        var choice = await SequenceNumberRemovalPrompt.ShowAsync(this, removal, displayName,
            SelectedPrizeListName, prizes.Select(item => item.Name).ToList(), CreateRemovalText());
        if (choice == SequenceNumberRemovalChoice.Cancel)
            return;

        // 删除会改变奖品池的可用数量，先按历史记录体检再落盘。
        if (!await ConfirmRosterChangeAsync(prize, RosterChangeKind.Remove))
            return;

        var shiftedCount = 0;
        if (choice == SequenceNumberRemovalChoice.DeleteAndShift)
        {
            // 先按原下标前移，再删除；反过来会让被删奖品之后的奖品下标整体错位。
            foreach (var entry in removal.ShiftEntries)
                prizes[entry.Index].Id = entry.NewNumber.ToString(CultureInfo.InvariantCulture);
            shiftedCount = removal.ShiftEntries.Count;
        }

        if (!prizes.Remove(prize))
        {
            this.ShowWarningToast(LR.M_DeletePrizeNotFound);
            OnPropertyChanged(nameof(SelectedPrizeList));
            return;
        }

        SaveSelectedPrizeList();
        OnPropertyChanged(nameof(SelectedPrizeList));
        EntriesChanged?.Invoke();
        _logger.LogInformation("已删除奖品池条目：奖品池={ListName}，记录={RecordId}，前移编号个数={ShiftedCount}。",
            SelectedPrizeListName, prize.RecordId, shiftedCount);
        this.ShowSuccessToast(shiftedCount > 0
            ? string.Format(LR.M_DeletePrizeShiftedSuccess, shiftedCount)
            : string.Format(LR.M_DeletePrizeSuccess, displayName));
    }

    private void ChangeCurrentListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var control = (Control)Resources["ChangeCurrentListDrawer"]!;
        control.DataContext = this;
        SettingsView.Current?.OpenDrawer(control);
    }

    private async void AddListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var listName = await ShowListNameDialogAsync(LR.M_ListNameDialogTitle_Add, LR.M_ListNameDialogPrimary_Add,
            GetNewListName());
        if (listName == null || !ValidateNewListName(listName))
            return;

        SaveSelectedPrizeList();
        if (!_catalogManager.CreatePrizeList(listName)) return;
        RefreshPrizeLists(listName);
        _logger.LogInformation("已创建奖品池：奖品池={ListName}。", listName);
        this.ShowSuccessToast(string.Format(LR.M_AddListSuccess, listName));
        IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.roster.created");
    }

    private async void DeleteListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SelectedPrizeListName) || SelectedPrizeList == null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        var deleteName = SelectedPrizeListName;
        if (!await ConfirmDeleteAsync(deleteName, SelectedPrizeList.Prizes.Count))
            return;

        if (!await IAppHost.GetService<ISecurityService>().AuthorizeAsync(
                [SecurityOperation.ClearHistory, SecurityOperation.ClearOverview], () => System.Threading.Tasks.Task.CompletedTask)) return;
        SelectedPrizeList = null;
        _catalogManager.DeletePrizeList(deleteName, deleteHistory: true);

        // 最后一份奖品池也可以删除：此时没有可切换的奖品池，页面回到"还没有奖池"的空状态。
        var nextName = PrizeListNames.FirstOrDefault(name => name != deleteName) ?? string.Empty;
        RefreshPrizeLists(nextName);

        // 默认奖池不能继续指向一份已经不存在的奖品池，否则设置里会留下一个幽灵名字。
        if (!HasAnyList)
            _catalogManager.SetDefaultPrizePool(string.Empty);

        _logger.LogInformation("已删除奖品池：奖品池={ListName}。", deleteName);
        this.ShowSuccessToast(string.Format(LR.M_DeleteListSuccess, deleteName));
    }

    private async void RenameListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SelectedPrizeListName) || SelectedPrizeList == null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        var oldName = SelectedPrizeListName;
        var newName = await ShowListNameDialogAsync(LR.M_ListNameDialogTitle_Rename,
            LR.M_ListNameDialogPrimary_Rename, oldName);
        if (newName == null || string.Equals(oldName, newName, StringComparison.Ordinal))
            return;

        if (!ValidateNewListName(newName) || !_catalogManager.RenamePrizeList(oldName, newName))
            return;

        SelectedPrizeList = null;
        RefreshPrizeLists(newName);
        _logger.LogInformation("已重命名奖品池：旧奖品池={OldListName}，新奖品池={NewListName}。", oldName, newName);
        this.ShowSuccessToast(string.Format(LR.M_RenameListSuccess, newName));
    }

    private void ImportButton_OnClick(object? sender, RoutedEventArgs e) => ImportItems();

    internal void ImportItems()
    {
        if (SelectedPrizeList == null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        var view = new LotteryListImportView(SelectedPrizeListName, OnPrizesImported);
        SettingsView.Current?.OpenDrawer(view);
        _logger.LogInformation("打开奖品池导入面板：目标奖品池={ListName}。", SelectedPrizeListName);
    }

    private void ExportButton_OnClick(object? sender, RoutedEventArgs e) => ExportItems();

    internal void ExportItems()
    {
        if (SelectedPrizeList is null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        SettingsView.Current?.OpenDrawer(new LotteryListExportView(SelectedPrizeListName,
            SelectedPrizeList.Prizes.ToList()));
        _logger.LogInformation("打开奖品池导出面板：奖品池={ListName}，奖品数={Count}。", SelectedPrizeListName,
            SelectedPrizeList.Prizes.Count);
    }

    private void VersionsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!HasSelectedList) return;
        var name = SelectedPrizeListName;
        SettingsView.Current?.OpenDrawer(new RosterVersionDrawer(name, ProfileRosterKind.Lottery, () => SetEmbeddedList(name)));
    }

    private async void AddPrizeButton_OnClick(object? sender, RoutedEventArgs e) => await AddItemAsync();

    internal async Task AddItemAsync()
    {
        if (SelectedPrizeList == null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        PrizeDraft? draft = null;
        while (true)
        {
            draft = await ShowAddPrizeFormAsync(draft);
            if (draft is null)
                return;

            if (string.IsNullOrWhiteSpace(draft.Id) && string.IsNullOrWhiteSpace(draft.Name))
            {
                this.ShowWarningToast(LR.M_AddPrizeRequired);
                continue;
            }

            if (!double.TryParse(draft.Weight, out var prizeWeight) || prizeWeight <= 0 ||
                !int.TryParse(draft.Count, out var prizeCount) || prizeCount <= 0)
            {
                this.ShowWarningToast(LR.M_AddPrizeInvalidValues);
                continue;
            }

            if (SelectedPrizeList == null)
                return;

            var conflict = ProfileSequenceNumbering.Analyze(
                SelectedPrizeList.Prizes.Select(prize => prize.Id).ToList(), draft.Id);
            if (conflict.Kind == SequenceNumberConflictKind.None)
            {
                await CommitNewPrizeAsync(draft, draft.Id, prizeWeight, prizeCount, insertIndex: null,
                    shiftedCount: 0, LR.M_AddPrizeSuccess);
                return;
            }

            var choice = await SequenceNumberConflictPrompt.ShowAsync(this, conflict,
                SelectedPrizeList.Prizes.Select(prize => prize.Name).ToList(), CreateConflictText());

            switch (choice)
            {
                case SequenceNumberConflictChoice.ShiftAndInsert:
                {
                    foreach (var entry in conflict.ShiftEntries)
                        SelectedPrizeList.Prizes[entry.Index].Id =
                            entry.NewNumber.ToString(CultureInfo.InvariantCulture);
                    await CommitNewPrizeAsync(draft, draft.Id, prizeWeight, prizeCount, conflict.InsertIndex,
                        conflict.ShiftEntries.Count,
                        string.Format(LR.M_AddPrizeShiftedSuccess, conflict.ShiftEntries.Count));
                    return;
                }

                case SequenceNumberConflictChoice.AppendAtEnd:
                {
                    var appendNumber = conflict.AppendNumber?.ToString(CultureInfo.InvariantCulture) ?? draft.Id;
                    await CommitNewPrizeAsync(draft, appendNumber, prizeWeight, prizeCount, insertIndex: null,
                        shiftedCount: 0, string.Format(LR.M_AddPrizeAppendedSuccess, appendNumber));
                    return;
                }

                case SequenceNumberConflictChoice.KeepDuplicate:
                {
                    await CommitNewPrizeAsync(draft, draft.Id, prizeWeight, prizeCount, insertIndex: null,
                        shiftedCount: 0, LR.M_AddPrizeDuplicateSuccess);
                    return;
                }

                default:
                    // 返回修改：保留用户已填写的内容，回到表单继续编辑
                    continue;
            }
        }
    }

    private async Task<PrizeDraft?> ShowAddPrizeFormAsync(PrizeDraft? previous)
    {
        var form = new StackPanel { Spacing = 8 };
        var id = AddInputField(form, LR.C_PrizeId, previous?.Id ?? string.Empty);
        var name = AddInputField(form, LR.C_Name, previous?.Name ?? string.Empty);
        var weight = AddInputField(ShowWeight ? form : null, LR.C_Weight, previous?.Weight ?? "1");
        var count = AddInputField(ShowCount ? form : null, LR.C_Count, previous?.Count ?? "1");
        var tags = RosterTagEditor.AppendTo(form, SelectedPrizeList?.Prizes.Select(item => item.Tags) ?? [],
            previous?.Tags);

        var dialog = new FAContentDialog
        {
            Title = LR.M_AddPrizeTitle,
            Content = new ScrollViewer
            {
                MaxHeight = 420, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = form
            },
            PrimaryButtonText = LR.C_AddPrize,
            CloseButtonText = LR.C_Cancel,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(previous?.Id) ||
                                     !string.IsNullOrWhiteSpace(previous?.Name),
            DefaultButton = FAContentDialogButton.Primary
        };

        void UpdatePrimaryButtonState()
        {
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(id.Text) ||
                                            !string.IsNullOrWhiteSpace(name.Text);
        }

        id.TextChanged += (_, _) => UpdatePrimaryButtonState();
        name.TextChanged += (_, _) => UpdatePrimaryButtonState();
        var result = await dialog.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return null;

        return new PrizeDraft(
            id.Text?.Trim() ?? string.Empty,
            name.Text?.Trim() ?? string.Empty,
            weight.Text?.Trim() ?? string.Empty,
            count.Text?.Trim() ?? string.Empty,
            tags.Value);
    }

    private async Task CommitNewPrizeAsync(PrizeDraft draft, string id, double weight, int count, int? insertIndex,
        int shiftedCount, string toastMessage)
    {
        if (SelectedPrizeList == null)
            return;

        var prize = new Prize
        {
            RecordId = Guid.NewGuid(),
            Id = id,
            Name = draft.Name,
            Weight = weight,
            Count = count,
            Tags = draft.Tags
        };

        if (insertIndex is { } index && index >= 0 && index <= SelectedPrizeList.Prizes.Count)
            SelectedPrizeList.Prizes.Insert(index, prize);
        else
            SelectedPrizeList.Prizes.Add(prize);

        if (!SaveSelectedPrizeList()) return;
        OnPropertyChanged(nameof(SelectedPrizeList));
        EntriesChanged?.Invoke();
        _logger.LogInformation("已向奖品池新增奖品：奖品池={ListName}，当前奖品数={Count}，顺延编号个数={ShiftedCount}。",
            SelectedPrizeListName, SelectedPrizeList.Prizes.Count, shiftedCount);

        // 新奖品可能因历史次数已达上限而立刻不可用：这时候提示比"添加成功"更有用。
        var assessment = _eligibilityGuard.AssessPrizes(SelectedPrizeListName, SelectedPrizeList,
            RosterChangeKind.Add, prize);
        if (assessment.TargetBlocked)
            this.ShowWarningToast(string.Format(LR.M_PrizeEligibilityAddedBlocked,
                string.IsNullOrWhiteSpace(prize.Name) ? prize.Id : prize.Name));
        else
            this.ShowSuccessToast(toastMessage);
        IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.prize.added");
    }

    private static SequenceNumberRemovalText CreateRemovalText() => new(
        LR.M_DeletePrizeTitle,
        LR.M_DeletePrizeContent,
        LR.M_DeletePrizeShiftContent,
        LR.M_AddPrizeConflictPreviewHeader,
        LR.M_AddPrizeConflictPreviewLine,
        LR.M_AddPrizeConflictPreviewEllipsis,
        LR.M_DeletePrizePrimary,
        LR.M_DeletePrizeShiftPrimary,
        LR.M_DeletePrizeSecondary,
        LR.C_Cancel,
        LR.M_AddPrizeConflictUnnamed);

    private static SequenceNumberConflictText CreateConflictText() => new(
        LR.M_AddPrizeConflictTitle,
        LR.M_AddPrizeConflictContent,
        LR.M_AddPrizeConflictNotNumericContent,
        LR.M_AddPrizeConflictDuplicatedContent,
        LR.M_AddPrizeConflictPreviewHeader,
        LR.M_AddPrizeConflictPreviewLine,
        LR.M_AddPrizeConflictPreviewEllipsis,
        LR.M_AddPrizeConflictPrimary,
        LR.M_AddPrizeConflictSecondary,
        LR.M_AddPrizeConflictKeepDuplicate,
        LR.M_AddPrizeConflictClose,
        LR.M_AddPrizeConflictUnnamed);

    private sealed record PrizeDraft(string Id, string Name, string Weight, string Count, string Tags);

    private static TextBox AddInputField(StackPanel? form, string label, string initialText = "")
    {
        var field = new StackPanel { Spacing = 4 };
        field.Children.Add(new TextBlock { Text = label });

        var input = new TextBox { Text = initialText, MinWidth = 320 };
        field.Children.Add(input);
        form?.Children.Add(field);
        return input;
    }

    private async Task<bool> ConfirmOverwriteAsync(int currentCount, int importCount)
    {
        var result = await new FAContentDialog
        {
            Title = LR.M_OverwriteTitle,
            Content = string.Format(LR.M_OverwriteContent, currentCount, importCount),
            PrimaryButtonText = LR.M_OverwritePrimary,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary;
    }

    internal async Task<bool> ConfirmDeleteAsync(string listName, int prizeCount)
    {
        var history = _historyQueryService.LoadPrizeHistory(listName);
        var overview = IAppHost.GetService<IOverviewStatisticsService>().Load();
        overview.Lottery.TryGetValue(listName, out var statistics);
        var request = new DestructiveActionConfirmRequest(
            LR.Page_Title,
            listName,
            [
                new DestructiveActionMetric(LR.M_DeleteList_MetricPrizes, prizeCount.ToString("N0")),
                new DestructiveActionMetric(LR.M_DeleteList_MetricHistoryRounds,
                    history?.TotalRounds.ToString("N0") ?? "—"),
                new DestructiveActionMetric(LR.M_DeleteList_MetricHistoryRecords,
                    history is null ? "—" : CountHistoryRecords(history.Prizes.Values).ToString("N0")),
                new DestructiveActionMetric(LR.M_DeleteList_MetricOverviewRounds,
                    (statistics?.TotalRounds ?? 0).ToString("N0")),
                new DestructiveActionMetric(LR.M_DeleteList_MetricOverviewDraws,
                    (statistics?.TotalDrawnCount ?? 0).ToString("N0"))
            ],
            LR.M_DeleteList_ImpactTitle,
            LR.M_DeleteList_Impact,
            LR.M_DeleteList_Irreversible,
            LR.M_DeleteList_Advice);
        var result = await new FAContentDialog
        {
            Title = LR.M_DeleteListTitle,
            Content = new ScrollViewer
            {
                MaxHeight = 540,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new DestructiveActionConfirmView(request)
            },
            PrimaryButtonText = LR.M_DeleteListPrimary,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary;
    }

    private static long CountHistoryRecords(IEnumerable<ProfileHistory> records) =>
        records.Sum(record => (long)(record?.Histories?.Count ?? 0));

    private async Task<string?> ShowListNameDialogAsync(string title, string primaryButtonText, string listName)
    {
        var textBox = new TextBox
        {
            Text = listName,
            PlaceholderText = LR.M_ListNamePlaceholder,
            MinWidth = 320
        };

        var result = await new FAContentDialog
        {
            Title = title,
            Content = textBox,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary ? textBox.Text?.Trim() : null;
    }

    private bool ValidateNewListName(string listName)
    {
        if (string.IsNullOrWhiteSpace(listName))
        {
            this.ShowWarningToast(LR.M_ListNameEmpty);
            return false;
        }

        if (listName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            this.ShowWarningToast(LR.M_ListNameInvalid);
            return false;
        }

        if (_catalogManager.PrizeListExists(listName))
        {
            this.ShowWarningToast(string.Format(LR.M_ListNameExists, listName));
            return false;
        }

        return true;
    }

    private string GetNewListName()
    {
        var defaultName = LR.C_DefaultListName;
        var candidateName = defaultName;
        var suffix = 2;

        while (_catalogManager.PrizeListExists(candidateName))
        {
            candidateName = $"{defaultName} {suffix}";
            suffix++;
        }

        return candidateName;
    }

    private async void OnPrizesImported(IReadOnlyList<Prize> prizes)
    {
        if (SelectedPrizeList == null)
            return;

        var currentCount = SelectedPrizeList.Prizes.Count;
        if (currentCount > 0 && !await ConfirmOverwriteAsync(currentCount, prizes.Count))
            return;

        if (!_catalogManager.ReplacePrizes(SelectedPrizeListName, prizes))
        {
            this.ShowWarningToast(RosterTransferText.Get("M_RuleSaveFailed"));
            return;
        }

        SelectedPrizeList = _catalogManager.LoadPrizeList(SelectedPrizeListName);
        OnPropertyChanged(nameof(SelectedPrizeList));
        SettingsView.Current?.CloseDrawer();
        EntriesChanged?.Invoke();
        _logger.LogInformation("已导入奖品池：目标奖品池={ListName}，导入数量={Count}。", SelectedPrizeListName, prizes.Count);
        this.ShowSuccessToast(string.Format(LR.M_ImportSuccess, prizes.Count, SelectedPrizeListName));
        IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.roster.import.done");

        // 整表替换后按历史记录体检一次：只提示，不拦。
        if (SelectedPrizeList != null)
        {
            var assessment = _eligibilityGuard.AssessPrizes(SelectedPrizeListName, SelectedPrizeList,
                RosterChangeKind.Replace);
            if (assessment.HasBlockedMembers)
                this.ShowWarningToast(string.Format(LR.M_PrizeEligibilityImportWarn, assessment.BlockedNames.Count));
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
