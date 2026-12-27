using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Services.Archive;
using SecRandom.Core.Services.Profiles;
using R = SecRandom.Langs.SettingsView.Resources;

namespace SecRandom.Services.ImportExport;

internal static class ArchiveFiles
{
    internal static async Task<bool?> ChooseWebSourceAsync(TopLevel? owner, bool all)
    {
        var result = await new FAContentDialog
        {
            Title = all ? R.C_MoreOptions_ImportAllData : R.C_MoreOptions_ImportSettings,
            Content = R.M_SelectImportSource,
            PrimaryButtonText = R.C_FromClient,
            SecondaryButtonText = R.C_FromWeb,
            CloseButtonText = R.C_Cancel,
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(owner);
        return result switch { FAContentDialogResult.Primary => false, FAContentDialogResult.Secondary => true, _ => null };
    }

    internal static string WebConfirmation(WebArchive data)
    {
        var state = data.State;
        var text = state.Lists == null ? R.M_WebSettings : string.Format(R.M_WebAll, state.Lists.Length, data.History!.Length);
        if (!RosterSelection.IsValidRange(state.Range.Start, state.Range.End)) text += "\n" + R.M_WebRangeSkipped;
        return text;
    }

    internal static FilePickerFileType Type(bool zip) => zip
        ? new(R.C_ZipFileType) { Patterns = ["*.zip"], MimeTypes = ["application/zip", "application/x-zip-compressed"], AppleUniformTypeIdentifiers = ["public.zip-archive"] }
        : new(R.C_JsonFileType) { Patterns = ["*.json"], MimeTypes = ["application/json", "text/json"], AppleUniformTypeIdentifiers = ["public.json"] };

    internal static async Task PickImportAsync(IStorageProvider storage, bool all, bool web, Func<string, Task> import)
    {
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = web ? R.C_FromWeb : R.C_FromClient, AllowMultiple = false,
            FileTypeFilter = [Type(all && !web), FilePickerFileTypes.All]
        });
        using var file = files.FirstOrDefault();
        if (file == null) return;
        var limit = !all ? DataArchiveService.MaxTransferBytes : web ? WebArchive.MaxBytes : DataArchiveService.MaxTotalBytes;
        await ReadAsync(file, limit, import);
    }

    // Android document URIs and security-scoped Apple files must stay open through the provider.
    private static string? LocalPath(IStorageFile file) => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid()
        ? file.TryGetLocalPath() : null;

    internal static async Task ReadAsync(IStorageFile file, long limit, Func<string, Task> import)
    {
        if (LocalPath(file) is { } path)
        {
            await import(path);
            return;
        }
        var temp = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            await using (var input = await file.OpenReadAsync())
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    if (output.Position > limit - read) throw new InvalidDataException(string.Format(R.M_ArchiveTooLarge, limit / 1048576));
                    await output.WriteAsync(buffer.AsMemory(0, read));
                }
            }
            await import(temp);
        }
        finally { File.Delete(temp); }
    }

    internal static Task<bool> SupportsWebAsync(string path) => Task.Run(() =>
    {
        if (new FileInfo(path).Length > 512L * 1024 * 1024) return false;
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry(WebArchive.Entry) != null;
    });

    internal static async Task WriteAsync(IStorageFile file, Func<string, Task<string>> export, bool diagnostic = false)
    {
        if (!diagnostic && LocalPath(file) is { } path)
        {
            await export(path);
            return;
        }
        var temp = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            await export(temp);
            await using var input = File.OpenRead(temp);
            await using var output = await file.OpenWriteAsync();
            if (output.CanSeek)
            {
                output.Position = 0;
                output.SetLength(0);
            }
            await input.CopyToAsync(output);
            await output.FlushAsync();
        }
        finally { File.Delete(temp); }
    }
}
