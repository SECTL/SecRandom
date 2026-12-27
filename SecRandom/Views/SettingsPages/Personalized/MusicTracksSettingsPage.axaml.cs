using System;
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
using LR = SecRandom.Langs.SettingsPages.Personalized.MusicTracks.Resources;

namespace SecRandom.Views.SettingsPages.Personalized;

[PageInfo(PageId, FluentIcons.MusicNote2Filled, "settings.personalized", isHide: true)]
public partial class MusicTracksSettingsPage : UserControl
{
    internal const string PageId = "settings.personalized.music.tracks";

    public MusicLibraryService Library { get; } = IAppHost.GetService<MusicLibraryService>();
    private DrawAudioService DrawAudio { get; } = IAppHost.GetService<DrawAudioService>();

    public MusicTracksSettingsPage()
    {
        DataContext = this;
        InitializeComponent();
        Loaded += (_, _) => Library.Refresh();
        Unloaded += (_, _) => DrawAudio.StopPreview();
    }

    private async void Import_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await AudioFilePicker.PickAsync(this, LR.C_Import);
            if (files.Count == 0) return;
            var imported = await Library.ImportAsync(files);
            if (imported.Count > 0)
                this.ShowSuccessToast(string.Format(LR.M_Imported, imported.Count));
            else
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

    private void StopPreview_OnClick(object? sender, RoutedEventArgs e) => DrawAudio.StopPreview();

    private async void Delete_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not MusicTrack track)
            return;

        var result = await new FAContentDialog
        {
            Title = LR.M_DeleteTitle,
            Content = string.Format(LR.M_DeleteContent, track.DisplayName),
            PrimaryButtonText = AudioResources.M_DeletePrimary,
            CloseButtonText = AudioResources.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return;

        DrawAudio.StopPreview();
        try
        {
            if (Library.Delete(track))
                this.ShowSuccessToast(string.Format(AudioResources.M_DeleteSuccess, track.DisplayName));
            else
                this.ShowErrorToast(LR.M_DeleteFailed);
        }
        catch (Exception)
        {
            this.ShowErrorToast(LR.M_DeleteFailed);
        }
    }
}
