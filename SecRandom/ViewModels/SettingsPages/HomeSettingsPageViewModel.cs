using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Stats;
using SecRandom.Views.SettingsPages.ListManagement;
using Resources = SecRandom.Langs.SettingsPages.Home.Resources;

namespace SecRandom.ViewModels.SettingsPages;

public sealed partial class HomeSettingsPageViewModel : ViewModelBase
{
    [ObservableProperty] private long _totalRounds;
    [ObservableProperty] private long _totalDrawnCount;
    [ObservableProperty] private int _randomNumberTotalRounds;
    [ObservableProperty] private string _randomNumberLastDraw = Resources.M_NoDrawHistory;
    [ObservableProperty] private bool _hasRandomNumberRecords;

    public bool HasNoRandomNumberRecords => !HasRandomNumberRecords;

    partial void OnHasRandomNumberRecordsChanged(bool value) => OnPropertyChanged(nameof(HasNoRandomNumberRecords));

    private readonly IProfileCatalogManager _catalogManager;
    private readonly IOverviewStatisticsService _overviewStatistics;
    private readonly IRandomNumberStatisticsService _randomNumberStatistics;

    public HomeSettingsPageViewModel(
        MainConfigHandler configHandler,
        IProfileCatalogManager catalogManager,
        IOverviewStatisticsService overviewStatistics,
        IRandomNumberStatisticsService randomNumberStatistics) : base(configHandler)
    {
        _catalogManager = catalogManager;
        _overviewStatistics = overviewStatistics;
        _randomNumberStatistics = randomNumberStatistics;
    }

    public ObservableCollection<HomeProfileCard> Lists { get; } = [];
    public bool HasLists => Lists.Count > 0;
    public ObservableCollection<RandomNumberRangeRow> RandomNumberRanges { get; } = [];

    public void Refresh()
    {
        RefreshLists();
        RefreshRandomNumbers();
    }

    private void RefreshLists()
    {
        var overview = _overviewStatistics.Load();
        Lists.Clear();
        foreach (var choice in RosterChoice.Load(_catalogManager, true))
        {
            var key = choice.Key;
            var count = key.IsPrize
                ? _catalogManager.LoadPrizeList(key.Name)?.Prizes.Count(item => item.IsCandidate)
                : _catalogManager.LoadStudentList(key.Name)?.Students.Count(item => item.IsCandidate);
            var store = key.IsPrize ? overview.Lottery : overview.RollCall;
            store.TryGetValue(key.Name, out var statistics);
            Lists.Add(new HomeProfileCard(choice, count ?? 0, statistics?.TotalRounds ?? 0,
                statistics?.TotalDrawnCount ?? 0, FormatLastDrawnTime(statistics?.LastDrawAt)));
        }

        TotalRounds = Lists.Sum(card => (long)card.TotalRounds);
        TotalDrawnCount = Lists.Sum(card => (long)card.TotalDrawnCount);
        OnPropertyChanged(nameof(HasLists));
    }

    private void RefreshRandomNumbers()
    {
        var snapshot = _randomNumberStatistics.Load();
        RandomNumberTotalRounds = snapshot.TotalRounds;
        RandomNumberLastDraw = FormatLastDrawnTime(snapshot.LastDrawAt);

        RandomNumberRanges.Clear();
        foreach (var range in snapshot.Ranges)
        {
            RandomNumberRanges.Add(new RandomNumberRangeRow(
                $"{range.RangeStart} - {range.RangeEnd}",
                range.DrawCount,
                FormatLastDrawnTime(range.LastDrawAt)));
        }

        HasRandomNumberRecords = RandomNumberRanges.Count > 0;
    }

    private static string FormatLastDrawnTime(DateTime? time)
    {
        if (time is not { } lastDrawnTime || lastDrawnTime == DateTime.MinValue)
            return Resources.M_NoDrawHistory;

        var elapsed = DateTime.Now - lastDrawnTime;
        if (elapsed < TimeSpan.FromMinutes(1))
            return Resources.M_JustNow;
        if (elapsed < TimeSpan.FromHours(1))
            return string.Format(Resources.M_MinutesAgo, (int)elapsed.TotalMinutes);
        if (lastDrawnTime.Date == DateTime.Today)
            return string.Format(Resources.M_TodayAt, lastDrawnTime.ToString("t", CultureInfo.CurrentCulture));
        if (lastDrawnTime.Date == DateTime.Today.AddDays(-1))
            return string.Format(Resources.M_YesterdayAt, lastDrawnTime.ToString("t", CultureInfo.CurrentCulture));

        return lastDrawnTime.ToString("g", CultureInfo.CurrentCulture);
    }
}

public record HomeProfileCard(
    RosterChoice List,
    int RecordCount,
    int TotalRounds,
    int TotalDrawnCount,
    string LastDrawnTime);

public record RandomNumberRangeRow(
    string Range,
    int DrawCount,
    string LastDrawnTime);
