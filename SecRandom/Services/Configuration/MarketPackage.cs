using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace SecRandom.Services.Configuration;

internal static class MarketPackage
{
    // Verify the signed header, nonce, tag and ciphertext before decrypting any market content.
    internal static byte[] Open(byte[] package, byte[] key, byte[] verificationKey, ReadOnlySpan<byte> magic,
        int maximumBytes)
    {
        const int prefix = 4 + 12 + 16;
        const int signature = 64;
        if (package.Length <= prefix + signature || package.Length > maximumBytes || key.Length != 32 ||
            !package.AsSpan(0, 4).SequenceEqual(magic))
            throw new InvalidDataException("Invalid market package");
        var verifier = new Ed25519Signer();
        verifier.Init(false, new Ed25519PublicKeyParameters(verificationKey, 0));
        verifier.BlockUpdate(package, 0, package.Length - signature);
        if (!verifier.VerifySignature(package[^signature..]))
            throw new CryptographicException("Invalid market signature");

        var plaintext = new byte[package.Length - prefix - signature];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(package.AsSpan(4, 12), package.AsSpan(prefix, plaintext.Length), package.AsSpan(16, 16),
            plaintext, magic);
        return plaintext;
    }
}
