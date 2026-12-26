using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Desktop;
using LR = SecRandom.Langs.SettingsPages.Shortcut.Resources;

namespace SecRandom.Views.SettingsPages.More;

public partial class ShortcutCard : UserControl
{
    public static readonly StyledProperty<string> ShortcutProperty =
        AvaloniaProperty.Register<ShortcutCard, string>(nameof(Shortcut), string.Empty);

    public string Shortcut
    {
        get => GetValue(ShortcutProperty);
        set => SetValue(ShortcutProperty, value);
    }

    public string? Glyph { get => Icon.Glyph; set => Icon.Glyph = value; }
    public string? Title
    {
        get => Label.Text;
        set
        {
            Label.Text = value;
            AutomationProperties.SetName(Clear, $"{LR.C_ShortcutClear} {value}");
            RefreshKeys();
        }
    }

    internal event Action? ShortcutChanged;
    private bool _recording;
    private Window? _recordingWindow;

    public ShortcutCard()
    {
        InitializeComponent();
        Capture.AddHandler(KeyDownEvent, Capture_OnKeyDown, RoutingStrategies.Tunnel);
        Capture.LostFocus += (_, _) => SetRecording(false);
        DetachedFromVisualTree += (_, _) => SetRecording(false);
        RefreshKeys();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ShortcutProperty) return;
        RefreshKeys();
        ShortcutChanged?.Invoke();
    }

    internal void ShowStatus(string? other, string? status)
    {
        Conflict.IsVisible = other != null;
        Conflict.Text = other == null ? null : string.Format(LR.C_ShortcutConflict, other);
        Status.Text = status;
        Status.IsVisible = other == null && status != null && !_recording;
        AutomationProperties.SetHelpText(Capture, Conflict.Text ?? status);
    }

    private void RefreshKeys()
    {
        var assigned = !string.IsNullOrWhiteSpace(Shortcut);
        Clear.IsVisible = assigned && !_recording;
        Prompt.Text = _recording ? LR.C_ShortcutCapture : LR.C_Unassigned;
        Prompt.IsVisible = !Clear.IsVisible;
        var platform = IAppHost.TryGetService<IPlatformServiceRoot>()?.Kind ?? PlatformKind.Unknown;
        var display = ShortcutKeys.Parse(Shortcut) is { } gesture ? ShortcutKeys.Format(gesture, platform) : Shortcut;
        Keycaps.ItemsSource = Clear.IsVisible ? display.Split('+', StringSplitOptions.TrimEntries) : null;
        AutomationProperties.SetName(Capture, $"{Title} {(Clear.IsVisible ? display : Prompt.Text)}");
    }

    private void SetRecording(bool recording)
    {
        if (_recording == recording) return;
        _recording = recording;
        // A deactivated window can retain keyboard focus. Never leave global shortcuts paused in the background.
        if (_recordingWindow != null) _recordingWindow.Deactivated -= CancelRecording;
        _recordingWindow = recording ? TopLevel.GetTopLevel(this) as Window : null;
        if (_recordingWindow != null) _recordingWindow.Deactivated += CancelRecording;
        IAppHost.TryGetService<GlobalShortcutService>()?.SetCapturing(recording);
        Capture.Classes.Set("recording", recording);
        RefreshKeys();
    }

    private void CancelRecording(object? sender, EventArgs e) => SetRecording(false);

    private void Capture_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Capture.Focus()) SetRecording(!_recording);
    }

    private void Clear_OnClick(object? sender, RoutedEventArgs e)
    {
        SetCurrentValue(ShortcutProperty, string.Empty);
        Capture.Focus();
    }

    private void Capture_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;
        if (e.Key == Key.Back)
            SetCurrentValue(ShortcutProperty, string.Empty);
        else if (e.Key != Key.Escape)
        {
            if (ShortcutKeys.FromEvent(e) is not { } gesture) return;
            SetCurrentValue(ShortcutProperty, ShortcutKeys.Format(gesture));
        }
        SetRecording(false);
    }
}
