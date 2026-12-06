using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using SecRandom.Core;
using SecRandom.Core.Behaviors;
using CR = SecRandom.Langs.Common.Resources;

namespace SecRandom.Views;

/// <summary>
///     启动画面：在 Host 还没构建、配置服务都还拿不到的时候就要能显示，
///     所以它刻意不依赖注入——自己读资源、自己写控件，构造开销必须小到可以忽略。
/// </summary>
public sealed partial class StartupSplashWindow : Window
{
    private const int MotifColumns = 11;
    private const int MotifRows = 3;
    private const double MotifSpacing = 14;
    private const int MotifSegmentDurationMs = 520;
    private static readonly (int Column, int Row)[] MotifPath =
    [
        (1, 1), (5, 1), (9, 1), (10, 0), (7, 1), (3, 2),
        (0, 1), (4, 1), (8, 2), (10, 1), (6, 0), (2, 1)
    ];

    private CompositionVisual? _motifVisual;
    private Ellipse? _motifActiveDot;

    public StartupSplashWindow()
    {
        InitializeComponent();

        VersionText.Text = GlobalConstants.Version;
        SetStatus(CR.Splash_Starting);
        BuildMotif();

        Opened += (_, _) => StartMotifAnimation();
        Closed += (_, _) => StopMotifAnimation();

        // 低配模式保留静态候选点，同时跳过卡片入场和候选点循环动画。
        if (IntroAnimationPolicy.IsEnabled)
            SplashCard.Classes.Add("animate");
    }

    /// <summary>报一次进度：0~100 的百分比 + 一行状态文字。</summary>
    public void Report(double percent, string status)
    {
        // 进度条不接受越界值：调用方按阶段给数，这里兜住手滑写错的情况，
        // 免得一个 120 让整条进度看起来"倒着走"。
        var clamped = Math.Clamp(percent, 0, 100);
        BootProgress.Value = clamped;
        PercentText.Text = $"{clamped:0}%";
        SetStatus(status);
    }

    /// <summary>
    ///     让出一次渲染机会。Host 构建是跑在 UI 线程上的同步重活，
    ///     不在这里让出的话窗口只会停在上一个阶段的画面上（甚至一帧都没画出来）。
    /// </summary>
    public static Task LetRenderAsync(int milliseconds = 80) => Task.Delay(milliseconds);

    private void SetStatus(string status)
    {
        StatusText.Text = status;
    }

    /// <summary>
    ///     中景的那排点：一片候选里亮起一个，是"随机选中一个"的最小图形表达。
    ///     欢迎页的名单行是同一套语义的完整版，两处连起来像同一个人做的。
    /// </summary>
    private void BuildMotif()
    {
        var application = Application.Current;
        var variant = application?.ActualThemeVariant;
        var dim = application?.TryFindResource("TextFillColorPrimaryBrush", variant, out var dimBrush) == true
            ? dimBrush as IBrush ?? Brushes.LightGray
            : Brushes.LightGray;
        var accent = application?.TryFindResource("AccentFillColorDefaultBrush", variant, out var accentBrush) == true
            ? accentBrush as IBrush ?? Brushes.SteelBlue
            : Brushes.SteelBlue;

        for (var row = 0; row < MotifRows; row++)
        for (var column = 0; column < MotifColumns; column++)
        {
            const double radius = 2.5;
            var dot = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = dim,
                Opacity = 0.16
            };
            Canvas.SetLeft(dot, column * MotifSpacing + (MotifSpacing - radius * 2) / 2);
            Canvas.SetTop(dot, row * MotifSpacing + (MotifSpacing - radius * 2) / 2);
            MotifHost.Children.Add(dot);
        }

        _motifActiveDot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = accent,
            Opacity = 0.95
        };
        MotifHost.Children.Add(_motifActiveDot);
        SetActiveMotifPosition(MotifPath[0].Column, MotifPath[0].Row);
    }

    private void StartMotifAnimation()
    {
        if (!IntroAnimationPolicy.IsEnabled || _motifActiveDot is null || _motifVisual is not null)
            return;

        var visual = ElementComposition.GetElementVisual(_motifActiveDot);
        if (visual is null)
            return;

        // 动画交给合成线程，UI 线程同步构建 Host 时仍可继续播放。
        var start = MotifPath[0];
        var animation = visual.Compositor.CreateVector3DKeyFrameAnimation();
        animation.Target = nameof(visual.Translation);
        animation.Duration = TimeSpan.FromMilliseconds(MotifSegmentDurationMs * MotifPath.Length);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;

        var easing = Easing.Parse("0.16, 1, 0.3, 1");
        for (var index = 0; index < MotifPath.Length; index++)
        {
            var point = MotifPath[index];
            animation.InsertKeyFrame(
                (float)index / MotifPath.Length,
                new Vector3D(
                    (point.Column - start.Column) * MotifSpacing,
                    (point.Row - start.Row) * MotifSpacing,
                    0),
                easing);
        }

        animation.InsertKeyFrame(1, new Vector3D(0, 0, 0), easing);
        visual.StartAnimation(nameof(visual.Translation), animation);
        _motifVisual = visual;
    }

    private void StopMotifAnimation()
    {
        if (_motifVisual is not { } visual)
            return;

        visual.StopAnimation(nameof(visual.Translation));
        _motifVisual = null;
    }

    private void SetActiveMotifPosition(double column, double row)
    {
        if (_motifActiveDot is null)
            return;

        Canvas.SetLeft(_motifActiveDot, column * MotifSpacing + (MotifSpacing - _motifActiveDot.Width) / 2);
        Canvas.SetTop(_motifActiveDot, row * MotifSpacing + (MotifSpacing - _motifActiveDot.Height) / 2);
    }
}
