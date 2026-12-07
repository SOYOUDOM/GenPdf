using System.Security.Cryptography;
using AIAPdfEngine.Kernel.Crypto;

namespace AIAPdfEngine.LegacyEncryption;

/// <summary>
/// Turns on legacy PDF encryption (standard security handler revisions 2–4: RC4-40, RC4-128, AES-128) in AIAPdfEngine.
/// ISO 32000-1 §7.6.3.3 derives the keys of these revisions with MD5 and encrypts with RC4, so they are kept out of the
/// main library. Call <see cref="Enable"/> once at start-up only if the application must open such PDFs (e.g. older bank
/// statements protected by an owner password) or write them for very old viewers. New documents should use AES-256.
/// </summary>
public static class LegacyEncryptionSupport
{
    /// <summary>Registers MD5/RC4 with AIAPdfEngine for the whole process.</summary>
    public static void Enable() => Kernel.Crypto.LegacyEncryption.SetAlgorithms(new LegacyEncryptionAlgorithms());

    /// <summary>Removes them again.</summary>
    public static void Disable() => Kernel.Crypto.LegacyEncryption.SetAlgorithms(null);
}

/// <summary>MD5 and RC4 as required by the legacy PDF standard security handler. Not for any other use.</summary>
public sealed class LegacyEncryptionAlgorithms : ILegacyEncryptionAlgorithms
{
    public byte[] Md5(byte[] data)
    {
        using var md5 = MD5.Create();
        return md5.ComputeHash(data);
    }

    public byte[] Rc4(byte[] key, byte[] data)
    {
        var s = new byte[256];
        for (int i = 0; i < 256; i++) s[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var r = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 255; j = (j + s[i]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
            r[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]);
        }
        return r;
    }
}
