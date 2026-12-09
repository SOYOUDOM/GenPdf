using System.IO.Compression;
using System.Text;

namespace AIAPdfEngine.Kernel.Font;

/// <summary>
/// Converts WOFF 1.0 (zlib tables) and WOFF 2.0 (Brotli, transformed glyf/loca/hmtx) web fonts back into plain
/// TrueType/OpenType (sfnt) data, so they can be parsed, subset and embedded like .ttf/.otf files.
/// </summary>
internal static class WoffDecoder
{
    public static bool IsWoff(byte[] d) => d.Length >= 4 && d[0] == 'w' && d[1] == 'O' && d[2] == 'F' && (d[3] == 'F' || d[3] == '2');

    /// <summary>The sfnt data of a WOFF/WOFF2 font; other data is returned unchanged.</summary>
    public static byte[] ToSfnt(byte[] data)
    {
        if (!IsWoff(data)) return data;
        return data[3] == 'F' ? Woff1(data) : Woff2(data);
    }

    // ===================================================================== WOFF 1.0

    private static byte[] Woff1(byte[] d)
    {
        uint flavor = U32(d, 4);
        int numTables = U16(d, 12);
        var tables = new List<(string tag, byte[] data)>();
        for (int i = 0; i < numTables; i++)
        {
            int e = 44 + i * 20;
            string tag = Encoding.ASCII.GetString(d, e, 4);
            int offset = (int)U32(d, e + 4), compLen = (int)U32(d, e + 8), origLen = (int)U32(d, e + 12);
            if (offset < 0 || compLen < 0 || offset + compLen > d.Length) throw new InvalidDataException("WOFF: table out of range");
            byte[] t;
            if (compLen < origLen)
            {
                // zlib stream: 2-byte header, deflate data, adler32
                using var ms = new MemoryStream(d, offset + 2, compLen - 2);
                using var z = new DeflateStream(ms, CompressionMode.Decompress);
                t = new byte[origLen];
                int read = 0;
                while (read < origLen)
                {
                    int n = z.Read(t, read, origLen - read);
                    if (n <= 0) throw new InvalidDataException("WOFF: truncated table " + tag);
                    read += n;
                }
            }
            else
            {
                t = new byte[origLen];
                Buffer.BlockCopy(d, offset, t, 0, origLen);
            }
            tables.Add((tag, t));
        }
        return BuildSfnt(flavor, tables);
    }

    // ===================================================================== WOFF 2.0

    private static readonly string[] KnownTags =
    {
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG",
        "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC",
        "JSTF", "MATH", "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc",
        "feat", "fmtx", "fvar", "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat",
        "Gloc", "Feat", "Sill",
    };

    private sealed class Entry
    {
        public string Tag = "";
        public int Transform;
        public int OrigLength, Length; // Length: the stored (possibly transformed) length
        public bool Transformed => Tag is "glyf" or "loca" ? Transform != 3 : Transform != 0;
    }

    private static byte[] Woff2(byte[] d)
    {
        uint flavor = U32(d, 4);
        if (flavor == 0x74746366) throw new NotSupportedException("WOFF2 font collections are not supported");
        int numTables = U16(d, 12);
        int compressedLength = (int)U32(d, 20);
        int p = 48;
        var entries = new List<Entry>();
        for (int i = 0; i < numTables; i++)
        {
            int flags = d[p++];
            var e = new Entry { Transform = (flags >> 6) & 3 };
            int tagIndex = flags & 0x3F;
            if (tagIndex == 63) { e.Tag = Encoding.ASCII.GetString(d, p, 4); p += 4; }
            else if (tagIndex < KnownTags.Length) e.Tag = KnownTags[tagIndex];
            else throw new InvalidDataException("WOFF2: bad table tag");
            e.OrigLength = (int)Base128(d, ref p);
            e.Length = e.Transformed ? (int)Base128(d, ref p) : e.OrigLength;
            entries.Add(e);
        }
        var compressed = new byte[compressedLength];
        Buffer.BlockCopy(d, p, compressed, 0, compressedLength);
        var stream = BrotliDecoder.Decompress(compressed);
        var raw = new Dictionary<string, (int offset, Entry e)>(StringComparer.Ordinal);
        int off = 0;
        foreach (var e in entries)
        {
            if (off + e.Length > stream.Length) throw new InvalidDataException("WOFF2: table data out of range");
            raw[e.Tag] = (off, e);
            off += e.Length;
        }
        byte[] Slice(string tag) { var (o, e) = raw[tag]; var t = new byte[e.Length]; Buffer.BlockCopy(stream, o, t, 0, e.Length); return t; }

        var tables = new List<(string tag, byte[] data)>();
        byte[]? glyf = null, loca = null;
        short[]? xMins = null;
        int numGlyphs = 0;
        if (raw.TryGetValue("glyf", out var g) && g.e.Transformed)
        {
            (glyf, loca, xMins, numGlyphs) = ReconstructGlyf(stream, g.offset, g.e.Length, raw.TryGetValue("head", out var hd) ? Slice("head") : null);
        }
        foreach (var e in entries)
        {
            byte[] t;
            if (e.Tag == "glyf" && glyf != null) t = glyf;
            else if (e.Tag == "loca" && loca != null) t = loca;
            else if (e.Tag == "hmtx" && e.Transformed)
            {
                int numHMetrics = raw.TryGetValue("hhea", out _) ? U16(Slice("hhea"), 34) : 0;
                if (numGlyphs == 0 && raw.ContainsKey("maxp")) numGlyphs = U16(Slice("maxp"), 4);
                t = ReconstructHmtx(Slice("hmtx"), numGlyphs, numHMetrics, xMins);
            }
            else if (e.Transformed && e.Tag is not ("glyf" or "loca")) throw new NotSupportedException("WOFF2: unknown transform of " + e.Tag);
            else t = Slice(e.Tag);
            tables.Add((e.Tag, t));
        }
        return BuildSfnt(flavor, tables);
    }

    private static uint Base128(byte[] d, ref int p)
    {
        uint v = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = d[p++];
            if (i == 0 && b == 0x80) throw new InvalidDataException("WOFF2: bad UIntBase128");
            if ((v & 0xFE000000) != 0) throw new InvalidDataException("WOFF2: UIntBase128 overflow");
            v = (v << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) return v;
        }
        throw new InvalidDataException("WOFF2: UIntBase128 too long");
    }

    private sealed class Reader
    {
        private readonly byte[] _d;
        public int Pos;
        private readonly int _end;
        public Reader(byte[] d, int start, int length) { _d = d; Pos = start; _end = start + length; }
        private void Need(int n) { if (Pos + n > _end) throw new InvalidDataException("WOFF2: glyf stream truncated"); }
        public byte U8() { Need(1); return _d[Pos++]; }
        public int U16() { Need(2); int v = (_d[Pos] << 8) | _d[Pos + 1]; Pos += 2; return v; }
        public short S16() => (short)U16();
        public uint U32() { Need(4); uint v = (uint)((_d[Pos] << 24) | (_d[Pos + 1] << 16) | (_d[Pos + 2] << 8) | _d[Pos + 3]); Pos += 4; return v; }
        public int UInt255()
        {
            int code = U8();
            return code switch
            {
                253 => U16(),
                255 => U8() + 253,
                254 => U8() + 506,
                _ => code,
            };
        }
        public void Copy(byte[] dst, int dstPos, int n) { Need(n); Buffer.BlockCopy(_d, Pos, dst, dstPos, n); Pos += n; }
    }

    /// <summary>Rebuilds glyf and loca from the WOFF2 transformed glyf table (WOFF2 spec 5.1–5.3).</summary>
    private static (byte[] glyf, byte[] loca, short[] xMins, int numGlyphs) ReconstructGlyf(byte[] s, int start, int length, byte[]? head)
    {
        var h = new Reader(s, start, length);
        h.U16(); // reserved
        int optionFlags = h.U16();
        int numGlyphs = h.U16();
        int indexFormat = h.U16();
        int nContourSize = (int)h.U32(), nPointsSize = (int)h.U32(), flagSize = (int)h.U32(), glyphSize = (int)h.U32(),
            compositeSize = (int)h.U32(), bboxSize = (int)h.U32(), instrSize = (int)h.U32();
        int at = h.Pos;
        var nContours = new Reader(s, at, nContourSize); at += nContourSize;
        var nPoints = new Reader(s, at, nPointsSize); at += nPointsSize;
        var flags = new Reader(s, at, flagSize); at += flagSize;
        var glyphs = new Reader(s, at, glyphSize); at += glyphSize;
        var composites = new Reader(s, at, compositeSize); at += compositeSize;
        int bitmapLen = ((numGlyphs + 31) >> 5) << 2;
        int bboxBitmapStart = at;
        var bboxes = new Reader(s, at + bitmapLen, bboxSize - bitmapLen); at += bboxSize;
        var instructions = new Reader(s, at, instrSize); at += instrSize;
        int overlapStart = (optionFlags & 1) != 0 ? at : -1;
        bool HasBBox(int i) => (s[bboxBitmapStart + (i >> 3)] & (0x80 >> (i & 7))) != 0;

        var outGlyf = new MemoryStream();
        var offsets = new int[numGlyphs + 1];
        var xMins = new short[numGlyphs];
        var buf = new MemoryStream();
        for (int gi = 0; gi < numGlyphs; gi++)
        {
            offsets[gi] = (int)outGlyf.Length;
            int nc = nContours.S16();
            buf.SetLength(0);
            if (nc == 0)
            {
                if (HasBBox(gi)) throw new InvalidDataException("WOFF2: bbox for an empty glyph");
            }
            else if (nc > 0)
            {
                // simple glyph
                var endPts = new int[nc];
                int total = 0;
                for (int c = 0; c < nc; c++) { total += nPoints.UInt255(); endPts[c] = total - 1; }
                var xs = new int[total];
                var ys = new int[total];
                var on = new bool[total];
                int x = 0, y = 0;
                for (int k = 0; k < total; k++)
                {
                    int f = flags.U8();
                    on[k] = (f & 0x80) == 0;
                    int b = f & 0x7F, dx, dy;
                    if (b < 10) { dx = 0; dy = Sign(b, ((b & 14) << 7) + glyphs.U8()); }
                    else if (b < 20) { dx = Sign(b, (((b - 10) & 14) << 7) + glyphs.U8()); dy = 0; }
                    else if (b < 84)
                    {
                        int b0 = b - 20, b1 = glyphs.U8();
                        dx = Sign(b, 1 + (b0 & 0x30) + (b1 >> 4));
                        dy = Sign(b >> 1, 1 + ((b0 & 0x0C) << 2) + (b1 & 0x0F));
                    }
                    else if (b < 120)
                    {
                        int b0 = b - 84;
                        dx = Sign(b, 1 + ((b0 / 12) << 8) + glyphs.U8());
                        dy = Sign(b >> 1, 1 + (((b0 % 12) >> 2) << 8) + glyphs.U8());
                    }
                    else if (b < 124)
                    {
                        int b1 = glyphs.U8(), b2 = glyphs.U8(), b3 = glyphs.U8();
                        dx = Sign(b, (b1 << 4) + (b2 >> 4));
                        dy = Sign(b >> 1, ((b2 & 0x0F) << 8) + b3);
                    }
                    else
                    {
                        int b1 = glyphs.U8(), b2 = glyphs.U8(), b3 = glyphs.U8(), b4 = glyphs.U8();
                        dx = Sign(b, (b1 << 8) + b2);
                        dy = Sign(b >> 1, (b3 << 8) + b4);
                    }
                    x += dx; y += dy;
                    xs[k] = x; ys[k] = y;
                }
                int instrLen = glyphs.UInt255();
                short xMin, yMin, xMax, yMax;
                if (HasBBox(gi)) { xMin = bboxes.S16(); yMin = bboxes.S16(); xMax = bboxes.S16(); yMax = bboxes.S16(); }
                else if (total == 0) xMin = yMin = xMax = yMax = 0;
                else
                {
                    xMin = (short)xs.Min(); xMax = (short)xs.Max(); yMin = (short)ys.Min(); yMax = (short)ys.Max();
                }
                xMins[gi] = xMin;
                W16(buf, nc); W16(buf, xMin); W16(buf, yMin); W16(buf, xMax); W16(buf, yMax);
                foreach (var e in endPts) W16(buf, e);
                W16(buf, instrLen);
                var ins = new byte[instrLen];
                instructions.Copy(ins, 0, instrLen);
                buf.Write(ins, 0, instrLen);
                bool overlap = overlapStart >= 0 && (s[overlapStart + (gi >> 3)] & (0x80 >> (gi & 7))) != 0;
                // flags, then x and y deltas (short form where possible)
                var fl = new byte[total];
                int px = 0, py = 0;
                for (int k = 0; k < total; k++)
                {
                    int f = on[k] ? 1 : 0;
                    if (k == 0 && overlap) f |= 0x40;
                    int ddx = xs[k] - px, ddy = ys[k] - py;
                    if (ddx == 0) f |= 0x10;
                    else if (ddx >= -255 && ddx <= 255) f |= 0x02 | (ddx > 0 ? 0x10 : 0);
                    if (ddy == 0) f |= 0x20;
                    else if (ddy >= -255 && ddy <= 255) f |= 0x04 | (ddy > 0 ? 0x20 : 0);
                    fl[k] = (byte)f;
                    px = xs[k]; py = ys[k];
                }
                buf.Write(fl, 0, total);
                px = 0;
                for (int k = 0; k < total; k++)
                {
                    int dd = xs[k] - px; px = xs[k];
                    if ((fl[k] & 0x02) != 0) buf.WriteByte((byte)Math.Abs(dd));
                    else if ((fl[k] & 0x10) == 0) W16(buf, dd);
                }
                py = 0;
                for (int k = 0; k < total; k++)
                {
                    int dd = ys[k] - py; py = ys[k];
                    if ((fl[k] & 0x04) != 0) buf.WriteByte((byte)Math.Abs(dd));
                    else if ((fl[k] & 0x20) == 0) W16(buf, dd);
                }
            }
            else
            {
                // composite glyph: components from the composite stream, bbox always explicit
                if (!HasBBox(gi)) throw new InvalidDataException("WOFF2: composite glyph without bbox");
                short xMin = bboxes.S16(), yMin = bboxes.S16(), xMax = bboxes.S16(), yMax = bboxes.S16();
                xMins[gi] = xMin;
                W16(buf, -1); W16(buf, xMin); W16(buf, yMin); W16(buf, xMax); W16(buf, yMax);
                bool haveInstructions = false;
                while (true)
                {
                    int f = composites.U16();
                    int glyph = composites.U16();
                    W16(buf, f); W16(buf, glyph);
                    int argBytes = (f & 0x0001) != 0 ? 4 : 2;
                    if ((f & 0x0008) != 0) argBytes += 2;
                    else if ((f & 0x0040) != 0) argBytes += 4;
                    else if ((f & 0x0080) != 0) argBytes += 8;
                    var a = new byte[argBytes];
                    composites.Copy(a, 0, argBytes);
                    buf.Write(a, 0, argBytes);
                    if ((f & 0x0100) != 0) haveInstructions = true;
                    if ((f & 0x0020) == 0) break;
                }
                if (haveInstructions)
                {
                    int instrLen = glyphs.UInt255();
                    W16(buf, instrLen);
                    var ins = new byte[instrLen];
                    instructions.Copy(ins, 0, instrLen);
                    buf.Write(ins, 0, instrLen);
                }
            }
            if (buf.Length > 0)
            {
                buf.WriteTo(outGlyf);
                while (outGlyf.Length % 4 != 0) outGlyf.WriteByte(0);
            }
        }
        offsets[numGlyphs] = (int)outGlyf.Length;
        // loca in the format of the transformed table (head.indexToLocFormat must agree); long when short does not fit
        bool longFormat = indexFormat != 0 || offsets[numGlyphs] > 0x1FFFE;
        if (head != null && head.Length >= 52 && longFormat != (U16(head, 50) != 0))
            longFormat = U16(head, 50) != 0 || offsets[numGlyphs] > 0x1FFFE;
        var loca = new MemoryStream();
        foreach (var o in offsets)
        {
            if (longFormat) { loca.WriteByte((byte)(o >> 24)); loca.WriteByte((byte)(o >> 16)); loca.WriteByte((byte)(o >> 8)); loca.WriteByte((byte)o); }
            else W16(loca, o / 2);
        }
        return (outGlyf.ToArray(), loca.ToArray(), xMins, numGlyphs);
    }

    private static int Sign(int flag, int v) => (flag & 1) != 0 ? v : -v;

    private static byte[] ReconstructHmtx(byte[] t, int numGlyphs, int numHMetrics, short[]? xMins)
    {
        int flags = t[0];
        int p = 1;
        var adv = new int[numHMetrics];
        for (int i = 0; i < numHMetrics; i++) { adv[i] = U16(t, p); p += 2; }
        var lsb = new int[numGlyphs];
        for (int i = 0; i < numHMetrics; i++)
        {
            if ((flags & 1) == 0) { lsb[i] = (short)U16(t, p); p += 2; }
            else lsb[i] = xMins != null && i < xMins.Length ? xMins[i] : 0;
        }
        for (int i = numHMetrics; i < numGlyphs; i++)
        {
            if ((flags & 2) == 0) { lsb[i] = (short)U16(t, p); p += 2; }
            else lsb[i] = xMins != null && i < xMins.Length ? xMins[i] : 0;
        }
        var ms = new MemoryStream();
        for (int i = 0; i < numHMetrics; i++) { W16(ms, adv[i]); W16(ms, lsb[i]); }
        for (int i = numHMetrics; i < numGlyphs; i++) W16(ms, lsb[i]);
        return ms.ToArray();
    }

    // ===================================================================== sfnt

    private static byte[] BuildSfnt(uint flavor, List<(string tag, byte[] data)> tables)
    {
        tables = tables.OrderBy(t => t.tag, StringComparer.Ordinal).ToList();
        int n = tables.Count;
        int entrySelector = 0;
        while ((1 << (entrySelector + 1)) <= n) entrySelector++;
        int searchRange = (1 << entrySelector) * 16;
        var ms = new MemoryStream();
        W32(ms, flavor);
        W16(ms, n); W16(ms, searchRange); W16(ms, entrySelector); W16(ms, n * 16 - searchRange);
        int offset = 12 + 16 * n;
        foreach (var (tag, data) in tables)
        {
            ms.Write(Encoding.ASCII.GetBytes(tag), 0, 4);
            W32(ms, Checksum(data));
            W32(ms, (uint)offset);
            W32(ms, (uint)data.Length);
            offset += (data.Length + 3) & ~3;
        }
        foreach (var (_, data) in tables)
        {
            ms.Write(data, 0, data.Length);
            while (ms.Length % 4 != 0) ms.WriteByte(0);
        }
        return ms.ToArray();
    }

    private static uint Checksum(byte[] d)
    {
        uint sum = 0;
        for (int i = 0; i < d.Length; i += 4)
        {
            uint v = 0;
            for (int k = 0; k < 4; k++) v = (v << 8) | (i + k < d.Length ? d[i + k] : 0u);
            sum += v;
        }
        return sum;
    }

    private static int U16(byte[] d, int p) => (d[p] << 8) | d[p + 1];
    private static uint U32(byte[] d, int p) => (uint)((d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]);
    private static void W16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    private static void W32(Stream s, uint v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
}
