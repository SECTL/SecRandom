using Avalonia.Platform.Storage;
using MiniExcelLibs;

namespace SecRandom.Helpers;

internal static class ExportFileWriter
{
    public static Task WriteWorkbookAsync(Stream output, IReadOnlyList<Dictionary<string, object?>> rows) =>
        MiniExcel.SaveAsAsync(output, rows, excelType: ExcelType.XLSX);

    public static async Task<bool> PickAndSaveAsync(
        Func<FilePickerSaveOptions, Task<IStorageFile?>> pickFile,
        FilePickerSaveOptions options,
        Func<Stream, string, Task> write)
    {
        options.ShowOverwritePrompt = true;
        IStorageFile? file;
        try
        {
            file = await pickFile(options);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (file is null)
            return false;

        using (file)
            await SaveAsync(file.TryGetLocalPath(), file.OpenWriteAsync, output => write(output, file.Name));
        return true;
    }

    internal static async Task SaveAsync(string? localPath, Func<Task<Stream>> openWriteAsync, Func<Stream, Task> write)
    {
        // Keep the original intact until the complete export can be renamed on the same volume.
        var directory = localPath is null ? Path.GetTempPath() : Path.GetDirectoryName(localPath)!;
        var temporaryPath = Path.Combine(directory, $".SecRandom-{Guid.NewGuid():N}.tmp");
        var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            await using (temporary)
                await write(temporary);

            if (localPath is not null)
            {
                File.Move(temporaryPath, localPath, overwrite: true);
                return;
            }

            await using var source = File.OpenRead(temporaryPath);
            await using var destination = await openWriteAsync();
            if (destination.CanSeek)
                destination.Position = 0;
            await source.CopyToAsync(destination);
            if (destination.CanSeek && destination.Length > destination.Position)
                destination.SetLength(destination.Position);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
