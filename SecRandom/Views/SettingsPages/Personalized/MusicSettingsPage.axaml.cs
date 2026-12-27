using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Draw;
using SecRandom.Services.Music;
using LR = SecRandom.Langs.SettingsPages.Personalized.Music.Resources;

namespace SecRandom.Views.SettingsPages.Personalized;

[PageInfo("settings.personalized.music", FluentIcons.Speaker2Filled, "settings.personalized")]
public partial class MusicSettingsPage : UserControl, INotifyPropertyChanged
{
    private event PropertyChangedEventHandler? NotifyPropertyChanged;

    public MusicSettingsPage()
    {
        Loaded += (_, _) =>
        {
            if (SupportsEffects) RefreshEffects();
        };
        _volumeSave.Tick += (_, _) => SaveEffects();
        Unloaded += (_, _) =>
        {
            if (_volumeSave.IsEnabled) SaveEffects();
        };
        DataContext = this;
        InitializeComponent();
    }

    private MusicLibraryService Library { get; } = IAppHost.GetService<MusicLibraryService>();
    public bool SupportsEffects { get; } = IAppHost.GetService<DrawAudioService>().SupportsEffects;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private void OpenSoundEffects_OnClick(object? sender, RoutedEventArgs e) =>
        SettingsView.Current?.NavigateToPage(SoundEffectsSettingsPage.PageId);

    private void OpenMusicTracks_OnClick(object? sender, RoutedEventArgs e) =>
        SettingsView.Current?.NavigateToPage(MusicTracksSettingsPage.PageId);

    private readonly MainConfigHandler _config = IAppHost.GetService<MainConfigHandler>();
    private readonly DispatcherTimer _volumeSave = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _refreshing;

    public bool AutomaticEffects
    {
        get => Library.EffectSettings.Enabled;
        set
        {
            if (AutomaticEffects == value) return;
            Library.EffectSettings.Enabled = value;
            SaveEffects();
            if (value) S_AutomaticEffects.IsExpanded = true;
        }
    }

    public int EffectVolume
    {
        get => Library.EffectSettings.Volume;
        set
        {
            if (EffectVolume == value) return;
            Library.EffectSettings.Volume = value;
            OnPropertyChanged(nameof(EffectVolume));
            _volumeSave.Stop();
            _volumeSave.Start();
        }
    }

    private void RefreshEffects()
    {
        _refreshing = true;
        try
        {
            var choices = Library.GetEffects().Prepend(new MusicSelection(string.Empty, LR.C_Silent)).ToList();
            foreach (var box in new[] { ButtonClick, DrawAnimation, DrawResult, TimerTick, TimerEnd })
            {
                var id = Library.EffectSettings.Bindings.GetValueOrDefault(box.Name!);
                box.ItemsSource = choices;
                box.SelectedItem = choices.FirstOrDefault(item => item.Id == id) ?? choices[0];
            }
        }
        finally { _refreshing = false; }
    }

    private void Binding_OnChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || sender is not ComboBox { Name: { } name, SelectedItem: MusicSelection sound }) return;
        Library.EffectSettings.Bindings[name] = sound.Id;
        SaveEffects();
    }

    private void SaveEffects()
    {
        _volumeSave.Stop();
        try { _config.Save(); }
        catch (Exception ex) { this.ShowErrorToast(LR.M_SaveFailed, ex); }
    }

    private void OnPropertyChanged(string propertyName)
    {
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
