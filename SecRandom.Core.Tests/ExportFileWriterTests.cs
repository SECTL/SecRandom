using System.Text;
using Avalonia.Platform.Storage;
using MiniExcelLibs;
using SecRandom.Helpers;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Core.Tests;

public sealed class ExportFileWriterTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SecRandom-export-");

    [Fact]
    public async Task Workbook_ReplacesExistingFileWithReadableRoster()
    {
        var path = Path.Combine(_directory.FullName, "default.xlsx");
        await ExportRosterAsync(path, "旧名单");
        await ExportRosterAsync(path, "张三");

        var row = Assert.Single(MiniExcel.Query(path, useHeaderRow: true).Cast<IDictionary<string, object?>>());
        Assert.Equal("张三", row["姓名"]);
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public async Task Csv_ReplacesLongerFileAndKeepsUtf8BomAndQuoting()
    {
        var path = Path.Combine(_directory.FullName, "default.CSV");
        File.WriteAllText(path, new string('a', 500));
        await ExportRosterAsync(path, "甲,乙");

        Assert.True(File.ReadAllBytes(path).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal($"\"姓名\"{Environment.NewLine}\"甲,乙\"", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public async Task WriteFailure_LeavesOriginalFileAndRemovesPartialExport()
    {
        var path = Path.Combine(_directory.FullName, "default.xlsx");
        File.WriteAllText(path, "original");

        await Assert.ThrowsAsync<IOException>(() => ExportFileWriter.SaveAsync(path, UnexpectedProvider, stream =>
        {
            stream.WriteByte(1);
            throw new IOException("Failed to generate workbook");
        }));

        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public async Task LockedWindowsFile_LeavesOriginalIntactAndCanBeRetried()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var path = Path.Combine(_directory.FullName, "default.xlsx");
        File.WriteAllText(path, "original");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Record.ExceptionAsync(() => ExportRosterAsync(path, "张三"));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        }

        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
        await ExportRosterAsync(path, "张三");
        Assert.Single(MiniExcel.GetSheetNames(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledPicker_RequestsOverwriteConfirmationAndSkipsWriting(bool throws)
    {
        var saved = await ExportFileWriter.PickAndSaveAsync(options =>
        {
            Assert.True(options.ShowOverwritePrompt);
            if (throws)
                throw new OperationCanceledException();
            return Task.FromResult<IStorageFile?>(null);
        }, new FilePickerSaveOptions(), (_, _) => throw new InvalidOperationException());

        Assert.False(saved);
    }

    [Fact]
    public async Task NonLocalFile_TruncatesPreviousContentsAfterCopy()
    {
        var destination = new MemoryStream(new byte[128]) { Position = 12 };
        await ExportFileWriter.SaveAsync(null, () => Task.FromResult<Stream>(destination),
            stream => stream.WriteAsync("[]"u8.ToArray(), TestContext.Current.CancellationToken).AsTask());

        Assert.Equal("[]", Encoding.UTF8.GetString(destination.ToArray()));
    }

    private static Task ExportRosterAsync(string path, string name) =>
        ExportFileWriter.SaveAsync(path, UnexpectedProvider, stream =>
            RosterListExportView.WriteFileAsync(stream, Path.GetFileName(path), [new() { ["姓名"] = name }]));

    private static Task<Stream> UnexpectedProvider() => throw new InvalidOperationException();

    public void Dispose() => _directory.Delete(recursive: true);
}
