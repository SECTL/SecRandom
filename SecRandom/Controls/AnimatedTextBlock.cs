using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SecRandom.Controls;

/// <summary>按文本元素分组，只变换渲染坐标，不触发重新测量。时钟由宿主统一提供。</summary>
internal sealed class AnimatedTextBlock : StackPanel
{
    internal enum GlyphEffect { Sway, Wave, Cheer, Pop }
    internal readonly record struct Pose(double Angle, double Y, double Scale, double Alpha);

    internal AnimatedTextBlock(string value, double fontSize, IBrush foreground, FontWeight weight)
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(this, value);
        var elements = StringInfo.GetTextElementEnumerator(value);
        while (elements.MoveNext())
            Children.Add(new TextBlock
            {
                Text = elements.GetTextElement(), FontSize = fontSize, FontWeight = weight,
                Foreground = foreground, VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = RelativePoint.Center, RenderTransform = new MatrixTransform()
            });
    }

    internal static Pose Sample(GlyphEffect effect, int index, int count, double time, double amplitude)
    {
        // 总错峰时间封顶，长名字和短名字都能尽快读到完整结果。
        if (effect == GlyphEffect.Pop)
        {
            var progress = Math.Clamp((time - index * Math.Min(.048, .24 / Math.Max(1, count - 1))) / .36, 0, 1);
            if (progress >= 1) return new Pose(0, 0, 1, 1);
            var jump = 4 * progress * (1 - progress);
            return new Pose(.09 * Math.Sin(progress * Math.PI * 2) * amplitude,
                (1 - progress) * 6 - jump * 11 * amplitude, 1 - .26 * (1 - progress) + .21 * jump,
                Math.Min(1, progress * 5));
        }
        var phase = time * Math.Tau * (effect == GlyphEffect.Cheer ? 1.8 : 1.15) - index * .87;
        var wave = Math.Sin(phase);
        return effect switch
        {
            GlyphEffect.Sway => new Pose(.21 * wave * amplitude, 0, 1, 1),
            GlyphEffect.Wave => new Pose(.065 * Math.Cos(phase) * amplitude, 4 * wave * amplitude, 1, 1),
            _ => new Pose(.22 * Math.Cos(phase * 1.12) * amplitude, -5 * Math.Max(0, wave) * amplitude,
                1 + .04 * wave * amplitude, 1)
        };
    }

    internal void Update(GlyphEffect effect, double time, double amplitude)
    {
        for (var i = 0; i < Children.Count; i++)
        {
            var glyph = Children[i];
            var pose = Sample(effect, i, Children.Count, time, amplitude);
            glyph.Opacity = pose.Alpha;
            ((MatrixTransform)glyph.RenderTransform!).Matrix = Matrix.CreateScale(pose.Scale, pose.Scale)
                * Matrix.CreateRotation(pose.Angle) * Matrix.CreateTranslation(0, pose.Y);
        }
    }
}
