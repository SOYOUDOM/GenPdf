using AIAPdfEngine.Kernel.Exceptions;

namespace AIAPdfEngine.Kernel.Crypto;

/// <summary>
/// The algorithms of the legacy PDF standard security handler (revisions 2–4: RC4-40/128 and AES-128). ISO 32000-1
/// §7.6.3.3 defines their key derivation with MD5 and RC4, both broken algorithms, so this library does not contain them.
/// Applications that must read or write such files reference the separate <c>AIAPdfEngine.LegacyEncryption</c> assembly
/// and call <c>LegacyEncryptionSupport.Enable()</c> once at start-up. AES-256 (revision 6) never needs them.
/// </summary>
public interface ILegacyEncryptionAlgorithms
{
    /// <summary>MD5 digest (16 bytes).</summary>
    byte[] Md5(byte[] data);
    /// <summary>RC4 encryption/decryption of <paramref name="data"/> with <paramref name="key"/>.</summary>
    byte[] Rc4(byte[] key, byte[] data);
}

/// <summary>Registry for <see cref="ILegacyEncryptionAlgorithms"/> (none by default).</summary>
public static class LegacyEncryption
{
    private static volatile ILegacyEncryptionAlgorithms? _algorithms;

    /// <summary>Enables (or with null disables) RC4 / AES-128 PDF encryption for the whole process.</summary>
    public static void SetAlgorithms(ILegacyEncryptionAlgorithms? algorithms) => _algorithms = algorithms;

    /// <summary>True when legacy algorithms are registered.</summary>
    public static bool IsEnabled => _algorithms != null;

    private static ILegacyEncryptionAlgorithms Required => _algorithms ?? throw new UnsupportedEncryptionException(
        "This PDF uses legacy encryption (RC4 or AES-128, standard security handler revision 2-4), which needs MD5/RC4. " +
        "Reference AIAPdfEngine.LegacyEncryption and call LegacyEncryptionSupport.Enable() to support it, or use AES-256.");

    internal static void EnsureEnabled() { _ = Required; }
    internal static byte[] Md5(byte[] data) => Required.Md5(data);
    internal static byte[] Rc4(byte[] key, byte[] data) => Required.Rc4(key, data);
}
