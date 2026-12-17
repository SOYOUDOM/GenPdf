using System.Text;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Font.Shaping;

namespace AIAPdfEngine.Kernel.Font;

public static class PdfEncodings
{
    public const string IDENTITY_H = "Identity-H";
    public const string WINANSI = "Cp1252";
}

public enum EmbeddingStrategy { PREFER_EMBEDDED, FORCE_EMBEDDED, PREFER_NOT_EMBEDDED, FORCE_NOT_EMBEDDED }

/// <summary>Base class for fonts usable in content streams and the layout engine.</summary>
public abstract class PdfFont
{
    private PdfDictionary? _dict;

    /// <summary>The font dictionary, created on first use. The font may be shared across pages.</summary>
    public PdfDictionary GetPdfObject(PdfDocument? doc = null)
    {
        if (_dict == null)
        {
            _dict = CreateDictionary();
            _dict.MakeIndirect();
        }
        if (doc != null && !doc.Fonts.Contains(this)) doc.Fonts.Add(this);
        return _dict;
    }

    protected abstract PdfDictionary CreateDictionary();

    /// <summary>Glyph advance of a Unicode code point in 1/1000 em.</summary>
    public abstract int GetWidth(int codePoint);

    /// <summary>Width of <paramref name="text"/> in points at <paramref name="fontSize"/> (shaped for complex scripts).</summary>
    public virtual float GetWidth(string text, float fontSize)
    {
        double w = 0;
        foreach (var cp in CodePoints(text)) w += GetWidth(cp);
        return (float)(w * fontSize / 1000.0);
    }

    public abstract int GetAscent();     // 1/1000 em, positive
    public abstract int GetDescent();    // 1/1000 em, negative
    public virtual int GetCapHeight() => (int)(GetAscent() * 0.9);
    public float GetAscent(float fontSize) => GetAscent() * fontSize / 1000f;
    public float GetDescent(float fontSize) => GetDescent() * fontSize / 1000f;

    /// <summary>
    /// Ascent, descent (both positive) and line gap in em, as browsers use them for CSS <c>line-height: normal</c>
    /// (hhea metrics, or OS/2 typo metrics when the font sets USE_TYPO_METRICS).
    /// </summary>
    internal virtual (float Ascent, float Descent, float LineGap) GetLineMetrics() => (GetAscent() / 1000f, -GetDescent() / 1000f, 0f);
    /// <summary>
    /// Ascent and descent (em, descent positive) as iText's layout takes them in HTML mode
    /// (TextRenderer.calculateAscenderDescender): the OS/2 Windows metrics, unless they are missing or equal to the
    /// typographic ones. Standard fonts use their AFM values.
    /// </summary>
    internal virtual (float Ascent, float Descent) GetITextMetrics() => (GetAscent() / 1000f, -GetDescent() / 1000f);
    /// <summary>x-height in em (CSS <c>vertical-align: middle</c>); 0.5 when the font does not tell.</summary>
    internal virtual float GetXHeightRatio() => 0.5f;
    public abstract string GetFontName();
    public abstract bool ContainsGlyph(int codePoint);
    public virtual bool IsBold() => false;
    public virtual bool IsItalic() => false;

    /// <summary>Encodes text for a content stream string operand (records glyph usage for subsetting).</summary>
    internal abstract byte[] ConvertToBytes(string text);
    internal abstract bool UsesHexStrings { get; }

    /// <summary>Called when the document is closed (subsetting, widths, ToUnicode).</summary>
    internal virtual void Flush() { }

    internal static IEnumerable<int> CodePoints(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                yield return char.ConvertToUtf32(s[i], s[i + 1]);
                i++;
            }
            else yield return char.IsSurrogate(s[i]) ? 0xFFFD : s[i]; // a lone surrogate is U+FFFD (WHATWG, browsers)
        }
    }
}

/// <summary>One of the 14 standard Type 1 fonts (not embedded, WinAnsiEncoding).</summary>
public class PdfType1Font : PdfFont
{
    private readonly StandardFontMetrics _m;
    internal PdfType1Font(string name) => _m = StandardFontMetrics.Get(name);

    protected override PdfDictionary CreateDictionary()
    {
        var d = new PdfDictionary();
        d.Put(PdfName.Type, PdfName.Font);
        d.Put(PdfName.Subtype, new PdfName("Type1"));
        d.Put("BaseFont", new PdfName(_m.Name));
        if (!_m.Symbolic) d.Put("Encoding", new PdfName("WinAnsiEncoding"));
        return d;
    }

    public override int GetWidth(int cp)
    {
        if (_m.Symbolic) return cp >= 32 && cp <= 126 ? _m.Ascii[cp - 32] : 788;
        int code = cp <= 0xFFFF ? WinAnsi.FromUnicode((char)cp) : -1;
        return code < 0 ? _m.GetWidth('?') : _m.GetWidth(code);
    }
    public override int GetAscent() => _m.Ascent;
    public override int GetDescent() => _m.Descent;
    // iText scales the typographic metrics of Type 1 fonts by 1.2 in HTML mode (TextRenderer.TYPO_ASCENDER_SCALE_COEFF)
    internal override (float Ascent, float Descent) GetITextMetrics() => (_m.Ascent * 1.2f / 1000f, -_m.Descent * 1.2f / 1000f);
    public override int GetCapHeight() => _m.CapHeight;
    internal override float GetXHeightRatio() => _m.XHeight > 0 ? _m.XHeight / 1000f : 0.5f;
    public override string GetFontName() => _m.Name;

    /// <summary>Line metrics of the fonts browsers substitute (Arial, Times New Roman, Courier New).</summary>
    internal override (float Ascent, float Descent, float LineGap) GetLineMetrics() =>
        _m.Name.StartsWith("Helvetica") ? (1854 / 2048f, 434 / 2048f, 67 / 2048f)
        : _m.Name.StartsWith("Times") ? (1825 / 2048f, 443 / 2048f, 87 / 2048f)
        : _m.Name.StartsWith("Courier") ? (1705 / 2048f, 615 / 2048f, 0f)
        : base.GetLineMetrics();
    public override bool IsBold() => _m.Bold;
    public override bool IsItalic() => _m.Italic;
    public override bool ContainsGlyph(int cp) => _m.Symbolic ? cp >= 32 && cp <= 126 : cp <= 0xFFFF && WinAnsi.FromUnicode((char)cp) >= 32;
    internal override bool UsesHexStrings => false;

    internal override byte[] ConvertToBytes(string text)
    {
        var bytes = new List<byte>(text.Length);
        foreach (var cp in CodePoints(text))
        {
            if (_m.Symbolic) { bytes.Add(cp >= 32 && cp <= 126 ? (byte)cp : (byte)' '); continue; }
            int b = cp <= 0xFFFF ? WinAnsi.FromUnicode((char)cp) : -1;
            if (b == '\t') b = ' ';
            bytes.Add(b < 32 ? (byte)'?' : (byte)b);
        }
        return bytes.ToArray();
    }
}

/// <summary>Embedded TrueType / OpenType font using Identity-H (full Unicode, subsetted for glyf fonts).</summary>
public class PdfType0Font : PdfFont
{
    private readonly TrueTypeFont _ttf;
    internal TrueTypeFont Ttf => _ttf;
    private readonly bool _subset;
    private readonly SortedDictionary<int, string> _used = new(); // gid -> unicode text
    private PdfDictionary? _cidFont, _descriptor;
    private PdfStream? _fontFile, _toUnicode;
    private readonly string _prefix;
    /// <summary>Synthetic bold: outlines grown by this many font units on each side (0 = the font as it is).</summary>
    private readonly double _embolden;
    private readonly Dictionary<int, PdfType0Font> _boldVariants = new();

    internal PdfType0Font(TrueTypeFont ttf, bool subset, double embolden = 0)
    {
        _embolden = embolden;
        _ttf = ttf;
        _subset = subset && !ttf.IsCff;
        // subset tag (PDF 9.6.4): six random upper-case letters
        _prefix = new string(NetCompat.RandomBytes(6).Select(b => (char)('A' + b % 26)).ToArray()) + "+";
        _used[0] = "";
    }

    public TrueTypeFont GetFontProgram() => _ttf;

    private string BaseName => (_subset ? _prefix : "") + _ttf.PostScriptName + (_embolden > 0 ? "-SyntheticBold" : "");

    /// <summary>The same font with emboldened outlines (synthetic bold), grown by <paramref name="unitsPerSide"/> font units
    /// on each side; glyphs, advances and shaping are those of this font. Null for fonts whose outlines cannot be
    /// emboldened (CFF) – draw those another way.</summary>
    internal PdfType0Font? GetSyntheticBold(int unitsPerSide)
    {
        if (_ttf.IsCff || unitsPerSide <= 0 || _embolden > 0) return null;
        lock (_boldVariants)
        {
            if (!_boldVariants.TryGetValue(unitsPerSide, out var f))
                _boldVariants[unitsPerSide] = f = new PdfType0Font(_ttf, true, unitsPerSide);
            return f;
        }
    }

    protected override PdfDictionary CreateDictionary()
    {
        var d = new PdfDictionary();
        d.Put(PdfName.Type, PdfName.Font);
        d.Put(PdfName.Subtype, new PdfName("Type0"));
        d.Put("BaseFont", new PdfName(BaseName));
        d.Put("Encoding", new PdfName("Identity-H"));

        _descriptor = new PdfDictionary().MakeIndirect();
        _descriptor.Put(PdfName.Type, new PdfName("FontDescriptor"));
        _descriptor.Put("FontName", new PdfName(BaseName));
        int flags = 32;
        if (_ttf.IsFixedPitch) flags |= 1;
        if (_ttf.ItalicAngle != 0) flags |= 64;
        _descriptor.Put("Flags", new PdfNumber(flags));
        double grow = _embolden * 1000.0 / _ttf.UnitsPerEm;   // emboldened outlines reach a little further
        _descriptor.Put("FontBBox", new PdfArray(_ttf.BBox.Select((v, i) => v + (i < 2 ? -grow : grow)).ToArray()));
        _descriptor.Put("ItalicAngle", new PdfNumber(_ttf.ItalicAngle));
        _descriptor.Put("Ascent", new PdfNumber(_ttf.Ascent));
        _descriptor.Put("Descent", new PdfNumber(_ttf.Descent));
        _descriptor.Put("CapHeight", new PdfNumber(_ttf.CapHeight));
        _descriptor.Put("StemV", new PdfNumber(IsBold() ? 140 : 80));

        _cidFont = new PdfDictionary().MakeIndirect();
        _cidFont.Put(PdfName.Type, PdfName.Font);
        _cidFont.Put(PdfName.Subtype, new PdfName(_ttf.IsCff ? "CIDFontType0" : "CIDFontType2"));
        _cidFont.Put("BaseFont", new PdfName(BaseName));
        _cidFont.Put("CIDSystemInfo", new PdfDictionary().Put("Registry", new PdfString("Adobe")).Put("Ordering", new PdfString("Identity")).Put("Supplement", new PdfNumber(0)));
        _cidFont.Put("FontDescriptor", _descriptor);
        _cidFont.Put("DW", new PdfNumber(1000));
        if (!_ttf.IsCff) _cidFont.Put("CIDToGIDMap", new PdfName("Identity"));
        d.Put("DescendantFonts", new PdfArray().Add(_cidFont));

        _fontFile = new PdfStream().MakeIndirect();
        _descriptor.Put(_ttf.IsCff ? "FontFile3" : "FontFile2", _fontFile);
        _toUnicode = new PdfStream().MakeIndirect();
        d.Put("ToUnicode", _toUnicode);
        return d;
    }

    public override int GetWidth(int cp) => _ttf.GetAdvance(_ttf.GetGlyph(cp));

    // ---- complex script shaping (Khmer) ----------------------------------------------------------------

    private readonly Dictionary<string, List<ShapedGlyph>> _shapeCache = new();

    /// <summary>Shapes text with the font's OpenType tables (Khmer runs) – cached.</summary>
    public List<ShapedGlyph> Shape(string text)
    {
        lock (_shapeCache)
        {
            if (_shapeCache.TryGetValue(text, out var g)) return g;
            if (_shapeCache.Count > 20000) _shapeCache.Clear();
            g = TextShaper.Shape(_ttf, text);
            _shapeCache[text] = g;
            return g;
        }
    }

    public override float GetWidth(string text, float fontSize)
    {
        if (!TextShaper.NeedsShaping(text)) return base.GetWidth(text, fontSize);
        long sum = 0;
        foreach (var g in Shape(text)) sum += g.XAdvance;
        return (float)(sum * (double)fontSize / _ttf.UnitsPerEm);
    }

    /// <summary>
    /// Content-stream operators that draw shaped text: TJ with glyph positioning, Ts for vertical mark offsets,
    /// wrapped in an /ActualText span so copy/paste and search return the original Unicode text.
    /// </summary>
    internal string ShapedOperators(string text, float fontSize, float baseRise, bool actualText = true)
    {
        var glyphs = Shape(text);
        double scale = 1000.0 / _ttf.UnitsPerEm;
        lock (_used)
            foreach (var g in glyphs)
                if (!_used.TryGetValue(g.Gid, out var src) || (src.Length == 0 && g.Source.Length > 0)) _used[g.Gid] = g.Source;

        var sb = new StringBuilder();
        if (actualText)
        {
            sb.Append("/Span <</ActualText <FEFF");
            foreach (var b in Encoding.BigEndianUnicode.GetBytes(text)) sb.Append(b.ToString("X2"));
            sb.Append(">>> BDC\n");
        }
        sb.Append('[');
        double pen = 0, cur = 0;
        int curY = 0;
        bool inHex = false;
        foreach (var g in glyphs)
        {
            if (g.YOffset != curY)
            {
                if (inHex) { sb.Append('>'); inHex = false; }
                sb.Append("] TJ\n").Append(PdfNumber.Format(baseRise + g.YOffset * (double)fontSize / _ttf.UnitsPerEm)).Append(" Ts\n[");
                curY = g.YOffset;
            }
            double target = (pen + g.XOffset) * scale;
            double adj = target - cur;
            if (Math.Abs(adj) > 0.05)
            {
                if (inHex) { sb.Append('>'); inHex = false; }
                sb.Append(' ').Append(PdfNumber.Format(-adj)).Append(' ');
            }
            if (!inHex) { sb.Append('<'); inHex = true; }
            sb.Append(g.Gid.ToString("X4"));
            cur = target + _ttf.GetAdvance(g.Gid);
            pen += g.XAdvance;
        }
        if (inHex) sb.Append('>');
        double final = pen * scale - cur;
        if (Math.Abs(final) > 0.05) sb.Append(' ').Append(PdfNumber.Format(-final));
        sb.Append("] TJ\n");
        if (curY != 0) sb.Append(PdfNumber.Format(baseRise)).Append(" Ts\n");
        if (actualText) sb.Append("EMC");
        return sb.ToString();
    }

    public override int GetAscent() => _ttf.Ascent;
    public override int GetDescent() => _ttf.Descent;
    internal override (float Ascent, float Descent, float LineGap) GetLineMetrics() => (_ttf.Ascent / 1000f, -_ttf.Descent / 1000f, _ttf.LineGap / 1000f);
    internal override (float Ascent, float Descent) GetITextMetrics()
    {
        bool typo = _ttf.WinAscent == 0 || _ttf.WinDescent == 0 || (_ttf.TypoAscent == _ttf.WinAscent && _ttf.TypoDescent == _ttf.WinDescent);
        return typo ? (_ttf.TypoAscent / 1000f, -_ttf.TypoDescent / 1000f) : (_ttf.WinAscent / 1000f, -_ttf.WinDescent / 1000f);
    }
    public override int GetCapHeight() => _ttf.CapHeight;
    internal override float GetXHeightRatio() => _ttf.XHeight > 0 ? _ttf.XHeight / 1000f : 0.5f;
    public override string GetFontName() => _ttf.PostScriptName;
    public override bool IsBold() => _ttf.WeightClass >= 600 || _embolden > 0;
    public override bool IsItalic() => _ttf.ItalicAngle != 0;
    public override bool ContainsGlyph(int cp) => _ttf.GetGlyph(cp) != 0;
    internal override bool UsesHexStrings => true;

    internal override byte[] ConvertToBytes(string text)
    {
        var r = new List<byte>(text.Length * 2);
        lock (_used)
        {
            foreach (var cp in CodePoints(text))
            {
                int gid = _ttf.GetGlyph(cp == '\t' ? ' ' : cp);
                if (!_used.ContainsKey(gid) || _used[gid].Length == 0) _used[gid] = char.ConvertFromUtf32(cp);
                r.Add((byte)(gid >> 8)); r.Add((byte)gid);
            }
        }
        return r.ToArray();
    }

    internal override void Flush()
    {
        if (_cidFont == null) return;
        // Widths
        var w = new PdfArray();
        var gids = _used.Keys.ToList();
        for (int i = 0; i < gids.Count;)
        {
            int start = gids[i];
            var run = new PdfArray();
            int j = i;
            while (j < gids.Count && gids[j] == start + (j - i)) { run.Add(new PdfNumber(_ttf.GetAdvance(gids[j]))); j++; }
            w.Add(new PdfNumber(start)).Add(run);
            i = j;
        }
        _cidFont.Put("W", w);

        // Font program
        byte[] program = _subset ? _ttf.Subset(new HashSet<int>(gids), _embolden) : _ttf.Data;
        _fontFile!.SetData(program, true);
        if (_ttf.IsCff) _fontFile.Put(PdfName.Subtype, new PdfName("OpenType"));
        else _fontFile.Put("Length1", new PdfNumber(program.Length));

        // ToUnicode CMap
        var sb = new StringBuilder();
        sb.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        sb.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        sb.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        sb.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        List<KeyValuePair<int, string>> entries;
        lock (_used) entries = _used.Where(kv => kv.Value.Length > 0).ToList();
        for (int i = 0; i < entries.Count; i += 100)
        {
            var chunk = entries.Skip(i).Take(100).ToList();
            sb.Append(chunk.Count).Append(" beginbfchar\n");
            foreach (var kv in chunk)
            {
                sb.Append('<').Append(kv.Key.ToString("X4")).Append("> <");
                foreach (var b in Encoding.BigEndianUnicode.GetBytes(kv.Value)) sb.Append(b.ToString("X2"));
                sb.Append(">\n");
            }
            sb.Append("endbfchar\n");
        }
        sb.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        _toUnicode!.SetData(Encoding.ASCII.GetBytes(sb.ToString()), true);
    }
}

/// <summary>Creates fonts, mirroring iText's PdfFontFactory.</summary>
public static class PdfFontFactory
{
    /// <summary>Creates a standard font (Helvetica by default).</summary>
    public static PdfFont CreateFont() => CreateFont(StandardFonts.HELVETICA);

    /// <summary>Creates a standard-14 font by name or loads a .ttf/.otf file by path.</summary>
    public static PdfFont CreateFont(string fontProgram, string encoding = PdfEncodings.IDENTITY_H,
        EmbeddingStrategy strategy = EmbeddingStrategy.PREFER_EMBEDDED)
    {
        if (StandardFonts.IsStandardFont(fontProgram)) return new PdfType1Font(fontProgram);
        return CreateFont(File.ReadAllBytes(fontProgram), encoding, strategy);
    }

    public static PdfFont CreateFont(byte[] fontProgram, string encoding = PdfEncodings.IDENTITY_H,
        EmbeddingStrategy strategy = EmbeddingStrategy.PREFER_EMBEDDED, bool subset = true)
    {
        return new PdfType0Font(new TrueTypeFont(fontProgram), subset);
    }

    /// <summary>Creates font number <paramref name="ttcIndex"/> of a TrueType/OpenType collection (.ttc).</summary>
    public static PdfFont CreateTtcFont(byte[] ttc, int ttcIndex, string encoding = PdfEncodings.IDENTITY_H,
        EmbeddingStrategy strategy = EmbeddingStrategy.PREFER_EMBEDDED, bool subset = true) =>
        new PdfType0Font(new TrueTypeFont(ttc, ttcIndex), subset);

    /// <summary>Creates font number <paramref name="ttcIndex"/> of a TrueType/OpenType collection file.</summary>
    public static PdfFont CreateTtcFont(string ttcPath, int ttcIndex, string encoding = PdfEncodings.IDENTITY_H,
        EmbeddingStrategy strategy = EmbeddingStrategy.PREFER_EMBEDDED) =>
        CreateTtcFont(File.ReadAllBytes(ttcPath), ttcIndex, encoding, strategy);

    /// <summary>Registers a font file under an alias for <see cref="CreateRegisteredFont"/>.</summary>
    private static readonly Dictionary<string, string> Registered = new(StringComparer.OrdinalIgnoreCase);
    public static void Register(string path, string? alias = null)
    {
        var ttf = new TrueTypeFont(File.ReadAllBytes(path));
        lock (Registered) // shared by every thread (a web server converting in parallel)
        {
            Registered[alias ?? ttf.PostScriptName] = path;
            Registered[ttf.FamilyName] = Registered.GetValueOrDefault(ttf.FamilyName) ?? path;
        }
    }
    public static PdfFont CreateRegisteredFont(string name)
    {
        string? p;
        lock (Registered) Registered.TryGetValue(name, out p);
        return p != null ? CreateFont(p) : CreateFont(name);
    }
    public static bool IsRegistered(string name) { lock (Registered) return Registered.ContainsKey(name); }
}
