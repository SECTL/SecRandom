using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Helpers;
using SecRandom.Services.Draw;
using SecRandom.Services.Notification;
using SecRandom.Shared.Models.Profile;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.ListManagement;
using SR = SecRandom.Langs.MainPages.RollCall.Resources;

namespace SecRandom.ViewModels.MainPages;

public sealed record DrawChoice(string Label, DrawListKey? Key)
{
    public override string ToString() => Label;
}

public sealed record DrawTagChoice(string Value)
{
    public static DrawTagChoice All { get; } = new("");
    public override string ToString() => Value.Length == 0 ? SR.O_AllTags
        : Value == SR.O_AllTags ? $"「{Value}」" : Value;
}

public sealed record DrawResultCell(string Header, RollCallResultItem Item);

public sealed partial class RollCallPageViewModel
{
    private readonly MultiListDrawService? _multiListDraw;
    private readonly RosterRuleService? _rules;
    private DrawMode _selectedRepeat;
    private DrawListKey[] _columns = [];
    private IReadOnlyList<DrawColumn> _lastColumns = [];
    private string _limitingList = string.Empty;
    private bool UsesColumns => _columns.Length != 0;
    public bool IsMultiList => _columns.Length > 1;
    public string SelectionSummary => IsMultiList ? string.Format(Text("M_ListCount"), _columns.Length) : string.Empty;
    internal static string Text(string key) => SR.ResourceManager.GetString(key, SR.Culture)!;

    private IDisposable? UseStudentRules() => UsesColumns || IsNumberMode || string.IsNullOrEmpty(SelectedStudentListName)
        ? null : _rules?.Use(new(SelectedStudentListName, false));

    public IReadOnlyList<DrawChoice> Choices { get; private set; } = [];
    public IReadOnlyList<DrawListKey> SelectedLists => UsesColumns ? _columns
        : IsNumberMode || string.IsNullOrEmpty(SelectedStudentListName) ? [] : [new(SelectedStudentListName, false)];

    public DrawChoice? SelectedChoice
    {
        get => IsMultiList ? null
            : Choices.FirstOrDefault(x => x.Key == (IsNumberMode ? null
                : UsesColumns ? _columns[0] : new DrawListKey(SelectedStudentListName, false)));
        set
        {
            if (value is null || _isRefreshingLists ||
                value == SelectedChoice || !CanEditDrawSettings) return;
            if (value.Key is { } key) SelectLists([key]);
            else SelectSingle(RosterSelection.None);
        }
    }

    internal void ApplyListPicker(IReadOnlyList<DrawListKey> order, IReadOnlySet<DrawListKey> included)
    {
        if (!CanEditDrawSettings || _playingProof || _isRefreshingLists || included.Count == 0) return;
        // 弹层打开期间目录仍可能变更。按当前目录校正完整草稿，再从上往下取勾选项。
        RefreshLists(order, included);
        if (IsMultiList && included.Count == _columns.Length && _columns.SequenceEqual(order.Where(included.Contains)))
            IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.rollcall.lists");
    }

    private void RefreshChoices(IReadOnlyList<DrawListKey> keys)
    {
        DrawChoice[] items = [new(NoListOption, null), .. RosterChoice.InOrder(keys).Select(item => new DrawChoice(
            item.WithReservedLabel(NoListOption).Label, item.Key))];
        // 两侧面板同时绑定同一个 VM。只在目录实际变更时替换 ItemsSource，绝不能在选中事件里重建它。
        if (Choices.SequenceEqual(items)) return;
        Choices = items;
        OnPropertyChanged(nameof(Choices));
    }

    private void RefreshSelection(IReadOnlyList<DrawListKey> keys, IReadOnlySet<DrawListKey>? draft)
    {
        var selected = SelectedLists;
        var included = draft?.ToHashSet() ?? selected.ToHashSet();
        var before = Choices.Select(c => c.Key).OfType<DrawListKey>().Where(included.Contains).ToArray();
        while (_pendingKeyChanges.TryDequeue(out var change))
            if (included.Remove(change.From) && change.To is { } replacement) included.Add(replacement);
        var after = keys.Where(included.Contains).ToArray();
        RefreshChoices(keys);
        if ((draft == null && !_hasExplicitSelection) || (after.Length == 0 && (selected.Count > 0 || draft != null)))
            ApplyDefaultList();
        else if (draft != null || !before.SequenceEqual(after))
        {
            if (!selected.SequenceEqual(after)) SelectLists(after);
            _hasExplicitSelection = SelectedLists.SequenceEqual(after);
        }
        OnPropertyChanged(nameof(SelectedChoice));
    }

    private void NotifyListMode()
    {
        OnPropertyChanged(nameof(IsNumberMode));
        OnPropertyChanged(nameof(IsGroupSelectorVisible));
        OnPropertyChanged(nameof(IsGenderSelectorVisible));
        OnPropertyChanged(nameof(IsHistoryGroupSelectorVisible));
        OnPropertyChanged(nameof(IsRemainingListButtonVisible));
        OnPropertyChanged(nameof(IsMultiList));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(SelectedChoice));
    }

    private void SelectSingle(string name)
    {
        if (SelectedStudentListName != name) SelectedStudentListName = name;
        else if (UsesColumns) ActivateSingle(name);
    }

    private void ReturnToSingleList()
    {
        if (UsesColumns) SelectSingle(SelectedStudentListName);
    }

    public void SelectLists(IReadOnlyList<DrawListKey> selected)
    {
        if (!CanEditDrawSettings || selected.Count == 0 || selected.Distinct().Count() != selected.Count ||
            !selected.All(key => Choices.Any(option => option.Key == key))) return;
        if (selected.Count == 1 && !selected[0].IsPrize)
        {
            SelectSingle(selected[0].Name);
            return;
        }
        if (_multiListDraw is null) return;
        try
        {
            var course = _linkageDrawCoordinator.GetCourseName();
            foreach (var column in CaptureColumns(selected)) _multiListDraw.Prepare(column, course);
            _columns = selected.ToArray();
            _hasExplicitSelection = !_isRefreshingLists;
            ClearUncommittedPreview();
            StatusText = SR.M_Ready;
            NotifyListMode();
            RefreshFilterOptions();
            RefreshCounts();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "无法读取所选名单");
            OnPropertyChanged(nameof(SelectedChoice));
            ShowDrawUnavailableToast(SR.M_DrawFailed);
        }
    }

    private string Label(DrawListKey key) => Choices.FirstOrDefault(c => c.Key == key)?.Label ?? key.Name;

    private DrawColumnSelection[] CaptureColumns(IReadOnlyList<DrawListKey> keys) =>
        keys[0] != _filterSource ? DrawColumnSelection.Create(keys)
        : DrawColumnSelection.Create(keys, IsGroupSelectorVisible ? CurrentGroupScope : "",
            IsGenderSelectorVisible ? CurrentGenderScope : "", CurrentHistoryGroup, IsGroupDraw, CurrentTagScope);

    private void RefreshColumnCounts(bool resetExhausted)
    {
        RemainingItems.Clear();
        try
        {
            var course = _linkageDrawCoordinator.GetCourseName();
            if (!IsMultiList)
            {
                var column = CaptureColumns(_columns)[0];
                var snapshot = _multiListDraw!.GetStockSnapshot(column, course);
                if (resetExhausted && snapshot.RemainingCount == 0 && _multiListDraw.ResetIfExhausted(column, course))
                    snapshot = _multiListDraw.GetStockSnapshot(column, course);
                TotalCount = snapshot.TotalCount;
                RemainingCount = snapshot.RemainingCount;
                _limitingList = Label(_columns[0]);
                foreach (var entry in snapshot.Remaining)
                    RemainingItems.Add(new(string.IsNullOrWhiteSpace(entry.Name) ? entry.Id : entry.Name,
                        entry.Id, entry.Name, string.Empty, string.Empty, entry.Tags));
                return;
            }
            var limit = CaptureColumns(_columns).Select(column =>
            {
                var remaining = _multiListDraw!.Remaining(column, course);
                if (resetExhausted && remaining == 0 && _multiListDraw.ResetIfExhausted(column, course))
                    remaining = _multiListDraw.Remaining(column, course);
                return (Key: column.List, Count: remaining);
            }).MinBy(x => x.Count);
            TotalCount = RemainingCount = limit.Count;
            _limitingList = Label(limit.Key);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "无法读取多名单抽取进度");
            TotalCount = RemainingCount = 0;
            _limitingList = string.Join(SR.M_ResultSeparator, _columns.Select(Label));
        }
        finally { DrawCount = Math.Clamp(DrawCount, 1, MaximumDrawCount); }
    }

    private async Task<bool> AuthorizeColumnsAsync(DrawListKey[] keys, bool reset)
    {
        var operations = keys.Select(key => key.IsPrize
            ? reset ? SecurityOperation.LotteryReset : SecurityOperation.LotteryStart
            : reset ? SecurityOperation.RollCallReset : SecurityOperation.RollCallStart).Distinct().ToArray();
        return await _linkageDrawCoordinator.AuthorizeAsync(operations, () => Task.CompletedTask,
                   onBlocked: ShowDrawAuthorizationNotice) && ReferenceEquals(keys, _columns);
    }

    private async Task ResetColumnsAsync()
    {
        var keys = _columns;
        var columns = CaptureColumns(keys);
        if (!await AuthorizeColumnsAsync(keys, true) || App.Current?.GetRootWindow() is not { } owner) return;
        var labels = keys.Select(Label).ToArray();
        var first = columns[0];
        var filters = new[] { first.DrawGroups ? DrawGroupsOption : first.Group, first.Gender, first.Tag };
        if (filters.Any(value => value.Length > 0))
            labels[0] += " (" + string.Join(SR.M_ResultSeparator, filters.Where(value => value.Length > 0)) + ")";
        var dialog = new FAContentDialog
        {
            Title = SR.C_Reset, PrimaryButtonText = SR.C_Reset, CloseButtonText = SR.C_Close,
            Content = string.Format(Text("M_ResetLists"), string.Join(SR.M_ResultSeparator, labels)),
            DefaultButton = FAContentDialogButton.Close
        };
        if (await dialog.ShowAsync(owner) != FAContentDialogResult.Primary || !ReferenceEquals(keys, _columns)) return;
        foreach (var column in columns) _multiListDraw!.Reset(column);
        ClearPresentation();
        MainView.ShowSuccessToast(SR.M_ResetDone);
    }

    private async Task DrawColumnsAsync(bool pushTutorialEvent, CapsuleAnchor? origin)
    {
        var keys = _columns;
        var columns = CaptureColumns(keys);
        var count = DrawCount;
        const NotificationSettingsType kind = NotificationSettingsType.RollCall;
        var fullscreenStarted = false;
        var committed = false;
        SetDrawCommandRunning(true);
        try
        {
            if (!await AuthorizeColumnsAsync(keys, false)) return;
            var course = _linkageDrawCoordinator.GetCourseName();
            _lastResultWasGroupDraw = _lastResultWasNumber = _lastResultWasPlayback = false;
            var fullscreen = _notificationService?.UsesFullscreenNotificationService(kind) == true;
            var checkImages = pushTutorialEvent && ResultDisplayHints.NeedsImages(Config, _notificationService, kind);
            IReadOnlyList<FullscreenResultItem> frozen = [];
            var scope = string.Join(SR.M_ResultSeparator, keys.Select(Label));
            var preview = Task.CompletedTask;
            if (AnimationEnabled || fullscreen || checkImages)
            {
                DrawColumn[] pools;
                using (DrawExecutionTrace.Measure("multi-list.page-candidate-pool"))
                    pools = columns.Select(column => _multiListDraw!.Preview(column, course)).ToArray();
                if (fullscreen || checkImages)
                    frozen = pools.SelectMany(MapColumn).ToArray();
                if (checkImages) ResultDisplayHints.WarnIfMissing(frozen);
                if (fullscreen)
                {
                    _notificationService!.BeginFullscreenPresentation(kind,
                        FullscreenNotificationComposer.CreateSeed(kind, frozen, TotalCount, RemainingCount, scope));
                    fullscreenStarted = true;
                }
                if (AnimationEnabled && pools.All(p => p.Students.Count + p.Prizes.Count > 0))
                {
                    var manual = AnimationSettings.Animation == AnimationMode.ManualStop;
                    preview = DrawTaskObserver.ObservePreviewAsync(ShowColumnPreviewAsync(pools, count), _logger, "multi-list");
                    // 手动模式保留原提交时点，按下停止前不能扣减库存。
                    if (manual) await preview;
                }
            }
            if (!ReferenceEquals(keys, _columns)) return;
            var results = await DrawTaskObserver.RunDrawAsync(_profileService,
                () => _multiListDraw!.DrawSelectedAsync(columns, count, course));
            if (results.Count != keys.Length)
            {
                ClearUncommittedPreview();
                ShowDrawUnavailableToast(SR.M_NoEligibleCandidates);
                return;
            }
            committed = true;
            var suppress = results.Any(r => r.SuppressPresentation);
            if (suppress) StopPreview();
            else await preview;
            using (DrawExecutionTrace.Measure("multi-list.result-build"))
                ShowColumns(results, count, false);
            DrawExecutionTrace.MarkMilestone("result-ready");
            if (!suppress) TriggerResultAnimation();
            if (_notificationService is not null)
            {
                // 只有整批提交成功后才发布；列表长度不同的候选池不能像最终结果那样按行转置。
                try
                {
                    var presentation = MapResultRows(results, count);
                    _notificationService.QueueColumns(presentation, suppress, origin);
                    if (_notificationService.UsesFullscreenNotificationService(kind))
                    {
                        var snapshot = FullscreenNotificationComposer.CreateSnapshot(kind, presentation, frozen,
                            TotalCount, Math.Max(0, RemainingCount - count), course, null, scope);
                        _notificationService.CompleteFullscreenPresentation(kind, snapshot, animate: !suppress);
                        fullscreenStarted = false;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "多名单抽取已完成，发布结果通知失败。");
                }
            }
            if (pushTutorialEvent)
                IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.rollcall.start");
            DrawTaskObserver.ObserveSideEffect(() => PlayResultMusicAsync(_lastResultStudents.FirstOrDefault()),
                _logger, "multi-list", "多名单结果音乐");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "多名单抽取未完成");
            ClearUncommittedPreview();
            ShowDrawUnavailableToast(SR.M_DrawFailed, FAInfoBarSeverity.Error);
        }
        finally
        {
            if (fullscreenStarted) _notificationService?.CancelFullscreenPresentation(kind);
            StopPreview();
            SetDrawCommandRunning(false);
            RefreshCounts(resetExhaustedColumns: committed && ReferenceEquals(keys, _columns));
        }
    }

    private static IReadOnlyList<FullscreenResultItem> MapColumn(DrawColumn column) => column.List.IsPrize
        ? FullscreenNotificationComposer.MapPrizes(column.Prizes, sourceKey: "prize:" + column.List.Name)
        : FullscreenNotificationComposer.MapStudents(column.Students, column.IsGroupDraw, sourceKey: "student:" + column.List.Name);

    internal static IReadOnlyList<FullscreenResultItem> MapResultRows(IReadOnlyList<DrawColumn> results, int count)
    {
        var columns = results.Select(MapColumn).ToArray();
        var items = new List<FullscreenResultItem>(columns.Length * count);
        for (var row = 0; row < count; row++)
            foreach (var column in columns)
                items.Add(column[row] with { ColumnCount = columns.Length });
        return items;
    }

    private async Task ShowColumnPreviewAsync(DrawColumn[] pools, int count)
    {
        using var stage = DrawExecutionTrace.Measure("multi-list.preview");
        using var cts = new CancellationTokenSource();
        _previewCts = cts;
        IsDrawing = true;
        var frames = AnimationSettings.Animation == AnimationMode.ManualStop ? int.MaxValue
            : Math.Clamp(AnimationSettings.AutoplayCount, 1, 999);
        try
        {
            await PlayAnimationMusicAsync(MusicSettings.AnimationMusic);
            var clock = new PreviewFrameClock(PreviewAnimationDuration);
            for (var frame = 0; frame < frames && !cts.IsCancellationRequested; ++frame)
            {
                ShowColumns(pools, count, true);
                TriggerPreviewAnimation();
                DrawExecutionTrace.MarkMilestone("preview-first-frame");
                await clock.WaitAsync(cts.Token);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_previewCts, cts)) StopPreview(); }
    }

    private void ShowColumns(IReadOnlyList<DrawColumn> results, int count, bool preview)
    {
        ResultItems.Clear();
        var headings = results.Select(c => Label(c.List)).ToArray();
        _lastColumns = preview ? [] : results;
        _lastResultStudents = preview ? [] : results.SelectMany(c => c.Students).ToList();
        for (var row = 0; row < count; row++)
        {
            var cells = new DrawResultCell[results.Count];
            for (var i = 0; i < results.Count; i++)
            {
                var column = results[i];
                var prize = column.List.IsPrize;
                var index = preview ? Random.Shared.Next(prize ? column.Prizes.Count : column.Students.Count) : row;
                var item = prize ? CreatePrizeCell(column.Prizes[index])
                    : CreateResultItem(column.Students[index], true, column.IsGroupDraw);
                cells[i] = new(headings[i], item);
            }
            ResultItems.Add(cells.Length == 1 ? cells[0].Item : cells[0].Item with
            {
                Cells = cells, Opacity = 1,
                DisplayText = string.Join(SR.M_ResultSeparator, cells.Select(c => c.Item.DisplayText).Where(text => text.Length > 0))
            });
        }
        IsResultVisible = true;
        ResultText = string.Join(Environment.NewLine, ResultItems.Select(item => item.DisplayText));
        OnPropertyChanged(nameof(ResultText));
    }

    private RollCallResultItem CreatePrizeCell(Prize prize)
    {
        var content = MainContent;
        var showImage = content.HasFlag(ResultContent.Image);
        var display = ResultPresentation.Format(content, prize.Name, prize.Id, tags: prize.Tags);
        var accent = ResolveAccentBrush();
        var defaults = Config.EffectiveDefaultDrawSettings;
        return new(display, prize.Name, prize.Id, "", "", prize.Tags,
            ResultDisplayHints.ShowTags(content, display, prize.Tags),
            accent, DrawColorHelper.ResolveTextBrush(accent, Config.Appearance.Theme), 1, false, "",
            showImage ? LotteryPageViewModel.BuildImage(prize) : null, showImage, defaults.StudentImagePosition,
            AvatarInitialResolver.Resolve(prize.Name, prize.Id), defaults.StudentImageSize);
    }
}
