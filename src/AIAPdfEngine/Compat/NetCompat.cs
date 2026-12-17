using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace AIAPdfEngine;

// Helpers for APIs that .NET Core 2.1+/.NET 5+ have but .NET Standard 2.0 (and so .NET Framework 4.6.1+) does not.
// Everything here only uses .NET Standard 2.0 APIs, so the library behaves the same on every runtime.

/// <summary>Static replacements for newer framework helpers (hashing, random bytes, Latin-1, math).</summary>
internal static class NetCompat
{
    /// <summary>ISO-8859-1 (NetCompat.Latin1 on .NET 5+); built into every runtime as code page 28591.</summary>
    public static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

    public static byte[] Sha256(byte[] data) { using var h = SHA256.Create(); return h.ComputeHash(data); }
    public static byte[] Sha384(byte[] data) { using var h = SHA384.Create(); return h.ComputeHash(data); }
    public static byte[] Sha512(byte[] data) { using var h = SHA512.Create(); return h.ComputeHash(data); }

    public static byte[] RandomBytes(int count)
    {
        var b = new byte[count];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(b);
        return b;
    }

    public static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    public static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
    public static double Clamp(double v, double min, double max) => v < min ? min : v > max ? max : v;
    public static double Log2(double v) => Math.Log(v, 2);

    public static int PopCount(uint v)
    {
        int n = 0;
        while (v != 0) { v &= v - 1; n++; }
        return n;
    }

    public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    /// <summary>Unicode category of a code point (also outside the BMP).</summary>
    public static UnicodeCategory GetUnicodeCategory(int codePoint) =>
        codePoint < 0x10000 ? CharUnicodeInfo.GetUnicodeCategory((char)codePoint)
            : CharUnicodeInfo.GetUnicodeCategory(char.ConvertFromUtf32(codePoint), 0);

    /// <summary>zlib (RFC 1950) compression: header, raw deflate data and the Adler-32 checksum.</summary>
    public static byte[] ZlibCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78); ms.WriteByte(0x9C);
        using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true)) z.Write(data, 0, data.Length);
        uint a = 1, b = 0;
        int i = 0;
        while (i < data.Length)
        {
            int n = Math.Min(data.Length - i, 5552); // largest block that cannot overflow before the modulo
            for (int end = i + n; i < end; i++) { a += data[i]; b += a; }
            a %= 65521; b %= 65521;
        }
        uint adler = (b << 16) | a;
        ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16)); ms.WriteByte((byte)(adler >> 8)); ms.WriteByte((byte)adler);
        return ms.ToArray();
    }

    public static bool IsWindows => System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
    public static bool IsMacOS => System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX);
}

/// <summary>MathF for .NET Standard 2.0 (single-precision wrappers over System.Math).</summary>
internal static class MathF
{
    public static float Floor(float x) => (float)Math.Floor(x);
    public static float Ceiling(float x) => (float)Math.Ceiling(x);
    public static float Round(float x) => (float)Math.Round(x);
    public static float Round(float x, int digits) => (float)Math.Round(x, digits);
    public static float Round(float x, MidpointRounding mode) => (float)Math.Round(x, mode);
    public static float Sqrt(float x) => (float)Math.Sqrt(x);
    public static float Abs(float x) => Math.Abs(x);
}

/// <summary>Compares objects by reference (System.Collections.Generic.ReferenceEqualityComparer on .NET 5+).</summary>
internal sealed class ReferenceEqualityComparer : IEqualityComparer<object?>
{
    public static ReferenceEqualityComparer Instance { get; } = new();
    private ReferenceEqualityComparer() { }
    public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
    public int GetHashCode(object? obj) => RuntimeHelpers.GetHashCode(obj!);
}

/// <summary>Extension methods standing in for instance methods that .NET Standard 2.0 lacks.</summary>
internal static class NetCompatExtensions
{
    public static bool StartsWith(this string s, char c) => s.Length > 0 && s[0] == c;
    public static bool EndsWith(this string s, char c) => s.Length > 0 && s[s.Length - 1] == c;
    public static bool Contains(this string s, char c) => s.IndexOf(c) >= 0;
    public static bool Contains(this string s, string value, StringComparison comparison) => s.IndexOf(value, comparison) >= 0;
    public static string[] Split(this string s, char separator, StringSplitOptions options) => s.Split(new[] { separator }, options);
    public static string Replace(this string s, string oldValue, string? newValue, StringComparison comparison)
    {
        if (comparison == StringComparison.Ordinal) return s.Replace(oldValue, newValue);
        var sb = new StringBuilder();
        int pos = 0, i;
        while ((i = s.IndexOf(oldValue, pos, comparison)) >= 0)
        {
            sb.Append(s, pos, i - pos).Append(newValue);
            pos = i + oldValue.Length;
        }
        return sb.Append(s, pos, s.Length - pos).ToString();
    }

    /// <summary>A copy of <paramref name="length"/> bytes starting at <paramref name="offset"/>.</summary>
    public static byte[] SubArray(this byte[] a, int offset, int length)
    {
        var r = new byte[length];
        Buffer.BlockCopy(a, offset, r, 0, length);
        return r;
    }

    public static void Write(this Stream s, byte[] data) => s.Write(data, 0, data.Length);

    public static void ReadExactly(this Stream s, byte[] buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = s.Read(buffer, read, buffer.Length - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    public static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key, TValue value) where TKey : notnull
    {
        if (d.ContainsKey(key)) return false;
        d.Add(key, value);
        return true;
    }

    public static TValue? GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key) where TKey : notnull =>
        d.TryGetValue(key, out var v) ? v : default;

    public static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key, TValue fallback) where TKey : notnull =>
        d.TryGetValue(key, out var v) ? v : fallback;

    public static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key, out TValue value) where TKey : notnull
    {
        if (!d.TryGetValue(key, out value!)) return false;
        d.Remove(key);
        return true;
    }

    public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> kv, out TKey key, out TValue value)
    {
        key = kv.Key;
        value = kv.Value;
    }

    public static HashSet<T> ToHashSet<T>(this IEnumerable<T> items) => new(items);

    public static byte[] EncryptCbc(this SymmetricAlgorithm alg, byte[] data, byte[] iv, PaddingMode padding) =>
        Transform(alg, CipherMode.CBC, padding, true, data, iv);
    public static byte[] DecryptCbc(this SymmetricAlgorithm alg, byte[] data, byte[] iv, PaddingMode padding) =>
        Transform(alg, CipherMode.CBC, padding, false, data, iv);
    public static byte[] EncryptEcb(this SymmetricAlgorithm alg, byte[] data, PaddingMode padding) =>
        Transform(alg, CipherMode.ECB, padding, true, data, new byte[alg.BlockSize / 8]);

    private static byte[] Transform(SymmetricAlgorithm alg, CipherMode mode, PaddingMode padding, bool encrypt, byte[] data, byte[] iv)
    {
        alg.Mode = mode;
        alg.Padding = padding;
        using var t = encrypt ? alg.CreateEncryptor(alg.Key, iv) : alg.CreateDecryptor(alg.Key, iv);
        return t.TransformFinalBlock(data, 0, data.Length);
    }
}

/// <summary>
/// Stack check for the recursive parts of the library (HTML tree, layout, PDF objects). Hosts like IIS run requests on
/// threads with only 256–512 KB of stack; a stack overflow there ends the whole process and cannot be caught. Calling
/// <see cref="Check"/> at the top of a recursive method turns that into a catchable
/// <see cref="InsufficientExecutionStackException"/> when the remaining stack gets low (.NET's own guard, as used by
/// Roslyn and System.Text.Json).
/// </summary>
internal static class StackGuard
{
    public static void Check() => System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
}
