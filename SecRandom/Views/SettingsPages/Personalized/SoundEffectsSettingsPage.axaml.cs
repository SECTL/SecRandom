using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Services.Draw;
using SecRandom.Services.Music;
using AudioResources = SecRandom.Langs.SettingsPages.Personalized.Music.Resources;
using LR = SecRandom.Langs.SettingsPages.Personalized.SoundEffects.Resources;

namespace SecRandom.Views.SettingsPages.Personalized;

[PageInfo(PageId, FluentIcons.Speaker2Filled, "settings.personalized", isHide: true)]
public partial class SoundEffectsSettingsPage : UserControl
{
    internal const string PageId = "settings.personalized.music.effects";

    private MusicLibraryService Library { get; } = IAppHost.GetService<MusicLibraryService>();
    private DrawAudioService DrawAudio { get; } = IAppHost.GetService<DrawAudioService>();

    public SoundEffectsSettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshEffects();
    }

    private void RefreshEffects(string? selected = null)
    {
        var effects = Library.GetEffects();
        selected ??= (EffectPicker.SelectedItem as MusicSelection)?.Id;
        EffectPicker.ItemsSource = effects;
        EffectPicker.SelectedItem = effects.FirstOrDefault(item => item.Id == selected) ?? effects[0];
    }

    private void EffectPicker_OnChanged(object? sender, SelectionChangedEventArgs e)
    {
        DeleteEffect.IsEnabled = EffectPicker.SelectedItem is MusicSelection item && System.IO.Path.HasExtension(item.Id);
    }

    private void SoundMarket_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SettingsView.Current is not { IsPreviewMode: false } settings || !DrawAudio.SupportsEffects) return;
        settings.OpenDrawer(new SoundMarketDrawer(IAppHost.GetService<SoundMarketService>(), Library, DrawAudio, RefreshEffects));
    }

    private async void ImportEffect_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await AudioFilePicker.PickAsync(this, LR.C_ImportEffect);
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
            this.ShowErrorToast(AudioResources.M_EffectFailed);
    }

    private void StopEffect_OnClick(object? sender, RoutedEventArgs e) => DrawAudio.StopEffect();

    private async void DeleteEffect_OnClick(object? sender, RoutedEventArgs e)
    {
        if (EffectPicker.SelectedItem is not MusicSelection item) return;
        var result = await new FAContentDialog
        {
            Title = LR.M_DeleteEffect,
            Content = string.Format(LR.M_DeleteEffectContent, item.DisplayName),
            PrimaryButtonText = AudioResources.M_DeletePrimary,
            CloseButtonText = AudioResources.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary) return;

        DrawAudio.StopEffect();
        if (Library.DeleteEffect(item.Id))
        {
            RefreshEffects();
            this.ShowSuccessToast(string.Format(AudioResources.M_DeleteSuccess, item.DisplayName));
        }
        else this.ShowErrorToast(LR.M_DeleteEffectFailed);
    }
}
