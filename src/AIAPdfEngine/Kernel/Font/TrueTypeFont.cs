using System.Text;

namespace AIAPdfEngine.Kernel.Font;

/// <summary>Minimal sfnt (TrueType / OpenType-CFF) parser with glyph-preserving subsetting.</summary>
public sealed class TrueTypeFont
{
    public byte[] Data { get; private set; }
    private readonly Dictionary<string, (int offset, int length)> _tables = new();
    private readonly Dictionary<int, int> _cmap = new();
    private ushort[] _advances = Array.Empty<ushort>();

    public int UnitsPerEm { get; private set; } = 1000;
    public int NumGlyphs { get; private set; }
    public int Ascent { get; private set; }      // scaled to 1000
    public int Descent { get; private set; }     // scaled to 1000 (negative)
    /// <summary>Line gap (hhea, or OS/2 typo when USE_TYPO_METRICS is set), scaled to 1000.</summary>
    public int LineGap { get; private set; }
    /// <summary>OS/2 typographic and Windows ascent / descent, scaled to 1000 (descents negative; 0 when absent).</summary>
    internal int TypoAscent, TypoDescent, WinAscent, WinDescent;
    public int CapHeight { get; private set; }
    /// <summary>x-height (OS/2 sxHeight, version 2+; 0 when the font does not say), scaled to 1000.</summary>
    public int XHeight { get; private set; }
    public int[] BBox { get; private set; } = new int[4];
    public float ItalicAngle { get; private set; }
    public bool IsFixedPitch { get; private set; }
    public bool IsCff { get; private set; }
    public int WeightClass { get; private set; } = 400;
    /// <summary>The style bits say italic or oblique (OS/2 fsSelection bit 0 or 9, head macStyle bit 1): what CSS font matching
    /// (browsers) and iText's FontSelector use. The post table's italic angle alone does not make a face italic.</summary>
    public bool StyleItalic { get; private set; }
    /// <summary>OS/2 xAvgCharWidth, scaled to 1000 (0 when absent).</summary>
    internal int AvgCharWidth;
    /// <summary>OS/2 usWidthClass: 1 ultra-condensed .. 5 normal .. 9 ultra-expanded.</summary>
    public int WidthClass { get; private set; } = 5;
    public string PostScriptName { get; private set; } = "Font";
    public string FamilyName { get; private set; } = "";
    public string SubfamilyName { get; private set; } = "";
    /// <summary>Typographic family (name ID 16), e.g. "AIA Everest" for a font whose family name is "AIA Everest Medium"; empty if absent.</summary>
    public string TypographicFamilyName { get; private set; } = "";
    public int FsType { get; private set; }
    private int _indexToLocFormat;

    public TrueTypeFont(byte[] data) : this(data, 0) { }

    /// <summary>Parses a .ttf/.otf/.woff/.woff2 font, or face <paramref name="ttcIndex"/> of a TrueType/OpenType collection (.ttc).</summary>
    public TrueTypeFont(byte[] data, int ttcIndex)
    {
        Data = data; // replaced by the sfnt data in Parse
        try { Parse(data, ttcIndex); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException and not ArgumentOutOfRangeException { ParamName: nameof(ttcIndex) }
                                      or OverflowException or KeyNotFoundException)
        {
            // a table offset or length points outside the file: corrupt or hostile data
            throw new InvalidDataException("Corrupt font file: " + e.Message, e);
        }
    }

    private void Parse(byte[] data, int ttcIndex)
    {
        data = WoffDecoder.ToSfnt(data); // WOFF / WOFF2 web fonts
        int baseOffset = 0;
        if (data.Length > 12 && Encoding.ASCII.GetString(data, 0, 4) == "ttcf")
        {
            int faces = (int)U32(data, 8);
            if (ttcIndex < 0 || ttcIndex >= faces) throw new ArgumentOutOfRangeException(nameof(ttcIndex), $"The collection has {faces} fonts.");
            baseOffset = (int)U32(data, 12 + 4 * ttcIndex);
        }
        Data = data;
        uint version = U32(data, baseOffset);
        if (version != 0x00010000 && version != 0x4F54544F && version != 0x74727565)
            throw new InvalidDataException("Not a TrueType/OpenType font.");
        int numTables = U16(data, baseOffset + 4);
        for (int i = 0; i < numTables; i++)
        {
            int rec = baseOffset + 12 + i * 16;
            string tag = Encoding.ASCII.GetString(data, rec, 4);
            _tables[tag] = CheckedTable(tag, U32(data, rec + 8), U32(data, rec + 12), data.Length);
        }
        if (baseOffset != 0)
        {
            Data = Rebuild(_tables.Keys.ToList(), t => Slice(t));
            _tables.Clear();
            for (int i = 0; i < numTables; i++)
            {
                int rec = 12 + i * 16;
                string tag = Encoding.ASCII.GetString(Data, rec, 4);
                _tables[tag] = CheckedTable(tag, U32(Data, rec + 8), U32(Data, rec + 12), Data.Length);
            }
        }
        IsCff = _tables.ContainsKey("CFF ");
        ParseHead(); ParseHhea(); ParseMaxp(); ParseHmtx(); ParseCmap(); ParsePost(); ParseOs2(); ParseName();
    }

    /// <summary>A table record whose offset lies outside the file is corrupt (OTS, which Chrome runs on every web
    /// font, rejects it); a length running past the end is cut at the end of the file.</summary>
    private static (int offset, int length) CheckedTable(string tag, uint offset, uint length, int fileLength)
    {
        if (offset > (uint)fileLength) throw new InvalidDataException($"Corrupt font file: table '{tag}' lies outside the file.");
        return ((int)offset, (int)Math.Min(length, (uint)fileLength - offset));
    }

    private static int U16(byte[] d, int o) => (d[o] << 8) | d[o + 1];
    private static short S16(byte[] d, int o) => (short)((d[o] << 8) | d[o + 1]);
    private static uint U32(byte[] d, int o) => (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]);
    /// <summary>True when the font file has the table (e.g. "glyf", "fpgm").</summary>
    public bool HasTable(string tag) => _tables.ContainsKey(tag);
    private int Table(string tag) => _tables.TryGetValue(tag, out var t) ? t.offset : -1;
    private byte[] Slice(string tag) { var (o, l) = _tables[tag]; return Data.SubArray(o, Math.Min(l, Data.Length - o)); }
    private int Scale(int v) => (int)Math.Round(v * 1000.0 / UnitsPerEm);

    private void ParseHead()
    {
        int o = Table("head");
        if (o < 0) throw new InvalidDataException("Missing head table.");
        UnitsPerEm = U16(Data, o + 18);
        if (UnitsPerEm == 0) throw new InvalidDataException("Invalid font: unitsPerEm is 0."); // every metric divides by it
        BBox = new[] { Scale(S16(Data, o + 36)), Scale(S16(Data, o + 38)), Scale(S16(Data, o + 40)), Scale(S16(Data, o + 42)) };
        _indexToLocFormat = S16(Data, o + 50);
        if ((U16(Data, o + 44) & 2) != 0) StyleItalic = true;
    }

    private int _numHMetrics;
    private void ParseHhea()
    {
        int o = Table("hhea");
        Ascent = Scale(S16(Data, o + 4));
        Descent = Scale(S16(Data, o + 6));
        LineGap = Scale(S16(Data, o + 8));
        _numHMetrics = U16(Data, o + 34);
    }

    private void ParseMaxp() => NumGlyphs = U16(Data, Table("maxp") + 4);

    private void ParseHmtx()
    {
        int o = Table("hmtx");
        _advances = new ushort[NumGlyphs];
        ushort last = 0;
        for (int g = 0; g < NumGlyphs; g++)
        {
            if (g < _numHMetrics) last = (ushort)U16(Data, o + g * 4);
            _advances[g] = last;
        }
    }

    private void ParsePost()
    {
        int o = Table("post");
        if (o < 0) return;
        ItalicAngle = S16(Data, o + 4) + U16(Data, o + 6) / 65536f;
        IsFixedPitch = U32(Data, o + 12) != 0;
    }

    private void ParseOs2()
    {
        int o = Table("OS/2");
        CapHeight = (int)(Ascent * 0.7);
        if (o < 0) return;
        int version = U16(Data, o);
        AvgCharWidth = Scale(S16(Data, o + 2));
        WeightClass = U16(Data, o + 4);
        if (o + 64 <= Data.Length && (U16(Data, o + 62) & 0x201) != 0) StyleItalic = true;
        int wc = U16(Data, o + 6);
        if (wc is >= 1 and <= 9) WidthClass = wc;
        FsType = U16(Data, o + 8);
        int typoAsc = S16(Data, o + 68), typoDesc = S16(Data, o + 70);
        TypoAscent = Scale(typoAsc); TypoDescent = Scale(typoDesc);
        if (_tables["OS/2"].length >= 78) { WinAscent = Scale(U16(Data, o + 74)); WinDescent = -Scale(U16(Data, o + 76)); }
        if ((U16(Data, o + 62) & 0x80) != 0 && typoAsc != 0) { Ascent = Scale(typoAsc); Descent = Scale(typoDesc); LineGap = Scale(S16(Data, o + 72)); } // USE_TYPO_METRICS
        else if (Ascent == 0 && Descent == 0 && _tables["OS/2"].length >= 78)
        {
            // no hhea metrics: use the Windows ones (what browsers fall back to)
            Ascent = Scale(U16(Data, o + 74)); Descent = -Scale(U16(Data, o + 76)); LineGap = 0;
        }
        if (version >= 2 && _tables["OS/2"].length >= 90) { XHeight = Scale(S16(Data, o + 86)); CapHeight = Scale(S16(Data, o + 88)); }
    }

    private void ParseName()
    {
        int o = Table("name");
        if (o < 0) return;
        int count = U16(Data, o + 2), strOff = o + U16(Data, o + 4);
        for (int i = 0; i < count; i++)
        {
            int r = o + 6 + i * 12;
            int platform = U16(Data, r), nameId = U16(Data, r + 6), len = U16(Data, r + 8), off = U16(Data, r + 10);
            if (nameId != 1 && nameId != 2 && nameId != 6 && nameId != 16) continue;
            string s = platform == 3 || platform == 0
                ? Encoding.BigEndianUnicode.GetString(Data, strOff + off, len)
                : NetCompat.Latin1.GetString(Data, strOff + off, len);
            if (nameId == 6 && (PostScriptName == "Font" || platform == 3)) PostScriptName = new string(s.Where(c => c > 32 && c < 127 && "[](){}<>/%".IndexOf(c) < 0).ToArray());
            if (nameId == 1 && (FamilyName == "" || platform == 3)) FamilyName = s;
            if (nameId == 2 && (SubfamilyName == "" || platform == 3)) SubfamilyName = s;
            if (nameId == 16 && (TypographicFamilyName == "" || platform == 3)) TypographicFamilyName = s;
        }
        if (PostScriptName.Length == 0) PostScriptName = "Font";
    }

    private void ParseCmap()
    {
        int o = Table("cmap");
        if (o < 0) return;
        int n = U16(Data, o + 2);
        int best = -1, bestScore = -1;
        for (int i = 0; i < n; i++)
        {
            int r = o + 4 + i * 8;
            int pid = U16(Data, r), eid = U16(Data, r + 2);
            int sub = o + (int)U32(Data, r + 4);
            int fmt = U16(Data, sub);
            int score = (pid, eid, fmt) switch
            {
                (3, 10, 12) => 5, (0, 4, 12) => 5, (0, 6, 12) => 4, (3, 1, 4) => 3, (0, 3, 4) => 3, (0, _, 4) => 2, (3, 0, 4) => 1, _ => -1
            };
            if (score > bestScore) { bestScore = score; best = sub; }
        }
        if (best < 0) return;
        int format = U16(Data, best);
        if (format == 4)
        {
            int segX2 = U16(Data, best + 6);
            int ends = best + 14, starts = ends + segX2 + 2, deltas = starts + segX2, ranges = deltas + segX2;
            for (int s = 0; s < segX2 / 2; s++)
            {
                int end = U16(Data, ends + s * 2), start = U16(Data, starts + s * 2);
                int delta = S16(Data, deltas + s * 2), rangeOff = U16(Data, ranges + s * 2);
                if (start == 0xFFFF) break;
                for (int c = start; c <= end; c++)
                {
                    int g;
                    if (rangeOff == 0) g = (c + delta) & 0xFFFF;
                    else
                    {
                        int addr = ranges + s * 2 + rangeOff + (c - start) * 2;
                        if (addr + 1 >= Data.Length) continue;
                        g = U16(Data, addr);
                        if (g != 0) g = (g + delta) & 0xFFFF;
                    }
                    if (g != 0 && g < NumGlyphs) _cmap[c] = g;
                }
            }
        }
        else if (format == 12)
        {
            int groups = (int)U32(Data, best + 12);
            for (int i = 0; i < groups; i++)
            {
                int r = best + 16 + i * 12;
                long sc = U32(Data, r), ec = U32(Data, r + 4), sg = U32(Data, r + 8);
                for (long c = sc; c <= ec && c - sc < 0x10000; c++)
                {
                    long g = sg + (c - sc);
                    if (g < NumGlyphs) _cmap[(int)c] = (int)g;
                }
            }
        }
    }

    public int GetGlyph(int codePoint)
    {
        if (_cmap.TryGetValue(codePoint, out var g)) return g;
        if (codePoint == 0xA0 && _cmap.TryGetValue(' ', out g)) return g;
        return 0;
    }

    /// <summary>Advance width scaled to 1/1000 em.</summary>
    public int GetAdvance(int gid) => gid >= 0 && gid < _advances.Length ? Scale(_advances[gid]) : 0;

    public IReadOnlyDictionary<int, int> GetCmap() => _cmap;

    /// <summary>Raw bytes of an sfnt table, or null when absent.</summary>
    public byte[]? GetTableBytes(string tag) => _tables.ContainsKey(tag) ? Slice(tag) : null;

    /// <summary>Advance width in font units.</summary>
    public int GetRawAdvance(int gid) => gid >= 0 && gid < _advances.Length ? _advances[gid] : 0;

    /// <summary>Glyph id for a code point, or 0 when the font has no glyph.</summary>
    public bool HasGlyph(int codePoint) => _cmap.ContainsKey(codePoint);

    private AIAPdfEngine.Kernel.Font.Shaping.ShapingFont? _shaping;
    internal AIAPdfEngine.Kernel.Font.Shaping.ShapingFont ShapingData => _shaping ??= new AIAPdfEngine.Kernel.Font.Shaping.ShapingFont(this);

    // ---- subsetting ----------------------------------------------------------------------------

    /// <summary>
    /// Returns a font program keeping glyph IDs unchanged but emptying the outlines of unused glyphs
    /// (composite glyph components are included automatically).
    /// </summary>
    public byte[] Subset(HashSet<int> usedGlyphs) => Subset(usedGlyphs, 0);

    /// <summary>Subset whose glyph outlines are grown by <paramref name="embolden"/> font units on each side
    /// (synthetic bold, <see cref="GlyphEmbolden"/>); 0 = the original outlines. An emboldened font has no hinting.</summary>
    internal byte[] Subset(HashSet<int> usedGlyphs, double embolden)
    {
        try { return SubsetCore(usedGlyphs, embolden); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Corrupt font file (glyph data outside its table): " + e.Message, e);
        }
    }

    private byte[] SubsetCore(HashSet<int> usedGlyphs, double embolden)
    {
        if (IsCff || Table("glyf") < 0 || Table("loca") < 0) return Data;
        int locaO = Table("loca"), glyfO = Table("glyf");
        var loca = new long[NumGlyphs + 1];
        for (int i = 0; i <= NumGlyphs; i++)
            loca[i] = _indexToLocFormat == 0 ? U16(Data, locaO + i * 2) * 2L : U32(Data, locaO + i * 4);

        var keep = new HashSet<int>(usedGlyphs) { 0 };
        var stack = new Stack<int>(keep);
        while (stack.Count > 0)
        {
            int g = stack.Pop();
            if (g < 0 || g >= NumGlyphs) continue;
            long start = loca[g], end = loca[g + 1];
            if (end <= start) continue;
            int p = glyfO + (int)start;
            if (S16(Data, p) >= 0) continue; // simple glyph
            p += 10;
            while (true)
            {
                int flags = U16(Data, p), comp = U16(Data, p + 2);
                if (keep.Add(comp)) stack.Push(comp);
                p += 4 + ((flags & 1) != 0 ? 4 : 2);
                if ((flags & 8) != 0) p += 2; else if ((flags & 0x40) != 0) p += 4; else if ((flags & 0x80) != 0) p += 8;
                if ((flags & 0x20) == 0) break;
            }
        }

        var glyf = new MemoryStream();
        var newLoca = new byte[(NumGlyphs + 1) * 4];
        for (int g = 0; g < NumGlyphs; g++)
        {
            WriteU32(newLoca, g * 4, (uint)glyf.Length);
            if (!keep.Contains(g)) continue;
            long start = loca[g], end = loca[g + 1];
            if (end > start && glyfO + end <= Data.Length)
            {
                if (embolden > 0)
                {
                    var eg = GlyphEmbolden.Glyph(Data.SubArray(glyfO + (int)start, (int)(end - start)), embolden);
                    glyf.Write(eg, 0, eg.Length);
                }
                else glyf.Write(Data, glyfO + (int)start, (int)(end - start));
                while (glyf.Length % 4 != 0) glyf.WriteByte(0);
            }
        }
        WriteU32(newLoca, NumGlyphs * 4, (uint)glyf.Length);

        var head = Slice("head");
        head[50] = 0; head[51] = 1; // long loca
        head[8] = head[9] = head[10] = head[11] = 0; // checkSumAdjustment
        if (embolden > 0)
        {
            // the font's bounding box grows with the outlines
            int grow = (int)Math.Ceiling(embolden);
            void Put(int pos, int v) { head[pos] = (byte)(v >> 8); head[pos + 1] = (byte)v; }
            Put(36, S16(head, 36) - grow); Put(38, S16(head, 38) - grow); Put(40, S16(head, 40) + grow); Put(42, S16(head, 42) + grow);
        }
        // hinting programs (cvt/fpgm/prep) do not fit emboldened outlines: such a font is drawn unhinted
        var tags = new[] { "head", "hhea", "maxp", "hmtx", "loca", "glyf", "cvt ", "fpgm", "prep", "cmap", "OS/2", "post", "name", "gasp" }
            .Where(t => _tables.ContainsKey(t) && !(embolden > 0 && t is "cvt " or "fpgm" or "prep")).ToList();
        return Rebuild(tags, t => t switch
        {
            "head" => head,
            "loca" => newLoca,
            "glyf" => glyf.ToArray(),
            "post" => TruncatePost(Slice("post")),
            _ => Slice(t)
        });
    }

    private static byte[] TruncatePost(byte[] post)
    {
        // Keep the 32 byte header only (format 3: no glyph names)
        var r = post.Take(32).ToArray();
        if (r.Length < 32) return post;
        r[0] = 0; r[1] = 3; r[2] = 0; r[3] = 0;
        return r;
    }

    private static byte[] Rebuild(List<string> tags, Func<string, byte[]> content)
    {
        tags = tags.OrderBy(t => t, StringComparer.Ordinal).ToList();
        var datas = tags.Select(content).ToList();
        int n = tags.Count;
        int entrySelector = (int)Math.Floor(NetCompat.Log2(n));
        int searchRange = (1 << entrySelector) * 16;
        var ms = new MemoryStream();
        var hdr = new byte[12 + n * 16];
        bool cff = tags.Contains("CFF ");
        WriteU32(hdr, 0, cff ? 0x4F54544Fu : 0x00010000u);
        hdr[4] = (byte)(n >> 8); hdr[5] = (byte)n;
        hdr[6] = (byte)(searchRange >> 8); hdr[7] = (byte)searchRange;
        hdr[8] = (byte)(entrySelector >> 8); hdr[9] = (byte)entrySelector;
        int rangeShift = n * 16 - searchRange;
        hdr[10] = (byte)(rangeShift >> 8); hdr[11] = (byte)rangeShift;
        int offset = hdr.Length;
        for (int i = 0; i < n; i++)
        {
            int r = 12 + i * 16;
            Encoding.ASCII.GetBytes(tags[i]).CopyTo(hdr, r);
            WriteU32(hdr, r + 4, Checksum(datas[i]));
            WriteU32(hdr, r + 8, (uint)offset);
            WriteU32(hdr, r + 12, (uint)datas[i].Length);
            offset += (datas[i].Length + 3) & ~3;
        }
        ms.Write(hdr);
        foreach (var d in datas)
        {
            ms.Write(d);
            for (int p = d.Length; p % 4 != 0; p++) ms.WriteByte(0);
        }
        return ms.ToArray();
    }

    private static uint Checksum(byte[] d)
    {
        uint sum = 0;
        for (int i = 0; i < d.Length; i += 4)
        {
            uint v = 0;
            for (int j = 0; j < 4; j++) v = (v << 8) | (i + j < d.Length ? d[i + j] : 0u);
            sum += v;
        }
        return sum;
    }

    private static void WriteU32(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }
}
