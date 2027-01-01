using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Notification;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

public sealed record CapsuleMotionOption(int Value, string Label);

[PageInfo("settings.notification.capsule", FluentIcons.ButtonFilled, "settings.notification")]
public sealed partial class CapsuleNotificationSettingsPage : UserControl
{
    private readonly MainConfigHandler _config = IAppHost.GetService<MainConfigHandler>();
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Screens? _screens;
    private bool _refreshing;
    public NotificationSettingsConfig Channels { get; }
    public CapsuleNotificationSettings Settings => Channels.Capsule;
    public bool SupportsNoActivate => CapsuleNotificationWindow.SupportsNoActivate;
    public string[] PreviewChannels { get; } = [Langs.Common.Resources.Feat_RollCall, Langs.Common.Resources.Feat_QuickDraw];
    public string[] Modes { get; } = [LR.O_Capsule_Random, LR.O_Capsule_Group, LR.O_Capsule_Fixed, LR.O_Capsule_Hidden];
    public CountdownStyleOption[] CountdownStyles { get; } = CountdownStyleOption.CreateOptions();
    public CapsuleMotionOption[] Motions { get; } =
    [
        new((int)CapsuleMotion.Shuffle, LR.O_Capsule_Shuffle),
        new((int)CapsuleMotion.Jump, LR.O_Capsule_Jump),
        new((int)CapsuleMotion.Cheer, LR.O_Capsule_Cheer),
        new((int)CapsuleMotion.Sway, LR.O_Capsule_Sway),
        new((int)CapsuleMotion.Wave, LR.O_Capsule_Wave),
        new((int)CapsuleMotion.Still, LR.O_Capsule_Still)
    ];
    public string[] Groups { get; } = [LR.O_Capsule_Smiles, LR.O_Capsule_Party, LR.O_Capsule_Cats,
        LR.O_Capsule_Animals, LR.O_Capsule_Go, LR.O_Capsule_Love, LR.O_Capsule_Wow, LR.O_Capsule_Dance, LR.O_Capsule_Custom];
    public string[] Themes { get; } = [LR.O_Capsule_Auto, LR.O_Capsule_Light, LR.O_Capsule_Dark];
    public string[] WindowPositionLabels { get; } = [LR.O_WindowPosition_TopLeft, LR.O_WindowPosition_Top,
        LR.O_WindowPosition_TopRight, LR.O_WindowPosition_Left, LR.O_WindowPosition_Center, LR.O_WindowPosition_Right,
        LR.O_WindowPosition_BottomLeft, LR.O_WindowPosition_Bottom, LR.O_WindowPosition_BottomRight];
    public ObservableCollection<MonitorOption> MonitorOptions { get; } = [];
    public ObservableCollection<MonitorOption> SelectedMonitors { get; } = [];

    public CapsuleNotificationSettingsPage()
    {
        Channels = _config.Data.NotificationSettings;
        InitializeComponent();
        DataContext = this;
        RefreshFaces();
        _save.Tick += (_, _) => Commit();
        SelectedMonitors.CollectionChanged += (_, _) =>
        {
            if (!_refreshing) Settings.EnabledMonitors = SelectedMonitors.Select(m => m.Value).ToArray();
        };
        Loaded += (_, _) =>
        {
            Settings.PropertyChanged += Changed;
            Channels.Default.PropertyChanged += DurationChanged;
            Channels.RollCall.PropertyChanged += DurationChanged;
            Channels.QuickDraw.PropertyChanged += DurationChanged;
            RefreshDurations();
            _screens = TopLevel.GetTopLevel(this)?.Screens;
            if (_screens is not null) _screens.Changed += RefreshMonitors;
            RefreshMonitors(this, EventArgs.Empty);
            RefreshFaces();
        };
        Unloaded += (_, _) =>
        {
            if (_screens is not null) _screens.Changed -= RefreshMonitors;
            _screens = null;
            Settings.PropertyChanged -= Changed;
            Channels.Default.PropertyChanged -= DurationChanged;
            Channels.RollCall.PropertyChanged -= DurationChanged;
            Channels.QuickDraw.PropertyChanged -= DurationChanged;
            Commit();
        };
    }

    private void RefreshDurations()
    {
        int Seconds(NotificationSettingsType type) => Math.Clamp(_config.Data.GetOverrideNotificationSettings(
            type, OverridableNotificationSettingsType.Service).DisplayDuration, 1, 60);
        DurationSummary.Text = string.Format(LR.C_CapsuleDurationSummary,
            Seconds(NotificationSettingsType.RollCall), Seconds(NotificationSettingsType.QuickDraw));
    }

    private void DurationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(NotificationChannelSettings.DisplayDuration) or
            nameof(OverridableNotificationChannelSettings.OverrideServiceSettings))) return;
        RefreshDurations();
        if (e.PropertyName == nameof(NotificationChannelSettings.DisplayDuration)) ScheduleSave();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Settings.FaceMode) or nameof(Settings.Faces)) RefreshFaces();
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _save.Stop();
        _save.Start();
    }

    private void Commit()
    {
        if (!_save.IsEnabled) return;
        _save.Stop();
        if (!_config.TrySave()) this.ShowErrorToast(LR.M_NotificationSaveFailed);
    }

    private void RefreshMonitors(object? sender, EventArgs args)
    {
        _refreshing = true;
        try
        {
            NotificationMonitorOptions.Populate(NotificationMonitor.Read(_screens), Settings.EnabledMonitors,
                MonitorOptions, SelectedMonitors);
        }
        finally { _refreshing = false; }
    }

    private void RefreshFaces()
    {
        S_Capsule_Group.IsVisible = Settings.FaceMode == (int)CapsuleFaceMode.Group;
        S_Capsule_Fixed.IsVisible = Settings.FaceMode == (int)CapsuleFaceMode.Fixed;
        var faces = CapsuleFaces.All(Settings);
        _refreshing = true;
        try
        {
            FacePicker.ItemsSource = faces;
            FacePicker.SelectedItem = faces.Contains(Settings.SelectedFace) ? Settings.SelectedFace : faces[0];
        }
        finally { _refreshing = false; }
    }

    private void FaceChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_refreshing && FacePicker.SelectedItem is string face) Settings.SelectedFace = face;
    }

    private async void EditFacesClick(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var input = new TextBox { AcceptsReturn = true, Height = 290, FontSize = 17,
            Text = string.Join(Environment.NewLine, CapsuleFaces.All(Settings)) };
        var restore = new Button { Content = LR.C_CapsuleReset };
        restore.Click += (_, _) => input.Text = string.Join(Environment.NewLine, CapsuleFaces.Defaults);
        var hint = new TextBlock { Text = LR.M_CapsuleInvalid, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
        var dialog = new FAContentDialog
        {
            Title = LR.S_Capsule_Manage, PrimaryButtonText = LR.C_CapsuleSave, CloseButtonText = LR.C_CapsuleCancel,
            Content = new StackPanel { Spacing = 8, Children = { input, hint, restore } }
        };
        string[] ReadFaces() => (input.Text ?? string.Empty).ReplaceLineEndings("\n")
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        input.TextChanged += (_, _) =>
        {
            var faces = ReadFaces();
            dialog.IsPrimaryButtonEnabled = faces.Length > 0 && faces.All(CapsuleNotificationSettings.ValidFace);
            hint.IsVisible = !dialog.IsPrimaryButtonEnabled;
        };
        if (await dialog.ShowAsync(top) != FAContentDialogResult.Primary) return;
        var updated = ReadFaces();
        if (updated.Length == 0 || !updated.All(CapsuleNotificationSettings.ValidFace)) return;
        if (!updated.Contains(Settings.SelectedFace)) Settings.SelectedFace = updated[0];
        Settings.Faces = updated.SequenceEqual(CapsuleFaces.Defaults) ? null : updated;
        RefreshFaces();
    }

    private void PreviewClick(object? sender, RoutedEventArgs e)
    {
        var type = PreviewChannel.SelectedIndex == 0 ? NotificationSettingsType.RollCall : NotificationSettingsType.QuickDraw;
        if (!IAppHost.GetService<NotificationService>().PreviewCapsule(CapsuleAnchor.FromButton(sender), type))
            this.ShowWarningToast(LR.M_NotificationTestUnavailable);
    }
}
