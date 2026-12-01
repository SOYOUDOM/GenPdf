using System.Security.Cryptography;
using System.Text;
using MiniPdf.Kernel.Pdf;

namespace MiniPdf.Kernel.Crypto;

public static class EncryptionConstants
{
    /// <summary>RC4 128-bit (PDF 1.4, revision 3). Legacy – prefer AES.</summary>
    public const int STANDARD_ENCRYPTION_128 = 1;
    /// <summary>AES 128-bit (PDF 1.6, revision 4).</summary>
    public const int ENCRYPTION_AES_128 = 2;
    /// <summary>AES 256-bit (PDF 2.0, revision 6).</summary>
    public const int ENCRYPTION_AES_256 = 3;
    public const int DO_NOT_ENCRYPT_METADATA = 8;

    public const int ALLOW_DEGRADED_PRINTING = 4;
    public const int ALLOW_PRINTING = 4 | 2048;
    public const int ALLOW_MODIFY_CONTENTS = 8;
    public const int ALLOW_COPY = 16;
    public const int ALLOW_MODIFY_ANNOTATIONS = 32;
    public const int ALLOW_FILL_IN = 256;
    public const int ALLOW_SCREENREADERS = 512;
    public const int ALLOW_ASSEMBLY = 1024;
}

/// <summary>Standard security handler (password based encryption) – writing side.</summary>
internal sealed class StandardSecurityHandler
{
    private static readonly byte[] Pad =
    {
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
    };

    private readonly int _type;
    private readonly byte[] _key;
    public PdfDictionary EncryptDictionary { get; }

    public StandardSecurityHandler(byte[]? userPassword, byte[]? ownerPassword, int permissions, int encryptionType, byte[] documentId)
    {
        bool encryptMetadata = (encryptionType & EncryptionConstants.DO_NOT_ENCRYPT_METADATA) == 0;
        _type = encryptionType & 7;
        userPassword ??= Array.Empty<byte>();
        if (ownerPassword == null || ownerPassword.Length == 0) ownerPassword = RandomNumberGenerator.GetBytes(16);
        int p = unchecked((int)(0xFFFFF0C0u | (uint)(permissions & 0xF3C)));
        var d = new PdfDictionary();
        d.Put("Filter", new PdfName("Standard"));
        d.Put("P", new PdfNumber(p));

        if (_type == EncryptionConstants.ENCRYPTION_AES_256)
        {
            _key = RandomNumberGenerator.GetBytes(32);
            var up = Truncate127(userPassword);
            var op = Truncate127(ownerPassword);
            var uvs = RandomNumberGenerator.GetBytes(8); var uks = RandomNumberGenerator.GetBytes(8);
            var u = Concat(Hash2B(up, uvs, Array.Empty<byte>()), uvs, uks);
            var ue = AesNoPad(Hash2B(up, uks, Array.Empty<byte>()), new byte[16], _key, CipherMode.CBC);
            var ovs = RandomNumberGenerator.GetBytes(8); var oks = RandomNumberGenerator.GetBytes(8);
            var o = Concat(Hash2B(op, ovs, u), ovs, oks);
            var oe = AesNoPad(Hash2B(op, oks, u), new byte[16], _key, CipherMode.CBC);
            var perms = new byte[16];
            BitConverter.GetBytes(p).CopyTo(perms, 0);
            perms[4] = perms[5] = perms[6] = perms[7] = 0xFF;
            perms[8] = (byte)(encryptMetadata ? 'T' : 'F');
            perms[9] = (byte)'a'; perms[10] = (byte)'d'; perms[11] = (byte)'b';
            RandomNumberGenerator.GetBytes(4).CopyTo(perms, 12);
            var permsEnc = AesNoPad(_key, null, perms, CipherMode.ECB);

            d.Put("V", new PdfNumber(5)); d.Put("R", new PdfNumber(6)); d.Put("Length", new PdfNumber(256));
            d.Put("CF", new PdfDictionary().Put("StdCF", new PdfDictionary()
                .Put("AuthEvent", new PdfName("DocOpen")).Put("CFM", new PdfName("AESV3")).Put("Length", new PdfNumber(32))));
            d.Put("StmF", new PdfName("StdCF")); d.Put("StrF", new PdfName("StdCF"));
            d.Put("O", new PdfString(o, true)); d.Put("U", new PdfString(u, true));
            d.Put("OE", new PdfString(oe, true)); d.Put("UE", new PdfString(ue, true));
            d.Put("Perms", new PdfString(permsEnc, true));
            if (!encryptMetadata) d.Put("EncryptMetadata", PdfBoolean.False);
        }
        else
        {
            // Revision 3 (RC4-128) and 4 (AES-128) share the key derivation.
            var userPad = PadPassword(userPassword);
            var ownerPad = PadPassword(ownerPassword);
            var hash = MD5.HashData(ownerPad);
            for (int i = 0; i < 50; i++) hash = MD5.HashData(hash);
            var okey = hash.Take(16).ToArray();
            var oValue = Rc4(okey, userPad);
            for (int i = 1; i <= 19; i++) oValue = Rc4(XorKey(okey, i), oValue);

            using (var md5 = MD5.Create())
            {
                var buf = new MemoryStream();
                buf.Write(userPad); buf.Write(oValue); buf.Write(BitConverter.GetBytes(p)); buf.Write(documentId);
                if (!encryptMetadata && _type == EncryptionConstants.ENCRYPTION_AES_128) buf.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
                var k = MD5.HashData(buf.ToArray());
                for (int i = 0; i < 50; i++) k = MD5.HashData(k.Take(16).ToArray());
                _key = k.Take(16).ToArray();
            }
            var uHash = MD5.HashData(Concat(Pad, documentId));
            var uValue = Rc4(_key, uHash);
            for (int i = 1; i <= 19; i++) uValue = Rc4(XorKey(_key, i), uValue);
            uValue = Concat(uValue, new byte[16]);

            bool aes = _type == EncryptionConstants.ENCRYPTION_AES_128;
            d.Put("V", new PdfNumber(aes ? 4 : 2)); d.Put("R", new PdfNumber(aes ? 4 : 3)); d.Put("Length", new PdfNumber(128));
            if (aes)
            {
                d.Put("CF", new PdfDictionary().Put("StdCF", new PdfDictionary()
                    .Put("AuthEvent", new PdfName("DocOpen")).Put("CFM", new PdfName("AESV2")).Put("Length", new PdfNumber(16))));
                d.Put("StmF", new PdfName("StdCF")); d.Put("StrF", new PdfName("StdCF"));
                if (!encryptMetadata) d.Put("EncryptMetadata", PdfBoolean.False);
            }
            d.Put("O", new PdfString(oValue, true)); d.Put("U", new PdfString(uValue, true));
        }
        EncryptDictionary = d;
    }

    public byte[] Encrypt(byte[] data, int objNum, int gen)
    {
        if (_type == EncryptionConstants.ENCRYPTION_AES_256) return AesCbcEncrypt(_key, data);
        var src = new byte[_key.Length + 5 + (_type == EncryptionConstants.ENCRYPTION_AES_128 ? 4 : 0)];
        _key.CopyTo(src, 0);
        src[_key.Length] = (byte)objNum; src[_key.Length + 1] = (byte)(objNum >> 8); src[_key.Length + 2] = (byte)(objNum >> 16);
        src[_key.Length + 3] = (byte)gen; src[_key.Length + 4] = (byte)(gen >> 8);
        if (_type == EncryptionConstants.ENCRYPTION_AES_128) Encoding.ASCII.GetBytes("sAlT").CopyTo(src, _key.Length + 5);
        var objKey = MD5.HashData(src).Take(Math.Min(_key.Length + 5, 16)).ToArray();
        return _type == EncryptionConstants.ENCRYPTION_AES_128 ? AesCbcEncrypt(objKey, data) : Rc4(objKey, data);
    }

    // ---- primitives -------------------------------------------------------------------------

    private static byte[] AesCbcEncrypt(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = RandomNumberGenerator.GetBytes(16);
        var enc = aes.EncryptCbc(data, iv, PaddingMode.PKCS7);
        return Concat(iv, enc);
    }

    private static byte[] AesNoPad(byte[] key, byte[]? iv, byte[] data, CipherMode mode)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return mode == CipherMode.ECB ? aes.EncryptEcb(data, PaddingMode.None) : aes.EncryptCbc(data, iv!, PaddingMode.None);
    }

    /// <summary>Algorithm 2.B (ISO 32000-2) – hash used by revision 6.</summary>
    internal static byte[] Hash2B(byte[] password, byte[] salt, byte[] udata)
    {
        byte[] k = SHA256.HashData(Concat(password, salt, udata));
        using var aes = Aes.Create();
        for (int round = 0; ; round++)
        {
            var k1Unit = Concat(password, k, udata);
            var k1 = new byte[k1Unit.Length * 64];
            for (int i = 0; i < 64; i++) k1Unit.CopyTo(k1, i * k1Unit.Length);
            aes.Key = k.Take(16).ToArray();
            var e = aes.EncryptCbc(k1, k.Skip(16).Take(16).ToArray(), PaddingMode.None);
            int mod = 0;
            for (int i = 0; i < 16; i++) mod += e[i];
            k = (mod % 3) switch { 0 => SHA256.HashData(e), 1 => SHA384.HashData(e), _ => SHA512.HashData(e) };
            int done = round + 1;
            if (done >= 64 && e[^1] <= done - 32) break;
        }
        return k.Take(32).ToArray();
    }

    internal static byte[] Rc4(byte[] key, byte[] data)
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

    private static byte[] PadPassword(byte[] pw)
    {
        var r = new byte[32];
        int n = Math.Min(32, pw.Length);
        Array.Copy(pw, r, n);
        Array.Copy(Pad, 0, r, n, 32 - n);
        return r;
    }

    private static byte[] XorKey(byte[] key, int v) => key.Select(b => (byte)(b ^ v)).ToArray();
    private static byte[] Truncate127(byte[] b) => b.Length > 127 ? b.Take(127).ToArray() : b;
    internal static byte[] Concat(params byte[][] parts)
    {
        var r = new byte[parts.Sum(p => p.Length)];
        int o = 0;
        foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
        return r;
    }
}
