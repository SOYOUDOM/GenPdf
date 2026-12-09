using System.Text;

namespace AIAPdfEngine.Html;

/// <summary>
/// Index of the fonts installed on the machine, so CSS <c>font-family</c> names find them like in a browser.
/// Only the table directory and the <c>name</c>/<c>OS/2</c>/<c>head</c> tables of each font file are read (once per
/// process, on first use); a font file itself is loaded only when a family asks for it.
/// </summary>
internal static class SystemFonts
{
    internal sealed class Entry
    {
        public string Path = "";
        public int Index;                          // face index inside a .ttc/.otc collection
        public HashSet<string> Families = new();   // lower-case family names: typographic (16), WWS (21), legacy (1), all languages
        public int Weight = 400;
        public int Stretch = 5;                    // OS/2 usWidthClass (5 = normal)
        public bool Italic;
    }

    private static readonly Lazy<Dictionary<string, List<Entry>>> Index = new(Scan, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Installed faces whose family name is <paramref name="family"/> (case-insensitive).</summary>
    public static IReadOnlyList<Entry> Find(string family) =>
        Index.Value.TryGetValue(family.ToLowerInvariant(), out var list) ? list : Array.Empty<Entry>();

    /// <summary>All installed faces (each once), in a stable order.</summary>
    public static IEnumerable<Entry> All() =>
        Index.Value.Values.SelectMany(l => l).Distinct().OrderBy(e => e.Path, StringComparer.Ordinal).ThenBy(e => e.Index);

    private static readonly Dictionary<(string, int), List<(int lo, int hi)>?> Coverage = new();

    /// <summary>Whether the face maps the code point in its cmap (format 4 or 12 Unicode subtable); results are cached.</summary>
    public static bool Covers(Entry e, int cp)
    {
        List<(int lo, int hi)>? ranges;
        lock (Coverage)
        {
            if (!Coverage.TryGetValue((e.Path, e.Index), out ranges))
            {
                try { ranges = ReadCoverage(e.Path, e.Index); } catch (Exception) { ranges = null; }
                Coverage[(e.Path, e.Index)] = ranges;
            }
        }
        if (ranges == null) return false;
        int lo = 0, hi = ranges.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (cp < ranges[mid].lo) hi = mid - 1;
            else if (cp > ranges[mid].hi) lo = mid + 1;
            else return true;
        }
        return false;
    }

    /// <summary>Code point ranges of the best Unicode cmap subtable (glyph 0 excluded for format 4 ranges is ignored: delta mapping).</summary>
    private static List<(int lo, int hi)>? ReadCoverage(string path, int face)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        var head = Read(fs, 0, 12);
        long faceOff = 0;
        if (Encoding.ASCII.GetString(head, 0, 4) == "ttcf") faceOff = U32(Read(fs, 12 + face * 4, 4), 0);
        var dirHead = Read(fs, faceOff, 12);
        int numTables = U16(dirHead, 4);
        var dir = Read(fs, faceOff + 12, numTables * 16);
        long cmapOff = -1; int cmapLen = 0;
        for (int i = 0; i < numTables; i++)
            if (Encoding.ASCII.GetString(dir, i * 16, 4) == "cmap") { cmapOff = U32(dir, i * 16 + 8); cmapLen = (int)Math.Min(U32(dir, i * 16 + 12), 16 << 20); }
        if (cmapOff < 0) return null;
        var cmap = Read(fs, cmapOff, cmapLen);
        int n = U16(cmap, 2);
        int best = -1, bestFormat = 0;
        for (int i = 0; i < n; i++)
        {
            int pid = U16(cmap, 4 + i * 8), eid = U16(cmap, 6 + i * 8);
            int off = (int)U32(cmap, 8 + i * 8);
            if (off + 2 > cmap.Length) continue;
            int format = U16(cmap, off);
            bool unicode = pid == 0 || pid == 3 && (eid == 1 || eid == 10);
            if (!unicode) continue;
            if (format == 12 && bestFormat != 12) { best = off; bestFormat = 12; }
            else if (format == 4 && bestFormat == 0) { best = off; bestFormat = 4; }
        }
        if (best < 0) return null;
        var ranges = new List<(int, int)>();
        if (bestFormat == 12)
        {
            int groups = (int)U32(cmap, best + 12);
            for (int g = 0; g < groups && best + 16 + g * 12 + 12 <= cmap.Length; g++)
                ranges.Add(((int)U32(cmap, best + 16 + g * 12), (int)U32(cmap, best + 20 + g * 12)));
        }
        else
        {
            int segX2 = U16(cmap, best + 6), ends = best + 14, starts = ends + segX2 + 2;
            for (int k = 0; k < segX2 / 2; k++)
            {
                int end = U16(cmap, ends + k * 2), start = U16(cmap, starts + k * 2);
                if (start == 0xFFFF) continue;
                ranges.Add((start, end));
            }
        }
        ranges.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return ranges;
    }

    /// <summary>The usual font folders of Windows (machine and per-user installs), macOS and Linux (fontconfig defaults).</summary>
    internal static IEnumerable<string> Directories()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = new List<string>();
        if (NetCompat.IsWindows)
        {
            dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Fonts));
            dirs.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts"));
        }
        else if (NetCompat.IsMacOS)
        {
            dirs.AddRange(new[] { "/System/Library/Fonts", "/Library/Fonts", System.IO.Path.Combine(home, "Library", "Fonts") });
        }
        else
        {
            dirs.AddRange(new[] { "/usr/share/fonts", "/usr/local/share/fonts", System.IO.Path.Combine(home, ".fonts"), System.IO.Path.Combine(home, ".local", "share", "fonts") });
        }
        return dirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct();
    }

    private static Dictionary<string, List<Entry>> Scan()
    {
        var byFamily = new Dictionary<string, List<Entry>>();
        foreach (var dir in Directories())
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).ToList(); }
            catch (Exception) { continue; }
            foreach (var file in files)
            {
                var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".ttf" or ".otf" or ".ttc" or ".otc")) continue;
                try
                {
                    foreach (var e in ReadFaces(file))
                        foreach (var fam in e.Families)
                        {
                            if (!byFamily.TryGetValue(fam, out var list)) byFamily[fam] = list = new List<Entry>();
                            list.Add(e);
                        }
                }
                catch (Exception) { /* unreadable or not a font */ }
            }
        }
        return byFamily;
    }

    /// <summary>Reads the names, weight and style of every face in a font file without loading the whole file.</summary>
    internal static List<Entry> ReadFaces(string path)
    {
        var result = new List<Entry>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        var head = Read(fs, 0, 12);
        var offsets = new List<long>();
        if (Encoding.ASCII.GetString(head, 0, 4) == "ttcf")
        {
            int n = (int)Math.Min(U32(head, 8), 256);
            var tbl = Read(fs, 12, n * 4);
            for (int i = 0; i < n; i++) offsets.Add(U32(tbl, i * 4));
        }
        else offsets.Add(0);
        for (int face = 0; face < offsets.Count; face++)
        {
            var dirHead = Read(fs, offsets[face], 12);
            uint version = U32(dirHead, 0);
            if (version != 0x00010000 && version != 0x4F54544F && version != 0x74727565) continue;
            int numTables = U16(dirHead, 4);
            var dir = Read(fs, offsets[face] + 12, numTables * 16);
            var tables = new Dictionary<string, (long off, int len)>();
            for (int i = 0; i < numTables; i++)
                tables[Encoding.ASCII.GetString(dir, i * 16, 4)] = (U32(dir, i * 16 + 8), (int)Math.Min(U32(dir, i * 16 + 12), 4 << 20));
            if (!tables.TryGetValue("name", out var nameT)) continue;
            var e = new Entry { Path = path, Index = face };
            var name = Read(fs, nameT.off, nameT.len);
            int count = U16(name, 2), strOff = U16(name, 4);
            for (int i = 0; i < count && 6 + i * 12 + 12 <= name.Length; i++)
            {
                int r = 6 + i * 12;
                int platform = U16(name, r), encoding = U16(name, r + 2), nameId = U16(name, r + 6), len = U16(name, r + 8), off = U16(name, r + 10);
                if (nameId is not (1 or 16 or 21) || strOff + off + len > name.Length) continue;
                string s = platform is 0 or 3 ? Encoding.BigEndianUnicode.GetString(name, strOff + off, len)
                    : platform == 1 && encoding == 0 ? NetCompat.Latin1.GetString(name, strOff + off, len) : "";
                s = s.Trim('\0', ' ');
                if (s.Length > 0) e.Families.Add(s.ToLowerInvariant());
            }
            if (e.Families.Count == 0) continue;
            if (tables.TryGetValue("OS/2", out var os2) && os2.len >= 64)
            {
                var o = Read(fs, os2.off, 64);
                int w = U16(o, 4);
                if (w is >= 1 and <= 1000) e.Weight = w;
                int wc = U16(o, 6);
                if (wc is >= 1 and <= 9) e.Stretch = wc;
                e.Italic = (U16(o, 62) & 0x201) != 0; // ITALIC or OBLIQUE
            }
            else if (tables.TryGetValue("head", out var headT) && headT.len >= 46)
            {
                var h = Read(fs, headT.off, 46);
                int macStyle = U16(h, 44);
                if ((macStyle & 1) != 0) e.Weight = 700;
                e.Italic = (macStyle & 2) != 0;
            }
            result.Add(e);
        }
        return result;
    }

    private static byte[] Read(FileStream fs, long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > fs.Length) throw new InvalidDataException("Truncated font file.");
        var buf = new byte[length];
        fs.Position = offset;
        fs.ReadExactly(buf);
        return buf;
    }

    private static int U16(byte[] d, int o) => (d[o] << 8) | d[o + 1];
    private static uint U32(byte[] d, int o) => (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]);
}
