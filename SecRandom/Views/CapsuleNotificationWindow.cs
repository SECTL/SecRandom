using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using SecRandom.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Controls;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Notification;
using SecRandom.Services.Platform;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using LR = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views;

/// <summary>一个窗口只维护一个时钟。替换结果时重置动画和计时，过期的剪贴板回调不能改动新结果。</summary>
internal sealed class CapsuleNotificationWindow : Window
{
    private readonly DispatcherTimer _timer = new();
    private readonly Stopwatch _clock = new();
    private readonly List<Bitmap> _images = [];
    private readonly Border _pill = new() { CornerRadius = new CornerRadius(1000),
        BoxShadow = BoxShadows.Parse("0 4 12 0 #33000000"), RenderTransformOrigin = RelativePoint.Center };
    private readonly Grid _row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
    private readonly EdgeCountdownRing _countdownRing = new() { IsCapsule = true, IsHitTestVisible = false };
    private readonly TextBlock _countdown = new() { Name = "CapsuleCountdown", FontSize = 16,
        FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false };
    private readonly Button _copy = new() { Width = 34, Height = 34, Padding = new Thickness(0),
        CornerRadius = new CornerRadius(17), HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly Border _chip = new() { CornerRadius = new CornerRadius(1000), Padding = new Thickness(10, 6),
        VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = RelativePoint.Center };
    private readonly Border _result = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _lift = new();
    private readonly MatrixTransform _jump = new();
    private readonly ImpactStars _stars = new() { IsHitTestVisible = false };
    private AnimatedTextBlock? _face, _letters;
    private CapsuleMotion _motion;
    private double _speed, _amplitude, _duration, _previousTick, _reading, _feedbackUntil;
    private double _roomBelow;
    private string _clipboardText = string.Empty;
    private bool _pauseOnHover, _hovering, _copying, _settled;
    private int _revision, _displayedSeconds;
    private CapsuleNotificationSettings? _settings;

    internal CapsuleNotificationWindow()
    {
        Title = "SecRandom";
        ShowActivated = false;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = CanMinimize = CanMaximize = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Grid.SetColumn(_result, 1);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center, Children = { _countdown, _copy } };
        Grid.SetColumn(actions, 2);
        _row.Children.AddRange([_chip, _result, actions]);
        _chip.RenderTransform = _jump;
        _result.RenderTransform = _lift;
        _pill.RenderTransform = _scale;
        _pill.Child = new Grid { Children = { _row, _countdownRing } };
        Content = new Grid { Children = { _pill, _stars } };
        _copy.Click += CopyResult;
        _pill.PointerMoved += (_, e) =>
        {
            // 跟随模式下忽略首帧的合成移动，和倒计时使用同一帧时间。
            if (e.Pointer.Type == PointerType.Mouse && _previousTick >= .12) _hovering = true;
        };
        _pill.PointerExited += (_, _) => _hovering = false;
        _timer.Tick += (_, _) => Advance(_clock.Elapsed.TotalSeconds);
        Opened += (_, _) => ApplyFocusFreeMode();
        Closing += (_, _) =>
        {
            // 在句柄销毁前清理平台服务按窗口保存的样式状态。
            if (SupportsNoActivate)
                this.ApplyPlatformFeatures(WindowFeatures.ToolWindow | WindowFeatures.NoActivate, enabled: false);
        };
        Closed += (_, _) =>
        {
            if (_settings is not null) _settings.PropertyChanged -= OnSettingsChanged;
            ++_revision;
            _timer.Stop();
            _clock.Stop();
            ReleaseImages();
        };
    }

    internal static bool SupportsNoActivate => IAppHost.TryGetService<IWindowFeatureService>()
        ?.SupportedFeatures.HasFlag(WindowFeatures.NoActivate) == true;

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CapsuleNotificationSettings.DoNotStealFocus)) ApplyFocusFreeMode();
    }

    private void ApplyFocusFreeMode()
    {
        // ShowActivated 只管弹出，点击复制时还需要原生免激活样式，保留工具窗口和指针交互。
        if (_settings is null || !SupportsNoActivate) return;
        if (_settings.DoNotStealFocus)
            this.ApplyPlatformFeatures(WindowFeatures.ToolWindow | WindowFeatures.NoActivate, enabled: true);
        else
        {
            this.ApplyPlatformFeatures(WindowFeatures.ToolWindow, enabled: true);
            this.ApplyPlatformFeatures(WindowFeatures.NoActivate, enabled: false);
        }
    }

    internal void Present(CapsuleNotificationSettings settings, CapsuleResult result, string face,
        CapsuleMotion motion, int seconds, NotificationMonitor? monitor, CapsuleAnchor? origin)
    {
        ++_revision;
        _timer.Stop();
        ReleaseImages();
        _previousTick = _reading = _feedbackUntil = 0;
        _hovering = _copying = _settled = false;
        _duration = seconds;
        if (!ReferenceEquals(_settings, settings))
        {
            if (_settings is not null) _settings.PropertyChanged -= OnSettingsChanged;
            _settings = settings;
            settings.PropertyChanged += OnSettingsChanged;
        }
        _pauseOnHover = settings.PauseOnHover;
        _motion = face.Length == 0 && motion == CapsuleMotion.Jump ? CapsuleMotion.Cheer : motion;
        _speed = settings.Speed / 100d;
        _amplitude = settings.Amplitude / 100d;
        _clipboardText = result.ClipboardText;
        _copy.IsVisible = settings.ShowCopy && _clipboardText.Length > 0;
        _copy.IsEnabled = false;
        SetCopyIcon(null);
        Opacity = settings.Opacity / 100d;
        RequestedThemeVariant = settings.Theme switch { 1 => ThemeVariant.Light, 2 => ThemeVariant.Dark, _ => ThemeVariant.Default };
        var dark = settings.Theme == 2 || settings.Theme == 0 && Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
        var ink = Brush(dark ? "#F7F6FF" : "#242139");
        var accent = Brush(dark ? "#DCD2FF" : "#5940B6");
        _pill.Background = Brush(dark ? "#252338" : "#FFFEFF");
        _pill.BorderBrush = Brush(dark ? "#645984" : "#D9D3F1");
        _chip.Background = Brush(dark ? "#443A67" : "#EEE9FF");
        var countdownStyle = (NotificationCountdownStyle)settings.CountdownStyle;
        _countdown.IsVisible = countdownStyle == NotificationCountdownStyle.Text;
        _countdownRing.IsVisible = countdownStyle == NotificationCountdownStyle.Edge;
        if (_countdownRing.IsVisible)
        {
            var gradient = settings.CountdownColorMode == (int)NotificationCountdownColorMode.Gradient;
            _countdownRing.SetPalette(gradient,
                gradient ? settings.CountdownGradientStart : settings.CountdownSolidColor,
                gradient ? settings.CountdownGradientEnd : settings.CountdownSolidColor);
        }
        _pill.BorderThickness = new Thickness(_countdownRing.IsVisible ? 0 : 1);
        if (_countdown.IsVisible)
        {
            // 仅文字模式预留秒数的宽度，避免 10 → 9 时结果和复制按钮移动。
            _countdown.Foreground = accent;
            _countdown.Width = double.NaN;
            _countdown.Text = string.Format(LR.C_CapsuleSeconds, seconds >= 10 ? 88 : 8);
            _countdown.Measure(Size.Infinity);
            _countdown.Width = Math.Ceiling(_countdown.DesiredSize.Width) + 4;
        }
        _displayedSeconds = -1;
        UpdateCountdown();
        _copy.Foreground = accent;
        _copy.Background = _chip.Background;
        _copy.BorderThickness = new Thickness(0);
        _row.Margin = new Thickness(face.Length > 0 ? 8 : 22, 8, _copy.IsVisible ? 10 : 22, 8);
        var scale = monitor?.Scale(this) ?? 1;
        var maxWidth = Math.Max(100, (monitor?.WorkingArea.Width ?? 1024) / scale - 40);
        var maxHeight = Math.Max(60, (monitor?.WorkingArea.Height ?? 768) / scale - 120);
        var size = Math.Min(settings.FontSize, Math.Max(14, maxWidth / 10));
        _chip.IsVisible = face.Length > 0;
        _face = face.Length > 0 ? new AnimatedTextBlock(face, size * .82, accent, FontWeight.Medium) : null;
        _chip.Child = _face is null ? null : new Viewbox { StretchDirection = StretchDirection.DownOnly,
            MaxWidth = maxWidth * .33, Child = _face };
        _letters = null;
        // 首次显示前和原生窗口的像素取整可能不同，给结果列留出余量，避免末字换行被裁切。
        const double roundingSpace = 4;
        var textWidth = Math.Max(40, maxWidth - (_face is null ? 0 : maxWidth * .33 + 30)
            - (_countdown.IsVisible ? _countdown.Width : 0) - _row.ColumnSpacing - (_copy.IsVisible ? 44 : 0) - 48 - roundingSpace);
        _result.Child = BuildResult(result, settings.AnimateResult && motion != CapsuleMotion.Still,
            size, ink, textWidth, maxHeight);
        // 额外留白只供星星、跳跃和阴影绘制，最终定位以胶囊轮廓为准。
        var jumpSpace = _motion == CapsuleMotion.Jump ? Math.Ceiling(size * 1.2 + 48) : 0;
        _pill.Margin = new Thickness(18, 26, 18, 18 + jumpSpace);
        _pill.Measure(new Size(maxWidth + 36, maxHeight + 180));
        Width = Math.Ceiling(_pill.DesiredSize.Width) + roundingSpace;
        Height = Math.Ceiling(_pill.DesiredSize.Height);

        _roomBelow = double.PositiveInfinity;
        if (monitor is not null && App.SupportsProgrammaticWindowPositioning)
        {
            var bounds = new PixelSize((int)Math.Ceiling(Width * scale), (int)Math.Ceiling((Height - jumpSpace - 8) * scale));
            var target = CapsulePlacement.Position(monitor.WorkingArea, bounds, origin, settings, scale);
            Position = new PixelPoint(target.X, target.Y - (int)Math.Round(8 * scale));
            // 底部停靠时保留最终锚点，将起跳高度收进工作区。
            _roomBelow = (monitor.WorkingArea.Bottom - target.Y - bounds.Height / 2d) / scale;
        }
        _scale.ScaleX = _scale.ScaleY = 1;
        _jump.Matrix = Matrix.Identity;
        _lift.Y = 0;
        _stars.SetFrame(default, 1);
        _pill.Opacity = _motion == CapsuleMotion.Still ? 1 : 0;
        _result.Opacity = _motion == CapsuleMotion.Jump ? 0 : 1;
        _letters?.Update(AnimatedTextBlock.GlyphEffect.Pop, 0, _amplitude);
        if (!IsVisible) Show();
        else ApplyFocusFreeMode();
        _timer.Interval = TimeSpan.FromMilliseconds(_motion == CapsuleMotion.Still && !_countdownRing.IsVisible
            ? 60 : AnimationFramePolicy.FrameIntervalMs);
        _clock.Restart();
        Advance(0);
        _timer.Start();
    }

    private Control BuildResult(CapsuleResult result, bool animate, double size, IBrush ink, double width, double height)
    {
        Control content;
        if (result.Pictures is { } paths)
        {
            var pictures = new WrapPanel { MaxWidth = width };
            foreach (var path in paths)
            {
                Control thumbnail = new TextBlock { Text = "◇", FontSize = size, Foreground = ink, TextAlignment = TextAlignment.Center };
                try
                {
                    if (DataPathReference.Resolve(path, Utils.DataRoot) is { } file && File.Exists(file))
                    {
                        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var bitmap = Bitmap.DecodeToWidth(stream, 128);
                        _images.Add(bitmap);
                        thumbnail = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
                    }
                }
                catch (Exception) { /* 缺图保留位置，不回显身份字段。 */ }
                pictures.Children.Add(new Border { Width = size * 1.7, Height = size * 1.7, Margin = new Thickness(2),
                    CornerRadius = new CornerRadius(size), ClipToBounds = true, Child = thumbnail });
            }
            content = pictures;
        }
        else
        {
            if (animate && result.Text.Length <= 80 && StringInfo.ParseCombiningCharacters(result.Text).Length <= 36)
            {
                var letters = new AnimatedTextBlock(result.Text, size, ink, FontWeight.SemiBold);
                letters.Measure(Size.Infinity);
                if (letters.DesiredSize.Width <= width) return _letters = letters;
            }
            content = new TextBlock { Text = result.Text, FontWeight = FontWeight.SemiBold, FontSize = size,
                Foreground = ink, TextWrapping = TextWrapping.Wrap, MaxWidth = width, TextAlignment = TextAlignment.Center };
        }
        content.Measure(new Size(width, double.PositiveInfinity));
        return content.DesiredSize.Height <= height ? content : new ScrollViewer
        {
            Content = content, MaxWidth = width, MaxHeight = height,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private void ReleaseImages()
    {
        _result.Child = null;
        foreach (var image in _images) image.Dispose();
        _images.Clear();
    }

    private async void CopyResult(object? sender, RoutedEventArgs e)
    {
        if (!_copy.IsEnabled || !_copy.IsVisible || _copying || Clipboard is not { } clipboard) return;
        var revision = _revision;
        _copying = true;
        bool copied;
        try { await clipboard.SetTextAsync(_clipboardText); copied = true; }
        catch (Exception) { copied = false; }
        if (_revision != revision) return;
        _copying = false;
        SetCopyIcon(copied);
        _feedbackUntil = _clock.Elapsed.TotalSeconds + 1;
        _reading = Math.Min(_reading, _duration - 1);
        UpdateCountdown();
    }

    private void SetCopyIcon(bool? success)
    {
        var text = success switch { true => LR.C_CapsuleCopied, false => LR.C_CapsuleCopyFailed, _ => LR.C_CapsuleCopy };
        _copy.Content = new PathIcon
        {
            Width = 17, Height = 17,
            Data = Geometry.Parse(success switch
            {
                true => "M1,9 L3,7 7,11 15,2 17,4 7,15 Z",
                false => "M2,4 L4,2 9,7 14,2 16,4 11,9 16,14 14,16 9,11 4,16 2,14 7,9 Z",
                _ => "M4,1 H14 Q17,1 17,4 V13 H15 V4 Q15,3 14,3 H4 Z " +
                     "M3,5 H11 Q13,5 13,7 V16 Q13,18 11,18 H3 Q1,18 1,16 V7 Q1,5 3,5 Z M3,7 V16 H11 V7 Z"
            })
        };
        ToolTip.SetTip(_copy, text);
        AutomationProperties.SetName(_copy, text);
    }

    private void UpdateCountdown()
    {
        if (!_countdownRing.IsVisible && !_countdown.IsVisible) return;
        var remaining = Math.Max(0, _duration - _reading);
        if (_countdownRing.IsVisible) _countdownRing.Progress = remaining / _duration;
        var seconds = (int)Math.Ceiling(remaining);
        if (_displayedSeconds == seconds) return;
        _displayedSeconds = seconds;
        if (_countdown.IsVisible) _countdown.Text = string.Format(LR.C_CapsuleSeconds, seconds);
        AutomationProperties.SetName(_countdown.IsVisible ? _countdown : _countdownRing,
            string.Format(LR.C_CapsuleAutoCloseHint, seconds));
    }

    internal const double ImpactTime = .40;
    internal void Advance(double elapsed)
    {
        var now = elapsed * _speed;
        var still = _motion == CapsuleMotion.Still;
        var jumping = _motion == CapsuleMotion.Jump;
        var reveal = jumping ? now - ImpactTime : now;
        if (_feedbackUntil > 0 && elapsed >= _feedbackUntil)
        {
            SetCopyIcon(null);
            _feedbackUntil = 0;
        }
        if (reveal >= 0)
        {
            _result.Opacity = 1;
            _copy.IsEnabled = elapsed >= .18;
        }
        if (!_copying && !(_pauseOnHover && _hovering))
        {
            var start = still ? 0 : ((jumping ? ImpactTime : 0) + (_letters is null ? .3 : .6)) / _speed;
            _reading += Math.Max(0, elapsed - Math.Max(start, _previousTick));
        }
        _previousTick = elapsed;
        var exit = Math.Clamp((_reading - _duration) / .16, 0, 1);
        UpdateCountdown();
        if (exit >= 1 || still && _reading >= _duration) { Close(); return; }
        if (still) return;
        var enter = Math.Clamp(now / .28, 0, 1);
        _pill.Opacity = Math.Min(1, enter * 3) * (1 - exit);
        _scale.ScaleX = 1 - .38 * Math.Pow(1 - enter, 3) + .035 * Math.Sin(enter * Math.PI) - .14 * exit;
        _scale.ScaleY = 1 - .14 * (1 - enter) - .12 * exit;
        _face?.Update(_motion switch
        {
            CapsuleMotion.Wave => AnimatedTextBlock.GlyphEffect.Wave,
            CapsuleMotion.Sway => AnimatedTextBlock.GlyphEffect.Sway,
            _ => AnimatedTextBlock.GlyphEffect.Cheer
        }, now, _amplitude);
        if (reveal >= 0 && _letters is not null && !_settled)
        {
            _letters.Update(AnimatedTextBlock.GlyphEffect.Pop, reveal, _amplitude);
            _settled = reveal >= .6;
        }
        if (!jumping) return;
        // 蓄力、抛物线上升、撞击，随后落回左侧。碰撞点从实际排版得到。
        var windup = Math.Sin(Math.PI * Math.Clamp(now / .16, 0, 1));
        var rise = Math.Clamp((now - .16) / (ImpactTime - .16), 0, 1);
        var land = Math.Clamp(reveal / .42, 0, 1);
        var horizontal = 1 - land * land * (3 - 2 * land);
        var dx = _result.Bounds.Center.X - _chip.Bounds.Center.X;
        var room = Math.Max(0, _roomBelow - _chip.Bounds.Height / 2 - 2);
        var impact = Math.Min(room, _chip.Bounds.Height / 2 + 10);
        var y = Math.Min(room, impact + (1 - rise * rise) * 32 + windup * 6 + 10 * Math.Sin(land * Math.PI));
        var bottomEdge = room < _chip.Bounds.Height / 2 + 8;
        // 在底边附近从左下角斜跳，避免出屏；通常从目标下方腾起，弹回左端后才上移。
        var slide = bottomEdge ? .32 * Math.Sin(Math.PI * rise) : horizontal;
        var retreat = Math.Clamp((land - .72) / .28, 0, 1);
        if (bottomEdge) y *= 1 - rise;
        _jump.Matrix = Matrix.CreateScale(1 + .12 * windup, 1 - .22 * windup)
            * Matrix.CreateTranslation(dx * slide, y * (1 - retreat * retreat * (3 - 2 * retreat)));
        var pulse = Math.Clamp(reveal / .36, 0, 1);
        _lift.Y = -14 * _amplitude * Math.Sin(Math.PI * pulse) * (1 - pulse);
        _stars.SetFrame(new Point(_pill.Margin.Left + _pill.BorderThickness.Left + _row.Bounds.X + _result.Bounds.Center.X,
            _pill.Margin.Top + _pill.Bounds.Height / 2), Math.Min(1, reveal / .55));
    }

    private sealed class ImpactStars : Control
    {
        private static readonly IBrush[] Colors = [Brushes.Orange, Brushes.MediumPurple, Brushes.LightSeaGreen];
        private static readonly Geometry Star = Geometry.Parse("M0,-9 L2.6,-2.8 8.5,-2.4 4,1.7 5.3,8 0,4.7 -5.3,8 -4,1.7 -8.5,-2.4 -2.6,-2.8 Z");
        private double _progress;
        private Point _center;
        public void SetFrame(Point center, double progress)
        {
            if (_progress == progress) return;
            _center = center;
            _progress = progress;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (_progress >= 1) return;
            if (_progress < 0)
            {
                var r = 12 + 1.5 * Math.Sin(_progress * Math.Tau);
                using var target = context.PushOpacity(Math.Clamp(2 + 2.75 * _progress, 0, 1));
                context.DrawEllipse(Brushes.Orange, null, _center, r, r);
                using var local = context.PushTransform(Matrix.CreateTranslation(_center.X, _center.Y));
                context.DrawGeometry(Brushes.White, null, Star);
                return;
            }
            using var alpha = context.PushOpacity(1 - _progress * _progress);
            for (var i = 0; i < 9; i++)
            {
                var angle = (i - 4) * .38;
                var distance = 14 + (i % 2 == 0 ? 64 : 52) * _progress;
                var x = _center.X + Math.Sin(angle) * distance;
                var y = _center.Y - Math.Cos(angle) * distance + 36 * _progress * _progress;
                var radius = (1 - _progress) * 4 + 1;
                using var transform = context.PushTransform(Matrix.CreateRotation(angle + _progress * 2)
                    * Matrix.CreateTranslation(x, y));
                context.DrawEllipse(Colors[i % 3], null, default, radius, radius * .34);
                context.DrawEllipse(Colors[i % 3], null, default, radius * .34, radius * 1.2);
            }
        }
    }
}
