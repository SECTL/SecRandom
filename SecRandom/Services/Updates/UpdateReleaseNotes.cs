using System.IO;
using SecRandom.Shared.Updates;

namespace SecRandom.Services.Updates;

internal sealed record UpdateReleaseNotes(string Version, string? Markdown)
{
    internal static UpdateReleaseNotes ForVersion(string version, string? rawMarkdown = null)
    {
        var tag = NormalizeTag(version);
        var markdown = ReleaseNotesSanitizer.Sanitize(rawMarkdown);
        if (markdown is null)
        {
            using var stream = typeof(UpdateReleaseNotes).Assembly.GetManifestResourceStream(
                $"SecRandom.ReleaseNotes/{tag}/CHANGELOG.md");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                markdown = ReleaseNotesSanitizer.Sanitize(reader.ReadToEnd());
            }
        }
        return new(tag, markdown);
    }

    internal static UpdateReleaseNotes? FromManifest(UpdateManifest manifest, string currentVersion, bool offerUpdate)
    {
        var tag = NormalizeTag(manifest.Version);
        if (!offerUpdate && tag != NormalizeTag(currentVersion))
            return null;

        // 清单中的正文来自 tag 对应的目录，不能借给另一个版本。
        return ForVersion(tag, tag == NormalizeTag(manifest.Tag) ? manifest.ReleaseNotes : null);
    }

    private static string NormalizeTag(string version) => "v" + version.Trim().TrimStart('v', 'V').Split('+', 2)[0];
}
