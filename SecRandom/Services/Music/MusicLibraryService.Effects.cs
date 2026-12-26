using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Shared;
using LR = SecRandom.Langs.SettingsPages.Personalized.Music.Resources;

namespace SecRandom.Services.Music;

public sealed partial class MusicLibraryService
{
    public string EffectDirectory { get; } = effectDirectory ?? Utils.GetPath("audio", "effects");
    internal SoundEffectSettingsConfig EffectSettings => configHandler.Data.SoundEffects;

    private static readonly string[] BuiltIns = ["$click", "$tick", "$chime", "$bell"];

    internal static string EffectName(string id) => id switch
    {
        "$click" => LR.C_Click,
        "$tick" => LR.C_Tick,
        "$chime" => LR.C_Chime,
        "$bell" => LR.C_Bell,
        _ => id
    };

    public IReadOnlyList<MusicSelection> GetEffects() =>
        [.. BuiltIns.Select(id => new MusicSelection(id, EffectName(id))),
         .. ReadTracks(EffectDirectory).Select(track => new MusicSelection(track.Id, track.Id))];

    internal Stream? OpenEffect(string id)
    {
        if (BuiltIns.Contains(id))
            return AssetLoader.Open(new Uri($"avares://SecRandom/Assets/Sounds/{id[1..]}.wav"));

        var path = ResolveManagedPath(EffectDirectory, id);
        return path is null ? null : SharedFileReader.OpenRead(path);
    }

    internal Task<List<MusicTrack>> ImportEffectsAsync(IEnumerable<IStorageFile> files, Func<string, bool> validate)
        => ImportFilesAsync(files, EffectDirectory, validate);

    public bool DeleteEffect(string id)
    {
        var path = ResolveManagedPath(EffectDirectory, id);
        if (path is null) return false;
        try
        {
            File.Delete(path);
            var bindings = EffectSettings.Bindings;
            foreach (var key in bindings.Keys.Where(key => bindings[key] == id).ToArray())
                bindings[key] = string.Empty;

            // 保留按钮名称、图标和排序。换个音效重新启用即可。
            var window = configHandler.Data.FloatingWindowSettings;
            var changed = false;
            foreach (var button in window.CustomButtons)
            {
                if (button.ActionKind != FloatingWindowButtonActionKind.SoundEffect || button.ActionTarget != id)
                    continue;
                button.ActionTarget = string.Empty;
                button.Enabled = false;
                changed = true;
            }
            if (changed) window.CustomButtons = [.. window.CustomButtons];
            configHandler.Save();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "删除音效失败：文件={FileName}。", id);
            return false;
        }
    }
}
