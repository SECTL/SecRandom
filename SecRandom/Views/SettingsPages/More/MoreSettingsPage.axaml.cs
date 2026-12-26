using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using SecRandom.Services.Security;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Stats;
using MoreResources = SecRandom.Langs.SettingsPages.More.Resources;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Mobile;
using SecRandom.Platforms.Abstractions;
using SecRandom.Views.MainPages;
using SecRandom.Views.Mobile;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Views.SettingsPages.More;

[PageInfo("settings.more", FluentIcons.MoreHorizontalFilled)]
public partial class MoreSettingsPage : MoreSettingsPageBase
{
    public MoreSettingsPage()
    {
        InitializeComponent();
        foreach (DrawControlRow row in ControlRows.Children)
            row.Moved += MoveControl;
    }

    public int LayoutIndex
    {
        get => Settings.DrawPanelLayout == DrawPanelLayout.Custom ? 1 : 0;
        set
        {
            if (value is 0 or 1)
                Settings.DrawPanelLayout = value == 1 ? DrawPanelLayout.Custom : DrawPanelLayout.ActionsFirst;
        }
    }

    public bool IsRemoteDrawControlAvailable => IsDesktop && IAppHost.TryGetService<FeatureRuntimeSnapshot>()
        ?.IsEnabled(StartupFeatureCatalog.ControlNode) == false;
    public bool RemoteDrawPageEnabled
    {
        get => IsRemoteDrawControlAvailable && IAppHost.TryGetService<IControlNodeStateStore>()?.Current.RemoteDrawPageEnabled == true;
        set
        {
            if (!IsRemoteDrawControlAvailable || IAppHost.TryGetService<IControlNodeStateStore>() is not { } store
                || store.Current.RemoteDrawPageEnabled == value)
                return;
            store.Update(state => state with { RemoteDrawPageEnabled = value });
            Notify(nameof(RemoteDrawPageEnabled));
        }
    }
    public bool IsDesktop => App.IsDesktop;
    public bool UseDesktopUI =>
        (IAppHost.TryGetService<IPlatformServiceRoot>() as MobilePlatformServiceRoot)?.UsesDesktopMainView ?? IsDesktop;

    protected override void OnSettingsChanged(string? name)
    {
        if (name is not (null or nameof(Settings.DrawPanelLayout) or nameof(Settings.CustomDrawPanelOrder)))
            return;

        Notify(nameof(LayoutIndex));
        DrawControlPanel.ApplyOrder(ControlRows, Settings.DrawPanelLayout, Settings.CustomDrawPanelOrder);
        for (var i = 0; i < ControlRows.Children.Count; i++)
            ((DrawControlRow)ControlRows.Children[i]).UpdatePosition(i, ControlRows.Children.Count);
    }

    private void MoveControl(int from, int to)
    {
        var order = ControlRows.Children.Select(DrawControlPanel.GetSlot).ToList();
        if (from == to || from < 0 || from >= order.Count || to < 0 || to >= order.Count) return;
        var item = order[from];
        order.RemoveAt(from);
        order.Insert(to, item);
        Settings.CustomDrawPanelOrder = order.ToArray();
        Settings.DrawPanelLayout = DrawPanelLayout.Custom;
    }

    private void OpenShortcuts_OnClick(object? sender, RoutedEventArgs e) =>
        SettingsView.Current?.SelectNavigationItemById(ShortcutSettingsPage.PageId);

    private void OverviewMenuFlyout_OnOpened(object? sender, EventArgs e)
    {
        var catalog = IAppHost.GetService<IProfileCatalogManager>();
        M_ClearOverviewLists.Items.Clear();
        AddListMenuItem(MoreResources.C_ClearOverview_All, OverviewClearTarget.Lists);
        var lists = RosterChoice.Load(catalog, true);
        if (lists.Count > 0)
            M_ClearOverviewLists.Items.Add(new Separator());
        foreach (var list in lists)
            AddListMenuItem(list.Label, OverviewClearTarget.ForList(list));
    }

    private void AddListMenuItem(string header, OverviewClearTarget target)
    {
        var item = new MenuItem { Header = header, Tag = target };
        item.Click += ClearOverviewMenuItem_OnClick;
        M_ClearOverviewLists.Items.Add(item);
    }

    private async void ClearOverviewMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        var target = sender switch
        {
            MenuItem { Tag: "all" } => OverviewClearTarget.All,
            MenuItem { Tag: "numbers" } => OverviewClearTarget.RandomNumbers,
            MenuItem { Tag: OverviewClearTarget value } => value,
            _ => null
        };
        if (target is null)
            return;

        // MenuItem belongs to the flyout PopupRoot, which has no OverlayLayer for dialogs.
        // Resolve the actual window from this settings page instead.
        var page = TopLevel.GetTopLevel(this);
        var overviewStatistics = IAppHost.GetService<IOverviewStatisticsService>().Load();
        var randomStatistics = IAppHost.GetService<IRandomNumberStatisticsService>().Load();
        var request = new DestructiveActionConfirmRequest(
            MoreResources.S_OverviewData,
            target.Subject,
            BuildOverviewMetrics(target, overviewStatistics, randomStatistics),
            MoreResources.M_ClearOverview_ImpactTitle,
            target.Description,
            MoreResources.M_ClearOverview_Irreversible,
            MoreResources.M_ClearOverview_Advice);
        var result = await new FAContentDialog
        {
            Title = MoreResources.M_ClearOverview_Title,
            Content = new ScrollViewer
            {
                MaxHeight = 540,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new DestructiveActionConfirmView(request)
            },
            PrimaryButtonText = target == OverviewClearTarget.All
                ? MoreResources.C_ClearOverview_All
                : MoreResources.C_ClearOverview,
            CloseButtonText = SecRandom.Langs.Common.Resources.C_Close,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(page);

        if (result != FAContentDialogResult.Primary)
            return;

        try
        {
            if (!await IAppHost.GetService<ISecurityService>().AuthorizeAsync(SecurityOperation.ClearOverview,
                    () => System.Threading.Tasks.Task.CompletedTask)) return;
            target.Clear(IAppHost.GetService<IOverviewStatisticsService>());
        }
        catch (Exception exception)
        {
            await new FAContentDialog
            {
                Title = MoreResources.M_ClearOverview_Failed,
                Content = exception.Message,
                CloseButtonText = SecRandom.Langs.Common.Resources.C_Close,
                DefaultButton = FAContentDialogButton.Close
            }.ShowAsync(page);
        }
    }

    private static IReadOnlyList<DestructiveActionMetric> BuildOverviewMetrics(
        OverviewClearTarget target,
        OverviewStatisticsSnapshot overview,
        RandomNumberStatisticsSnapshot randomNumbers)
    {
        var profiles = target.SelectProfiles(overview);
        var rounds = profiles.Sum(item => (long)item.TotalRounds);
        var drawn = profiles.Sum(item => (long)item.TotalDrawnCount);
        var metrics = new List<DestructiveActionMetric>();
        if (target.IncludesLists)
            metrics.Add(new DestructiveActionMetric(
                MoreResources.M_ClearOverview_MetricProfiles, FormatCount(profiles.Count)));
        if (target.IncludesRandomNumbers)
        {
            rounds += randomNumbers.TotalRounds;
            drawn += randomNumbers.TotalDrawnCount;
            metrics.Add(new DestructiveActionMetric(
                MoreResources.M_ClearOverview_MetricRanges, FormatCount(randomNumbers.Ranges.Count)));
        }

        metrics.Add(new DestructiveActionMetric(
            MoreResources.M_ClearOverview_MetricRounds, FormatCount(rounds)));
        metrics.Add(new DestructiveActionMetric(
            MoreResources.M_ClearOverview_MetricDrawn, FormatCount(drawn)));
        return metrics;
    }

    private static string FormatCount(long count) => count.ToString("N0", CultureInfo.CurrentCulture);
}
