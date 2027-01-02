using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Views;
using SecRandom.Services.Draw;
using SecRandom.Services.ViewEngine;
using SecRandom.ViewModels.MainPages;
using SR = SecRandom.Langs.MainPages.RemainingList.Resources;

namespace SecRandom.Views.MainPages;

public sealed partial class RemainingListView : ViewBase
{
    private readonly RemainingListSource _source;
    private readonly string _emptyText;
    private readonly IPluginEventBus? _events;
    private readonly QuickDrawPageViewModel? _quickDraw;
    private readonly ILogger<RemainingListView>? _logger;
    private RemainingListSnapshot _snapshot = RemainingListSnapshot.Empty;
    private volatile IReadOnlyList<DrawChoice> _choices = [];
    private IDisposable? _drawSubscription;
    private IDisposable? _resetSubscription;
    private bool _updating;
    private bool _attached;
    private int _pending;
    private string? _notice;
    private bool _refreshAfterQuickDraw;

    public RemainingListView(RemainingListViewState state, ILogger<RemainingListView>? logger = null)
    {
        _source = state.Source;
        _events = state.Events;
        _quickDraw = state.QuickDraw;
        _emptyText = state.EmptyText;
        _logger = logger;
        Header = state.Title;
        InitializeComponent();
        States.SelectionChanged += (_, _) => ApplySearch();
        Compact.IsCheckedChanged += (_, _) => ApplySearch();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        if (_source.Owner is { } owner) owner.PropertyChanged += Owner_OnPropertyChanged;
        if (_quickDraw is not null) _quickDraw.PropertyChanged += QuickDraw_OnPropertyChanged;
        _drawSubscription = _events?.Subscribe<HostEvents.DrawCompleted>(draw =>
        {
            if (!draw.IsNumberDraw) QueueRefresh(draw.ListName, draw.PrizeListName);
            else if (draw.Students.Count > 0 && draw.Prizes.Count > 0) QueueRefresh(draw.ListName, null);
        });
        _resetSubscription = _events?.Subscribe<DrawProgressReset>(reset =>
            QueueRefresh(reset.List.IsPrize ? null : reset.List.Name, reset.List.IsPrize ? reset.List.Name : null));
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        if (_source.Owner is { } owner) owner.PropertyChanged -= Owner_OnPropertyChanged;
        if (_quickDraw is not null) _quickDraw.PropertyChanged -= QuickDraw_OnPropertyChanged;
        _drawSubscription?.Dispose();
        _resetSubscription?.Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    private void QuickDraw_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuickDrawPageViewModel.PendingList) && _refreshAfterQuickDraw && _quickDraw?.PendingList is null)
            QueueRefresh();
    }

    private void Owner_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IRemainingListOwner.RemainingCount) or nameof(IRemainingListOwner.CanEditDrawSettings))
            QueueRefresh();
    }

    // 提交事件可能来自后台线程，切到 UI 线程后再读取当前选项和筛选条件。
    private void QueueRefresh(string? members = null, string? prizes = null)
    {
        if (members is not null || prizes is not null)
        {
            var choices = _choices;
            if (!choices.Any(c => c.Key is { } key && key.Name == (key.IsPrize ? prizes : members))) return;
        }
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _pending, 0);
            if (_attached) Refresh();
        }, DispatcherPriority.Background);
    }

    private void ListPicker_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ListPicker.SelectedIndex >= 0) Refresh(resetScroll: true);
    }

    private void Refresh(bool resetScroll = false)
    {
        // 抽取落库时滚动动画可能仍在播放，等页面揭晓结果后再读进度。
        ListPicker.IsEnabled = _source.Owner?.CanEditDrawSettings ?? true;
        if (!ListPicker.IsEnabled && DataContext is RemainingListSnapshot) return;
        _updating = true;
        _refreshAfterQuickDraw = false;
        try
        {
            var selected = (ListPicker.SelectedItem as DrawChoice)?.Key;
            var choices = _source.Choices();
            if (!_choices.SequenceEqual(choices))
            {
                _choices = choices;
                ListPicker.ItemsSource = choices;
                ListPicker.SelectedItem = choices.FirstOrDefault(c => c.Key == selected) ?? choices.FirstOrDefault();
                resetScroll = true;
            }
            ListPicker.IsVisible = choices.Count > 1;
            ListTitle.IsVisible = choices.Count == 1;
            ListHeading.IsVisible = choices.Count > 0;
            var choice = ListPicker.SelectedItem as DrawChoice;
            _refreshAfterQuickDraw = _quickDraw?.PendingList is { } pending && choice?.Key == pending;
            if (_refreshAfterQuickDraw && !resetScroll) return;
            // 首次打开或切到正在抽的名单时，等待揭晓，不能保留另一列的条目。
            _notice = !ListPicker.IsEnabled || _refreshAfterQuickDraw ? SecRandom.Langs.MainPages.QuickDraw.Resources.M_Drawing
                : choices.Count == 0 ? SR.M_SelectList : null;
            _snapshot = _notice is null ? _source.Read(Math.Max(0, ListPicker.SelectedIndex))
                : RemainingListSnapshot.Empty with { ListName = choice?.Label ?? "" };
        }
        catch (Exception error)
        {
            _logger?.LogWarning(error, "无法更新剩余条目");
            _snapshot = RemainingListSnapshot.Empty with { ListName = (ListPicker.SelectedItem as DrawChoice)?.Label ?? "" };
            _notice = SR.M_ReadFailed;
        }
        finally { _updating = false; }
        DataContext = _snapshot;
        Summary.IsVisible = _notice is null;
        ArrangeToolbar(Layout.Bounds.Width);
        ApplySearch(resetScroll);
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) => ApplySearch();

    private void ClearSearch_OnClick(object? sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void ApplySearch(bool resetScroll = true)
    {
        if (!_attached || _updating) return;
        var state = _snapshot.HasStates && States.SelectedIndex >= 0
            ? (RemainingFilter)States.SelectedIndex : RemainingFilter.Available;
        var query = _snapshot.HasItems ? SearchBox.Text : null;
        var items = _snapshot.Search(query, state);
        var compact = Compact.IsChecked == true;
        var viewHint = compact ? SR.C_Cards : SR.C_Compact;
        ToolTip.SetTip(Compact, viewHint);
        Avalonia.Automation.AutomationProperties.SetName(Compact, viewHint);
        ClearSearch.IsVisible = !string.IsNullOrEmpty(query);
        MatchCount.IsVisible = !string.IsNullOrWhiteSpace(query) && items.Count > 0;
        MatchCount.Text = string.Format(SR.C_Matches, items.Count);
        EmptyMessage.Text = _notice ?? (!string.IsNullOrWhiteSpace(query) ? SR.M_NoMatch
            : state == RemainingFilter.Drawn ? SR.M_NoDraws
            : _snapshot.Unit == RemainingUnit.Groups ? SR.M_EmptyGroup
            : _snapshot.Total == 0 ? SR.M_Empty
            : _snapshot.Unit is RemainingUnit.Stock or RemainingUnit.Prizes ? SR.M_Exhausted : _emptyText);
        EmptyMessage.IsVisible = items.Count == 0;
        CardScroll.IsVisible = !compact && items.Count > 0;
        CompactScroll.IsVisible = compact && items.Count > 0;
        ItemsPresenter.ItemsSource = compact ? null : items;
        Rows.ItemsSource = compact ? items : null;
        if (resetScroll) (compact ? CompactScroll : CardScroll).ScrollToHome();
    }

    private void Layout_OnSizeChanged(object? sender, SizeChangedEventArgs e) => ArrangeToolbar(e.NewSize.Width);

    private void ArrangeToolbar(double width)
    {
        var narrow = width < 480 || !_snapshot.ShowProgress;
        Grid.SetColumnSpan(Summary, narrow ? 2 : 1);
        Grid.SetRow(ProgressLabel, narrow ? 1 : 0);
        Grid.SetColumn(ProgressLabel, narrow ? 0 : 1);
        Grid.SetColumnSpan(ProgressLabel, narrow ? 2 : 1);

        var stacked = width < 560 || !_snapshot.HasItems;
        Toolbar.RowSpacing = stacked && _snapshot.HasItems ? 10 : 0;
        SearchBox.Width = stacked ? double.NaN : 320;
        Grid.SetColumnSpan(SearchBox, stacked ? 2 : 1);
        Grid.SetColumnSpan(ListHeading, stacked ? 2 : 1);
        Grid.SetRow(SearchBox, stacked ? 1 : 0);
        Grid.SetColumn(SearchBox, stacked ? 0 : 1);
    }

    private void Cards_OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var panel = (UniformGrid)sender!;
        // Leave room for two short names across on a phone and wider cards on desktop.
        var width = e.NewSize.Width + panel.ColumnSpacing;
        panel.Columns = width < 316 ? 1 : Math.Clamp((int)(width / 196), 2, 6);
    }
}
