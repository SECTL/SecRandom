using System.Security.Cryptography;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Configuration;

namespace SecRandom.Services.Music;

internal enum SoundInstallState { Available, Installed, Update }

public sealed partial class MusicLibraryService
{
    internal SoundInstallState GetSoundState(SoundClipInfo[] sounds)
    {
        if (!Directory.Exists(EffectDirectory)) return SoundInstallState.Available;
        if (sounds.All(Installed)) return SoundInstallState.Installed;
        return sounds.Any(clip => Directory.EnumerateFiles(EffectDirectory, clip.FilePrefix + "*.wav")
            .Any(file => System.Version.TryParse(Path.GetFileNameWithoutExtension(file)[clip.FilePrefix.Length..], out var old)
                && old < System.Version.Parse(clip.Version))) ? SoundInstallState.Update : SoundInstallState.Available;
    }

    private bool Installed(SoundClipInfo info)
    {
        var file = new FileInfo(Path.Combine(EffectDirectory, info.FileName));
        if (!file.Exists || file.LinkTarget is not null || file.Length != 44 + info.DurationMs * 48) return false;
        using var input = file.OpenRead();
        return Convert.ToHexString(SHA256.HashData(input)).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    // A theme and its single-item downloads share immutable versioned files. Never replace an imported file.
    internal async Task InstallSoundsAsync(SoundClipInfo[] sounds, byte[][] clips, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sounds.Length is not (1 or 5) || sounds.Length != clips.Length) throw new InvalidDataException();
        for (var i = 0; i < clips.Length; i++)
            if (!sounds[i].Matches(clips[i])) throw new InvalidDataException();
        Directory.CreateDirectory(EffectDirectory);
        var staged = new List<(string Temp, string Destination)>();
        var added = new List<string>();
        try
        {
            for (var i = 0; i < sounds.Length; i++)
            {
                var info = sounds[i];
                if (Installed(info)) continue;
                var temp = Path.Combine(EffectDirectory, $".{Guid.NewGuid():N}.tmp");
                staged.Add((temp, Path.Combine(EffectDirectory, info.FileName)));
                await File.WriteAllBytesAsync(temp, clips[i], token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            foreach (var (temp, destination) in staged)
            {
                File.Move(temp, destination);
                added.Add(destination);
            }
        }
        catch
        {
            foreach (var file in added) RemovePartial(file);
            throw;
        }
        finally
        {
            foreach (var (temp, _) in staged) RemovePartial(temp);
        }
    }

    private static void RemovePartial(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal void ApplySounds(SoundClipInfo[] sounds, SoundEffectEvent? singleEvent)
    {
        if ((singleEvent.HasValue && !Enum.IsDefined(singleEvent.Value)) ||
            sounds.Length != (singleEvent.HasValue ? 1 : 5) || sounds.Any(clip => !clip.Valid() || !Installed(clip)) ||
            sounds.DistinctBy(clip => clip.Trigger).Count() != sounds.Length) throw new InvalidDataException();
        var settings = EffectSettings;
        var previous = settings.Bindings;
        var next = new Dictionary<string, string>(previous);
        foreach (var sound in sounds) next[singleEvent?.ToString() ?? sound.Trigger] = sound.FileName;
        settings.Bindings = next;
        try { configHandler.Save(); }
        catch { settings.Bindings = previous; throw; }
    }
}
