using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.Notification;

namespace SecRandom.Core.Services.Notification;

public sealed partial class TextLibraryService
{
    private bool TryMigrateLegacyLibrary()
    {
        var legacy = Path.Combine(Path.GetDirectoryName(FilePath)!, "library.json");
        if (!File.Exists(legacy)) return false;

        CreateDatabase(ReadLegacyDocument(legacy));
        try { File.Move(legacy, legacy + ".migrated", overwrite: false); }
        catch (IOException ex) { _logger.LogWarning(ex, "Could not move legacy text library after migration"); }
        return true;
    }

    private static TextLibraryDocument ReadLegacyDocument(string path)
    {
        var json = SharedFileReader.ReadAllText(path);
        using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (parsed.RootElement.ValueKind != JsonValueKind.Object ||
            !parsed.RootElement.TryGetProperty("texts", out var texts) || texts.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid legacy text library entries.");
        var options = new JsonSerializerOptions(ConfigServiceBase.JsonOptions) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var document = JsonSerializer.Deserialize<TextLibraryDocument>(json, options);
        if (document is null || document.Texts is null || document.FormatVersion > 1)
            throw new InvalidDataException("Invalid or unsupported legacy text library.");
        return document;
    }
}
