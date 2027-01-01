using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Services.Integration;
using LR = SecRandom.Langs.SettingsPages.Linkage.Resources;

namespace SecRandom.Views.SettingsPages.Linkage;

[PageInfo("settings.linkage.integrationChannels", FluentIcons.PlugConnectedFilled, "settings.linkage")]
public partial class IntegrationChannelsSettingsPage : UserControl
{
    private bool _isSubscribed;
    public static readonly StyledProperty<string> DiscoveryHintProperty =
        AvaloniaProperty.Register<IntegrationChannelsSettingsPage, string>(nameof(DiscoveryHint));

    public IntegrationChannelsSettingsPage()
    {
        DataContext = this;
        InitializeComponent();
        RefreshIntegrationChannels();
    }

    private IntegrationChannelService? IntegrationService { get; } = IAppHost.TryGetService<IntegrationChannelService>();
    public ObservableCollection<IntegrationChannelRow> IntegrationChannels { get; } = [];
    public ObservableCollection<IntegrationChannel> PendingChannels { get; } = [];
    public string DiscoveryHint
    {
        get => GetValue(DiscoveryHintProperty);
        private set => SetValue(DiscoveryHintProperty, value);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!_isSubscribed && IntegrationService is not null)
        {
            IntegrationService.Changed += IntegrationServiceOnChanged;
            _isSubscribed = true;
        }
        RefreshIntegrationChannels();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_isSubscribed && IntegrationService is not null)
            IntegrationService.Changed -= IntegrationServiceOnChanged;
        _isSubscribed = false;
    }

    private void IntegrationServiceOnChanged() => Dispatcher.UIThread.Post(RefreshIntegrationChannels);

    private void RefreshIntegrationChannels()
    {
        PendingChannels.Clear();
        foreach (var channel in IntegrationService?.PendingChannels ?? [])
            PendingChannels.Add(channel);
        DiscoveryHint = PendingChannels.Count == 0 ? LR.M_IntegrationNoPending : LR.S_IntegrationPending_D;

        if (IntegrationService is null)
            return;

        // Reuse rows so changing a switch or rescanning does not collapse the open card.
        var channels = IntegrationService.Channels;
        for (var index = 0; index < channels.Count; index++)
        {
            var channel = channels[index];
            var row = IntegrationChannels.FirstOrDefault(item => item.Channel.AppId == channel.AppId);
            if (row is null)
                IntegrationChannels.Insert(index, new IntegrationChannelRow(channel, IntegrationService));
            else
            {
                var previous = IntegrationChannels.IndexOf(row);
                if (previous != index)
                    IntegrationChannels.Move(previous, index);
                row.Refresh(channel);
            }
        }
        while (IntegrationChannels.Count > channels.Count)
            IntegrationChannels.RemoveAt(IntegrationChannels.Count - 1);
    }

    private async void MatchIntegrationChannel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IntegrationService is null || (sender as Control)?.DataContext is not IntegrationChannel pending)
            return;

        if (!IntegrationService.PendingChannels.Any(channel =>
                channel.AppId == pending.AppId && channel.InstanceId == pending.InstanceId))
            return;

        var content = string.Format(
            CultureInfo.CurrentCulture,
            LR.M_IntegrationMatchContent,
            pending.DisplayName,
            pending.AppId,
            IntegrationChannelRow.DescribeFeatures(pending));
        var result = await new FAContentDialog
        {
            Title = LR.M_IntegrationMatchTitle,
            Content = content,
            PrimaryButtonText = LR.C_Confirm,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return;

        if (!IntegrationService.ApprovePending(pending))
        {
            this.ShowWarningToast(LR.M_IntegrationMatchUnavailable);
            RefreshIntegrationChannels();
            return;
        }

        this.ShowSuccessToast(LR.M_IntegrationMatched);
    }

    private void DismissIntegrationChannel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IntegrationService is null || (sender as Control)?.DataContext is not IntegrationChannel pending)
            return;

        if (IntegrationService.DismissPending(pending))
            this.ShowSuccessToast(LR.M_IntegrationDismissed);
    }

    private async void DiscoverIntegrationChannels_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IntegrationService is null)
            return;

        await Task.Run(IntegrationService.DiscoverNow);
        this.ShowSuccessToast(LR.M_IntegrationScanned);
    }

    private async void RenameIntegrationChannel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IntegrationService is null || (sender as Control)?.DataContext is not IntegrationChannelRow row)
            return;

        var editor = new TextBox
        {
            Text = row.Channel.CustomName ?? string.Empty,
            PlaceholderText = LR.M_IntegrationRenamePlaceholder,
            MaxLength = 64
        };
        var result = await new FAContentDialog
        {
            Title = LR.M_IntegrationRenameTitle,
            Content = editor,
            PrimaryButtonText = LR.C_Confirm,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result == FAContentDialogResult.Primary && IntegrationService.SetCustomName(row.Channel.AppId, editor.Text))
            this.ShowSuccessToast(LR.M_IntegrationRenamed);
    }

    private async void RemoveIntegrationChannel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IntegrationService is null || (sender as Control)?.DataContext is not IntegrationChannelRow row)
            return;

        var content = string.Format(CultureInfo.CurrentCulture,
            LR.M_IntegrationRemoveContent,
            row.Channel.EffectiveName);
        var result = await new FAContentDialog
        {
            Title = LR.M_IntegrationRemoveTitle,
            Content = content,
            PrimaryButtonText = LR.C_Confirm,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result == FAContentDialogResult.Primary && IntegrationService.Remove(row.Channel.AppId))
            this.ShowSuccessToast(LR.M_IntegrationRemoved);
    }
}

public sealed class IntegrationChannelRow(IntegrationChannel channel, IntegrationChannelService service) : ObservableObject
{
    public IntegrationChannel Channel { get; private set; } = channel;
    public string StatusLabel { get; private set; } = service.IsOnline(channel) ? LR.M_IntegrationOnline : LR.M_IntegrationOffline;
    public string Features => DescribeFeatures(Channel);

    internal static string DescribeFeatures(IntegrationChannel channel)
    {
        List<string> features = [];
        if (channel.SupportsNotificationResults) features.Add(LR.C_IntegrationNotifications);
        if (channel.SupportsFloatingWindowButton) features.Add(LR.C_IntegrationButton);
        if (channel.SupportsWindowLinkage) features.Add(LR.C_IntegrationWindowLinkage);
        return features.Count == 0 ? LR.M_IntegrationNoFeatures : string.Join(" | ", features);
    }

    public bool IsEnabled
    {
        get => Channel.Enabled;
        set
        {
            if (value != Channel.Enabled && service.SetEnabled(Channel.AppId, value))
                Refresh(Channel with { Enabled = value });
        }
    }

    public bool IsLinkageEnabled
    {
        get => Channel.LinkageEnabled;
        set
        {
            if (value != Channel.LinkageEnabled && service.SetLinkageEnabled(Channel.AppId, value))
                Refresh(Channel with { LinkageEnabled = value });
        }
    }

    internal void Refresh(IntegrationChannel channel)
    {
        Channel = channel;
        StatusLabel = service.IsOnline(channel) ? LR.M_IntegrationOnline : LR.M_IntegrationOffline;
        OnPropertyChanged(nameof(Channel));
        OnPropertyChanged(nameof(Features));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(IsLinkageEnabled));
    }
}
