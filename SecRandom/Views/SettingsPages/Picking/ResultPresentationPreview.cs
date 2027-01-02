using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Notification;
using SecRandom.Views.Fullscreen;
using SecRandom.Views.MainPages;
using R = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Views.SettingsPages.Picking;

/// <summary>示例只来自内置资源。预览不经过抽取、验证、历史或语音服务。</summary>
public sealed partial class ResultPresentationPreview : Button
{
    private const int PreviewSeconds = 3;
    private const NotificationSettingsType Kind = NotificationSettingsType.RollCall;
    protected override Type StyleKeyOverride => typeof(Button);
    private readonly Flyout _preview;
    private readonly List<Bitmap> _images = [];
    private FullscreenImageWall? _wall;
    private FullscreenNotificationStage? _fullscreen;
    private IDisposable? _refresh;
    private CancellationTokenSource? _playback;
    public bool FullscreenOnly { get; set; }

    public ResultPresentationPreview()
    {
        InitializeComponent();
        _preview = (Flyout)Flyout!;
        SampleCount.ItemsSource = new[] { 1, 2, 4, 9 };
        SampleCount.SelectedIndex = 0;
        SampleCount.SelectionChanged += (_, _) => RefreshPreview();
        Replay.Click += (_, _) => RenderSample();
        PreviewFullscreen.Click += (_, _) => ShowFullscreen();
        ClosePreview.Click += (_, _) => _preview.Hide();
        _preview.Opening += (_, _) =>
        {
            FullscreenActions.IsVisible = FullscreenOnly;
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            // 给弹层边框、操作区和屏幕边缘留出空隙，横屏时优先收小画面。
            PreviewPanel.Width = Math.Clamp(top.ClientSize.Width - 56, 180, 512);
            StageFrame.Height = Math.Clamp(top.ClientSize.Height - (FullscreenOnly ? 188 : 140),
                80, PreviewPanel.Width * 9 / 16);
        };
        _preview.Opened += (_, _) => RenderSample();
        _preview.Closed += (_, _) => Reset();
        Unloaded += (_, _) => _preview.Hide();
    }

    internal void RefreshPreview()
    {
        if (!_preview.IsOpen) return;
        if (!FullscreenOnly) { RenderSample(); return; }
        _refresh?.Dispose();
        _refresh = DispatcherTimer.RunOnce(RenderSample, TimeSpan.FromMilliseconds(120));
    }

    internal static FullscreenResultItem[] Samples()
    {
        string[] names = [R.M_FullscreenPreviewStudent1, R.M_FullscreenPreviewStudent2, R.M_FullscreenPreviewStudent3];
        return Enumerable.Range(1, 12).Select(i => new FullscreenResultItem(names[(i - 1) % names.Length],
            $"{i:00}", $"avares://SecRandom/Assets/ResultSamples/{i:00}.jpg")
        {
            RecordId = Guid.NewGuid(), Name = names[(i - 1) % names.Length], Number = $"{i:00}",
            Group = $"{(char)('A' + (i - 1) / 3)}", Tags = $"#{i}"
        }).ToArray();
    }

    private int Count => SampleCount.SelectedItem is int count ? count : 1;

    private void ShowFullscreen()
    {
        var presenter = IAppHost.TryGetService<FullscreenNotificationPresenter>();
        if (presenter is null || presenter.HasActiveSession)
        {
            this.ShowWarningToast(R.M_FullscreenPreviewUnavailable);
            return;
        }
        _preview.Hide();
        var pool = Samples();
        presenter.Begin(Kind, FullscreenNotificationComposer.CreateSeed(Kind, pool, pool.Length, pool.Length, null));
        presenter.Complete(Kind, FullscreenNotificationComposer.CreatePreviewSnapshot(Kind, pool.Take(Count).ToArray(), pool),
            autoCloseSecondsOverride: PreviewSeconds);
    }

    private async void RenderSample()
    {
        if (!_preview.IsOpen || !IsLoaded || IAppHost.TryGetService<MainConfigHandler>() is not { } handler) return;
        var config = handler.Data;
        Reset();
        var pool = Samples();
        var results = pool.Take(Count).ToArray();
        if (FullscreenOnly)
        {
            var stage = new FullscreenNotificationStage(handler) { Width = 1920, Height = 1080 };
            _fullscreen = stage;
            if (TopLevel.GetTopLevel(this) is { } top &&
                FullscreenNotificationWindow.GetTargetScreens(top, handler, Kind)[0] is { Bounds.Width: > 0, Bounds.Height: > 0 } screen)
            {
                var scale = screen.Scale(top);
                stage.PreviewScale = scale;
                stage.Width = screen.Bounds.Width / scale;
                stage.Height = screen.Bounds.Height / scale;
            }
            StageHost.Children.Add(new Viewbox { Child = stage, Stretch = Stretch.Uniform, IsHitTestVisible = false });
            var style = FullscreenNotificationPresenter.ResolveStyle(config.NotificationSettings.Fullscreen);
            stage.BeginIdle(FullscreenNotificationComposer.CreateSeed(Kind, pool, pool.Length, pool.Length, null));
            var snapshot = FullscreenNotificationComposer.CreatePreviewSnapshot(Kind, results, pool, config: config);
            await stage.PlayAsync(snapshot, style, FullscreenNotificationPresenter.ResolveDuration(style, Kind),
                CancellationToken.None);
            if (_fullscreen == stage) stage.StartCountdown(PreviewSeconds);
            return;
        }
        var content = ResultPresentation.Resolve(config, Kind, fullscreen: false);
        if (content == ResultContent.Image)
        {
            var snapshot = FullscreenNotificationComposer.CreatePreviewSnapshot(Kind, results, pool, config: config)
                with { Results = results, Content = content };
            _playback = new CancellationTokenSource();
            _wall = new FullscreenImageWall();
            StageHost.Children.Add(_wall);
            _wall.Begin([]);
            try { await _wall.RevealAsync(snapshot, false, true, _playback.Token); }
            catch (OperationCanceledException) { }
            return;
        }
        var compact = results.Length == 9;
        var grid = new UniformGrid
        {
            Columns = (int)Math.Ceiling(Math.Sqrt(results.Length)),
            Margin = new Thickness(compact ? 4 : 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var position = config.EffectiveDefaultDrawSettings.StudentImagePosition;
        foreach (var item in FullscreenNotificationComposer.Project(results, content,
                     FullscreenNotificationComposer.SeparateLines(config), true))
        {
            var card = new Border
            {
                Margin = new Thickness(compact ? 3 : 5),
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(44, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var row = new StackPanel
            {
                Spacing = 10,
                Orientation = position is StudentImagePositionMode.Left or StudentImagePositionMode.Right
                    ? Orientation.Horizontal : Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var layers = new Panel();
            if (content.HasFlag(ResultContent.Image) && item.ImagePath is { } path && AssetLoader.Exists(new Uri(path)))
            {
                using var stream = AssetLoader.Open(new Uri(path));
                var bitmap = Bitmap.DecodeToWidth(stream, 320);
                _images.Add(bitmap);
                if (position == StudentImagePositionMode.CardBackground)
                    layers.Children.Add(new ResultCardBackground { Source = bitmap, CornerRadius = new CornerRadius(11) });
                else
                    row.Children.Add(new Border
                    {
                        Width = results.Length == 1 ? 112 : 64,
                        Height = results.Length == 1 ? 112 : 64,
                        CornerRadius = new CornerRadius(10),
                        ClipToBounds = true,
                        Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill }
                    });
            }
            var text = new TextBlock
            {
                Text = item.DisplayText,
                FontSize = results.Length == 1 ? 42 : 21,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(244, 247, 252)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = results.Length == 1 ? 640 : 260,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (position is StudentImagePositionMode.Right or StudentImagePositionMode.Bottom)
                row.Children.Insert(0, text);
            else
                row.Children.Add(text);
            layers.Children.Add(new Viewbox
            {
                Margin = new Thickness(results.Length == 1 ? 20 : compact ? 4 : 12),
                StretchDirection = StretchDirection.DownOnly,
                Child = row
            });
            card.Child = layers;
            grid.Children.Add(card);
        }
        StageHost.Children.Add(grid);
    }

    private void Reset()
    {
        _refresh?.Dispose();
        _refresh = null;
        _playback?.Cancel();
        _playback?.Dispose();
        _playback = null;
        _fullscreen?.Dispose();
        _fullscreen = null;
        StageHost.Children.Clear();
        _wall?.Dispose();
        _wall = null;
        foreach (var image in _images) image.Dispose();
        _images.Clear();
    }
}
