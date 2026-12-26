using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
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

    /// <summary>一次循环里随机跳多少格；越长，同一个窗口里看到重复轨迹的时间越晚。</summary>
    private const int MotifRandomHops = 16;

    private static readonly (int Column, int Row) MotifOrigin = (5, 1);
    private static readonly TimeSpan ProgressTransitionDuration = TimeSpan.FromMilliseconds(440);

    private CompositionVisual? _motifVisual;
    private Ellipse? _motifActiveDot;

    public StartupSplashWindow()
    {
        InitializeComponent();

        VersionText.Text = GlobalConstants.Version;
        SetStatus(CR.Splash_Starting);
        BuildMotif();
        ConfigureProgressMotion();

        Opened += (_, _) => StartMotifAnimation();
        Closed += (_, _) => StopMotifAnimation();

        // 低配模式保留静态候选点，同时跳过卡片入场和候选点循环动画。
        if (IntroAnimationPolicy.IsEnabled)
            SplashCard.Classes.Add("animate");
    }

    /// <summary>报一次进度：0~100 的百分比 + 一行状态文字。</summary>
    /// <param name="percent">目标进度，会被夹到 0~100。</param>
    /// <param name="status">底栏那一行状态文字。</param>
    /// <param name="snap">true 表示不做补间、直接落到目标值（收尾那一下用，免得关窗时进度还没爬满）。</param>
    public void Report(double percent, string status, bool snap = false)
    {
        // 进度条不接受越界值：调用方按阶段给数，这里兜住手滑写错的情况，
        // 免得一个 120 让整条进度看起来"倒着走"。
        var clamped = Math.Clamp(percent, 0, 100);

        // 收尾那一下直接落值：窗口下一帧就要关了，补间还没走完就消失反而像没跑完。
        if (snap)
            BootProgress.Transitions = null;

        BootProgress.Value = clamped;
        SetStatus(status);
    }

    /// <summary>
    ///     让出一次渲染机会。Host 构建是跑在 UI 线程上的同步重活，
    ///     不在这里让出的话窗口只会停在上一个阶段的画面上（甚至一帧都没画出来）。
    /// </summary>
    public static Task LetRenderAsync(int milliseconds = 80) => Task.Delay(milliseconds);

    /// <summary>
    ///     进度条不许"跳"到下个阶段：给 Value 挂一条补间，数值变化会被逐帧插值，
    ///     进度条和右侧百分比一起慢慢走过去（百分比文字绑在 Percentage 上，跟着走）。
    /// </summary>
    private void ConfigureProgressMotion()
    {
        if (!IntroAnimationPolicy.IsEnabled)
            return;

        BootProgress.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = ProgressBar.ValueProperty,
                Duration = ProgressTransitionDuration,
                Easing = new CubicEaseOut()
            }
        };
    }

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
        SetActiveMotifPosition(MotifOrigin.Column, MotifOrigin.Row);
    }

    private void StartMotifAnimation()
    {
        if (!IntroAnimationPolicy.IsEnabled || _motifActiveDot is null || _motifVisual is not null)
            return;

        var visual = ElementComposition.GetElementVisual(_motifActiveDot);
        if (visual is null)
            return;

        // 动画交给合成线程，UI 线程同步构建 Host 时仍可继续播放——所以随机轨迹必须在
        // 这里一次性算好、塞进关键帧，不能靠 UI 线程的计时器一格一格地挑下一跳。
        var path = BuildRandomMotifPath(MotifRandomHops);
        var segments = path.Count - 1;

        var animation = visual.Compositor.CreateVector3DKeyFrameAnimation();
        animation.Target = nameof(visual.Translation);
        animation.Duration = TimeSpan.FromMilliseconds(MotifSegmentDurationMs * segments);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;

        var easing = Easing.Parse("0.16, 1, 0.3, 1");
        for (var index = 0; index < segments; index++)
            animation.InsertKeyFrame((float)index / segments, MotifOffset(path[index]), easing);

        // 末帧回到起点，Forever 循环才不会在接缝处跳一下。
        animation.InsertKeyFrame(1, MotifOffset(MotifOrigin), easing);

        visual.StartAnimation(nameof(visual.Translation), animation);
        _motifVisual = visual;
    }

    /// <summary>
    ///     随机生成一条"每步落在另一个候选点上"的轨迹：每扇窗都是新的一条，
    ///     所以看不出固定顺序，也不会连续两格停在同一个位置。
    /// </summary>
    private static List<(int Column, int Row)> BuildRandomMotifPath(int hops)
    {
        var path = new List<(int Column, int Row)>(hops + 2) { MotifOrigin };
        var current = MotifOrigin;

        for (var step = 0; step < hops; step++)
        {
            current = PickRandomMotifCell(current);
            path.Add(current);
        }

        path.Add(MotifOrigin);
        return path;
    }

    private static (int Column, int Row) PickRandomMotifCell((int Column, int Row) previous)
    {
        var cells = MotifColumns * MotifRows;
        var previousIndex = previous.Row * MotifColumns + previous.Column;

        // 在"除上一格以外的所有格子"里等概率挑一个：跳过自己，避免原地抖一下。
        var index = Random.Shared.Next(cells - 1);
        if (index >= previousIndex)
            index++;

        return (index % MotifColumns, index / MotifColumns);
    }

    private static Vector3D MotifOffset((int Column, int Row) cell) => new(
        (cell.Column - MotifOrigin.Column) * MotifSpacing,
        (cell.Row - MotifOrigin.Row) * MotifSpacing,
        0);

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
