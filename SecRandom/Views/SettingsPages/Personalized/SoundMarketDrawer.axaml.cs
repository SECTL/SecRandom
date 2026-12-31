using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Configuration;
using SecRandom.Services.Draw;
using SecRandom.Services.Music;
using Common = SecRandom.Langs.Common.Resources;
using Audio = SecRandom.Langs.SettingsPages.Personalized.Music.Resources;
using LR = SecRandom.Langs.SettingsPages.Personalized.SoundEffects.Resources;

namespace SecRandom.Views.SettingsPages.Personalized;

public partial class SoundMarketDrawer : UserControl, IDrawerCloseAware
{
    private readonly SoundMarketService _market;
    private readonly MusicLibraryService _library;
    private readonly DrawAudioService _audio;
    private readonly Action<string?> _refresh;
    private readonly string _version;
    private readonly MarketDrawerState _state;
    private SoundMarketCard[] _cards = [];
    private bool _working;
    private bool _previewing;
    private int _previewRequest;
    private (MarketItem Entry, byte[][] Clips)? _previewCache;

    internal SoundMarketDrawer(SoundMarketService market, MusicLibraryService library, DrawAudioService audio,
        Action<string?> refresh, string? version = null)
    {
        _version = version ?? MarketCatalog.HostVersion;
        (_market, _library, _audio, _refresh) = (market, library, audio, refresh);
        InitializeComponent();
        _state = new(RefreshButton, Tools, ListScroll, Status, DownloadBar, Transfer, RetryButton);
        FilterBox.ItemsSource = new[] { Common.C_MarketAll, LR.C_Themes, Common.C_MarketInstalled }.Concat(SoundMarketCard.Labels).ToArray();
        FilterBox.SelectedIndex = 0;
        Loaded += Refresh_OnClick;
        Unloaded += (_, _) => Close();
    }

    private void Close_OnClick(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();
    private void Stop_OnClick(object? sender, RoutedEventArgs e) => StopPreview();

    private void StopPreview()
    {
        _previewRequest++;
        if (_previewing) _audio.StopEffect();
        _previewing = false;
    }

    private async void Refresh_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_state.Busy || _working) return;
        StopPreview();
        _cards = [];
        _previewCache = null;
        var cards = await _state.RunAsync(LR.M_Loading, LR.M_Network, LR.M_Invalid, async (progress, token) =>
        {
            var items = await _market.Catalog.LoadAsync(progress, token).ConfigureAwait(false);
            return items.OrderByDescending(item => item.Sounds!.Length)
                .Select(item => new SoundMarketCard(item, _library.GetSoundState(item.Sounds!), _version)).ToArray();
        });
        if (cards is null) return;
        _cards = cards;
        Filter();
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) => Filter();
    private void FilterBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => Filter();

    private void Filter(bool reset = true)
    {
        if (_cards.Length == 0 || _state.Busy || !Tools.IsEnabled) return;
        var matches = _cards.Where(card => card.Matches(FilterBox.SelectedIndex, SearchBox.Text?.Trim())).ToArray();
        Packs.ItemsSource = matches;
        if (reset) ListScroll.ScrollToHome();
        _state.Show(matches.Length == 0 ? LR.M_NoSounds : null);
    }

    private void Preview_OnClick(object? sender, RoutedEventArgs e) => Run(sender, preview: true);
    private void Get_OnClick(object? sender, RoutedEventArgs e) => Run(sender);
    private void Apply_OnClick(object? sender, RoutedEventArgs e) => Run(sender, apply: true);

    private async void Run(object? sender, bool preview = false, bool apply = false)
    {
        if (_state.Busy || _working || sender is not Button { CommandParameter: SoundMarketCard { Compatible: true } card }
            || card.Selection < 0 || card.Selection >= card.Choices.Length) return;
        var token = _state.Token;
        // Network requests are guarded by MarketDrawerState. Once playback starts, the next
        // click may arrive before its continuation returns to the UI thread.
        if (!preview) _working = true;
        StopPreview();
        var request = _previewRequest;
        try
        {
            var sounds = card.Entry.Sounds!;
            var index = card.Theme ? card.Selection : 0;
            SoundEffectEvent? target = card.Theme ? null : SoundMarketCard.Events[card.Selection];
            if (apply)
            {
                var changes = sounds.Select(sound => SoundMarketCard.Label(target?.ToString() ?? sound.Trigger) +
                    " → " + SoundMarketCard.Name(sound));
                var result = await new FAContentDialog
                {
                    Title = card.Title,
                    Content = LR.M_Confirm + "\n\n" + string.Join("\n", changes),
                    PrimaryButtonText = LR.C_Confirm,
                    CloseButtonText = Audio.C_Cancel,
                    DefaultButton = FAContentDialogButton.Close
                }.ShowAsync(TopLevel.GetTopLevel(this));
                if (result != FAContentDialogResult.Primary || token.IsCancellationRequested) return;
            }
            if (card.Installed)
            {
                if (preview)
                {
                    _previewing = true;
                    if (!await _audio.PlayEffectAsync(sounds[index].FileName) && !token.IsCancellationRequested &&
                        request == _previewRequest) this.ShowErrorToast(Audio.M_EffectFailed);
                    return;
                }
            }
            else
            {
                var offset = ListScroll.Offset;
                var clips = preview && _previewCache is { } cache && cache.Entry == card.Entry
                    ? cache.Clips
                    : await _state.RunAsync(string.Format(Common.C_MarketGetting, card.Title), LR.M_Network,
                    LR.M_Invalid, (progress, ct) => _market.DownloadAsync(card.Entry, _version, preview, progress, ct));
                if (clips is null || token.IsCancellationRequested) return;
                ListScroll.Offset = offset;
                if (preview)
                {
                    if (_previewRequest != request) return;
                    _previewCache = (card.Entry, clips);
                    _previewing = true;
                    if (!await _audio.PreviewEffectAsync(clips[index]) && !token.IsCancellationRequested &&
                        request == _previewRequest) this.ShowErrorToast(Audio.M_EffectFailed);
                    return;
                }
                await _library.InstallSoundsAsync(sounds, clips, token);
                if (token.IsCancellationRequested) return;
                _refresh(sounds[index].FileName);
                foreach (var other in _cards.Where(c => c.Entry.Sounds!.Intersect(sounds).Any()))
                    other.Update(_library.GetSoundState(other.Entry.Sounds!));
                Filter(false);
            }
            if (apply) _library.ApplySounds(sounds, target);
            this.ShowSuccessToast(!apply ? LR.M_Installed : _library.EffectSettings.Enabled ? LR.M_Applied : LR.M_AppliedOff);
        }
        catch (Exception ex) { if (!token.IsCancellationRequested) this.ShowErrorToast(LR.M_SaveFailed, ex); }
        finally { if (!preview) _working = false; }
    }

    private void Close()
    {
        StopPreview();
        _previewCache = null;
        _state.Dispose();
        Packs.ItemsSource = null;
        _cards = [];
    }

    Task IDrawerCloseAware.OnDrawerClosedAsync()
    {
        Close();
        return Task.CompletedTask;
    }
}

internal sealed class SoundMarketCard(MarketItem entry, SoundInstallState state, string? version = null) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    internal static readonly SoundEffectEvent[] Events = Enum.GetValues<SoundEffectEvent>();
    internal static string[] Labels => [Audio.S_ButtonClick, Audio.S_DrawAnimation, Audio.S_DrawResult, Audio.S_TimerTick, Audio.S_TimerEnd];
    internal static string Label(string trigger) => Labels[Array.FindIndex(Events, e => e.ToString() == trigger)];
    internal static string Name(SoundClipInfo sound) => Localized(sound.Title, sound.TitleEn, sound.TitleJa);
    private static string Localized(string zh, string en, string ja) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "zh" => zh, "ja" => ja, _ => en
    };

    internal MarketItem Entry => entry;
    internal bool Theme => entry.Sounds!.Length > 1;
    internal bool Installed => state == SoundInstallState.Installed;
    public string Title => Localized(entry.Title, entry.TitleEn, entry.TitleJa!);
    public string Version => "v" + entry.Version;
    public string Subtitle => string.Join("  ·  ", Theme ? LR.C_Themes : Label(entry.Sounds![0].Trigger),
        string.Format(LR.C_Time, entry.Sounds!.Sum(s => s.DurationMs) / 1000d), entry.Author);
    public string Stats => MarketDrawerState.Stats(entry);
    public bool Compatible { get; } = entry.Supports(version ?? MarketCatalog.HostVersion);
    public string ChoiceLabel => Theme ? LR.C_Sample : LR.C_Target;
    public string[] Choices { get; } = entry.Sounds!.Length > 1
        ? entry.Sounds.Select(s => Label(s.Trigger) + " · " + Name(s)).ToArray() : Labels;
    public int Selection { get; set; } = entry.Sounds!.Length > 1 ? 0 : Array.FindIndex(Events, e => e.ToString() == entry.Sounds![0].Trigger);
    public string ApplyLabel => Theme ? LR.C_Apply : LR.C_Bind;
    public bool CanDownload => Compatible && !Installed;
    public string DownloadLabel => !Compatible ? Common.C_MarketUpgrade : Installed ? Common.C_MarketInstalled :
        state == SoundInstallState.Update ? LR.C_Update : LR.C_Download;

    internal void Update(SoundInstallState current)
    {
        state = current;
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(DownloadLabel));
    }

    internal bool Matches(int filter, string? text) => (filter switch
    {
        1 => Theme,
        2 => Installed,
        >= 3 => !Theme && entry.Sounds![0].Trigger == Events[filter - 3].ToString(),
        _ => true
    }) && (string.IsNullOrWhiteSpace(text) || new[] { entry.Id, entry.Title, entry.TitleEn, entry.TitleJa!, entry.Author!, Subtitle }
        .Concat(entry.Sounds!.SelectMany(s => new[] { s.Title, s.TitleEn, s.TitleJa }))
        .Any(value => value.Contains(text, StringComparison.OrdinalIgnoreCase)));
}
