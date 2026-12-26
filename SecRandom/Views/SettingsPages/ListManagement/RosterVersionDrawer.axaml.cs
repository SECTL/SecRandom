using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.Profiles;
using SecRandom.Core.Services.Config;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;

namespace SecRandom.Views.SettingsPages.ListManagement;

public partial class RosterVersionDrawer : UserControl
{
    private readonly string _name;
    private readonly ProfileRosterKind _kind;
    private readonly Action _onRestored;
    private readonly IProfileCatalogManager _catalog;
    private IReadOnlyList<RosterVersionRow> _rows = [];

    public RosterVersionDrawer(string name, ProfileRosterKind kind, Action onRestored)
        : this(name, kind, onRestored, IAppHost.GetService<IProfileCatalogManager>()) { }

    internal RosterVersionDrawer(string name, ProfileRosterKind kind, Action onRestored, IProfileCatalogManager catalog)
    {
        _name = name;
        _kind = kind;
        _onRestored = onRestored;
        _catalog = catalog;
        DataContext = this;
        InitializeComponent();
        Loaded += RefreshButton_OnClick;
    }

    public string Title => Get("C_RosterVersions");
    public string Description => string.Format(Get("C_RosterVersions_D"), _name);
    public string SearchLabel => Get("C_RosterSearch");
    public string DisabledHint => Get("C_RosterDisabled");
    public bool HistoryDisabled => IAppHost.TryGetService<MainConfigHandler>()?.Data.Backup.RosterHistoryEnabled == false;

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();
    private async void RefreshButton_OnClick(object? sender, RoutedEventArgs e) => await RefreshAsync();

    internal async Task RefreshAsync()
    {
        if (!RefreshButton.IsEnabled) return;
        RefreshButton.IsEnabled = SearchBox.IsEnabled = false;
        Versions.ItemsSource = null;
        Status.IsVisible = true;
        Status.Text = Get("C_RosterLoading");
        try
        {
            _rows = await Task.Run(() => (_kind == ProfileRosterKind.RollCall
                    ? _catalog.GetStudentListVersions(_name) : _catalog.GetPrizeListVersions(_name))
                .Select(entry => new RosterVersionRow(entry)).ToArray());
            SearchBox.IsEnabled = _rows.Count > 0;
            FilterRows();
        }
        catch (Exception error)
        {
            _rows = [];
            IAppHost.TryGetService<ILogger<RosterVersionDrawer>>()?.LogWarning(error, "无法加载名单修改记录");
            Status.Text = Get("M_RosterLoadFailed");
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (SearchBox.IsEnabled) FilterRows();
    }

    private void FilterRows()
    {
        var query = SearchBox.Text?.Trim();
        var matches = string.IsNullOrEmpty(query) ? _rows : _rows.Select(row => row.Filter(query)).OfType<RosterVersionRow>().ToArray();
        Versions.ItemsSource = matches;
        VersionsScroll.ScrollToHome();
        Status.IsVisible = matches.Count == 0;
        Status.Text = Get(_rows.Count == 0 ? "C_RosterEmpty" : "C_RosterNoMatches");
    }

    private async void RestoreButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: RosterVersionRow { CanRestore: true } row } ||
            SettingsView.Current?.IsPreviewMode == true) return;
        Versions.IsEnabled = RefreshButton.IsEnabled = SearchBox.IsEnabled = false;
        var restored = false;
        try
        {
            var preview = await Task.Run(() => _catalog.PreviewRosterRestore(_name, _kind, row.Entry.VersionId));
            if (!IsEffectivelyEnabled || TopLevel.GetTopLevel(this) is not { } owner) return;
            if (preview is null || preview.Changes.Count == 0)
            {
                this.ShowWarningToast(Get(preview is null ? "M_RosterRestoreFailed" : "M_RosterUnchanged"));
                return;
            }
            var result = await new FAContentDialog
            {
                Title = Get("C_RosterRestoreTitle"),
                Content = new RosterVersionDetails(row, preview),
                PrimaryButtonText = Get("C_RosterRestore"),
                CloseButtonText = Get("C_Cancel"),
                DefaultButton = FAContentDialogButton.Close
            }.ShowAsync(owner);
            if (result != FAContentDialogResult.Primary || !IsEffectivelyEnabled || SettingsView.Current?.IsPreviewMode == true) return;

            restored = _kind == ProfileRosterKind.RollCall
                ? _catalog.RestoreStudentListVersion(_name, row.Entry.VersionId, preview.CurrentHash)
                : _catalog.RestorePrizeListVersion(_name, row.Entry.VersionId, preview.CurrentHash);
            if (!restored)
            {
                this.ShowWarningToast(Get("M_RosterRestoreFailed"));
                return;
            }
            _onRestored();
            this.ShowSuccessToast(Get("M_RosterRestored"));
            SettingsView.Current?.CloseDrawer();
        }
        catch (Exception error)
        {
            IAppHost.TryGetService<ILogger<RosterVersionDrawer>>()?.LogWarning(error, "名单恢复或刷新失败");
            this.ShowErrorToast(Get(restored ? "M_RosterReloadFailed" : "M_RosterRestoreFailed"));
        }
        finally { Versions.IsEnabled = RefreshButton.IsEnabled = SearchBox.IsEnabled = true; }
    }
}
