using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Services.Security;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Enums;
using SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer;
using SecRandom.Services.RosterTransfer;
using SecRandom.Shared.Models.Profile;
using SecRandom.Views.SettingsPages;
using ProfileHistory = SecRandom.Shared.Models.Profile.History;
using LR = SecRandom.Langs.SettingsPages.ListManagement.RollCallList.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

[PageInfo("settings.listManagement.rollCallList", FluentIcons.PeopleListFilled)]
public partial class RollCallListSettingsPage : UserControl, INotifyPropertyChanged
{
    private readonly RosterRuleService _rules = IAppHost.GetService<RosterRuleService>();
    private readonly MainConfigModel _config = IAppHost.GetService<MainConfigHandler>().Data;
    private LotteryListSettingsPage? _inventoryTable;
    private bool _refreshing;
    private Window? _rosterWindow;
    private event PropertyChangedEventHandler? NotifyPropertyChanged;
    private readonly ILogger<RollCallListSettingsPage> _logger =
        IAppHost.GetService<ILogger<RollCallListSettingsPage>>();
    private readonly IProfileCatalogManager _catalogManager =
        IAppHost.GetService<IProfileCatalogManager>();
    private readonly IHistoryQueryService _historyQueryService =
        IAppHost.GetService<IHistoryQueryService>();
    private readonly IRosterEligibilityGuard _eligibilityGuard =
        IAppHost.GetService<IRosterEligibilityGuard>();

    public bool IsDesktop => App.IsDesktop;
    public string ExportListLabel => RosterTransferText.Get("C_Export");

    public RollCallListSettingsPage()
    {
        DataContext = this;
        InitializeComponent();
        InitializeRoundControls();
        // 命令栏拉宽后会先还原一项再判断宽度，再测量一次以免最后一项盖住更多按钮。
        TutRosterToolbar.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > e.PreviousSize.Width) TutRosterToolbar.InvalidateMeasure();
        };
        MemberGrid.CellEditEnded += OrderFieldEdited;
        RefreshLists(null);
        Loaded += (_, _) =>
        {
            _config.PropertyChanged += OrderChanged;
            _rosterWindow = TopLevel.GetTopLevel(this) as Window;
            if (_rosterWindow != null) _rosterWindow.Activated += OnWindowActivated;
            RefreshDrawProgress();
            UpdateOrder();
        };
    }

    public IReadOnlyList<RosterChoice> Choices { get; private set; } = [];
    public RosterChoice? CurrentChoice { get; private set; }
    public bool IsInventory => CurrentChoice?.Key.IsPrize == true;
    private string SelectedStudentListName => !IsInventory ? CurrentChoice?.Key.Name ?? string.Empty : string.Empty;
    public StudentList? SelectedStudentList { get; private set; }
    public bool HasAnyList => Choices.Count > 0;
    public bool HasSelectedList => IsInventory ? _inventoryTable?.HasSelectedList == true : SelectedStudentList != null;
    public string CurrentListLabel => CurrentChoice?.Label ?? LR.C_NoList;
    public string MarketLabel => RosterTransferText.Get("C_Market");
    public string VersionsLabel => RosterTransferText.Get("C_RosterVersions");
    public string EditLabel => RosterTransferText.Get("C_RuleEdit");
    public string AddItemLabel => IsInventory ? RosterTransferText.Get("C_RuleAddItem") : LR.C_AddMember;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private void RefreshLists(DrawListKey? preferred)
    {
        Choices = RosterChoice.InOrder(RosterOrder.Load(_catalogManager, _config,
            persist: SettingsView.Current?.IsPreviewMode != true));
        _refreshing = true;
        try
        {
            OnPropertyChanged(nameof(Choices));
            OnPropertyChanged(nameof(HasAnyList));
            SelectList(Choices.FirstOrDefault(choice => choice.Key == preferred) ?? Choices.FirstOrDefault());
        }
        finally { _refreshing = false; }
    }

    private void OrderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainConfigModel.DrawListOrder)) return;
        var order = _config.DrawListOrder;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsLoaded && ReferenceEquals(order, _config.DrawListOrder)) UpdateOrder();
        });
    }

    private void MoveRoster(int from, int to)
    {
        if (SettingsView.Current?.IsPreviewMode == true) return;
        var order = Choices.Select(choice => choice.Key).ToList();
        var moved = order[from];
        order.RemoveAt(from);
        order.Insert(to, moved);
        RosterOrder.Load(_catalogManager, _config, order);
        UpdateOrder();
    }

    // 只重排目录，保留当前表格及尚未保存的编辑，不触发切换名单或新增版本。
    private void UpdateOrder()
    {
        if (Choices.Select(choice => choice.Key).SequenceEqual(_config.DrawListOrder)) return;
        var keys = RosterOrder.Load(_catalogManager, _config, persist: false);
        if (Choices.Select(choice => choice.Key).SequenceEqual(keys)) return;
        _refreshing = true;
        try
        {
            Choices = RosterChoice.InOrder(keys);
            OnPropertyChanged(nameof(Choices));
            OnPropertyChanged(nameof(HasAnyList));
            if (Choices.FirstOrDefault(choice => choice.Key == CurrentChoice?.Key) is { } current)
            {
                CurrentChoice = current;
                OnPropertyChanged(nameof(CurrentChoice));
                OnPropertyChanged(nameof(CurrentListLabel));
            }
            else SelectList(Choices.FirstOrDefault());
        }
        finally { _refreshing = false; }
    }

    private void SelectList(RosterChoice? choice)
    {
        RemoveRuleColumns();
        _ruleGrid = null;
        CurrentChoice = choice;
        if (IsInventory && _inventoryTable == null)
        {
            InventoryHost.Content = _inventoryTable = new LotteryListSettingsPage(embedded: true);
            _inventoryTable.EntriesChanged += RefreshRuleColumns;
            _inventoryTable.EntryGrid.CellEditEnded += OrderFieldEdited;
        }
        _inventoryTable?.SetEmbeddedList(IsInventory ? choice!.Key.Name : string.Empty);
        SelectedStudentList = SelectedStudentListName.Length == 0 ? null : _catalogManager.LoadStudentList(SelectedStudentListName);
        OnPropertyChanged(nameof(CurrentChoice));
        OnPropertyChanged(nameof(IsInventory));
        OnPropertyChanged(nameof(AddItemLabel));
        OnPropertyChanged(nameof(CurrentListLabel));
        OnPropertyChanged(nameof(SelectedStudentList));
        OnPropertyChanged(nameof(HasSelectedList));
        ConfigureColumns();
    }

    private bool SaveSelectedStudentList()
    {
        return SelectedStudentList == null || _catalogManager.SaveStudentList(SelectedStudentList);
    }

    private bool SaveCurrentList()
    {
        if (SettingsView.Current?.IsPreviewMode == true || !HasSelectedList) return true;
        var saved = IsInventory ? _inventoryTable!.SaveSelectedPrizeList() : SaveSelectedStudentList();
        if (!saved) this.ShowWarningToast(RosterTransferText.Get("M_RuleSaveFailed"));
        return saved;
    }

    private void OnWindowActivated(object? sender, EventArgs e) => RefreshDrawProgress();

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_rosterWindow != null) _rosterWindow.Activated -= OnWindowActivated;
        _rosterWindow = null;
        ManageRoundsButton.Flyout?.Hide();
        _config.PropertyChanged -= OrderChanged;
        _orderDrag?.Cancel();
        SaveCurrentList();
    }

    private void AttachedSettings_OnSettingsChanged(object? sender, EventArgs e) => SaveCurrentList();

    private void ListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || sender is not ListBox { SelectedItem: RosterChoice choice } || choice == CurrentChoice) return;
        if (SaveCurrentList()) SelectList(choice);
        else OnPropertyChanged(nameof(CurrentChoice));
    }

    private void RefreshButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SaveCurrentList()) RefreshLists(CurrentChoice?.Key);
    }

    /// <summary>
    ///     表格里的「启用」勾选：先按历史记录体检，通过才写回 <see cref="Student.Exists" />。
    ///     CheckBox 是单向绑定，取消时把勾还原，模型不会被误改。
    /// </summary>
    private async void ExistsCheckBox_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.DataContext is not Student student || SelectedStudentList == null)
            return;

        var enable = box.IsChecked == true;
        if (student.Exists == enable)
            return;

        if (!await ConfirmRosterChangeAsync(student, enable ? RosterChangeKind.Enable : RosterChangeKind.Disable))
        {
            box.IsChecked = student.Exists;
            return;
        }

        student.Exists = enable;
        SaveSelectedStudentList();
        OnPropertyChanged(nameof(SelectedStudentList));
    }

    /// <summary>
    ///     一次名单变更的资格体检：通过就放行，全员失去候选资格时拦下，其余情况提醒并让用户决定。
    ///     判定只读历史记录（默认记录组），不看本轮的临时抽取记录。
    /// </summary>
    private async Task<bool> ConfirmRosterChangeAsync(Student student, RosterChangeKind change)
    {
        if (SelectedStudentList == null)
            return true;

        var assessment =
            _eligibilityGuard.AssessStudents(SelectedStudentListName, SelectedStudentList, change, student);

        switch (assessment.Status)
        {
            case EligibilityStatus.Allow:
                return true;

            case EligibilityStatus.Block:
                this.ShowWarningToast(LR.M_EligibilityNoCandidate);
                return false;

            default:
                var result = await new FAContentDialog
                {
                    Title = LR.M_EligibilityTitle,
                    Content = BuildEligibilityContent(assessment, student),
                    PrimaryButtonText = LR.C_EligibilityContinue,
                    CloseButtonText = LR.C_Cancel,
                    DefaultButton = FAContentDialogButton.Close
                }.ShowAsync(TopLevel.GetTopLevel(this));
                return result == FAContentDialogResult.Primary;
        }
    }

    private static string BuildEligibilityContent(RosterEligibilityResult assessment, Student student)
    {
        var lines = new List<string>();
        var name = string.IsNullOrWhiteSpace(student.Name) ? student.Id : student.Name;
        if (assessment.TargetHistoryCount > 0)
            lines.Add(string.Format(LR.M_EligibilityTargetCount, name, assessment.TargetHistoryCount));

        if (assessment.HasBlockedMembers)
            lines.Add(string.Format(LR.M_EligibilityBlockedSummary,
                assessment.Average.ToString("0.#", CultureInfo.CurrentCulture), assessment.Threshold,
                assessment.BlockedNames.Count, string.Join("、", assessment.BlockedNames)));

        if (!assessment.ListIsActive)
            lines.Add(LR.M_EligibilityInactive);

        return string.Join(Environment.NewLine, lines);
    }

    private async void EditTagsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: Student entry }) await EditTagsAsync(entry);
    }

    private async void BatchTagsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsInventory) await _inventoryTable!.EditTagsAsync();
        else await EditTagsAsync();
    }

    private Task EditTagsAsync(Student? entry = null)
    {
        var list = SelectedStudentList;
        if (list == null) return Task.CompletedTask;
        return RosterTagDialog.ShowAsync(this, list.Students.Select(item => new RosterTagRow(item)).ToArray(),
            entry, () => ReferenceEquals(list, SelectedStudentList), SaveSelectedStudentList, _logger);
    }

    private async void EditStudentButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Student student } || SelectedStudentList == null)
            return;

        var form = new StackPanel { Spacing = 8 };
        var exists = new CheckBox { IsChecked = student.Exists, Content = LR.C_Exists };
        form.Children.Add(exists);
        var id = AddInputField(form, LR.C_StudentId, student.Id);
        var name = AddInputField(form, LR.C_Name, student.Name);
        var gender = AddInputField(form, LR.C_Gender, student.Gender);
        var group = AddInputField(form, LR.C_Group, student.Group);
        var tags = RosterTagEditor.AppendTo(form, SelectedStudentList.Students.Select(item => item.Tags), student.Tags);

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

        var studentId = id.Text?.Trim() ?? string.Empty;
        var studentName = name.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(studentId) && string.IsNullOrWhiteSpace(studentName))
        {
            this.ShowWarningToast(LR.M_AddMemberRequired);
            return;
        }

        var nextExists = exists.IsChecked == true;
        if (nextExists != student.Exists && !await ConfirmRosterChangeAsync(student,
                nextExists ? RosterChangeKind.Enable : RosterChangeKind.Disable))
            return;

        student.Exists = nextExists;
        student.Id = studentId;
        student.Name = studentName;
        student.Gender = gender.Text?.Trim() ?? string.Empty;
        student.Group = group.Text?.Trim() ?? string.Empty;
        student.Tags = tags.Value;
        SaveSelectedStudentList();
        OnPropertyChanged(nameof(SelectedStudentList));
        RefreshRuleColumns();
    }

    private async void DeleteStudentButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: Student student } || SelectedStudentList == null)
            return;

        var displayName = string.IsNullOrWhiteSpace(student.Name) ? student.Id : student.Name;
        var students = SelectedStudentList.Students;
        var removal = ProfileSequenceNumbering.AnalyzeRemoval(
            students.Select(item => item.Id).ToList(), students.IndexOf(student));
        var choice = await SequenceNumberRemovalPrompt.ShowAsync(this, removal, displayName,
            SelectedStudentListName, students.Select(item => item.Name).ToList(), CreateRemovalText());
        if (choice == SequenceNumberRemovalChoice.Cancel)
            return;

        // 删除会抬高剩余成员的平均门槛，先按历史记录体检再落盘。
        if (!await ConfirmRosterChangeAsync(student, RosterChangeKind.Remove))
            return;

        var shiftedCount = 0;
        if (choice == SequenceNumberRemovalChoice.DeleteAndShift)
        {
            // 先按原下标前移，再删除；反过来会让被删成员之后的成员下标整体错位。
            foreach (var entry in removal.ShiftEntries)
                students[entry.Index].Id = entry.NewNumber.ToString(CultureInfo.InvariantCulture);
            shiftedCount = removal.ShiftEntries.Count;
        }

        if (!students.Remove(student))
        {
            this.ShowWarningToast(LR.M_DeleteMemberNotFound);
            OnPropertyChanged(nameof(SelectedStudentList));
            return;
        }

        SaveSelectedStudentList();
        OnPropertyChanged(nameof(SelectedStudentList));
        RefreshRuleColumns();
        _logger.LogInformation("已删除点名名单成员：名单={ListName}，记录={RecordId}，前移编号人数={ShiftedCount}。",
            SelectedStudentListName, student.RecordId, shiftedCount);
        this.ShowSuccessToast(shiftedCount > 0
            ? string.Format(LR.M_DeleteMemberShiftedSuccess, shiftedCount)
            : string.Format(LR.M_DeleteMemberSuccess, displayName));
    }

    private void ChangeCurrentListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        UpdateOrder();
        var control = (Control)Resources["ChangeCurrentListDrawer"]!;
        control.DataContext = this;
        SettingsView.Current?.OpenDrawer(control);
    }

    private async void AddListButton_OnClick(object? sender, RoutedEventArgs e) => await EditListAsync(null);

    private async void EditListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentChoice != null && HasSelectedList) await EditListAsync(CurrentChoice.Key);
    }

    private void MarketButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SettingsView.Current is not { IsPreviewMode: false } settings) return;
        settings.OpenDrawer(new RosterMarketDrawer(IAppHost.GetService<RosterMarketService>(),
            template => EditListAsync(null, template)));
    }

    private async Task EditListAsync(DrawListKey? existing, RosterMarketCard? template = null)
    {
        if (SettingsView.Current?.IsPreviewMode == true) return;
        try
        {
            var lists = RosterChoice.Load(_catalogManager, true).Select(item => item.Key).ToArray();
            var baseName = template?.Title ?? LR.C_DefaultListName;
            var name = existing?.Name ?? baseName;
            for (var suffix = 2; existing == null && lists.Any(item =>
                    string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)); suffix++)
                name = $"{baseName} {suffix}";
            var result = await RosterRuleEditor.ShowAsync(this, existing, name, lists, _rules, template?.List);
            if (result is not { } draft || SettingsView.Current?.IsPreviewMode == true || !SaveCurrentList()) return;
            if (existing is { } previous)
            {
                if (previous.IsPrize != draft.Key.IsPrize)
                {
                    if (!_rules.ChangeLayout(previous, draft.Key, draft.Rules))
                    {
                        this.ShowWarningToast(RosterTransferText.Get("M_RuleSaveFailed"));
                        RefreshLists(previous);
                        return;
                    }
                }
                else
                {
                    var rename = previous.Name != draft.Key.Name;
                    if (rename && !Rename(previous, draft.Key.Name))
                    {
                        this.ShowWarningToast(RosterTransferText.Get("M_RuleSaveFailed"));
                        return;
                    }
                    try
                    {
                        if (_rules.Get(draft.Key) != draft.Rules) _rules.Save(draft.Key, draft.Rules);
                    }
                    catch
                    {
                        // 如果规则保存失败，尝试退回原名。无论回滚结果如何都不再保存旧名称的快照。
                        if (rename) Rename(draft.Key, previous.Name);
                        throw;
                    }
                }
            }
            else if (!_rules.Create(draft.Key, draft.Rules, template?.List.Rows ?? [],
                         sourceIsPrize: template?.List.IsPrize ?? draft.Key.IsPrize))
            {
                this.ShowWarningToast(string.Format(LR.M_ListNameExists, draft.Key.Name));
                return;
            }

            RefreshLists(draft.Key);
            if (existing == null)
            {
                if (template != null) SettingsView.Current?.CloseDrawer();
                this.ShowSuccessToast(string.Format(LR.M_AddListSuccess, draft.Key.Name));
                IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.roster.created");
            }
            else this.ShowSuccessToast(RosterTransferText.Get("M_RuleSaved"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "保存名单及抽取规则失败。");
            this.ShowWarningToast(RosterTransferText.Get("M_RuleSaveFailed"));
            RefreshLists(CurrentChoice?.Key);
        }
    }

    private bool Rename(DrawListKey key, string name) => key.IsPrize
        ? _catalogManager.RenamePrizeList(key.Name, name)
        : _catalogManager.RenameStudentList(key.Name, name);

    private async void DeleteListButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentChoice == null || !HasSelectedList || SettingsView.Current?.IsPreviewMode == true) return;
        var key = CurrentChoice.Key;
        var confirmed = key.IsPrize
            ? await _inventoryTable!.ConfirmDeleteAsync(key.Name, _inventoryTable.SelectedPrizeList!.Prizes.Count)
            : await ConfirmDeleteAsync(key.Name, SelectedStudentList!.Students.Count);
        if (!confirmed) return;
        if (!await IAppHost.GetService<ISecurityService>().AuthorizeAsync(
                [SecurityOperation.ClearHistory, SecurityOperation.ClearOverview], () => System.Threading.Tasks.Task.CompletedTask)) return;
        var deleted = key.IsPrize
            ? _catalogManager.DeletePrizeList(key.Name, deleteHistory: true)
            : _catalogManager.DeleteStudentList(key.Name, deleteHistory: true);
        var next = Choices.FirstOrDefault(item => item.Key != key && item.Key.IsPrize == key.IsPrize);
        RefreshLists(next?.Key);
        if (!deleted)
        {
            this.ShowWarningToast(RosterTransferText.Get("M_RuleSaveFailed"));
            return;
        }
        this.ShowSuccessToast(string.Format(LR.M_DeleteListSuccess, key.Name));
    }

    private void ImportButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsInventory) { _inventoryTable!.ImportItems(); return; }
        if (SelectedStudentList == null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        var view = new RollCallListImportView(SelectedStudentListName, OnStudentsImported);
        SettingsView.Current?.OpenDrawer(view);
        _logger.LogInformation("打开点名名单导入面板：目标名单={ListName}。", SelectedStudentListName);
    }

    private void ExportButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsInventory) { _inventoryTable!.ExportItems(); return; }
        if (SelectedStudentList is null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        SettingsView.Current?.OpenDrawer(new RollCallListExportView(SelectedStudentListName,
            SelectedStudentList.Students.ToList()));
        _logger.LogInformation("打开点名名单导出面板：名单={ListName}，成员数={Count}。", SelectedStudentListName,
            SelectedStudentList.Students.Count);
    }

    private void VersionsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (CurrentChoice == null || !SaveCurrentList()) return;
        var key = CurrentChoice.Key;
        SettingsView.Current?.OpenDrawer(new RosterVersionDrawer(key.Name,
            key.IsPrize ? ProfileRosterKind.Lottery : ProfileRosterKind.RollCall, () => RefreshLists(
                (key.IsPrize ? _catalogManager.PrizeListExists(key.Name) : _catalogManager.StudentListExists(key.Name))
                    ? key : key with { IsPrize = !key.IsPrize })));
    }

    private async void AddMemberButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsInventory) { await _inventoryTable!.AddItemAsync(); return; }
        if (SelectedStudentList == null)
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        StudentDraft? draft = null;
        while (true)
        {
            draft = await ShowAddMemberFormAsync(draft);
            if (draft is null)
                return;

            if (string.IsNullOrWhiteSpace(draft.Id) && string.IsNullOrWhiteSpace(draft.Name))
            {
                this.ShowWarningToast(LR.M_AddMemberRequired);
                continue;
            }

            if (SelectedStudentList == null)
                return;

            var conflict = ProfileSequenceNumbering.Analyze(
                SelectedStudentList.Students.Select(student => student.Id).ToList(), draft.Id);
            if (conflict.Kind == SequenceNumberConflictKind.None)
            {
                await CommitNewStudentAsync(draft, draft.Id, insertIndex: null, shiftedCount: 0,
                    LR.M_AddMemberSuccess);
                return;
            }

            var choice = await SequenceNumberConflictPrompt.ShowAsync(this, conflict,
                SelectedStudentList.Students.Select(student => student.Name).ToList(), CreateConflictText());

            switch (choice)
            {
                case SequenceNumberConflictChoice.ShiftAndInsert:
                {
                    foreach (var entry in conflict.ShiftEntries)
                        SelectedStudentList.Students[entry.Index].Id =
                            entry.NewNumber.ToString(CultureInfo.InvariantCulture);
                    await CommitNewStudentAsync(draft, draft.Id, conflict.InsertIndex,
                        conflict.ShiftEntries.Count,
                        string.Format(LR.M_AddMemberShiftedSuccess, conflict.ShiftEntries.Count));
                    return;
                }

                case SequenceNumberConflictChoice.AppendAtEnd:
                {
                    var appendNumber = conflict.AppendNumber?.ToString(CultureInfo.InvariantCulture) ?? draft.Id;
                    await CommitNewStudentAsync(draft, appendNumber, insertIndex: null, shiftedCount: 0,
                        string.Format(LR.M_AddMemberAppendedSuccess, appendNumber));
                    return;
                }

                case SequenceNumberConflictChoice.KeepDuplicate:
                {
                    await CommitNewStudentAsync(draft, draft.Id, insertIndex: null, shiftedCount: 0,
                        LR.M_AddMemberDuplicateSuccess);
                    return;
                }

                default:
                    // 返回修改：保留用户已填写的内容，回到表单继续编辑
                    continue;
            }
        }
    }

    private async Task<StudentDraft?> ShowAddMemberFormAsync(StudentDraft? previous)
    {
        var form = new StackPanel { Spacing = 8 };
        var id = AddInputField(form, LR.C_StudentId, previous?.Id ?? string.Empty);
        var name = AddInputField(form, LR.C_Name, previous?.Name ?? string.Empty);
        var gender = AddInputField(form, LR.C_Gender, previous?.Gender ?? string.Empty);
        var group = AddInputField(form, LR.C_Group, previous?.Group ?? string.Empty);
        var tags = RosterTagEditor.AppendTo(form, SelectedStudentList?.Students.Select(item => item.Tags) ?? [],
            previous?.Tags);

        var dialog = new FAContentDialog
        {
            Title = LR.M_AddMemberTitle,
            Content = new ScrollViewer
            {
                MaxHeight = 420, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = form
            },
            PrimaryButtonText = LR.C_AddMember,
            CloseButtonText = LR.C_Cancel,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(previous?.Id) ||
                                     !string.IsNullOrWhiteSpace(previous?.Name),
            DefaultButton = FAContentDialogButton.Primary
        };

        void UpdateCanConfirm()
        {
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(id.Text) ||
                                            !string.IsNullOrWhiteSpace(name.Text);
        }

        id.TextChanged += (_, _) => UpdateCanConfirm();
        name.TextChanged += (_, _) => UpdateCanConfirm();
        var result = await dialog.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return null;

        return new StudentDraft(
            id.Text?.Trim() ?? string.Empty,
            name.Text?.Trim() ?? string.Empty,
            gender.Text?.Trim() ?? string.Empty,
            group.Text?.Trim() ?? string.Empty,
            tags.Value);
    }

    private async Task CommitNewStudentAsync(StudentDraft draft, string id, int? insertIndex, int shiftedCount,
        string toastMessage)
    {
        if (SelectedStudentList == null)
            return;

        var shouldOfferHistoryClear = ShouldOfferStudentHistoryClear(SelectedStudentList);
        var student = new Student
        {
            RecordId = Guid.NewGuid(),
            Id = id,
            Name = draft.Name,
            Gender = draft.Gender,
            Group = draft.Group,
            Tags = draft.Tags
        };

        // 新增会拉低平均值：按历史记录体检，超出门槛的现有成员和「清空历史」建议一起提示，
        // 不额外弹第二个对话框。
        var assessment = _eligibilityGuard.AssessStudents(SelectedStudentListName, SelectedStudentList,
            RosterChangeKind.Add, student);
        var blockedSummary = assessment.HasBlockedMembers ? BuildEligibilityContent(assessment, student) : null;
        shouldOfferHistoryClear |= assessment.HasBlockedMembers;

        if (insertIndex is { } index && index >= 0 && index <= SelectedStudentList.Students.Count)
            SelectedStudentList.Students.Insert(index, student);
        else
            SelectedStudentList.Students.Add(student);

        SaveSelectedStudentList();
        OnPropertyChanged(nameof(SelectedStudentList));
        RefreshRuleColumns();
        var listName = SelectedStudentListName;
        if (shouldOfferHistoryClear && await ConfirmClearStudentHistoryAsync(listName, blockedSummary))
            await IAppHost.GetService<ISecurityService>().AuthorizeAsync(SecurityOperation.ClearHistory, () =>
            {
                _catalogManager.ClearStudentHistory(listName);
                return Task.CompletedTask;
            });
        _logger.LogInformation("已向点名名单新增成员：名单={ListName}，当前成员数={Count}，顺延编号人数={ShiftedCount}。",
            SelectedStudentListName, SelectedStudentList.Students.Count, shiftedCount);
        this.ShowSuccessToast(toastMessage);
    }

    private static SequenceNumberRemovalText CreateRemovalText() => new(
        LR.M_DeleteMemberTitle,
        LR.M_DeleteMemberContent,
        LR.M_DeleteMemberShiftContent,
        LR.M_AddMemberConflictPreviewHeader,
        LR.M_AddMemberConflictPreviewLine,
        LR.M_AddMemberConflictPreviewEllipsis,
        LR.M_DeleteMemberPrimary,
        LR.M_DeleteMemberShiftPrimary,
        LR.M_DeleteMemberSecondary,
        LR.C_Cancel,
        LR.M_AddMemberConflictUnnamed);

    private static SequenceNumberConflictText CreateConflictText() => new(
        LR.M_AddMemberConflictTitle,
        LR.M_AddMemberConflictContent,
        LR.M_AddMemberConflictNotNumericContent,
        LR.M_AddMemberConflictDuplicatedContent,
        LR.M_AddMemberConflictPreviewHeader,
        LR.M_AddMemberConflictPreviewLine,
        LR.M_AddMemberConflictPreviewEllipsis,
        LR.M_AddMemberConflictPrimary,
        LR.M_AddMemberConflictSecondary,
        LR.M_AddMemberConflictKeepDuplicate,
        LR.M_AddMemberConflictClose,
        LR.M_AddMemberConflictUnnamed);

    private sealed record StudentDraft(string Id, string Name, string Gender, string Group, string Tags);

    private bool ShouldOfferStudentHistoryClear(StudentList list)
    {
        if (list.Students.Count == 0)
            return false;

        var history = _historyQueryService.LoadStudentHistory(SelectedStudentListName);
        if (history is null)
            return false;

        var uniqueLegacyKeys = ProfileRecordIdentity.BuildUniqueStudentLegacyKeySet(list.Students);
        return list.Students.All(student =>
            (ProfileRecordIdentity.GetStudentHistory(history, student, uniqueLegacyKeys.Contains)?.TotalCount ?? 0) > 0);
    }

    private async Task<bool> ConfirmClearStudentHistoryAsync(string listName, string? extraContent = null)
    {
        var content = string.Format(LR.M_AddMemberHistoryResetContent, listName);
        if (!string.IsNullOrWhiteSpace(extraContent))
            content = content + Environment.NewLine + Environment.NewLine + extraContent;

        var result = await new FAContentDialog
        {
            Title = LR.M_AddMemberHistoryResetTitle,
            Content = content,
            PrimaryButtonText = LR.M_AddMemberHistoryResetPrimary,
            CloseButtonText = LR.M_AddMemberHistoryResetSecondary,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));

        return result == FAContentDialogResult.Primary;
    }

    private static TextBox AddInputField(StackPanel form, string label, string initialText = "")
    {
        var field = new StackPanel { Spacing = 4 };
        field.Children.Add(new TextBlock { Text = label });

        var input = new TextBox { Text = initialText, MinWidth = 320 };
        field.Children.Add(input);
        form.Children.Add(field);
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

    private async Task<bool> ConfirmDeleteAsync(string listName, int memberCount)
    {
        var history = _historyQueryService.LoadStudentHistory(listName);
        var overview = IAppHost.GetService<IOverviewStatisticsService>().Load();
        overview.RollCall.TryGetValue(listName, out var statistics);
        var request = new DestructiveActionConfirmRequest(
            LR.Page_Title,
            listName,
            [
                new DestructiveActionMetric(LR.M_DeleteList_MetricMembers, memberCount.ToString("N0")),
                new DestructiveActionMetric(LR.M_DeleteList_MetricHistoryRounds,
                    history?.TotalRounds.ToString("N0") ?? "—"),
                new DestructiveActionMetric(LR.M_DeleteList_MetricHistoryRecords,
                    history is null ? "—" : CountHistoryRecords(history.Students.Values).ToString("N0")),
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

    private async void OnStudentsImported(IReadOnlyList<Student> students)
    {
        if (SelectedStudentList == null)
            return;

        var currentCount = SelectedStudentList.Students.Count;
        if (currentCount > 0 && !await ConfirmOverwriteAsync(currentCount, students.Count))
            return;

        if (!_catalogManager.ReplaceStudents(SelectedStudentListName, students))
        {
            this.ShowWarningToast(LR.M_SelectListFirst);
            return;
        }

        SelectedStudentList = _catalogManager.LoadStudentList(SelectedStudentListName);
        OnPropertyChanged(nameof(SelectedStudentList));
        RefreshRuleColumns();
        SettingsView.Current?.CloseDrawer();
        _logger.LogInformation("已导入点名名单：目标名单={ListName}，导入数量={Count}。", SelectedStudentListName, students.Count);
        this.ShowSuccessToast(string.Format(LR.M_ImportSuccess, students.Count, SelectedStudentListName));

        // 整表替换也可能让历史次数与新成员集合对不上：导入后按历史记录体检一次，只提示不拦。
        if (SelectedStudentList != null)
        {
            var assessment = _eligibilityGuard.AssessStudents(SelectedStudentListName, SelectedStudentList,
                RosterChangeKind.Replace);
            if (assessment.HasBlockedMembers)
                this.ShowWarningToast(string.Format(LR.M_EligibilityImportWarn, assessment.BlockedNames.Count));
        }
        // 名单导入教学：数据真的写进名单了，教学才继续
        IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.roster.import.done");
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
