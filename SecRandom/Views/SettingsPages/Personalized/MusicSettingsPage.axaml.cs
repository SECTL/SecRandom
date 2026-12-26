using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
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
        Library.Refresh();
        Loaded += (_, _) =>
        {
            Library.Tracks.CollectionChanged += Tracks_OnChanged;
            Tracks_OnChanged(null, null);
            if (SupportsEffects) RefreshEffects();
        };
        _volumeSave.Tick += (_, _) => SaveEffects();
        Unloaded += (_, _) =>
        {
            Library.Tracks.CollectionChanged -= Tracks_OnChanged;
            if (_volumeSave.IsEnabled) SaveEffects();
        };
        DataContext = this;
        InitializeComponent();
    }

    public MusicLibraryService Library { get; } = IAppHost.GetService<MusicLibraryService>();
    private DrawAudioService DrawAudio { get; } = IAppHost.GetService<DrawAudioService>();
    private void Tracks_OnChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasTracks));
    }

    public bool IsEmpty => Library.Tracks.Count == 0;
    public bool HasTracks => !IsEmpty;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private async Task<IReadOnlyList<IStorageFile>> PickAudioAsync(string title)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return [];

        return await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(title) { Patterns = ["*.mp3", "*.wav", "*.flac"] }
            ]
        });
    }

    private async void Import_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await PickAudioAsync(LR.C_Import);
            var imported = await Library.ImportAsync(files);
            if (imported.Count > 0)
                this.ShowSuccessToast(string.Format(LR.M_Imported, imported.Count));
            else if (files.Count > 0)
                this.ShowErrorToast(LR.M_ImportFailed);
        }
        catch (Exception)
        {
            this.ShowErrorToast(LR.M_ImportFailed);
        }
    }

    private async void Preview_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is MusicTrack track)
        {
            if (!await DrawAudio.PreviewAsync(track.Id))
                this.ShowErrorToast(LR.M_PreviewFailed);
        }
    }

    private async void StopPreview_OnClick(object? sender, RoutedEventArgs e)
    {
        await DrawAudio.StopAsync();
    }

    private async void Delete_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not MusicTrack track)
            return;

        var result = await new FAContentDialog
        {
            Title = LR.M_DeleteTitle,
            Content = string.Format(LR.M_DeleteContent, track.DisplayName),
            PrimaryButtonText = LR.M_DeletePrimary,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return;

        await DrawAudio.StopAsync();
        try
        {
            if (Library.Delete(track))
                this.ShowSuccessToast(string.Format(LR.M_DeleteSuccess, track.DisplayName));
            else
                this.ShowErrorToast(LR.M_DeleteFailed);
        }
        catch (Exception)
        {
            this.ShowErrorToast(LR.M_DeleteFailed);
        }
    }

    private readonly MainConfigHandler _config = IAppHost.GetService<MainConfigHandler>();
    private readonly DispatcherTimer _volumeSave = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _refreshing;
    public bool SupportsEffects => DrawAudio.SupportsEffects;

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

    private void RefreshEffects(string? selected = null)
    {
        _refreshing = true;
        try
        {
            var effects = Library.GetEffects();
            selected ??= (EffectPicker.SelectedItem as MusicSelection)?.Id;
            EffectPicker.ItemsSource = effects;
            EffectPicker.SelectedItem = effects.FirstOrDefault(item => item.Id == selected) ?? effects[0];

            var choices = effects.Prepend(new MusicSelection(string.Empty, LR.C_Silent)).ToList();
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

    private void EffectPicker_OnChanged(object? sender, SelectionChangedEventArgs e)
    {
        DeleteEffect.IsEnabled = EffectPicker.SelectedItem is MusicSelection item && System.IO.Path.HasExtension(item.Id);
    }

    private async void ImportEffect_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await PickAudioAsync(LR.C_ImportEffect);
            if (files.Count == 0) return;
            var imported = await Library.ImportEffectsAsync(files, DrawAudioService.IsShortEffect);
            RefreshEffects(imported.LastOrDefault()?.Id);
            if (imported.Count == files.Count)
                this.ShowSuccessToast(string.Format(LR.M_EffectImported, imported.Count));
            else
                this.ShowWarningToast(string.Format(LR.M_EffectSkipped, imported.Count, files.Count - imported.Count));
        }
        catch (Exception ex) { this.ShowErrorToast(LR.M_EffectImportFailed, ex); }
    }

    private async void PreviewEffect_OnClick(object? sender, RoutedEventArgs e)
    {
        if (EffectPicker.SelectedItem is MusicSelection item && !await DrawAudio.PlayEffectAsync(item.Id))
            this.ShowErrorToast(LR.M_EffectFailed);
    }

    private void StopEffect_OnClick(object? sender, RoutedEventArgs e) => DrawAudio.StopEffect();

    private async void DeleteEffect_OnClick(object? sender, RoutedEventArgs e)
    {
        if (EffectPicker.SelectedItem is not MusicSelection item) return;
        var result = await new FAContentDialog
        {
            Title = LR.M_DeleteEffect,
            Content = string.Format(LR.M_DeleteEffectContent, item.DisplayName),
            PrimaryButtonText = LR.M_DeletePrimary,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary) return;

        DrawAudio.StopEffect();
        if (Library.DeleteEffect(item.Id))
        {
            RefreshEffects();
            this.ShowSuccessToast(string.Format(LR.M_DeleteSuccess, item.DisplayName));
        }
        else this.ShowErrorToast(LR.M_DeleteEffectFailed);
    }

    private void OnPropertyChanged(string propertyName)
    {
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
