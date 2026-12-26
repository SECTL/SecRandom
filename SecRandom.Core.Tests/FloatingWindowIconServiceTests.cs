using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Tests.DataRoot;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.FloatingWindow;
using SecRandom.Shared;
using SkiaSharp;

namespace SecRandom.Core.Tests;

public sealed class FloatingWindowIconServiceTests : IDisposable
{
    private readonly DataRootTestEnvironment _root = new();
    private readonly FloatingWindowIconService _service = new(new IconExtractor(), NullLogger<FloatingWindowIconService>.Instance);

    public FloatingWindowIconServiceTests()
    {
        SetRoot("ResetDataRootForTests");
        SetRoot("ConfigureDataRoot", _root.Root);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public async Task ImportImage_StoresProportionalPng(SKEncodedImageFormat format)
    {
        using var image = new SKBitmap(600, 300);
        image.Erase(SKColors.Red);
        using var encoded = image.Encode(format, 90);
        using var stream = new MemoryStream(encoded.ToArray(), writable: false);

        var result = await _service.ImportImageAsync(stream, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        var path = Assert.Single(Directory.GetFiles(FloatingWindowIconService.DirectoryPath));
        Assert.Equal(result.FileName, Path.GetFileName(path));
        using var codec = SKCodec.Create(path);
        Assert.Equal(SKEncodedImageFormat.Png, codec.EncodedFormat);
        Assert.Equal(new SKSizeI(256, 128), codec.Info.Size);
    }

    [Fact]
    public async Task ImportApplicationIcon_PreservesBgraChannelsAndAlphaWithoutUpscaling()
    {
        var result = await _service.ImportApplicationIconAsync("example.exe", TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        using var image = SKBitmap.Decode(Path.Combine(FloatingWindowIconService.DirectoryPath, result.FileName!));
        Assert.Equal(new SKSizeI(1, 1), image.Info.Size);
        Assert.Equal(new SKColor(255, 0, 0, 128), image.GetPixel(0, 0));
    }

    [Fact]
    public async Task ImportImage_RejectsInvalidAndOversizedInputsWithoutWritingFiles()
    {
        using var invalid = new MemoryStream("not an image"u8.ToArray());
        // GIF logical screen of 4097 × 4097 pixels with a single 1 × 1 frame.
        using var oversized = new MemoryStream(Convert.FromHexString(
            "47494638396101100110800000000000FFFFFF2C00000000010001000002024401003B"));
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(FloatingWindowIconImportError.UnsupportedFormat, (await _service.ImportImageAsync(invalid, token)).Error);
        Assert.Equal(FloatingWindowIconImportError.TooLarge, (await _service.ImportImageAsync(oversized, token)).Error);
        Assert.Empty(Directory.GetFiles(FloatingWindowIconService.DirectoryPath));
    }

    private sealed class IconExtractor : IPlatformApplicationIconExtractor
    {
        public PlatformIconExtractionResult Extract(string path) =>
            PlatformIconExtractionResult.Success(new PlatformIconImage(1, 1, [0, 0, 255, 128], PlatformIconPixelFormat.Bgra32));
    }

    private static void SetRoot(string method, params object[] args) =>
        typeof(Utils).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);

    public void Dispose()
    {
        SetRoot("ResetDataRootForTests");
        _root.Dispose();
    }
}
