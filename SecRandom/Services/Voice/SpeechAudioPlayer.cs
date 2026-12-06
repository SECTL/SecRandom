using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SecRandom.Core.Abstraction.Services;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Components;
using SoundFlow.Providers;
using SoundFlow.Structs;

namespace SecRandom.Services.Voice;

public sealed class SpeechAudioPlayer : ISpeechAudioPlayer
{
    public Task PlayAsync(
        string path,
        int volume,
        int playbackSpeed,
        CancellationToken cancellationToken = default) =>
        PlaySequenceAsync([path], volume, playbackSpeed, cancellationToken);

    public async Task PlaySequenceAsync(
        IReadOnlyList<string> paths,
        int volume,
        int playbackSpeed,
        CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0)
            return;

        cancellationToken.ThrowIfCancellationRequested();

        using var engine = new MiniAudioEngine();
        using var device = engine.InitializePlaybackDevice(null, AudioFormat.DvdHq);
        var format = AudioFormat.DvdHq;
        var speed = Math.Clamp(playbackSpeed, 1, 200) / 100f;
        var level = Math.Clamp(volume, 0, 100) / 100f;

        // 多段缓存播报共用同一个播放设备，逐段顺序播放，避免每段都重新打开设备
        device.Start();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var source = new StreamDataProvider(
                engine,
                format,
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            using var player = new SoundPlayer(engine, format, source)
            {
                Volume = level,
                PlaybackSpeed = speed
            };
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackEnded += (_, _) => completion.TrySetResult();
            using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));

            device.MasterMixer.AddComponent(player);
            player.Play();
            try
            {
                await completion.Task.ConfigureAwait(false);
            }
            finally
            {
                player.Stop();
                device.MasterMixer.RemoveComponent(player);
            }
        }
    }
}
