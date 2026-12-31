using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using SecRandom.Core.Models.SubConfigs;

namespace SecRandom.Services.Configuration;

internal sealed record SoundClipInfo(string Id, string Title, string TitleEn, string TitleJa, string Trigger,
    int DurationMs, string Sha256, string Version)
{
    internal string FilePrefix => $"SR-{Id}-v";
    internal string FileName => $"{FilePrefix}{Version}.wav";

    internal static bool ValidVersion(string? version) => version is not null &&
        Regex.IsMatch(version, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z");

    internal bool Valid() => MarketItem.ValidId(Id) && ValidVersion(Version) && MarketItem.ValidHash(Sha256) &&
        MarketItem.ValidText(Title) && MarketItem.ValidText(TitleEn) && MarketItem.ValidText(TitleJa) &&
        DurationMs is > 0 and <= 10000 && Enum.GetNames<SoundEffectEvent>().Contains(Trigger);

    // The market has exactly one wire format. Validate it before handing bytes to the native player.
    internal bool Matches(ReadOnlySpan<byte> wav) => Valid() && wav.Length == 44 + DurationMs * 48 &&
        wav[..4].SequenceEqual("RIFF"u8) && BinaryPrimitives.ReadInt32LittleEndian(wav[4..]) == wav.Length - 8 &&
        wav[8..16].SequenceEqual("WAVEfmt "u8) && BinaryPrimitives.ReadInt32LittleEndian(wav[16..]) == 16 &&
        BinaryPrimitives.ReadInt16LittleEndian(wav[20..]) == 1 && BinaryPrimitives.ReadInt16LittleEndian(wav[22..]) == 1 &&
        BinaryPrimitives.ReadInt32LittleEndian(wav[24..]) == 24000 && BinaryPrimitives.ReadInt32LittleEndian(wav[28..]) == 48000 &&
        BinaryPrimitives.ReadInt16LittleEndian(wav[32..]) == 2 && BinaryPrimitives.ReadInt16LittleEndian(wav[34..]) == 16 &&
        wav[36..40].SequenceEqual("data"u8) && BinaryPrimitives.ReadInt32LittleEndian(wav[40..]) == wav.Length - 44 &&
        Convert.ToHexString(SHA256.HashData(wav)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
}
