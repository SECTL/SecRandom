using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Helpers;

internal static class DrawAnimationHelper
{
    private const string ResultAnimationClass = "result-animation-item";
    // 每个展示区只维护一个时钟和一次界面更新。卡片数量只影响这一帧要写入的变换数量。
    private static readonly Dictionary<Control, AnimationRun> Animations = [];

    public static Task PreviewAsync(Control? target, DrawAnimationStyleMode style, int durationMs) =>
        AnimateAsync(target, style, durationMs, stagger: false);

    public static Task RevealAsync(Control? target, bool enabled, DrawAnimationStyleMode style, int durationMs) =>
        AnimateAsync(target, style, enabled ? durationMs : 0, stagger: true);

    public static void Cancel(Control? target)
    {
        if (target is null || !Animations.Remove(target, out var previous)) return;
        previous.Cancellation.Cancel();
        previous.Reset();
    }

    private static async Task AnimateAsync(Control? target, DrawAnimationStyleMode style, int durationMs, bool stagger)
    {
        if (target is null) return;
        Dispatcher.UIThread.VerifyAccess();
        Cancel(target);
        if (style == DrawAnimationStyleMode.DirectRotate || durationMs <= 0) return;

        // 调用来自 Render 优先级的回调。只在布局失效时排版，不为每一帧额外等待固定时间。
        if (!target.IsMeasureValid || !target.IsArrangeValid) target.UpdateLayout();
        var items = GetResultAnimationItems(target).ToArray();
        if (items.Length == 0) items = [target];
        using var cancellation = new CancellationTokenSource();
        var run = new AnimationRun(items, cancellation);
        Animations[target] = run;
        try
        {
            var transforms = new TransformGroup[items.Length];
            for (var i = 0; i < items.Length; i++)
            {
                items[i].RenderTransformOrigin = RelativePoint.Center;
                items[i].RenderTransform = transforms[i] = BuildTransformGroup(style);
                items[i].Opacity = 0;
            }

            var interval = AnimationFramePolicy.FrameIntervalMs;
            var totalMs = durationMs + Delay(items.Length - 1);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var remaining = totalMs - (int)clock.ElapsedMilliseconds;
                if (remaining <= 0) break;
                await Task.Delay(Math.Min(interval, remaining), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                var elapsed = clock.Elapsed.TotalMilliseconds;
                if (elapsed >= totalMs) break;
                for (var i = 0; i < items.Length; i++)
                {
                    var position = elapsed - Delay(i);
                    if (position <= 0) continue;
                    var progress = Math.Min(position / durationMs, 1);
                    ApplyFrame(items[i], transforms[i], style, progress);
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (Animations.GetValueOrDefault(target) == run)
            {
                Animations.Remove(target);
                run.Reset();
            }
        }

        int Delay(int index) => stagger ? Math.Min(index * 45, 220) : 0;
    }

    private sealed class AnimationRun(Control[] items, CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation => cancellation;

        public void Reset()
        {
            foreach (var item in items)
            {
                item.Opacity = 1;
                item.RenderTransform = null;
            }
        }
    }

    private static void ApplyFrame(Control target, TransformGroup transforms, DrawAnimationStyleMode style, double progress)
    {
        var eased = EaseOut(progress);
        target.Opacity = eased;
        var translate = (TranslateTransform)transforms.Children[0];
        translate.X = ResolveTranslateX(style, progress, eased);
        translate.Y = ResolveTranslateY(style, eased);
        var scale = (ScaleTransform)transforms.Children[1];
        scale.ScaleX = scale.ScaleY = ResolveScale(style, progress, eased);
        ((RotateTransform)transforms.Children[2]).Angle = ResolveAngle(style, progress, eased);
    }

    private static IEnumerable<Control> GetResultAnimationItems(Control target)
    {
        return target.GetVisualDescendants()
            .OfType<Control>()
            .Where(control => control.Classes.Contains(ResultAnimationClass));
    }

    private static double EaseOut(double progress)
    {
        return 1 - Math.Pow(1 - progress, 3);
    }

    private static TransformGroup BuildTransformGroup(DrawAnimationStyleMode style)
    {
        var (offsetY, scale, angle) = style switch
        {
            DrawAnimationStyleMode.FadeFloat => (34.0, 0.96, 0.0),
            DrawAnimationStyleMode.HorizontalShake => (4.0, 1.0, 0.0),
            _ => (0.0, 1.0, 0.0)
        };

        return new TransformGroup
        {
            Children =
            [
                new TranslateTransform(ResolveTranslateX(style, 0, 0), offsetY),
                new ScaleTransform(scale, scale),
                new RotateTransform(angle)
            ]
        };
    }

    private static double ResolveTranslateX(DrawAnimationStyleMode style, double progress, double eased)
    {
        return style switch
        {
            DrawAnimationStyleMode.HorizontalShake => Math.Sin(progress * Math.PI * 6 - Math.PI / 2) * (1 - eased) * 34,
            _ => 0
        };
    }

    private static double ResolveTranslateY(DrawAnimationStyleMode style, double eased)
    {
        return style == DrawAnimationStyleMode.FadeFloat ? (1 - eased) * 34 : 0;
    }

    private static double ResolveScale(DrawAnimationStyleMode style, double progress, double eased)
    {
        return style switch
        {
            DrawAnimationStyleMode.FadeFloat => 0.96 + 0.04 * eased,
            DrawAnimationStyleMode.HorizontalShake => 0.98 + 0.02 * eased,
            _ => 1
        };
    }

    private static double ResolveAngle(DrawAnimationStyleMode style, double progress, double eased)
    {
        return style == DrawAnimationStyleMode.HorizontalShake
            ? Math.Sin(progress * Math.PI * 6 - Math.PI / 2) * (1 - eased) * 3
            : 0;
    }
}
