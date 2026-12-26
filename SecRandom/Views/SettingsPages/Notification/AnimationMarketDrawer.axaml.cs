using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Helpers.UI;
using SecRandom.Services.Configuration;
using Common = SecRandom.Langs.Common.Resources;
using SecRandom.Services.Notification;
using SkiaSharp;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

public partial class AnimationMarketDrawer : UserControl, IDrawerCloseAware
{
    private readonly AnimationMarketService _market;
    private readonly Func<string, bool> _installed;
    private readonly Func<FullscreenThemeService.Package, CancellationToken, Task> _install;
    private readonly MarketDrawerState _state;
    private readonly string _version;
    private CancellationTokenSource? _covers;
    private bool _installing;
    private AnimationMarketCard[] _cards = [];

    internal AnimationMarketDrawer(AnimationMarketService market, Func<string, bool> installed,
        Func<FullscreenThemeService.Package, CancellationToken, Task> install, string? version = null)
    {
        (_market, _installed, _install) = (market, installed, install);
        InitializeComponent();
        _version = version ?? MarketCatalog.HostVersion;
        _state = new(RefreshButton, Tools, ListScroll, Status, DownloadBar, Transfer, RetryButton);
        FilterBox.ItemsSource = new[] { Common.C_MarketAll, Common.C_MarketCompatible, Common.C_MarketInstalled, Common.C_MarketAvailable };
        FilterBox.SelectedIndex = 0;
        Loaded += Refresh_OnClick;
        Unloaded += (_, _) => Close();
    }

    private void Close_OnClick(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();

    private async void Refresh_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_state.Busy || _installing) return;
        ClearCards();
        var entries = await _state.RunAsync(LR.M_ThemeLoading, LR.M_ThemeMarketNetwork, LR.M_ThemeMarketInvalid,
            _market.Catalog.LoadAsync);
        if (entries is null) return;
        _cards = entries.Select(item => new AnimationMarketCard(item, _installed("sectl." + item.Id), item.Supports(_version))).ToArray();
        Filter();
        _covers = CancellationTokenSource.CreateLinkedTokenSource(_state.Token);
        var token = _covers.Token;
        foreach (var batch in _cards.Chunk(4))
        {
            if (token.IsCancellationRequested) break;
            await Task.WhenAll(batch.Select(card => card.LoadCoverAsync(_market, token)));
        }
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) => Filter();
    private void FilterBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => Filter();

    private void Filter()
    {
        if (_cards.Length == 0 || _state.Busy || !Tools.IsEnabled) return;
        var query = SearchBox.Text?.Trim();
        var matches = _cards.Where(card => (FilterBox.SelectedIndex switch
        {
            1 => card.Compatible,
            2 => card.Installed,
            3 => !card.Installed,
            _ => true
        }) && (string.IsNullOrWhiteSpace(query) || card.Matches(query))).ToArray();
        Packs.ItemsSource = matches;
        ListScroll.ScrollToHome();
        _state.Show(matches.Length == 0 ? Common.C_MarketNoPacks : null);
    }

    private async void Get_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_state.Busy || _installing || sender is not Button { CommandParameter: AnimationMarketCard { Compatible: true } card }) return;
        var token = _state.Token;
        _installing = true;
        try
        {
            var entry = await _state.RunAsync(string.Format(Common.C_MarketGetting, card.Title), LR.M_ThemeMarketNetwork,
                LR.M_ThemeMarketInvalid, (progress, ct) => _market.DownloadAsync(card.Entry, _version, progress, ct));
            if (entry != null && !token.IsCancellationRequested) await _install(entry.Package, token);
        }
        catch (Exception ex) { if (!token.IsCancellationRequested) this.ShowErrorToast(LR.M_ThemeImportFailed, ex); }
        finally { _installing = false; }
    }

    private void ClearCards()
    {
        _covers?.Cancel();
        _covers?.Dispose();
        _covers = null;
        Packs.ItemsSource = null;
        foreach (var card in _cards) card.Cover?.Dispose();
        _cards = [];
    }

    private void Close()
    {
        _state.Dispose();
        ClearCards();
    }

    Task IDrawerCloseAware.OnDrawerClosedAsync()
    {
        Close();
        return Task.CompletedTask;
    }
}

internal sealed partial class AnimationMarketCard(MarketItem entry, bool installed, bool compatible) : ObservableObject
{
    private static bool Chinese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    public MarketItem Entry => entry;
    public string Title => Chinese ? entry.Title : entry.TitleEn;
    public string Description => Chinese ? entry.Description : entry.DescriptionEn;
    public string Version => entry.Version!;
    public string Stats => MarketDrawerState.Stats(entry);
    public bool Compatible => compatible;
    internal bool Matches(string query) => new[] { entry.Id, entry.Title, entry.TitleEn, entry.Description, entry.DescriptionEn, Version }
        .Any(text => text.Contains(query, StringComparison.OrdinalIgnoreCase));
    public bool Installed => installed;
    public string ActionLabel => !compatible ? Common.C_MarketUpgrade : installed ? LR.C_ThemeReplace : LR.C_ThemeGet;
    [ObservableProperty] private Bitmap? _cover;
    [ObservableProperty] private string _coverStatus = LR.M_ThemeLoading;

    internal async Task LoadCoverAsync(AnimationMarketService market, CancellationToken token)
    {
        try
        {
            var bytes = await market.FetchCoverAsync(entry, token);
            if (token.IsCancellationRequested) return;
            using (var codec = SKCodec.Create(new MemoryStream(bytes, writable: false)))
            {
                if (codec is null || codec.Info.Width > 1920 || codec.Info.Height > 1080 || codec.FrameCount > 1)
                    throw new InvalidDataException();
            }
            using var stream = new MemoryStream(bytes, writable: false);
            Cover = Bitmap.DecodeToWidth(stream, 720);
            CoverStatus = string.Empty;
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) CoverStatus = LR.M_ThemeNoCover;
        }
    }
}
