namespace SecRandom.Core.Abstraction.Services;

/// <summary>
/// Enumerates voices and synthesizes audio for one speech engine.
/// Audio playback stays behind <see cref="ISpeechAudioPlayer"/>.
/// </summary>
public interface ISpeechProvider
{
    int Engine { get; }

    Task<IReadOnlyList<VoiceOption>> GetVoicesAsync(CancellationToken cancellationToken = default);

    Task<SpeechAudio> SynthesizeAsync(SpeechSynthesisRequest request, CancellationToken cancellationToken = default);
}

public interface ISpeechAudioPlayer
{
    Task PlayAsync(
        string path,
        int volume,
        int playbackSpeed,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Plays several audio files one after another. Implementations that own a playback device
    /// should keep it open for the whole sequence, so a cached multi-member announcement does not
    /// reopen the device between segments.
    /// </summary>
    async Task PlaySequenceAsync(
        IReadOnlyList<string> paths,
        int volume,
        int playbackSpeed,
        CancellationToken cancellationToken = default)
    {
        foreach (var path in paths)
            await PlayAsync(path, volume, playbackSpeed, cancellationToken).ConfigureAwait(false);
    }
}

public sealed record VoiceOption(string Id, string DisplayName, string Description = "");

public sealed record SpeechSynthesisRequest(string Text, string VoiceId);

public sealed record SpeechAudio(byte[] Content, string FileExtension);
