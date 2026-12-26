using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.Notification;
using SecRandom.Helpers;
using SkiaSharp;

namespace SecRandom.Views.Fullscreen;

/// <summary>结果矩阵按行排列；末行平移半个空余宽度。多名单的每行是一轮，不能重新分列。</summary>
internal readonly record struct ResultMatrix(int Count, int Columns)
{
    public int Rows => (Count + Columns - 1) / Columns;

    public static ResultMatrix Create(int count, int fixedColumns, Size size)
    {
        count = Math.Max(count, 1);
        if (fixedColumns > 1) return new(count, Math.Min(count, fixedColumns));
        var wide = size.Width >= size.Height;
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var rows = (count + columns - 1) / columns;
        return new(count, wide ? columns : rows);
    }

    public Rect Cell(int index, Size size)
    {
        var row = index / Columns;
        var width = size.Width / Columns;
        var height = size.Height / Rows;
        var offset = (Columns - Math.Min(Columns, Count - row * Columns)) * 0.5;
        return new Rect((index % Columns + offset) * width, row * height, width, height);
    }
}

/// <summary>
/// 一次解码同时得到前景和低分辨率的延展底图。极小底图在 GPU 线性放大时自然柔化，
/// 不必为每格添加屏幕大小的模糊特效。两张图都随本次舞台释放。
/// </summary>
internal sealed record ResultPhoto(Bitmap Foreground, Bitmap? Backdrop) : IDisposable
{
    // 仅一个解码器并发工作，避免切换预览或窗口时多张大图同时占用原始像素缓冲。
    private static readonly SemaphoreSlim Decoder = new(1);

    public static async Task<ResultPhoto?> LoadAsync(string? path, int maxSide, bool soften, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        await Decoder.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var photo = await Task.Run(() => Decode(path, maxSide, soften), token).ConfigureAwait(false);
            if (token.IsCancellationRequested) photo?.Dispose();
            token.ThrowIfCancellationRequested();
            return photo;
        }
        finally
        {
            Decoder.Release();
        }
    }

    private static ResultPhoto? Decode(string path, int maxSide, bool soften)
    {
        Bitmap? foreground = null;
        try
        {
            using Stream stream = path.StartsWith("avares://SecRandom/Assets/ResultSamples/", StringComparison.Ordinal)
                ? AssetLoader.Open(new Uri(path)) : SharedFileReader.OpenRead(path);
            if (stream.Length is <= 0 or > 64 * 1024 * 1024) return null;
            using var codec = SKCodec.Create(new SKManagedStream(stream, false));
            if (codec is null) return null;
            var info = codec.Info;
            if (info.Width is <= 0 or > 32768 || info.Height is <= 0 or > 32768 ||
                (long)info.Width * info.Height > 48_000_000) return null;

            var scale = Math.Min(1f, (float)maxSide / Math.Max(info.Width, info.Height));
            var sampled = codec.GetScaledDimensions(scale);
            using var source = new SKBitmap(sampled.Width, sampled.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success) return null;
            using var reduced = ImageScaling.DownscaleIfNeeded(source, maxSide);
            foreground = Copy(reduced ?? source);
            using var tiny = soften ? ImageScaling.DownscaleIfNeeded(reduced ?? source, 18) : null;
            return new(foreground, tiny is null ? null : Copy(tiny));
        }
        catch (Exception)
        {
            // 文件被删、损坏或格式不支持：只替换该图片，不重抽，也不回退到姓名。
            foreground?.Dispose();
            return null;
        }
    }

    private static Bitmap Copy(SKBitmap source) => new(PixelFormat.Bgra8888, AlphaFormat.Premul,
        source.GetPixels(), new PixelSize(source.Width, source.Height), new Vector(96, 96), source.RowBytes);

    public void Dispose()
    {
        Foreground.Dispose();
        Backdrop?.Dispose();
    }
}

/// <summary>仅图模式没有文字控件。墙和结果绘在同一坐标系中，放大时只更新绘制，不重新布局窗口。</summary>
internal sealed class FullscreenImageWall : Control, IDisposable
{
    private const int WallColumns = 5;
    private const int WallRows = 4;
    private const int TileCount = WallColumns * WallRows;
    private static readonly IBrush BaseBrush = new SolidColorBrush(Color.FromRgb(13, 17, 25));
    private static readonly IBrush MissingBrush = new SolidColorBrush(Color.FromRgb(34, 44, 61));
    private static readonly IBrush MissingInk = new SolidColorBrush(Color.FromRgb(165, 183, 209));
    private readonly Stopwatch _elapsed = new();
    private readonly CancellationTokenSource _idle = new();
    private readonly List<FullscreenResultItem> _pool = [];
    private readonly Dictionary<string, ResultPhoto?> _thumbs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResultPhoto?> _photos = new(StringComparer.Ordinal);
    private IReadOnlyList<FullscreenResultItem> _results = [];
    private int[] _origins = [];
    private int _columns;
    private double _dim;
    private double _zoom;
    private bool _fill;
    private bool _disposed;

    public void Begin(IReadOnlyList<FullscreenResultItem> pool, bool animate = true)
    {
        _pool.AddRange(pool.Take(TileCount));
        if (animate) _elapsed.Start();
        _ = RollAsync(_idle.Token, animate);
    }

    private async Task RollAsync(CancellationToken token, bool animate)
    {
        try
        {
            foreach (var item in _pool)
            {
                token.ThrowIfCancellationRequested();
                var path = item.ImagePath;
                if (string.IsNullOrEmpty(path) || _thumbs.ContainsKey(path)) continue;
                await LoadIntoAsync(_thumbs, path, 512, false, token);
                InvalidateVisual();
            }
            if (!animate) return;
            while (!token.IsCancellationRequested)
            {
                InvalidateVisual();
                await Task.Delay(32, token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static async Task LoadIntoAsync(Dictionary<string, ResultPhoto?> cache, string path, int side,
        bool soften, CancellationToken token)
    {
        var photo = await ResultPhoto.LoadAsync(path, side, soften, token);
        if (token.IsCancellationRequested)
        {
            photo?.Dispose();
            token.ThrowIfCancellationRequested();
        }
        cache[path] = photo;
    }

    public async Task RevealAsync(FullscreenResultSnapshot snapshot, bool animate, bool lowSpec, CancellationToken token)
    {
        var items = snapshot.Results;
        _fill = snapshot.FillImage;
        _columns = items.FirstOrDefault()?.ColumnCount ?? 1;
        var side = Math.Clamp((int)((lowSpec ? 1920 : 4096) / Math.Sqrt(Math.Max(1, items.Count))), 32, 4096);
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            var path = item.ImagePath;
            if (!string.IsNullOrEmpty(path) && !_photos.ContainsKey(path))
                await LoadIntoAsync(_photos, path, side, !lowSpec && !_fill, token);
        }

        // 预览从墙开始；真实抽取已经等待过的时间不能再算一次。
        if (animate && _pool.Count > 0 && _elapsed.ElapsedMilliseconds < 750)
            await Task.Delay(Math.Max(0, 750 - (int)_elapsed.ElapsedMilliseconds), token);
        token.ThrowIfCancellationRequested();
        StopRolling();
        _results = items;
        _origins = items.Select(item => _pool.FindIndex(candidate =>
            item.RecordId != Guid.Empty && candidate.RecordId == item.RecordId && candidate.SourceKey == item.SourceKey)).ToArray();
        if (animate && _pool.Count > 0)
        {
            await TweenAsync(150, t => { _dim = t; InvalidateVisual(); }, token);
            await TweenAsync(450, t => { _zoom = t; InvalidateVisual(); }, token);
        }
        _zoom = 1;
        Release(_thumbs);
        InvalidateVisual();
    }

    private static async Task TweenAsync(int durationMs, Action<double> update, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var progress = Math.Min(1, clock.Elapsed.TotalMilliseconds / durationMs);
            update(progress * progress * (3 - 2 * progress));
            if (progress >= 1) return;
            await Task.Delay(16, token);
        }
    }

    public void StopRolling()
    {
        _elapsed.Stop();
        _idle.Cancel();
    }

    private Rect Tile(int index, Size size)
    {
        var width = size.Width / (WallColumns - 0.5);
        var height = size.Height / WallRows;
        var row = index / WallColumns;
        var drift = Math.Sin(_elapsed.Elapsed.TotalSeconds * 0.68 + row * 1.7) * 0.21;
        return new Rect((index % WallColumns - 0.25 + drift) * width, row * height, width, height)
            .Deflate(Math.Min(width, height) * 0.015);
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        context.FillRectangle(BaseBrush, new Rect(size));
        var radius = Math.Min(size.Width, size.Height) * 0.012;
        if (_zoom < 1 && _pool.Count > 0)
        {
            using (context.PushOpacity(1 - _dim * 0.77 - _zoom * 0.23))
            {
                for (var i = 0; i < TileCount; i++)
                {
                    var item = _pool[i % _pool.Count];
                    DrawPhoto(context, _thumbs.GetValueOrDefault(item.ImagePath ?? ""), Tile(i, size), radius, true, 0);
                }
            }
        }
        var matrix = ResultMatrix.Create(_results.Count, _columns, size);
        for (var i = 0; i < _results.Count; i++)
        {
            var target = matrix.Cell(i, size);
            if (_results.Count > 1) target = target.Deflate(Math.Min(target.Width, target.Height) * 0.005);
            var origin = _origins[i] >= 0 ? Tile(_origins[i], size) : target.Deflate(Math.Min(target.Width, target.Height) * 0.15);
            var frame = new Rect(origin.X + _zoom * (target.X - origin.X), origin.Y + _zoom * (target.Y - origin.Y),
                origin.Width + _zoom * (target.Width - origin.Width), origin.Height + _zoom * (target.Height - origin.Height));
            using (context.PushOpacity(_origins[i] < 0 ? _zoom : 1))
                DrawPhoto(context, _photos.GetValueOrDefault(_results[i].ImagePath ?? ""), frame,
                    radius * (1 - _zoom), _fill, _zoom);
        }
    }

    private static void DrawPhoto(DrawingContext context, ResultPhoto? photo, Rect frame, double radius, bool fill, double zoom)
    {
        using var clip = context.PushClip(new RoundedRect(frame, radius));
        if (photo is null)
        {
            context.FillRectangle(MissingBrush, frame);
            var r = Math.Min(frame.Width, frame.Height) * 0.1;
            var center = frame.Center;
            var pen = new Pen(MissingInk, r * 0.09);
            context.DrawRectangle(null, pen, new Rect(center.X - r, center.Y - r * 0.8, 2 * r, 1.6 * r), r * 0.2, r * 0.2);
            context.DrawEllipse(MissingInk, null, center + new Vector(-0.48, -0.31) * r, r * 0.16, r * 0.16);
            var peak = center + new Vector(0.32, -0.15) * r;
            context.DrawLine(pen, center + new Vector(-0.65, 0.8) * r, peak);
            context.DrawLine(pen, peak, center + new Vector(1, 0.53) * r);
            return;
        }

        var source = photo.Foreground.Size;
        var x = frame.Width / source.Width;
        var y = frame.Height / source.Height;
        var cover = Math.Max(x, y);
        var fit = Math.Min(x, y);
        Rect Scaled(double scale) => new(frame.Center.X - source.Width * scale / 2,
            frame.Center.Y - source.Height * scale / 2, source.Width * scale, source.Height * scale);
        context.FillRectangle(BaseBrush, frame);
        if (!fill && cover > fit * 1.001)
        {
            using (context.PushOpacity(0.36))
                context.DrawImage(photo.Backdrop ?? photo.Foreground, Scaled(cover));
        }
        context.DrawImage(photo.Foreground, Scaled(fill ? cover : cover + (fit - cover) * zoom));
    }

    private static void Release(Dictionary<string, ResultPhoto?> cache)
    {
        foreach (var photo in cache.Values) photo?.Dispose();
        cache.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRolling();
        _idle.Dispose();
        Release(_thumbs);
        Release(_photos);
    }
}
