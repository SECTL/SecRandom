using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SecRandom.Core;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Shared;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Voice;

public sealed class VoiceAnnouncementService(
    MainConfigHandler configHandler,
    IEnumerable<ISpeechProvider> speechProviders,
    ISpeechAudioPlayer audioPlayer,
    ILogger<VoiceAnnouncementService> logger,
    OmniTtsCredentialStore? omniTtsCredentialStore = null) : IVoiceAnnouncementService
{
    private const int VoiceNamePrefixLength = 48;
    private const int TextPrefixLength = 96;
    private const int CacheKeyLength = 32;
    private const int TextHashLength = 12;

    /// <summary>
    /// Audio containers the cache may hold. The lookup never trusts the engine's predicted
    /// extension: a provider may answer with a different container than the configured one.
    /// </summary>
    private static readonly string[] CacheAudioExtensions = [".mp3", ".wav"];

    private readonly IReadOnlyDictionary<int, ISpeechProvider> _speechProviders = speechProviders
        .GroupBy(provider => provider.Engine)
        .ToDictionary(group => group.Key, group => group.First());
    private readonly SemaphoreSlim _speakGate = new(1, 1);
    private readonly SemaphoreSlim _batchGate = new(1, 1);

    public Task<IReadOnlyList<VoiceOption>> GetVoicesAsync(
        int engine,
        CancellationToken cancellationToken = default)
    {
        return _speechProviders.TryGetValue(engine, out var provider)
            ? provider.GetVoicesAsync(cancellationToken)
            : Task.FromResult<IReadOnlyList<VoiceOption>>([]);
    }

    public Task SpeakAsync(string text, bool waitForCompletion = false, CancellationToken cancellationToken = default)
    {
        // 简洁模式隐藏了语音设置页，语音按默认设置关闭，这里直接短路
        if (configHandler.Data.SimpleModeEnabled)
            return Task.CompletedTask;

        if (string.IsNullOrWhiteSpace(text) || !configHandler.Data.VoiceSettings.VoiceEnable)
            return Task.CompletedTask;

        return SpeakSegmentsAsync([text.Trim()], waitForCompletion, cancellationToken);
    }

    public Task PreviewAsync(string text, CancellationToken cancellationToken = default)
    {
        if (configHandler.Data.SimpleModeEnabled || string.IsNullOrWhiteSpace(text))
            return Task.CompletedTask;

        return SpeakCoreAsync([text.Trim()], cancellationToken);
    }

    public Task SpeakStudentsAsync(
        IEnumerable<Student> students,
        bool waitForCompletion = false,
        CancellationToken cancellationToken = default)
    {
        var settings = configHandler.Data.VoiceSettings;
        var segments = students
            .Select(student => BuildAnnouncementText(settings, GetSpecificSettings(student), student.Id, student.Name))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
        return SpeakSegmentsAsync(segments, waitForCompletion, cancellationToken);
    }

    public Task SpeakPrizesAsync(
        IEnumerable<Prize> prizes,
        bool waitForCompletion = false,
        CancellationToken cancellationToken = default)
    {
        var settings = configHandler.Data.VoiceSettings;
        var segments = prizes
            .Select(prize => BuildAnnouncementText(settings, GetSpecificSettings(prize), prize.Id, prize.Name))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
        return SpeakSegmentsAsync(segments, waitForCompletion, cancellationToken);
    }

    /// <summary>
    /// Pre-generates the audio cache for a list of texts so later announcements play
    /// without network access. Uses the exact same cache key as real-time speech.
    /// </summary>
    public Task<VoiceBatchResult> GenerateCacheAsync(
        IEnumerable<string> texts,
        IProgress<VoiceBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var uniqueTexts = texts
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return GenerateCacheCoreAsync(uniqueTexts, progress, cancellationToken);
    }

    public Task<VoiceBatchResult> GenerateStudentsCacheAsync(
        IEnumerable<Student> students,
        IProgress<VoiceBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var settings = configHandler.Data.VoiceSettings;
        var texts = students
            .Select(student => BuildAnnouncementText(settings, GetSpecificSettings(student), student.Id, student.Name))
            .Where(value => !string.IsNullOrWhiteSpace(value));
        return GenerateCacheAsync(texts, progress, cancellationToken);
    }

    public Task<VoiceBatchResult> GeneratePrizesCacheAsync(
        IEnumerable<Prize> prizes,
        IProgress<VoiceBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var settings = configHandler.Data.VoiceSettings;
        var texts = prizes
            .Select(prize => BuildAnnouncementText(settings, GetSpecificSettings(prize), prize.Id, prize.Name))
            .Where(value => !string.IsNullOrWhiteSpace(value));
        return GenerateCacheAsync(texts, progress, cancellationToken);
    }

    public int ClearStudentsCache(IEnumerable<Student> students)
    {
        var settings = configHandler.Data.VoiceSettings;
        var texts = students
            .Select(student => BuildAnnouncementText(settings, GetSpecificSettings(student), student.Id, student.Name));
        return ClearCacheForTexts(texts);
    }

    public int ClearPrizesCache(IEnumerable<Prize> prizes)
    {
        var settings = configHandler.Data.VoiceSettings;
        var texts = prizes
            .Select(prize => BuildAnnouncementText(settings, GetSpecificSettings(prize), prize.Id, prize.Name));
        return ClearCacheForTexts(texts);
    }

    public bool HasStudentsCache(IEnumerable<Student> students)
    {
        var settings = configHandler.Data.VoiceSettings;
        var texts = students
            .Select(student => BuildAnnouncementText(settings, GetSpecificSettings(student), student.Id, student.Name));
        return HasCacheForTexts(texts);
    }

    public bool HasPrizesCache(IEnumerable<Prize> prizes)
    {
        var settings = configHandler.Data.VoiceSettings;
        var texts = prizes
            .Select(prize => BuildAnnouncementText(settings, GetSpecificSettings(prize), prize.Id, prize.Name));
        return HasCacheForTexts(texts);
    }

    /// <summary>Deletes every cached voice audio file (all engines share the same directory).</summary>
    public int ClearVoiceCache()
    {
        var cacheDirectory = GetCacheDirectory();
        if (!Directory.Exists(cacheDirectory))
            return 0;

        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(cacheDirectory))
        {
            try
            {
                File.Delete(file);
                removed++;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to delete voice cache file: {Path}.", file);
            }
        }

        return removed;
    }

    private int ClearCacheForTexts(IEnumerable<string> texts)
    {
        var settings = configHandler.Data.VoiceSettings;
        var voiceId = ResolveVoiceId(settings, settings.VoiceEngine);
        var baseNames = texts
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text.Trim())
            .Distinct(StringComparer.Ordinal)
            .SelectMany(text => new[]
            {
                BuildCacheBaseName(voiceId, settings.VoiceEngine, text),
                BuildLegacyCacheBaseName(voiceId, settings.VoiceEngine, text)
            })
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var removed = 0;
        foreach (var baseName in baseNames)
        {
            foreach (var extension in CacheAudioExtensions)
            {
                var path = Path.Combine(GetCacheDirectory(), baseName + extension);
                if (!File.Exists(path))
                    continue;

                try
                {
                    File.Delete(path);
                    removed++;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Failed to delete voice cache file: {Path}.", path);
                }
            }
        }

        return removed;
    }

    private bool HasCacheForTexts(IEnumerable<string> texts)
    {
        var settings = configHandler.Data.VoiceSettings;
        var voiceId = ResolveVoiceId(settings, settings.VoiceEngine);
        return texts
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text.Trim())
            .Distinct(StringComparer.Ordinal)
            .Any(text => FindCachedAudio(voiceId, settings.VoiceEngine, text) is not null);
    }

    private static bool IsUsableCacheFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<VoiceBatchResult> GenerateCacheCoreAsync(
        IReadOnlyList<string> texts,
        IProgress<VoiceBatchProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return new VoiceBatchResult(0, 0, 0, []);

        var settings = configHandler.Data.VoiceSettings;
        if (!_speechProviders.TryGetValue(settings.VoiceEngine, out var provider) ||
            provider.Engine == SystemSpeechProvider.SystemEngine && !OperatingSystem.IsWindows())
            throw new InvalidOperationException("The selected voice engine is not available on this platform.");
        if (provider.Engine == OmniTtsSpeechProvider.OmniEngine &&
            omniTtsCredentialStore is not null &&
            !omniTtsCredentialStore.HasKey(settings.OmniTtsProvider, settings.OmniTtsApiBaseUrl))
            throw new InvalidOperationException("OmniTTS API key is not configured.");

        await _batchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var generated = 0;
            var skipped = 0;
            List<string> failedTexts = [];
            var voiceId = ResolveVoiceId(settings, provider.Engine);
            for (var index = 0; index < texts.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = texts[index];
                progress?.Report(new VoiceBatchProgress(index + 1, texts.Count, text));

                if (FindCachedAudio(voiceId, provider.Engine, text) is not null)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    var audio = await provider.SynthesizeAsync(
                        new SpeechSynthesisRequest(text, voiceId),
                        cancellationToken).ConfigureAwait(false);
                    await WriteAudioAsync(GetCachedAudioPath(settings, provider.Engine, voiceId, text), audio, cancellationToken)
                        .ConfigureAwait(false);
                    generated++;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Batch voice cache generation failed for one text.");
                    failedTexts.Add(text);
                }
            }

            return new VoiceBatchResult(generated, skipped, failedTexts.Count, failedTexts);
        }
        finally
        {
            _batchGate.Release();
        }
    }

    private Task SpeakSegmentsAsync(
        IReadOnlyList<string> segments,
        bool waitForCompletion,
        CancellationToken cancellationToken)
    {
        if (configHandler.Data.SimpleModeEnabled)
            return Task.CompletedTask;

        if (segments.Count == 0 || !configHandler.Data.VoiceSettings.VoiceEnable)
            return Task.CompletedTask;

        var task = SpeakCoreAsync(segments, cancellationToken);
        if (waitForCompletion || configHandler.Data.VoiceSettings.VoiceWaitComplete)
            return ObserveAsync(task);

        _ = ObserveAsync(task);
        return Task.CompletedTask;
    }

    private async Task SpeakCoreAsync(IReadOnlyList<string> segments, CancellationToken cancellationToken)
    {
        await _speakGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var settings = configHandler.Data.VoiceSettings;
            var paths = await ResolveAudioPathsAsync(settings, segments, cancellationToken).ConfigureAwait(false);
            if (paths.Count == 0)
            {
                logger.LogWarning(
                    "Voice announcement skipped: the speech source is unavailable and no cached audio matched ({SegmentCount} segment(s)).",
                    segments.Count);
                return;
            }

            await audioPlayer.PlaySequenceAsync(paths, settings.VolumeSize, settings.SpeechRate, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _speakGate.Release();
        }
    }

    /// <summary>
    /// Resolves the audio to play, cache first: a hit never touches the network and never needs
    /// a usable engine, so a cleared API key or an unreachable provider still plays cached audio.
    /// Only a miss reaches the provider, and a failed synthesis falls back to whatever cached
    /// audio exists for the same text.
    /// </summary>
    private async Task<IReadOnlyList<string>> ResolveAudioPathsAsync(
        VoiceSettingsConfig settings,
        IReadOnlyList<string> segments,
        CancellationToken cancellationToken)
    {
        var joinedText = string.Join("，", segments);
        var configuredVoiceId = ResolveVoiceId(settings, settings.VoiceEngine);

        if (FindCachedAudio(configuredVoiceId, settings.VoiceEngine, joinedText) is { } joinedPath)
            return [joinedPath];

        // 逐条点名/抽奖文本各自都缓存过时整段离线播放，这正是批量生成缓存承诺的行为：
        // 多成员播报的整句文本不会预先缓存，只有每个成员的片段会。
        var segmentPaths = new string?[segments.Count];
        var allSegmentsCached = true;
        for (var index = 0; index < segments.Count; index++)
        {
            segmentPaths[index] = FindCachedAudio(configuredVoiceId, settings.VoiceEngine, segments[index]);
            allSegmentsCached &= segmentPaths[index] is not null;
        }

        if (allSegmentsCached)
            return segmentPaths!;

        var provider = ResolveProvider(settings);
        if (provider is not null)
        {
            var providerVoiceId = ResolveVoiceId(settings, provider.Engine);
            var synthesizedPath = FindCachedAudio(providerVoiceId, provider.Engine, joinedText);
            if (synthesizedPath is null)
            {
                try
                {
                    var audio = await provider.SynthesizeAsync(
                        new SpeechSynthesisRequest(joinedText, providerVoiceId),
                        cancellationToken).ConfigureAwait(false);
                    synthesizedPath = await WriteAudioAsync(
                            GetCachedAudioPath(settings, provider.Engine, providerVoiceId, joinedText),
                            audio,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Voice synthesis failed. Falling back to cached audio.");
                }
            }

            if (synthesizedPath is not null)
                return [synthesizedPath];
        }

        // 源连不上：能播多少播多少，先当前引擎与音色，再其他引擎/音色缓存过的同一段文本
        List<string> fallbackPaths = [];
        for (var index = 0; index < segments.Count; index++)
        {
            var path = segmentPaths[index] ?? FindAnyVoiceCachedAudio(segments[index]);
            if (path is not null)
                fallbackPaths.Add(path);
        }

        if (fallbackPaths.Count > 0)
            logger.LogWarning(
                "Voice source is unavailable. Playing {CachedCount}/{SegmentCount} cached segment(s).",
                fallbackPaths.Count,
                segments.Count);

        return fallbackPaths;
    }

    private ISpeechProvider? ResolveProvider(VoiceSettingsConfig settings)
    {
        if (!_speechProviders.TryGetValue(settings.VoiceEngine, out var provider) ||
            provider.Engine == SystemSpeechProvider.SystemEngine && !OperatingSystem.IsWindows())
        {
            if (!_speechProviders.TryGetValue(EdgeTtsSpeechProvider.EdgeEngine, out provider))
            {
                logger.LogWarning("Unsupported voice engine: {VoiceEngine}.", settings.VoiceEngine);
                return null;
            }

            logger.LogWarning("System TTS is unavailable on this platform. Falling back to Edge TTS.");
            return provider;
        }

        if (provider.Engine == OmniTtsSpeechProvider.OmniEngine &&
            omniTtsCredentialStore is not null &&
            !omniTtsCredentialStore.HasKey(settings.OmniTtsProvider, settings.OmniTtsApiBaseUrl))
        {
            if (!_speechProviders.TryGetValue(EdgeTtsSpeechProvider.EdgeEngine, out provider))
            {
                logger.LogWarning("OmniTTS API key is not configured and Edge TTS is unavailable.");
                return null;
            }

            logger.LogWarning("OmniTTS API key is not configured. Falling back to Edge TTS.");
        }

        return provider;
    }

    private static SpecificAnnouncementAttachedSettings? GetSpecificSettings(Student student) => student
        .GetAttachedObject<SpecificAnnouncementAttachedSettings>(
            Guid.Parse(GlobalConstants.SpecificAnnouncementAttachedSettings));

    private static SpecificAnnouncementAttachedSettings? GetSpecificSettings(Prize prize) => prize
        .GetAttachedObject<SpecificAnnouncementAttachedSettings>(
            Guid.Parse(GlobalConstants.SpecificAnnouncementAttachedSettings));

    private static string BuildAnnouncementText(
        VoiceSettingsConfig settings,
        SpecificAnnouncementAttachedSettings? specific,
        string id,
        string name)
    {
        var usesSpecificSettings = specific?.IsAttachSettingsEnabled == true;
        List<string> parts = [];
        AddIfNotBlank(parts, usesSpecificSettings ? specific?.Prefix : null);
        if (settings.AnnounceId)
            AddIfNotBlank(parts, id);
        if (settings.AnnounceName)
            AddIfNotBlank(parts, usesSpecificSettings && !string.IsNullOrWhiteSpace(specific?.TtsAlias) ? specific.TtsAlias : name);
        AddIfNotBlank(parts, usesSpecificSettings ? specific?.Suffix : null);
        return parts.Count == 0 ? name.Trim() : string.Join(" ", parts);
    }

    private string ResolveVoiceId(VoiceSettingsConfig settings, int engine)
    {
        if (engine == OmniTtsSpeechProvider.OmniEngine)
        {
            if (settings.OmniTtsProvider == OmniTtsProvider.MiMo)
            {
                if (OmniTtsSpeechProvider.IsMiMoVoiceCloneModel(settings.OmniTtsModel))
                    return $"clone:{settings.MiMoVoiceCloneReferenceHash}";

                if (OmniTtsSpeechProvider.IsMiMoVoiceDesignModel(settings.OmniTtsModel))
                {
                    var promptHash = Convert.ToHexString(SHA256.HashData(
                        Encoding.UTF8.GetBytes(settings.MiMoVoiceDesignPrompt ?? string.Empty)))[..32];
                    return $"design:{promptHash}";
                }
            }

            return settings.OmniTtsVoiceId;
        }

        if (engine == EdgeTtsSpeechProvider.EdgeEngine)
        {
            var defaultVoice = VoiceSettingsConfig.GetDefaultEdgeTtsVoiceName(configHandler.Data.General.Basic.Language);
            return string.IsNullOrWhiteSpace(settings.EdgeTtsVoiceName) ? defaultVoice : settings.EdgeTtsVoiceName;
        }

        return settings.SystemTtsVoiceName;
    }

    private static string GetCacheDirectory() => Utils.GetDirectoryPath("audio", "voice");

    /// <summary>
    /// Cache file name: <c>voice_text_cacheKey_textHash</c>. The trailing text hash makes the
    /// audio of one text findable again under a different engine or voice, which is what keeps
    /// an announcement playable after the configured voice changes and the source is offline.
    /// </summary>
    private static string BuildCacheBaseName(string voiceId, int engine, string text) =>
        $"{GetSafeCacheFileNamePart(voiceId, VoiceNamePrefixLength)}_"
        + $"{GetSafeCacheFileNamePart(text, TextPrefixLength)}_"
        + $"{GetCacheKey(engine, voiceId, text)}_"
        + GetTextHash(text);

    /// <summary>Pre-text-hash naming, still readable so an existing cache keeps working.</summary>
    private static string BuildLegacyCacheBaseName(string voiceId, int engine, string text) =>
        $"{GetSafeCacheFileNamePart(voiceId, VoiceNamePrefixLength)}_"
        + $"{GetSafeCacheFileNamePart(text, TextPrefixLength)}_"
        + GetCacheKey(engine, voiceId, text);

    private static string GetCachedAudioPath(
        VoiceSettingsConfig settings,
        int engine,
        string voiceId,
        string text) =>
        Path.Combine(
            GetCacheDirectory(),
            BuildCacheBaseName(voiceId, engine, text) + GetAudioExtension(settings, engine));

    private static string? FindCachedAudio(string voiceId, int engine, string text) =>
        FindCachedAudioByName(BuildCacheBaseName(voiceId, engine, text))
        ?? FindCachedAudioByName(BuildLegacyCacheBaseName(voiceId, engine, text));

    private static string? FindCachedAudioByName(string baseName)
    {
        var directory = GetCacheDirectory();
        foreach (var extension in CacheAudioExtensions)
        {
            var candidate = Path.Combine(directory, baseName + extension);
            if (IsUsableCacheFile(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Finds cached audio for <paramref name="text"/> produced by any engine or voice. Used only
    /// after synthesis failed, so a changed voice never silently replaces a fresh synthesis.
    /// </summary>
    private static string? FindAnyVoiceCachedAudio(string text)
    {
        var directory = GetCacheDirectory();
        if (!Directory.Exists(directory))
            return null;

        var suffix = $"_{GetTextHash(text)}";
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (!Path.GetFileNameWithoutExtension(file).EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (IsUsableCacheFile(file))
                    return file;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static string GetCacheKey(int engine, string voiceId, string text) =>
        Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{engine}\0{voiceId}\0{text}")))[..CacheKeyLength];

    private static string GetTextHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..TextHashLength];

    private static string GetSafeCacheFileNamePart(string value, int maximumBytes)
    {
        var safeValue = new string(value.Select(character =>
            character < ' ' || character is '"' or '*' or '/' or ':' or '<' or '>' or '?' or '\\' or '|'
                ? '_'
                : character).ToArray()).TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(safeValue))
            return "_";

        var builder = new StringBuilder();
        var byteCount = 0;
        foreach (var rune in safeValue.EnumerateRunes())
        {
            if (byteCount + rune.Utf8SequenceLength > maximumBytes)
                break;
            builder.Append(rune);
            byteCount += rune.Utf8SequenceLength;
        }

        return builder.Length == 0 ? "_" : builder.ToString();
    }

    private static async Task<string> WriteAudioAsync(string path, SpeechAudio audio, CancellationToken cancellationToken)
    {
        path = Path.ChangeExtension(path, audio.FileExtension);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, audio.Content, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
            return path;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static string GetAudioExtension(VoiceSettingsConfig settings, int engine) =>
        engine == OmniTtsSpeechProvider.OmniEngine &&
        (settings.OmniTtsProvider == OmniTtsProvider.Gemini ||
         settings.OmniTtsProvider == OmniTtsProvider.MiMo &&
         (OmniTtsSpeechProvider.IsMiMoVoiceCloneModel(settings.OmniTtsModel) ||
          OmniTtsSpeechProvider.IsMiMoVoiceDesignModel(settings.OmniTtsModel)))
            ? ".wav"
            : engine is EdgeTtsSpeechProvider.EdgeEngine or OmniTtsSpeechProvider.OmniEngine ? ".mp3" : ".wav";

    private static void AddIfNotBlank(ICollection<string> parts, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            parts.Add(value.Trim());
    }

    private async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Voice announcement failed.");
        }
    }
}

public sealed record VoiceBatchProgress(int Completed, int Total, string CurrentText);

public sealed record VoiceBatchResult(
    int Generated,
    int Skipped,
    int Failed,
    IReadOnlyList<string> FailedTexts);
