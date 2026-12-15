using System.IO.Compression;
using System.Reflection;

namespace AIAPdfEngine.Kernel.Font;

/// <summary>
/// Fonts compiled into AIAPdfEngine.dll, so documents render without any font setup:
/// Hanuman Regular/Bold (SIL Open Font License, Resources/Fonts/Hanuman-OFL.txt) for Khmer, always present, and the
/// optional private fonts that were in Resources/PrivateFonts when the DLL was built (e.g. AIA Everest; that folder is
/// git-ignored, see its README).
/// </summary>
internal static class BuiltInFonts
{
    private const string FontsPrefix = "AIAPdfEngine.Resources.Fonts.";
    private const string PrivatePrefix = "AIAPdfEngine.Resources.PrivateFonts.";

    /// <summary>Tests switch the private fonts off so their results do not depend on the build machine.</summary>
    internal static bool PrivateFontsEnabled = true;
    /// <summary>Tests: stands in for the compiled-in private fonts (null = the real resources).</summary>
    internal static List<(string Name, byte[] Data)>? TestPrivateFonts;

    private static byte[]? _hanumanRegular, _hanumanBold;
    private static PdfFont? _khmerRegular, _khmerBold;
    private static List<(string Name, byte[] Data)>? _private;
    private static readonly object Lock = new();

    internal static byte[] HanumanRegular { get { lock (Lock) return _hanumanRegular ??= Gzipped(FontsPrefix + "Hanuman-Regular.ttf.gz"); } }
    internal static byte[] HanumanBold { get { lock (Lock) return _hanumanBold ??= Gzipped(FontsPrefix + "Hanuman-Bold.ttf.gz"); } }

    /// <summary>The private font files compiled into the DLL (file name order), or none.</summary>
    internal static IReadOnlyList<(string Name, byte[] Data)> PrivateFonts
    {
        get
        {
            if (!PrivateFontsEnabled) return Array.Empty<(string, byte[])>();
            lock (Lock)
            {
                if (TestPrivateFonts != null) return TestPrivateFonts;
                if (_private != null) return _private;
                var asm = typeof(BuiltInFonts).Assembly;
                _private = new List<(string, byte[])>();
                foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith(PrivatePrefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
                {
                    using var s = asm.GetManifestResourceStream(name)!;
                    var ms = new MemoryStream();
                    s.CopyTo(ms);
                    _private.Add((name.Substring(PrivatePrefix.Length), ms.ToArray()));
                }
                return _private;
            }
        }
    }

    /// <summary>Khmer (U+1780–17FF) and Khmer Symbols (U+19E0–19FF).</summary>
    internal static bool IsKhmer(int cp) => cp is >= 0x1780 and <= 0x17FF or >= 0x19E0 and <= 0x19FF;

    /// <summary>
    /// The last-resort Khmer font (built-in Hanuman) for characters no font of the document can draw, so Khmer never
    /// comes out as "?" or empty boxes on machines without a Khmer font.
    /// </summary>
    internal static PdfFont Khmer(bool bold)
    {
        lock (Lock)
        {
            if (bold) return _khmerBold ??= PdfFontFactory.CreateFont(HanumanBold);
            return _khmerRegular ??= PdfFontFactory.CreateFont(HanumanRegular);
        }
    }

    internal static bool IsKhmerBold(PdfFont f) { lock (Lock) return _khmerBold != null && ReferenceEquals(f, _khmerBold); }

    private static byte[] Gzipped(string resource)
    {
        using var s = typeof(BuiltInFonts).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Missing embedded font " + resource);
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }
}
