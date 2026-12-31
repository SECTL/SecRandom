using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Music;
using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Components;
using SoundFlow.Providers;
using SoundFlow.Structs;

namespace SecRandom.Services.Draw;

public sealed class DrawAudioService(MusicLibraryService? musicLibrary, ILogger<DrawAudioService> logger,
    bool enableEffects = false) : IDisposable
{
    private readonly object _gate = new();
    private readonly IPlaybackBackend _backend = new SoundFlowPlaybackBackend();

    internal DrawAudioService(MusicLibraryService library, ILogger<DrawAudioService> log, IPlaybackBackend backend)
        : this(library, log, enableEffects: true) => _backend = backend;

    private PlaybackSession? _activeSession;
    private PlaybackSession? _fadingSession;
    private PlaybackSession? _effectSession;
    private int _effectRequest;
    private bool _isDisposed;

    public bool SupportsEffects => enableEffects && musicLibrary is not null;

    public Task<bool> TriggerEffectAsync(SoundEffectEvent trigger)
    {
        if (!SupportsEffects || musicLibrary?.EffectSettings is not { Enabled: true } settings)
            return Task.FromResult(false);
        var id = settings.GetBinding(trigger);
        return string.IsNullOrWhiteSpace(id) ? Task.FromResult(false) : PlayEffectAsync(id);
    }

    // 手动播放和试听也共享音效音量，但不受自动触发开关影响。
    public Task<bool> PlayEffectAsync(string id) => PlayEffectAsync(id, null);

    internal Task<bool> PreviewEffectAsync(byte[] wav) => PlayEffectAsync("market", wav);

    private Task<bool> PlayEffectAsync(string id, byte[]? preview)
    {
        if (!SupportsEffects || musicLibrary is null || IsSimpleModeEnabled()) return Task.FromResult(false);
        var volume = musicLibrary.EffectSettings.Volume;
        if (volume == 0) return Task.FromResult(true);
        var request = Interlocked.Increment(ref _effectRequest);
        return Task.Run(() =>
        {
            try
            {
                lock (_gate)
                {
                    // 连按时跳过已被下一次点击替代的请求，不触碰音乐和淡出会话。
                    if (_isDisposed) return false;
                    if (request != _effectRequest) return true;
                    var stream = preview is null ? musicLibrary.OpenEffect(id) : new MemoryStream(preview, writable: false);
                    if (stream is null) return false;
                    var handle = _backend.Create(stream, volume / 100f, false);
                    var session = new PlaybackSession(PlaybackKind.Effect, handle);
                    handle.PlaybackEnded += (_, _) => _ = Task.Run(() => CompleteSession(session));
                    DisposeSession(_effectSession);
                    _effectSession = session;
                    try { handle.Play(); }
                    catch
                    {
                        _effectSession = null;
                        DisposeSession(session);
                        throw;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "音效播放失败：{Effect}。", id);
                return false;
            }
        });
    }

    public void StopEffect()
    {
        Interlocked.Increment(ref _effectRequest);
        lock (_gate)
        {
            DisposeSession(_effectSession);
            _effectSession = null;
        }
    }

    internal static bool IsShortEffect(string path)
    {
        using var engine = new MiniAudioEngine();
        using var stream = File.OpenRead(path);
        using var source = new StreamDataProvider(engine, AudioFormat.DvdHq, stream);
        using var player = new SoundPlayer(engine, AudioFormat.DvdHq, source);
        return player.Duration is > 0 and <= 10;
    }

    // 简洁模式隐藏了音乐相关设置页，抽取音乐按默认设置关闭（不播放），
    // 这里在播放入口直接短路，用户已有的音乐配置不会被改写。
    private static bool IsSimpleModeEnabled()
        => IAppHost.TryGetService<MainConfigHandler>()?.Data.SimpleModeEnabled == true;

    public Task StartAnimationMusicAsync(string selection, int volume, int fadeIn, bool loop)
    {
        if (IsSimpleModeEnabled())
            return Task.CompletedTask;

        _ = TriggerEffectAsync(SoundEffectEvent.DrawAnimation);
        StartSession(PlaybackKind.Animation, selection, volume, fadeIn, 0, loop);
        return Task.CompletedTask;
    }

    public Task StopAnimationMusicAsync(int fadeOut, bool immediate = false)
    {
        PlaybackSession? animationSession;
        PlaybackSession? fadingSession;

        lock (_gate)
        {
            animationSession = _activeSession?.Kind == PlaybackKind.Animation ? _activeSession : null;
            if (animationSession is not null)
                _activeSession = null;

            fadingSession = _fadingSession;
            _fadingSession = !immediate && fadeOut > 0 ? animationSession : null;
        }

        DisposeSession(fadingSession);
        StopSession(animationSession, immediate ? 0 : fadeOut);
        return Task.CompletedTask;
    }

    public Task TransitionToResultMusicAsync(
        string selection,
        int volume,
        int fadeIn,
        int fadeOut,
        int animationFadeOut)
    {
        if (IsSimpleModeEnabled())
            return Task.CompletedTask;

        _ = TriggerEffectAsync(SoundEffectEvent.DrawResult);
        PlaybackSession? animationSession;
        PlaybackSession? fadingSession;

        lock (_gate)
        {
            animationSession = _activeSession?.Kind == PlaybackKind.Animation ? _activeSession : null;
            if (animationSession is not null)
                _activeSession = null;

            fadingSession = _fadingSession;
            _fadingSession = animationSession;
        }

        DisposeSession(fadingSession);

        if (animationSession is null)
            StartSession(PlaybackKind.Result, selection, volume, fadeIn, fadeOut, false);
        else
            _ = FadeThenStartResultAsync(animationSession, selection, volume, fadeIn, fadeOut, animationFadeOut);

        return Task.CompletedTask;
    }

    private async Task FadeThenStartResultAsync(
        PlaybackSession animationSession,
        string selection,
        int volume,
        int fadeIn,
        int fadeOut,
        int animationFadeOut)
    {
        var cancellationToken = animationSession.Cancellation.Token;
        try
        {
            await FadeVolumeAsync(animationSession, 0, animationFadeOut, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_fadingSession, animationSession))
                return;

            _fadingSession = null;
        }

        DisposeSession(animationSession);
        StartSession(PlaybackKind.Result, selection, volume, fadeIn, fadeOut, false);
    }

    public Task<bool> PreviewAsync(string selection)
    {
        return Task.FromResult(StartSession(PlaybackKind.Preview, selection, 100, 100, 0, false));
    }

    internal void StopPreview()
    {
        PlaybackSession? preview;
        lock (_gate)
        {
            if (_activeSession?.Kind != PlaybackKind.Preview) return;
            preview = _activeSession;
            _activeSession = null;
        }
        DisposeSession(preview);
    }

    public Task StopAsync(int fadeOut = 0)
    {
        PlaybackSession? activeSession;
        PlaybackSession? fadingSession;

        lock (_gate)
        {
            activeSession = _activeSession;
            _activeSession = null;
            fadingSession = _fadingSession;
            _fadingSession = fadeOut > 0 ? activeSession : null;
        }

        DisposeSession(fadingSession);
        StopSession(activeSession, fadeOut);
        return Task.CompletedTask;
    }

    // Kept for existing callers while draw sessions use explicit process/result methods.
    public Task PlayAsync(string selection, int volume, int fadeIn, int fadeOut,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.CompletedTask;

        StartSession(PlaybackKind.Result, selection, volume, fadeIn, fadeOut, false);
        return Task.CompletedTask;
    }

    private bool StartSession(PlaybackKind kind, string selection, int volume, int fadeIn, int fadeOut, bool loop)
    {
        if (musicLibrary is null || IsSimpleModeEnabled())
            return false;
        var path = selection == MusicLibraryService.RandomTrackId
            ? musicLibrary.ResolveRandomPath()
            : musicLibrary.ResolvePath(selection);
        if (path is null)
            return false;

        PlaybackSession? previousSession;
        PlaybackSession? fadingSession;
        PlaybackSession? session = null;

        lock (_gate)
        {
            if (_isDisposed)
                return false;

            previousSession = _activeSession;
            _activeSession = null;
            fadingSession = _fadingSession;
            _fadingSession = null;

            try
            {
                var handle = _backend.Create(File.OpenRead(path), Math.Clamp(volume, 0, 100) / 100f, loop);
                session = new PlaybackSession(kind, handle);
                handle.PlaybackEnded += (_, _) => CompleteSession(session);
                _activeSession = session;
                handle.Play();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "抽取音乐播放失败：文件={FileName}。", Path.GetFileName(path));
            }
        }

        DisposeSession(previousSession);
        DisposeSession(fadingSession);
        if (session is null)
            return false;

        if (fadeIn > 0)
        {
            session.Handle.Volume = 0;
            _ = FadeVolumeAsync(session, Math.Clamp(volume, 0, 100) / 100f, fadeIn, session.Cancellation.Token);
        }

        if (kind == PlaybackKind.Result && fadeOut > 0 && session.Handle.DurationSeconds * 1000 > fadeOut)
            _ = FadeResultBeforeEndAsync(session, fadeOut, session.Cancellation.Token);

        return true;
    }

    private async Task FadeResultBeforeEndAsync(PlaybackSession session, int fadeOut, CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromSeconds(session.Handle.DurationSeconds) - TimeSpan.FromMilliseconds(fadeOut);
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);

        await FadeOutAndDisposeAsync(session, fadeOut, cancellationToken).ConfigureAwait(false);
    }

    private void StopSession(PlaybackSession? session, int fadeOut)
    {
        if (session is null)
            return;

        if (fadeOut <= 0)
        {
            DisposeSession(session);
            return;
        }

        _ = FadeOutAndDisposeAsync(session, fadeOut, session.Cancellation.Token);
    }

    private async Task FadeOutAndDisposeAsync(PlaybackSession session, int fadeOut, CancellationToken cancellationToken)
    {
        try
        {
            await FadeVolumeAsync(session, 0, fadeOut, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            if (ReferenceEquals(_fadingSession, session))
                _fadingSession = null;
        }

        DisposeSession(session);
    }

    private static async Task FadeVolumeAsync(
        PlaybackSession session,
        float targetVolume,
        int durationMilliseconds,
        CancellationToken cancellationToken)
    {
        if (durationMilliseconds <= 0)
        {
            session.Handle.Volume = targetVolume;
            return;
        }

        var initialVolume = session.Handle.Volume;
        var steps = Math.Clamp(durationMilliseconds / 50, 1, 20);
        for (var step = 1; step <= steps; step++)
        {
            await Task.Delay(Math.Max(1, durationMilliseconds / steps), cancellationToken).ConfigureAwait(false);
            session.Handle.Volume = initialVolume + (targetVolume - initialVolume) * step / steps;
        }
    }

    private void CompleteSession(PlaybackSession session)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_effectSession, session))
            {
                _effectSession = null;
                DisposeSession(session);
                return;
            }
            if (ReferenceEquals(_activeSession, session))
                _activeSession = null;
            if (ReferenceEquals(_fadingSession, session))
                _fadingSession = null;
        }

        DisposeSession(session);
    }

    private static void DisposeSession(PlaybackSession? session)
    {
        if (session is null || Interlocked.Exchange(ref session.IsDisposed, 1) != 0)
            return;

        session.Cancellation.Cancel();
        try
        {
            session.Handle.Stop();
        }
        finally
        {
            session.Cancellation.Dispose();
            session.Handle.Dispose();
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        StopEffect();
        StopAsync().GetAwaiter().GetResult();
        _backend.Dispose();
    }

    private enum PlaybackKind
    {
        Animation,
        Result,
        Effect,
        Preview
    }

    private sealed class PlaybackSession(PlaybackKind kind, IPlaybackHandle handle)
    {
        public PlaybackKind Kind { get; } = kind;
        public IPlaybackHandle Handle { get; } = handle;
        public CancellationTokenSource Cancellation { get; } = new();
        public int IsDisposed;
    }

    internal interface IPlaybackBackend : IDisposable
    {
        IPlaybackHandle Create(Stream stream, float volume, bool loop);
    }

    internal interface IPlaybackHandle : IDisposable
    {
        event EventHandler<EventArgs> PlaybackEnded;
        float Volume { get; set; }
        float DurationSeconds { get; }
        void Play();
        void Stop();
    }

    private sealed class SoundFlowPlaybackBackend : IPlaybackBackend
    {
        private readonly AudioFormat _format = AudioFormat.DvdHq;
        private MiniAudioEngine? _engine;
        private AudioPlaybackDevice? _device;

        public IPlaybackHandle Create(Stream stream, float volume, bool loop)
        {
            try
            {
                _engine ??= new MiniAudioEngine();
                _device ??= _engine.InitializePlaybackDevice(null, _format);
                if (!_device.IsRunning)
                    _device.Start();

                var provider = new StreamDataProvider(_engine, _format, stream);
                var player = new SoundPlayer(_engine, _format, provider)
                {
                    Volume = volume,
                    IsLooping = loop
                };
                _device.MasterMixer.AddComponent(player);
                return new SoundFlowPlaybackHandle(_device, player, stream);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _device?.Stop();
            _device?.Dispose();
            _engine?.Dispose();
            _device = null;
            _engine = null;
        }
    }

    private sealed class SoundFlowPlaybackHandle(AudioPlaybackDevice device, SoundPlayer player, Stream stream) : IPlaybackHandle
    {
        public event EventHandler<EventArgs> PlaybackEnded
        {
            add => player.PlaybackEnded += value;
            remove => player.PlaybackEnded -= value;
        }

        public float Volume
        {
            get => player.Volume;
            set => player.Volume = value;
        }

        public float DurationSeconds => player.Duration;

        public void Play() => player.Play();

        public void Stop() => player.Stop();

        public void Dispose()
        {
            device.MasterMixer.RemoveComponent(player);
            player.Dispose();
            stream.Dispose();
        }
    }
}
