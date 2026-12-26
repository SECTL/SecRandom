using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Services.Profiles;
using Common = SecRandom.Langs.Common.Resources;
using SecRandom.Services.Configuration;
using SecRandom.Services.RosterTransfer;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;
using PickingResources = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

public partial class RosterMarketDrawer : UserControl, IDrawerCloseAware
{
    private readonly RosterMarketService _service;
    private readonly Func<RosterMarketCard, Task> _use;
    private readonly MarketDrawerState _state;
    private readonly string _version;
    private static readonly string[] Methods = ["random", "fair", "inventory", "weighted"];
    private RosterMarketCard[] _cards = [];

    internal RosterMarketDrawer(RosterMarketService service, Func<RosterMarketCard, Task> use, string? version = null)
    {
        _service = service;
        _use = use;
        DataContext = this;
        InitializeComponent();
        _version = version ?? MarketCatalog.HostVersion;
        _state = new(RefreshButton, Tools, ListScroll, Status, DownloadBar, Transfer, RetryButton);
        FilterBox.ItemsSource = new[] { Common.C_MarketAll, Common.C_MarketCompatible,
            PickingResources.O_AlgorithmRandom, PickingResources.O_AlgorithmFair, Get("C_RuleInventory"), Get("C_RuleWeighted") };
        FilterBox.SelectedIndex = 0;
        Loaded += RefreshButton_OnClick;
        Unloaded += (_, _) => _state.Dispose();
    }

    public string Title => Get("C_Market");
    public string Description => Get("C_Market_D");
    public string SearchLabel => Get("C_MarketSearch");

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();
    private async void RefreshButton_OnClick(object? sender, RoutedEventArgs e) => await RefreshAsync();

    internal async Task RefreshAsync()
    {
        if (_state.Busy) return;
        _cards = [];
        Templates.ItemsSource = null;
        if (ApiEndpointKeys.RosterMarket == null)
        {
            _state.Show(Get("M_MarketMissingKey"), true);
            return;
        }
        var lists = await _state.RunAsync(Get("C_MarketLoading"), Get("M_MarketNetwork"), Get("M_MarketInvalid"),
            _service.Catalog.LoadAsync);
        if (lists is null) return;
        _cards = lists.Select(item => new RosterMarketCard(item, item.Supports(_version))).ToArray();
        Filter();
    }

    private void FilterBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => Filter();
    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) => Filter();

    private void Filter()
    {
        if (_cards.Length == 0 || _state.Busy || !Tools.IsEnabled) return;
        var query = SearchBox.Text?.Trim();
        var index = FilterBox.SelectedIndex;
        var matches = _cards.Where(card => (index switch
        {
            1 => card.Compatible,
            >= 2 => card.Entry.Method == Methods[index - 2],
            _ => true
        }) && (string.IsNullOrEmpty(query) || card.Matches(query))).ToArray();
        Templates.ItemsSource = matches;
        ListScroll.ScrollToHome();
        _state.Show(matches.Length == 0 ? Get("C_MarketNoMatches") : null);
    }

    private async Task<bool> EnsureDownloadedAsync(RosterMarketCard card)
    {
        if (_state.Busy || !card.Compatible) return false;
        if (card.Downloaded) return true;
        var list = await _state.RunAsync(string.Format(Common.C_MarketGetting, card.Title), Get("M_MarketNetwork"),
            Get("M_MarketInvalid"), (progress, token) => _service.DownloadAsync(card.Entry, _version, progress, token));
        if (list is null) return false;
        card.SetList(list);
        return true;
    }

    private async void Preview_OnExpanded(object? sender, RoutedEventArgs e)
    {
        if (sender is Expander { DataContext: RosterMarketCard card }) await EnsureDownloadedAsync(card);
    }

    private async void UseButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: RosterMarketCard card } && await EnsureDownloadedAsync(card))
            await _use(card);
    }

    Task IDrawerCloseAware.OnDrawerClosedAsync()
    {
        _state.Dispose();
        return Task.CompletedTask;
    }
}

internal sealed class RosterMarketCard(MarketItem entry, bool compatible) : ObservableObject
{
    private OfficialRoster? _list;
    public MarketItem Entry => entry;
    public bool Compatible => compatible;
    public bool Downloaded => _list != null;
    public OfficialRoster List => _list ?? throw new InvalidOperationException();
    public string Stats => MarketDrawerState.Stats(entry);
    private static bool English => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
    public string Title => English ? entry.TitleEn : entry.Title;
    public string Description => English ? entry.DescriptionEn : entry.Description;
    public string PreviewLabel => string.Format(Get("C_MarketPreview"), entry.Count);
    public string UseLabel => compatible ? Get("C_MarketUse") : Common.C_MarketUpgrade;
    public string Method => entry.Method switch
    {
        "inventory" => Get("C_RuleInventory"),
        "weighted" => Get("C_RuleWeighted"),
        "fair" => PickingResources.O_AlgorithmFair,
        _ => PickingResources.O_AlgorithmRandom
    };
    public string Preview => string.Join(Environment.NewLine, _list?.Rows.Select(FormatRow) ?? entry.Names!);

    internal void SetList(OfficialRoster list)
    {
        _list = list;
        OnPropertyChanged(nameof(Preview));
    }

    private static string FormatRow(RosterSeedRow row) => row switch
    {
        { Count: { } count } => $"{row.Name} · {Get("C_RosterField_Count")} {count}",
        { Weight: { } weight } => $"{row.Name} · {Get("C_RosterField_Weight")} {weight}",
        { Group: { } group } => $"{row.Name} · {group}",
        _ => row.Name
    };

    internal bool Matches(string query) => new[] { entry.Id, entry.Title, entry.TitleEn, entry.Description, entry.DescriptionEn, Method, Preview }
        .Any(text => text.Contains(query, StringComparison.OrdinalIgnoreCase));
}
