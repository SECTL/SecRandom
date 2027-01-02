using System.ComponentModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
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
public sealed partial class ResultPresentationPreview : UserControl
{
    private const int PreviewSeconds = 3;
    private const NotificationSettingsType Kind = NotificationSettingsType.RollCall;
    private readonly ComboBox _count = new() { ItemsSource = new[] { 1, 2, 4, 9 }, SelectedIndex = 0, MinWidth = 64 };
    private readonly Grid _stage = new() { ClipToBounds = true };
    private readonly Border _stageFrame = new()
    {
        Height = 260,
        CornerRadius = new CornerRadius(14),
        Background = new SolidColorBrush(Color.FromRgb(18, 23, 33)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(48, 190, 205, 230)),
        BorderThickness = new Thickness(1),
        ClipToBounds = true
    };
    private readonly List<Bitmap> _images = [];
    private FullscreenImageWall? _wall;
    private FullscreenNotificationStage? _fullscreen;
    private IDisposable? _refresh;
    private CancellationTokenSource? _playback;
    private ResultContentSelection? _selection;
    private bool _renderQueued;
    public bool FullscreenOnly { get; set; }

    public ResultPresentationPreview()
    {
        InitializeComponent();
        var card = new FASettingsExpander { Header = R.S_Fullscreen_Preview };
        _stageFrame.Child = _stage;
        Content = new StackPanel { Spacing = 8, Children = { card, _stageFrame } };
        _count.SelectionChanged += (_, _) => RefreshPreview();
        Loaded += (_, _) =>
        {
            card.Footer ??= FullscreenOnly ? CreateFullscreenActions() : _count;
            if (FullscreenOnly) card.Description = R.S_Fullscreen_Preview_D;
            _selection = DataContext switch
            {
                DefaultDrawSettingsPage page => page.Presentation,
                Notification.FullscreenNotificationSettingsPage page => page.Presentation,
                _ => null
            };
            if (_selection is not null)
            {
                _selection.PropertyChanged += Changed;
                _selection.Selected.CollectionChanged += SelectionChanged;
            }
            RefreshPreview();
        };
        Unloaded += (_, _) =>
        {
            if (_selection is not null)
            {
                _selection.PropertyChanged -= Changed;
                _selection.Selected.CollectionChanged -= SelectionChanged;
            }
            _selection = null;
            _refresh?.Dispose();
            _refresh = null;
            Reset();
        };
    }

    private StackPanel CreateFullscreenActions()
    {
        var replay = new Button { Content = R.C_FloatingWindowPreview };
        var fullscreen = new Button { Name = "TutFullscreenPreview", Content = R.C_FullscreenPreview };
        replay.Click += (_, _) => RenderSample();
        fullscreen.Click += (_, _) => ShowFullscreen();
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _count, replay, fullscreen } };
    }

    internal void RefreshPreview()
    {
        if (!IsLoaded) return;
        if (!FullscreenOnly) { RenderSample(); return; }
        _refresh?.Dispose();
        _refresh = DispatcherTimer.RunOnce(RenderSample, TimeSpan.FromMilliseconds(120));
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResultContentSelection.UsesText)) RefreshPreview();
    }

    private void SelectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _renderQueued = false;
            RefreshPreview();
        });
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

    private int Count => _count.SelectedItem is int count ? count : 1;

    private void ShowFullscreen()
    {
        var presenter = IAppHost.TryGetService<FullscreenNotificationPresenter>();
        if (presenter is null || presenter.HasActiveSession)
        {
            this.ShowWarningToast(R.M_FullscreenPreviewUnavailable);
            return;
        }
        var pool = Samples();
        presenter.Begin(Kind, FullscreenNotificationComposer.CreateSeed(Kind, pool, pool.Length, pool.Length, null));
        presenter.Complete(Kind, FullscreenNotificationComposer.CreatePreviewSnapshot(Kind, pool.Take(Count).ToArray(), pool),
            autoCloseSecondsOverride: PreviewSeconds);
    }

    private async void RenderSample()
    {
        _refresh?.Dispose();
        _refresh = null;
        if (!IsLoaded || IAppHost.TryGetService<MainConfigHandler>() is not { } handler) return;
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
            _stage.Children.Add(new Viewbox { Child = stage, Stretch = Stretch.Uniform, IsHitTestVisible = false });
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
            _stage.Children.Add(_wall);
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
        _stage.Children.Add(grid);
    }

    private void Reset()
    {
        _playback?.Cancel();
        _playback?.Dispose();
        _playback = null;
        _fullscreen?.Dispose();
        _fullscreen = null;
        _stage.Children.Clear();
        _wall?.Dispose();
        _wall = null;
        foreach (var image in _images) image.Dispose();
        _images.Clear();
    }
}
