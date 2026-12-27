using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace SecRandom.Views.SettingsPages.Personalized;

internal static class AudioFilePicker
{
    internal static async Task<IReadOnlyList<IStorageFile>> PickAsync(Control owner, string title)
    {
        var topLevel = TopLevel.GetTopLevel(owner);
        if (topLevel is null) return [];

        return await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(title) { Patterns = ["*.mp3", "*.wav", "*.flac"] }
            ]
        });
    }
}
