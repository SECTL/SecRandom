using System;
using System.Linq;
using System.Globalization;
using System.Text.Json.Serialization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SecRandom.Core.Models.SubConfigs;

/// <summary>动作编号写入配置，设置页可独立调整显示顺序。</summary>
public enum CapsuleMotion
{
    Jump = 0,
    Cheer = 1,
    Sway = 2,
    Wave = 3,
    Shuffle = 4,
    Still = 5
}

/// <summary>胶囊样式在抽取与闪抽之间共享。是否启用、显示时长和动画开关沿用各自的通知设置。</summary>
public sealed partial class CapsuleNotificationSettings : ObservableObject, IJsonOnDeserialized
{
    [ObservableProperty] private bool _followSource = true;
    [ObservableProperty] private int _windowPosition = (int)NotificationWindowPosition.Top;
    [ObservableProperty] private string[] _enabledMonitors = [];
    [ObservableProperty] private int _horizontalOffset;
    [ObservableProperty] private int _verticalOffset;
    [ObservableProperty] private int _theme;
    [ObservableProperty] private int _fontSize = 24;
    [ObservableProperty] private int _opacity = 95;
    [ObservableProperty] private bool _doNotStealFocus = true;
    [ObservableProperty] private bool _showCopy = true;
    [ObservableProperty] private bool _pauseOnHover = true;
    [ObservableProperty] private bool _animateResult = true;
    [ObservableProperty] private int _speed = 100;
    [ObservableProperty] private int _amplitude = 100;
    [ObservableProperty] private int _motion = (int)CapsuleMotion.Shuffle;
    [ObservableProperty] private int _faceMode;
    [ObservableProperty] private int _faceGroup;
    [ObservableProperty] private string _selectedFace = string.Empty;
    // 空值表示跟随内置库，用户实际编辑过的列表才随备份保存。
    [ObservableProperty] private string[]? _faces;

    private int _countdownColorMode = (int)NotificationCountdownColorMode.Gradient;
    private Color _countdownSolidColor = NotificationCountdownPalette.DefaultStart;
    private Color _countdownGradientStart = NotificationCountdownPalette.DefaultStart;
    private Color _countdownGradientEnd = NotificationCountdownPalette.DefaultEnd;
    private int _countdownStyle = (int)NotificationCountdownStyle.Edge;

    /// <summary>仅控制倒计时的显示方式，关闭时间沿用本次通知的显示时长。</summary>
    public int CountdownStyle
    {
        get => _countdownStyle;
        set => SetProperty(ref _countdownStyle, NotificationCountdownStyles.Normalize(value));
    }

    /// <summary>倒计时颜色模式：0 = 渐变，1 = 纯色。</summary>
    public int CountdownColorMode
    {
        get => _countdownColorMode;
        set => SetProperty(
            ref _countdownColorMode,
            value is (int)NotificationCountdownColorMode.Gradient or (int)NotificationCountdownColorMode.Solid
                ? value
                : (int)NotificationCountdownColorMode.Gradient);
    }

    /// <summary>纯色模式的描边颜色；透明度归一为不透明，胶囊整体透明度另有设置。</summary>
    public Color CountdownSolidColor
    {
        get => _countdownSolidColor;
        set => SetProperty(ref _countdownSolidColor, NotificationCountdownPalette.ToOpaque(value));
    }

    /// <summary>渐变模式的起始色。</summary>
    public Color CountdownGradientStart
    {
        get => _countdownGradientStart;
        set => SetProperty(ref _countdownGradientStart, NotificationCountdownPalette.ToOpaque(value));
    }

    /// <summary>渐变模式的终止色。</summary>
    public Color CountdownGradientEnd
    {
        get => _countdownGradientEnd;
        set => SetProperty(ref _countdownGradientEnd, NotificationCountdownPalette.ToOpaque(value));
    }

    public static bool ValidFace(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128
        && !value.Any(char.IsControl) && !value.Contains('\u2028') && !value.Contains('\u2029')
        && StringInfo.ParseCombiningCharacters(value).Length <= 32;

    void IJsonOnDeserialized.OnDeserialized()
    {
        WindowPosition = (int)NotificationWindowAnchorLayout.Normalize(WindowPosition);
        EnabledMonitors = (EnabledMonitors ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        HorizontalOffset = Math.Clamp(HorizontalOffset, -2000, 2000);
        VerticalOffset = Math.Clamp(VerticalOffset, -2000, 2000);
        Theme = Math.Clamp(Theme, 0, 2);
        FontSize = Math.Clamp(FontSize, 14, 48);
        Opacity = Math.Clamp(Opacity, 30, 100);
        Speed = Math.Clamp(Speed, 60, 180);
        Amplitude = Math.Clamp(Amplitude, 20, 160);
        if (!Enum.IsDefined((CapsuleMotion)Motion)) Motion = (int)CapsuleMotion.Shuffle;
        FaceMode = Math.Clamp(FaceMode, 0, 3);
        FaceGroup = Math.Clamp(FaceGroup, 0, 8);
        Faces = Faces?.Where(ValidFace).Select(f => f.Trim()).Distinct().ToArray();
        if (Faces is { Length: 0 }) Faces = null;
        if (!ValidFace(SelectedFace)) SelectedFace = string.Empty;
    }
}
