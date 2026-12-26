using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Notification;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

public sealed record AnimationThemeOption(string Id, string Label, string Source, string? PackageId);

public partial class FullscreenNotificationSettingsPage
{
    private readonly FullscreenThemeService? _themes = IAppHost.TryGetService<FullscreenThemeService>();
    public bool IsAdvancedStyle => !IsLowSpecModeActive && Settings.AnimationStyle == FullscreenAnimationStyle.Advanced;
    public IReadOnlyList<AnimationThemeOption> AnimationThemes { get; private set; } = [];

    public AnimationThemeOption? SelectedAnimationTheme
    {
        get => AnimationThemes.FirstOrDefault(t => t.Id == Settings.AnimationThemeId);
        set
        {
            if (value is not null && AnimationThemes.Contains(value)) Settings.AnimationThemeId = value.Id;
        }
    }

    public bool CanRemoveAnimationPackage => SelectedAnimationTheme?.PackageId is not null;
    public bool HasAnimationThemes => AnimationThemes.Count != 0;
    public string AnimationPackageDescription => !HasAnimationThemes ? LR.M_ThemeEmpty :
        SelectedAnimationTheme is null ? LR.M_ThemeMissing : LR.S_Fullscreen_AnimationPack_D;

    private void RefreshAnimationThemes()
    {
        AnimationThemes = (_themes?.List() ?? []).Select(theme => new AnimationThemeOption(theme.Id,
            theme.Name, $"{theme.PackageId} · {theme.Version}", theme.PackageId)).ToArray();
        OnPropertyChanged(nameof(HasAnimationThemes));
        OnPropertyChanged(nameof(AnimationThemes));
        NotifyAnimationTheme();
    }

    private void NotifyAnimationTheme()
    {
        OnPropertyChanged(nameof(SelectedAnimationTheme));
        OnPropertyChanged(nameof(CanRemoveAnimationPackage));
        OnPropertyChanged(nameof(AnimationPackageDescription));
    }

    private static async Task<bool> ConfirmThemeChangeAsync(TopLevel top, string title, string message) =>
        await new FAContentDialog
        {
            Title = title, Content = message, PrimaryButtonText = title, CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(top) == FAContentDialogResult.Primary;

    private async void ImportTheme_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_themes is null || SettingsView.Current?.IsPreviewMode == true || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LR.C_ThemeImport, AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(LR.S_Fullscreen_AnimationPack) { Patterns = ["*.sranim", "*.zip"] },
                    FilePickerFileTypes.All
                ]
            });
            if (files.Count == 0) return;
            FullscreenThemeService.Package package;
            using (var file = files[0])
            await using (var stream = await file.OpenReadAsync())
                package = await Task.Run(() => FullscreenThemeService.Inspect(stream));

            await InstallThemeAsync(top, package);
        }
        catch (Exception ex) { this.ShowErrorToast(LR.M_ThemeImportFailed, ex); }
    }

    private void OpenAnimationMarket_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_themes is null || !IsAdvancedStyle || SettingsView.Current is not { IsPreviewMode: false } settings ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        settings.OpenDrawer(new AnimationMarketDrawer(IAppHost.GetService<AnimationMarketService>(),
            _themes.IsInstalled, (package, token) => InstallThemeAsync(top, package, token)));
    }

    private static void CloseAnimationMarket()
    {
        if (SettingsView.Current is { ViewModel.DrawerContent: AnimationMarketDrawer } settings)
            settings.CloseDrawer();
    }

    private async Task InstallThemeAsync(TopLevel top, FullscreenThemeService.Package package,
        CancellationToken marketClosed = default)
    {
        if (_themes is null) return;
        var replace = _themes.IsInstalled(package.Id);
        var message = string.Format(LR.M_ThemeTrust, package.Id, package.Themes.Length,
            string.Join(", ", package.Themes.Select(t => $"{t.Name} ({t.Version})")));
        if (replace) message += "\n\n" + LR.M_ThemeReplace;
        if (!IsLoaded || !IsAdvancedStyle || !await ConfirmThemeChangeAsync(top, replace ? LR.C_ThemeReplace : LR.C_ThemeImport, message) ||
            marketClosed.IsCancellationRequested || !IsLoaded || !IsAdvancedStyle) return;
        _themes.Install(package, replace);
        var selected = package.Themes.FirstOrDefault(t => t.Id == Settings.AnimationThemeId) ?? package.Themes[0];
        RefreshAnimationThemes();
        if (Settings.AnimationThemeId == selected.Id) S_Fullscreen_Preview.RefreshPreview();
        else Settings.AnimationThemeId = selected.Id;
        if (marketClosed.CanBeCanceled) CloseAnimationMarket();
        CommitSettings();
        this.ShowSuccessToast(LR.M_ThemeImported);
    }

    private async void RemoveTheme_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_themes is null || SettingsView.Current?.IsPreviewMode == true || TopLevel.GetTopLevel(this) is not { } top ||
            SelectedAnimationTheme?.PackageId is not { } id) return;
        try
        {
            if (!await ConfirmThemeChangeAsync(top, LR.C_ThemeRemove, string.Format(LR.M_ThemeConfirmRemove, id))) return;
            _themes.Remove(id);
            Settings.AnimationThemeId = FullscreenNotificationSettings.DefaultAnimationThemeId;
            RefreshAnimationThemes();
            CommitSettings();
            this.ShowSuccessToast(LR.M_ThemeRemoved);
        }
        catch (Exception ex) { this.ShowErrorToast(LR.M_ThemeRemoveFailed, ex); }
    }
}
