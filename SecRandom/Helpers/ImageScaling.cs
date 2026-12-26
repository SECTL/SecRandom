using SkiaSharp;

namespace SecRandom.Helpers;

internal static class ImageScaling
{
    /// <summary>按比例缩小长边；原图符合限制时返回 null，调用方只需释放新建的位图。</summary>
    public static SKBitmap? DownscaleIfNeeded(SKBitmap source, int maxDimension)
    {
        var longest = Math.Max(source.Width, source.Height);
        if (longest <= maxDimension)
            return null;

        var scale = (double)maxDimension / longest;
        var size = new SKSizeI(
            Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)));
        return source.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
               ?? throw new InvalidDataException("Unable to resize the image.");
    }
}
