using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QRCoder;
using SecRandom.Helpers;
using SecRandom.Services.Configuration;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace SecRandom.Services.RosterTransfer;

/// <summary>
/// Creates a self-contained list-transfer document and splits it into independently decodable QR frames.
/// QR images are generated before playback begins so the UI timer only changes the displayed frame.
/// </summary>
public sealed class RosterTransferService
{
    // Match SecRandom-Web/package.json exactly. Native clients retain their independent v2 manifest.
    public const string SupportedWebVersion = "0.3.1";
    private const string WebManifestPrefix = "SRQR3M";
    private const string ManifestPrefix = "SRQR2M";
    private const string DataPrefix = "SRQR2D";
    // Keep offline QR modules large enough for a 256 px presentation surface.
    // Data frames are padded below, and the manifest uses their selected version so every frame matches.
    private const int FramePayloadLength = 128;
    private const int FrameIndexDigits = 4;
    private const int FrameOffsetDigits = 7;
    private const int MaximumFrameCount = 4096;
    private const int MaxQrDimension = 960;
    private const int MaxDecodePixels = 8192 * 8192;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly string? _apiKey;

    public RosterTransferService(string? apiKey = null) => _apiKey = apiKey;

    public Task<RosterQrExportSession> CreateExportSessionAsync(
        RosterTransferDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var authenticationKey = GetAuthenticationKey();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compressedPayload = Compress(JsonSerializer.SerializeToUtf8Bytes(document, SerializerOptions));
            SyncTransferLimits.EnsureOfflineQrPayloadSize(compressedPayload.LongLength);
            var chunks = Split(compressedPayload, FramePayloadLength);
            if (chunks.Count > MaximumFrameCount)
                throw new InvalidOperationException("名单过大，无法在合理数量的二维码中传输。");

            var sessionId = Guid.NewGuid().ToString("N");
            var checksum = Convert.ToHexString(SHA256.HashData(compressedPayload));
            var fileName = Base64UrlEncode(Encoding.UTF8.GetBytes(document.FileName));
            var fields = ManifestFields(sessionId, fileName, compressedPayload.Length, chunks.Count, checksum);
            var webManifest = string.Join('|', WebManifestPrefix, fields, SupportedWebVersion,
                Base64UrlEncode(ManifestTag(authenticationKey, fields, web: true)));
            var nativeManifest = string.Join('|', ManifestPrefix, fields,
                Base64UrlEncode(ManifestTag(authenticationKey, fields, web: false)));
            var frames = new List<byte[]>(chunks.Count + 2);
            using var generator = new QRCodeGenerator();
            // Both signed manifests describe the same data frames. Include long filenames in sizing.
            var contents = new List<string>(chunks.Count + 2) { webManifest, nativeManifest };
            for (var index = 0; index < chunks.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                contents.Add(string.Join('|', DataPrefix, sessionId,
                    index.ToString($"D{FrameIndexDigits}", CultureInfo.InvariantCulture),
                    (index * FramePayloadLength).ToString($"D{FrameOffsetDigits}", CultureInfo.InvariantCulture),
                    compressedPayload.Length, checksum, Convert.ToBase64String(PadFrame(chunks[index]))));
            }

            var frameVersion = 0;
            foreach (var content in contents)
            {
                using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
                frameVersion = Math.Max(frameVersion, data.Version);
            }

            foreach (var content in contents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M,
                    requestedVersion: frameVersion);
                frames.Add(new PngByteQRCode(data).GetGraphic(8));
            }

            return new RosterQrExportSession(sessionId, frames, chunks.Count, compressedPayload.Length, document.Rows.Count);
        }, cancellationToken);
    }

    public byte[] CreateExampleQrPng()
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode("扫啥呢，示例二维码而已，好奇心太重了", QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(8);
    }

    public async Task<string?> DecodeQrTextAsync(Stream imageStream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageStream);
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The codec owns its wrapper, not the caller's camera stream.
            using var codec = SKCodec.Create(new SKManagedStream(imageStream, false))
                              ?? throw new InvalidDataException("Unsupported QR image format.");
            var size = codec.Info.Size;
            var longest = Math.Max(size.Width, size.Height);
            // JPEG can downsample during decoding; other formats may still need a final resize.
            if (longest > MaxQrDimension)
                size = codec.GetScaledDimensions((float)MaxQrDimension / longest);
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > MaxDecodePixels)
                throw new InvalidDataException("Invalid QR image dimensions.");

            using var image = new SKBitmap(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("Unable to decode the QR image.");
            using var resized = ImageScaling.DownscaleIfNeeded(image, MaxQrDimension);
            var frame = resized ?? image;
            var source = new RGBLuminanceSource(frame.Bytes, frame.Width, frame.Height,
                RGBLuminanceSource.BitmapFormat.RGBA32);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = true,
                Options = new DecodingOptions
                {
                    TryHarder = true,
                    PossibleFormats = [BarcodeFormat.QR_CODE]
                }
            };
            return reader.Decode(source)?.Text;
        }, cancellationToken).ConfigureAwait(false);
    }

    public RosterQrImportAccumulator CreateImportAccumulator() => new(GetAuthenticationKey());

    private byte[] GetAuthenticationKey()
    {
        var apiKey = _apiKey ?? ApiEndpointKeys.OfflineQr;
        if (apiKey is not { Length: >= 43 and <= 128 } || apiKey.Any(character =>
                character is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
            throw new InvalidOperationException("SECRANDOM_OFFLINE_QR_API_KEY must be configured as a 43-128 character base64url key.");

        return Encoding.ASCII.GetBytes(apiKey);
    }

    private static string ManifestFields(string sessionId, string fileName, int payloadLength, int totalFrames,
        string checksum) => string.Join('|', sessionId, fileName, payloadLength.ToString(CultureInfo.InvariantCulture),
        totalFrames.ToString(CultureInfo.InvariantCulture), checksum);

    internal static byte[] WebQrKey(byte[] key) => HMACSHA256.HashData(key,
        Encoding.UTF8.GetBytes("secrandom-roster-offline-qr/web-key/v3\n" + SupportedWebVersion));

    private static byte[] ManifestTag(byte[] key, string fields, bool web)
    {
        var data = fields.Replace('|', '\n');
        if (!web)
            return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("secrandom-roster-offline-qr/v2\n" + data));

        var subkey = WebQrKey(key);
        return HMACSHA256.HashData(subkey,
            Encoding.UTF8.GetBytes("secrandom-roster-offline-qr/v3\n" + data + "\n" + SupportedWebVersion));
    }

    private static byte[] Compress(byte[] payload)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
            brotli.Write(payload);
        return output.ToArray();
    }

    private static byte[] Decompress(byte[] payload)
    {
        using var input = new MemoryStream(payload);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > SyncTransferLimits.MaxOfflineQrPayloadBytes * 2L)
                throw new InvalidDataException("Offline QR transfer expands beyond its safety limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static List<byte[]> Split(byte[] content, int length)
    {
        var chunks = new List<byte[]>(Math.Max(1, (content.Length + length - 1) / length));
        for (var offset = 0; offset < content.Length; offset += length)
            chunks.Add(content[offset..Math.Min(content.Length, offset + length)]);
        if (chunks.Count == 0)
            chunks.Add([]);
        return chunks;
    }

    private static byte[] PadFrame(byte[] chunk)
    {
        var padded = new byte[FramePayloadLength];
        Buffer.BlockCopy(chunk, 0, padded, 0, chunk.Length);
        return padded;
    }

    private static string Base64UrlEncode(byte[] value) => Convert.ToBase64String(value)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return Convert.FromBase64String(padded);
    }

    public sealed class RosterQrImportAccumulator
    {
        private readonly byte[] _authenticationKey;
        private readonly Dictionary<int, byte[]> _chunks = [];
        private string? _checksum;
        private string? _fileName;
        private string? _sessionId;
        private string? _incompatibleWebSession;
        private int _payloadLength;
        private int _totalFrames;
        private DateTimeOffset _startedAt;

        internal RosterQrImportAccumulator(byte[] authenticationKey) => _authenticationKey = authenticationKey;

        public int AcceptedFrames => _chunks.Count;
        public int DuplicateFrames { get; private set; }
        public int RejectedFrames { get; private set; }
        public int TotalFrames => _totalFrames;
        public int PayloadLength => _payloadLength;
        public int ReceivedBytes => _chunks.Values.Sum(chunk => chunk.Length);
        public string FileName => _fileName ?? string.Empty;
        public string SessionId => _sessionId ?? "-";
        public DateTimeOffset StartedAt => _startedAt;
        public bool IsComplete => _totalFrames > 0 && _chunks.Count == _totalFrames;

        public void Reset()
        {
            _chunks.Clear();
            _checksum = null;
            _fileName = null;
            _sessionId = null;
            _incompatibleWebSession = null;
            _payloadLength = 0;
            _totalFrames = 0;
            _startedAt = default;
            DuplicateFrames = 0;
            RejectedFrames = 0;
        }

        public RosterQrFrameImportResult Add(string? qrText)
        {
            if (!TryParse(qrText, out var frame))
            {
                RejectedFrames++;
                return RosterQrFrameImportResult.Rejected;
            }

            if (frame.Kind == RosterQrFrameKind.Manifest)
            {
                if (frame.WebVersion is not null && frame.WebVersion != SupportedWebVersion)
                {
                    _incompatibleWebSession = frame.SessionId;
                    RejectedFrames++;
                    return RosterQrFrameImportResult.VersionMismatch;
                }

                if (frame.AuthenticationTag is null || !VerifyManifestAuthenticationTag(frame))
                {
                    RejectedFrames++;
                    return RosterQrFrameImportResult.Rejected;
                }

                if (_sessionId is not null && string.Equals(_sessionId, frame.SessionId, StringComparison.Ordinal))
                {
                    DuplicateFrames++;
                    return RosterQrFrameImportResult.Duplicate;
                }

                _chunks.Clear();
                _sessionId = frame.SessionId;
                _incompatibleWebSession = null;
                _fileName = frame.FileName;
                _checksum = frame.Checksum;
                _payloadLength = frame.PayloadLength;
                _totalFrames = frame.TotalFrames;
                _startedAt = DateTimeOffset.UtcNow;
                return RosterQrFrameImportResult.Accepted;
            }

            if (_sessionId is null || !string.Equals(_sessionId, frame.SessionId, StringComparison.Ordinal) ||
                     !string.Equals(_checksum, frame.Checksum, StringComparison.Ordinal) ||
                     _payloadLength != frame.PayloadLength || frame.Index >= _totalFrames)
            {
                RejectedFrames++;
                // Keep the update hint visible while this sender cycles through its data frames.
                return frame.SessionId == _incompatibleWebSession
                    ? RosterQrFrameImportResult.VersionMismatch
                    : RosterQrFrameImportResult.Rejected;
            }

            if (!_chunks.TryAdd(frame.Index, frame.Chunk!))
            {
                DuplicateFrames++;
                return RosterQrFrameImportResult.Duplicate;
            }

            return RosterQrFrameImportResult.Accepted;
        }

        public RosterTransferDocument GetCompletedDocument()
        {
            if (!IsComplete || _checksum is null)
                throw new InvalidOperationException("二维码传输尚未完成。");

            var receivedPayload = Enumerable.Range(0, _totalFrames).Select(index =>
                _chunks.TryGetValue(index, out var chunk)
                    ? chunk
                    : throw new InvalidOperationException("二维码分包缺失。"))
                .SelectMany(chunk => chunk)
                .ToArray();
            if (receivedPayload.Length < _payloadLength)
                throw new InvalidDataException("二维码传输校验失败，请重新扫描。");

            var compressedPayload = receivedPayload[.._payloadLength];
            SyncTransferLimits.EnsureOfflineQrPayloadSize(compressedPayload.LongLength);
            if (
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(_checksum), SHA256.HashData(compressedPayload)))
            {
                throw new InvalidDataException("二维码传输校验失败，请重新扫描。");
            }

            var document = JsonSerializer.Deserialize<RosterTransferDocument>(Decompress(compressedPayload), SerializerOptions);
            return document ?? throw new InvalidDataException("二维码内容无效。");
        }

        private static bool TryParse(string? value, out RosterQrFrame frame)
        {
            frame = default;
            var parts = value?.Split('|', StringSplitOptions.None);
            if (parts is not { Length: 7 or 8 } || parts[1].Length != 32 || !parts[1].All(Uri.IsHexDigit) ||
                parts[5].Length != 64 || !parts[5].All(Uri.IsHexDigit))
                return false;

            var web = parts[0] == WebManifestPrefix;
            if (parts.Length != (web ? 8 : 7))
                return false;
            if ((web || parts[0] == ManifestPrefix) &&
                int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var manifestPayloadLength) &&
                int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var manifestTotal) &&
                manifestPayloadLength is > 0 and <= SyncTransferLimits.MaxOfflineQrPayloadBytes &&
                manifestTotal is > 0 and <= MaximumFrameCount && IsBase64Url(parts[^1], 43) &&
                (!web || manifestTotal == (manifestPayloadLength + FramePayloadLength - 1) / FramePayloadLength))
            {
                try
                {
                    var fileName = Encoding.UTF8.GetString(Base64UrlDecode(parts[2]));
                    if (string.IsNullOrWhiteSpace(fileName))
                        return false;
                    frame = new RosterQrFrame(RosterQrFrameKind.Manifest, parts[1], fileName, 0, manifestTotal,
                        manifestPayloadLength, parts[5], null, parts[2], parts[^1], web ? parts[6] : null);
                    return true;
                }
                catch (System.FormatException)
                {
                    return false;
                }
            }

            if (parts[0] != DataPrefix ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
                !int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var payloadLength) ||
                index < 0 || offset < 0 || offset >= payloadLength ||
                payloadLength is <= 0 or > SyncTransferLimits.MaxOfflineQrPayloadBytes)
                return false;

            try
            {
                var chunk = Convert.FromBase64String(parts[6]);
                // New frames are 128 bytes; legacy clients used 320 bytes. Infer the
                // frame width from the offset so reverse-order scans remain compatible.
                var inferredLength = index > 0 && offset % index == 0 ? offset / index : chunk.Length;
                var isSingleLegacyFrame = index == 0 && chunk.Length == payloadLength && chunk.Length <= 320;
                if ((inferredLength is not (128 or 320) && !isSingleLegacyFrame) || chunk.Length <= 0 ||
                    chunk.Length > inferredLength || offset != index * inferredLength)
                    return false;
                frame = new RosterQrFrame(RosterQrFrameKind.Data, parts[1], null, index, 0, payloadLength, parts[5], chunk,
                    null, null);
                return true;
            }
            catch (System.FormatException)
            {
                return false;
            }
        }

        private bool VerifyManifestAuthenticationTag(RosterQrFrame frame)
        {
            if (!TryFromBase64Url(frame.AuthenticationTag!, out var suppliedTag))
                return false;

            var fields = ManifestFields(frame.SessionId, frame.FileNameToken!, frame.PayloadLength,
                frame.TotalFrames, frame.Checksum);
            var expectedTag = ManifestTag(_authenticationKey, fields, frame.WebVersion is not null);
            return CryptographicOperations.FixedTimeEquals(expectedTag, suppliedTag);
        }

        private static bool IsBase64Url(string value, int expectedLength) => value.Length == expectedLength && value.All(character =>
            character is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

        private static bool TryFromBase64Url(string value, out byte[] bytes)
        {
            try
            {
                bytes = Base64UrlDecode(value);
                return true;
            }
            catch (System.FormatException)
            {
                bytes = [];
                return false;
            }
        }
    }

    private readonly record struct RosterQrFrame(
        RosterQrFrameKind Kind,
        string SessionId,
        string? FileName,
        int Index,
        int TotalFrames,
        int PayloadLength,
        string Checksum,
        byte[]? Chunk,
        string? FileNameToken,
        string? AuthenticationTag,
        string? WebVersion = null);

    private enum RosterQrFrameKind
    {
        Manifest,
        Data
    }
}

public enum RosterTransferKind
{
    Students,
    Prizes
}

public sealed record RosterTransferDocument(
    int Version,
    RosterTransferKind Kind,
    string FileName,
    IReadOnlyList<RosterTransferRow> Rows);

public sealed record RosterTransferRow(
    bool Exists,
    string Id,
    string Name,
    string? DetailOne = null,
    string? DetailTwo = null,
    string? Tags = null);

public sealed record RosterQrExportSession(
    string SessionId,
    IReadOnlyList<byte[]> Frames,
    int DataFrameCount,
    int PayloadBytes,
    int RecordCount);

public enum RosterQrFrameImportResult
{
    Accepted,
    Duplicate,
    Rejected,
    VersionMismatch
}
