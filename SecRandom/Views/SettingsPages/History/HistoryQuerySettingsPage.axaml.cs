using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Icons;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Views.SettingsPages.History;

[PageInfo("settings.history.rollCall", FluentIcons.HistoryFilled, "settings.history")]
public partial class HistoryQuerySettingsPage : UserControl
{
    private readonly MainConfigModel _config = IAppHost.GetService<MainConfigHandler>().Data;
    private RollCallHistorySettingsPage? _groupTable;
    private LotteryHistorySettingsPage? _stockTable;
    private bool _updatingChoices;
    private DrawListKey[]? _displayedOrder;

    public HistoryQuerySettingsPage()
    {
        InitializeComponent();
        ReloadChoices();
        Loaded += (_, _) =>
        {
            _config.PropertyChanged += OnConfigChanged;
            SyncRosterOrder();
        };
        Unloaded += (_, _) => _config.PropertyChanged -= OnConfigChanged;
    }

    // Main and mobile history are read-only; only the settings route offers group migration.
    public bool ShowHistoryGroupMigration
    {
        get;
        set
        {
            field = value;
            if (_groupTable is not null) _groupTable.ShowHistoryGroupMigration = value;
            if (_stockTable is not null) _stockTable.ShowHistoryGroupMigration = value;
        }
    } = true;

    private void OnRefresh(object? sender, RoutedEventArgs e) => ReloadChoices();

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainConfigModel.DrawListOrder))
            Dispatcher.UIThread.Post(SyncRosterOrder);
    }

    private void SyncRosterOrder()
    {
        if (IsLoaded && !ReferenceEquals(_displayedOrder, _config.DrawListOrder))
            ReloadChoices(refreshTable: false);
    }

    private void ReloadChoices(bool refreshTable = true)
    {
        var previous = (TutHistoryRoster.SelectedItem as RosterChoice)?.Key;
        _displayedOrder = _config.DrawListOrder;
        var choices = HistoryRosterChoices.Load(out _);
        var settings = _config.HistoryManagementSettings;
        var selected = choices.FirstOrDefault(item => item.Key == previous)
            ?? choices.FirstOrDefault(item => item.Key == new DrawListKey(settings.SelectedClassName, false))
            ?? choices.FirstOrDefault(item => item.Key == new DrawListKey(settings.SelectedPoolName, true))
            ?? choices.FirstOrDefault();

        _updatingChoices = true;
        try
        {
            TutHistoryRoster.ItemsSource = choices;
            TutHistoryRoster.SelectedItem = selected;
            TutHistoryRoster.IsEnabled = choices.Count > 0;
        }
        finally
        {
            _updatingChoices = false;
        }
        if (refreshTable || previous != selected?.Key)
            ShowTable(selected);
    }

    private void OnRosterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updatingChoices)
            ShowTable(TutHistoryRoster.SelectedItem as RosterChoice);
    }

    // 两张表共用一个名单选择框，切换表格时将它放在当前筛选栏的第一位。
    private void UseFilters(WrapPanel filters)
    {
        if (TutHistoryRoster.Parent is not WrapPanel current || current == filters) return;
        current.Children.Remove(TutHistoryRoster);
        current.Children.Remove(RefreshHistory);
        filters.Children.Insert(0, TutHistoryRoster);
        filters.Children.Add(RefreshHistory);
    }

    private void ShowTable(RosterChoice? choice)
    {
        EmptyFilters.IsVisible = EmptyHistory.IsVisible = choice is null;
        if (choice is null)
        {
            UseFilters(EmptyFilters);
            HistoryTable.Content = null;
            return;
        }

        // Keep the two projections independent and load only the table being viewed.
        var key = choice.Key;
        if (key.IsPrize)
        {
            if (_stockTable is null)
                _stockTable = new LotteryHistorySettingsPage { ShowHistoryGroupMigration = ShowHistoryGroupMigration };
            else if (_stockTable.ViewModel.SelectedPoolName == key.Name)
                _stockTable.ViewModel.Refresh();
            _stockTable.ViewModel.SelectedPoolName = key.Name;
            UseFilters(_stockTable.HistoryFilters);
            HistoryTable.Content = _stockTable;
        }
        else
        {
            if (_groupTable is null)
                _groupTable = new RollCallHistorySettingsPage { ShowHistoryGroupMigration = ShowHistoryGroupMigration };
            else if (_groupTable.ViewModel.SelectedClassName == key.Name)
                _groupTable.ViewModel.Refresh();
            _groupTable.ViewModel.SelectedClassName = key.Name;
            UseFilters(_groupTable.HistoryFilters);
            HistoryTable.Content = _groupTable;
        }
    }
}
