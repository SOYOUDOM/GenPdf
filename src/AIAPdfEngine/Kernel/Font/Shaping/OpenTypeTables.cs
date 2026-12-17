namespace AIAPdfEngine.Kernel.Font.Shaping;

/// <summary>Big-endian reader over a font table.</summary>
internal readonly struct OtReader
{
    public readonly byte[] D;
    public OtReader(byte[] d) => D = d;
    public int U16(int o) => o + 1 < D.Length ? (D[o] << 8) | D[o + 1] : 0;
    public short S16(int o) => (short)U16(o);
    public int U32(int o) => o + 3 < D.Length ? (D[o] << 24) | (D[o + 1] << 16) | (D[o + 2] << 8) | D[o + 3] : 0;
    public string Tag(int o) => o + 3 < D.Length ? System.Text.Encoding.ASCII.GetString(D, o, 4) : "";
}

internal sealed class Coverage
{
    private readonly int[]? _glyphs;                  // format 1 (sorted)
    private readonly (int start, int end, int idx)[]? _ranges; // format 2
    public static readonly Coverage Empty = new(Array.Empty<int>());

    private Coverage(int[] glyphs) => _glyphs = glyphs;
    private Coverage((int, int, int)[] ranges) => _ranges = ranges;

    public static Coverage Parse(OtReader r, int o)
    {
        if (o <= 0) return Empty;
        int fmt = r.U16(o), n = r.U16(o + 2);
        if (fmt == 1) return new Coverage(Enumerable.Range(0, n).Select(i => r.U16(o + 4 + i * 2)).ToArray());
        if (fmt == 2) return new Coverage(Enumerable.Range(0, n).Select(i => (r.U16(o + 4 + i * 6), r.U16(o + 6 + i * 6), r.U16(o + 8 + i * 6))).ToArray());
        return Empty;
    }

    /// <summary>Coverage index of the glyph, or -1.</summary>
    public int Get(int gid)
    {
        if (_glyphs != null)
        {
            int i = Array.BinarySearch(_glyphs, gid);
            return i >= 0 ? i : -1;
        }
        int lo = 0, hi = _ranges!.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var (s, e, idx) = _ranges[mid];
            if (gid < s) hi = mid - 1;
            else if (gid > e) lo = mid + 1;
            else return idx + gid - s;
        }
        return -1;
    }
}

internal sealed class ClassDef
{
    private readonly int _start;
    private readonly int[]? _classes;
    private readonly (int start, int end, int cls)[]? _ranges;
    public static readonly ClassDef Empty = new(0, Array.Empty<int>());

    private ClassDef(int start, int[] classes) { _start = start; _classes = classes; }
    private ClassDef((int, int, int)[] ranges) => _ranges = ranges;

    public static ClassDef Parse(OtReader r, int o)
    {
        if (o <= 0) return Empty;
        int fmt = r.U16(o);
        if (fmt == 1)
        {
            int start = r.U16(o + 2), n = r.U16(o + 4);
            return new ClassDef(start, Enumerable.Range(0, n).Select(i => r.U16(o + 6 + i * 2)).ToArray());
        }
        if (fmt == 2)
        {
            int n = r.U16(o + 2);
            return new ClassDef(Enumerable.Range(0, n).Select(i => (r.U16(o + 4 + i * 6), r.U16(o + 6 + i * 6), r.U16(o + 8 + i * 6))).ToArray());
        }
        return Empty;
    }

    public int Get(int gid)
    {
        if (_classes != null)
        {
            int i = gid - _start;
            return i >= 0 && i < _classes.Length ? _classes[i] : 0;
        }
        int lo = 0, hi = _ranges!.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var (s, e, c) = _ranges[mid];
            if (gid < s) hi = mid - 1;
            else if (gid > e) lo = mid + 1;
            else return c;
        }
        return 0;
    }
}

/// <summary>Glyph definition table: glyph classes, mark attachment classes and mark glyph sets.</summary>
internal sealed class Gdef
{
    public bool HasGlyphClasses;
    private ClassDef _glyphClass = ClassDef.Empty, _markAttach = ClassDef.Empty;
    private readonly List<Coverage> _markSets = new();

    public const int Base = 0x02, Ligature = 0x04, Mark = 0x08;

    public static Gdef Parse(byte[]? data)
    {
        var g = new Gdef();
        if (data == null || data.Length < 12) return g;
        var r = new OtReader(data);
        int minor = r.U16(2);
        int gc = r.U16(4), mac = r.U16(10);
        if (gc != 0) { g._glyphClass = ClassDef.Parse(r, gc); g.HasGlyphClasses = true; }
        if (mac != 0) g._markAttach = ClassDef.Parse(r, mac);
        if (minor >= 2 && data.Length >= 14)
        {
            int ms = r.U16(12);
            if (ms != 0)
            {
                int n = r.U16(ms + 2);
                for (int i = 0; i < n; i++) g._markSets.Add(Coverage.Parse(r, ms + r.U32(ms + 4 + i * 4)));
            }
        }
        return g;
    }

    /// <summary>HarfBuzz style glyph props: class bits + (mark attachment class &lt;&lt; 8).</summary>
    public int GlyphProps(int gid)
    {
        switch (_glyphClass.Get(gid))
        {
            case 1: return Base;
            case 2: return Ligature;
            case 3: return Mark | (_markAttach.Get(gid) << 8);
            default: return 0;
        }
    }

    public bool MarkSetCovers(int set, int gid) => set < _markSets.Count && _markSets[set].Get(gid) >= 0;
}

internal abstract class Subtable { }

internal sealed class Lookup
{
    public int Type;
    public int Flag;
    public int MarkFilteringSet;
    public readonly List<Subtable> Subtables = new();
    /// <summary>Lookup props as used by HarfBuzz: flags | (filtering set &lt;&lt; 16).</summary>
    public int Props => (Flag & 0xFFFF) | (MarkFilteringSet << 16);
}

/// <summary>GSUB or GPOS table: scripts, features and lookups.</summary>
internal sealed class LayoutTable
{
    public readonly bool IsGpos;
    public readonly List<Lookup> Lookups = new();
    private readonly Dictionary<string, (int defaultLangSys, Dictionary<string, int> langSys)> _scripts = new();
    private readonly List<(string tag, int[] lookups)> _features = new();
    private readonly OtReader _r;

    private LayoutTable(byte[] data, bool gpos) { _r = new OtReader(data); IsGpos = gpos; }

    /// <summary>How many context rules and rule entries the table may still produce. Counts in a corrupt table can
    /// multiply to billions of rules (out of memory); real fonts need a small fraction. Exhausted = the table is
    /// treated as invalid and dropped, like a table that fails HarfBuzz's sanitizer.</summary>
    private long _budget = 4_000_000;

    private void Charge(int n)
    {
        if ((_budget -= n + 1) < 0) throw new InvalidDataException("OpenType layout table is too large or corrupt.");
    }

    public static LayoutTable? Parse(byte[]? data, bool gpos)
    {
        if (data == null || data.Length < 10) return null;
        try { return ParseTable(data, gpos); }
        catch (InvalidDataException) { return null; } // corrupt table: no substitutions/positioning (HarfBuzz drops it too)
    }

    private static LayoutTable? ParseTable(byte[] data, bool gpos)
    {
        var t = new LayoutTable(data, gpos);
        var r = t._r;
        int scriptList = r.U16(4), featureList = r.U16(6), lookupList = r.U16(8);
        // scripts
        int sc = r.U16(scriptList);
        for (int i = 0; i < sc; i++)
        {
            string tag = r.Tag(scriptList + 2 + i * 6);
            int so = scriptList + r.U16(scriptList + 6 + i * 6);
            int def = r.U16(so);
            var langs = new Dictionary<string, int>();
            int lc = r.U16(so + 2);
            for (int k = 0; k < lc; k++) langs[r.Tag(so + 4 + k * 6)] = so + r.U16(so + 8 + k * 6);
            t._scripts[tag] = (def == 0 ? 0 : so + def, langs);
        }
        // features
        int fc = r.U16(featureList);
        for (int i = 0; i < fc; i++)
        {
            string tag = r.Tag(featureList + 2 + i * 6);
            int fo = featureList + r.U16(featureList + 6 + i * 6);
            int n = r.U16(fo + 2);
            t._features.Add((tag, Enumerable.Range(0, n).Select(k => r.U16(fo + 4 + k * 2)).ToArray()));
        }
        // lookups
        int lcnt = r.U16(lookupList);
        for (int i = 0; i < lcnt; i++)
        {
            int lo = lookupList + r.U16(lookupList + 2 + i * 2);
            var lk = new Lookup { Type = r.U16(lo), Flag = r.U16(lo + 2) };
            int stc = r.U16(lo + 4);
            if ((lk.Flag & 0x10) != 0) lk.MarkFilteringSet = r.U16(lo + 6 + stc * 2);
            for (int s = 0; s < stc; s++)
            {
                int so = lo + r.U16(lo + 6 + s * 2);
                int type = lk.Type;
                if ((!gpos && type == 7) || (gpos && type == 9))
                {
                    type = r.U16(so + 2);
                    so += r.U32(so + 4);
                    if (s == 0) lk.Type = type;
                }
                var st = gpos ? t.ParseGpos(type, so) : t.ParseGsub(type, so);
                if (st != null) lk.Subtables.Add(st);
            }
            t.Lookups.Add(lk);
        }
        return t;
    }

    public bool HasScript(string tag) => _scripts.ContainsKey(tag);

    /// <summary>Lookup indices for a feature under the given script (default language system).</summary>
    public int[] FeatureLookups(string[] scriptTags, string feature, string? lang = null)
    {
        foreach (var s in scriptTags)
        {
            if (!_scripts.TryGetValue(s, out var script)) continue;
            int ls = lang != null && script.langSys.TryGetValue(lang, out var l) ? l : script.defaultLangSys;
            if (ls == 0) return Array.Empty<int>();
            var result = new SortedSet<int>();
            int req = _r.U16(ls + 2), n = _r.U16(ls + 4);
            var indices = Enumerable.Range(0, n).Select(k => _r.U16(ls + 6 + k * 2)).ToList();
            if (req != 0xFFFF) indices.Add(req);
            foreach (var fi in indices)
                if (fi < _features.Count && _features[fi].tag == feature) foreach (var li in _features[fi].lookups) result.Add(li);
            return result.ToArray();
        }
        return Array.Empty<int>();
    }

    // ---------------------------------------------------------------- GSUB parsing

    private Subtable? ParseGsub(int type, int o)
    {
        var r = _r;
        int fmt = r.U16(o);
        switch (type)
        {
            case 1:
            {
                var cov = Coverage.Parse(r, o + r.U16(o + 2));
                if (fmt == 1) return new SingleSubst { Cov = cov, Delta = r.S16(o + 4) };
                int n = r.U16(o + 4);
                return new SingleSubst { Cov = cov, Subst = Enumerable.Range(0, n).Select(i => r.U16(o + 6 + i * 2)).ToArray() };
            }
            case 2:
            case 3:
            {
                var cov = Coverage.Parse(r, o + r.U16(o + 2));
                int n = r.U16(o + 4);
                var seqs = new int[n][];
                for (int i = 0; i < n; i++)
                {
                    int so = o + r.U16(o + 6 + i * 2);
                    int c = r.U16(so);
                    seqs[i] = Enumerable.Range(0, c).Select(k => r.U16(so + 2 + k * 2)).ToArray();
                }
                return type == 2 ? new MultipleSubst { Cov = cov, Sequences = seqs } : new AlternateSubst { Cov = cov, Alternates = seqs };
            }
            case 4:
            {
                var cov = Coverage.Parse(r, o + r.U16(o + 2));
                int n = r.U16(o + 4);
                var sets = new (int lig, int[] comps)[n][];
                for (int i = 0; i < n; i++)
                {
                    int so = o + r.U16(o + 6 + i * 2);
                    int c = r.U16(so);
                    sets[i] = new (int, int[])[c];
                    for (int k = 0; k < c; k++)
                    {
                        int lo = so + r.U16(so + 2 + k * 2);
                        int cc = r.U16(lo + 2);
                        sets[i][k] = (r.U16(lo), Enumerable.Range(0, Math.Max(0, cc - 1)).Select(x => r.U16(lo + 4 + x * 2)).ToArray());
                    }
                }
                return new LigatureSubst { Cov = cov, Sets = sets };
            }
            case 5: return ParseContext(o, false);
            case 6: return ParseContext(o, true);
            default: return null; // type 8 (reverse chaining) is not used by the supported shapers
        }
    }

    // ---------------------------------------------------------------- GPOS parsing

    internal static int ValueSize(int fmt) => NetCompat.PopCount((uint)(fmt & 0xFF)) * 2;

    private ValueRecord ReadValue(int fmt, int o)
    {
        var v = new ValueRecord();
        int p = o;
        if ((fmt & 1) != 0) { v.XPlacement = _r.S16(p); p += 2; }
        if ((fmt & 2) != 0) { v.YPlacement = _r.S16(p); p += 2; }
        if ((fmt & 4) != 0) { v.XAdvance = _r.S16(p); p += 2; }
        if ((fmt & 8) != 0) { v.YAdvance = _r.S16(p); }
        return v;
    }

    private Anchor? ReadAnchor(int o)
    {
        if (o <= 0) return null;
        return new Anchor(_r.S16(o + 2), _r.S16(o + 4));
    }

    private Subtable? ParseGpos(int type, int o)
    {
        var r = _r;
        int fmt = r.U16(o);
        switch (type)
        {
            case 1:
            {
                var cov = Coverage.Parse(r, o + r.U16(o + 2));
                int vf = r.U16(o + 4);
                if (fmt == 1) return new SinglePos { Cov = cov, Values = new[] { ReadValue(vf, o + 6) }, Shared = true };
                int n = r.U16(o + 6), sz = ValueSize(vf);
                return new SinglePos { Cov = cov, Values = Enumerable.Range(0, n).Select(i => ReadValue(vf, o + 8 + i * sz)).ToArray() };
            }
            case 2:
            {
                var cov = Coverage.Parse(r, o + r.U16(o + 2));
                int vf1 = r.U16(o + 4), vf2 = r.U16(o + 6), s1 = ValueSize(vf1), s2 = ValueSize(vf2);
                var pp = new PairPos { Cov = cov, Format = fmt, HasSecond = vf2 != 0 };
                if (fmt == 1)
                {
                    int n = r.U16(o + 8);
                    pp.Sets = new Dictionary<int, (ValueRecord, ValueRecord)>[n];
                    for (int i = 0; i < n; i++)
                    {
                        int so = o + r.U16(o + 10 + i * 2);
                        int c = r.U16(so);
                        var d = new Dictionary<int, (ValueRecord, ValueRecord)>();
                        for (int k = 0; k < c; k++)
                        {
                            int ro = so + 2 + k * (2 + s1 + s2);
                            d.TryAdd(r.U16(ro), (ReadValue(vf1, ro + 2), ReadValue(vf2, ro + 2 + s1)));
                        }
                        pp.Sets[i] = d;
                    }
                }
                else if (fmt == 2)
                {
                    pp.Cd1 = ClassDef.Parse(r, o + r.U16(o + 8));
                    pp.Cd2 = ClassDef.Parse(r, o + r.U16(o + 10));
                    pp.C1 = r.U16(o + 12); pp.C2 = r.U16(o + 14);
                    pp.Matrix = new (ValueRecord, ValueRecord)[pp.C1, pp.C2];
                    int p = o + 16;
                    for (int a = 0; a < pp.C1; a++)
                        for (int b = 0; b < pp.C2; b++) { pp.Matrix[a, b] = (ReadValue(vf1, p), ReadValue(vf2, p + s1)); p += s1 + s2; }
                }
                return pp;
            }
            case 4:
            case 5:
            case 6:
            {
                var markCov = Coverage.Parse(r, o + r.U16(o + 2));
                var baseCov = Coverage.Parse(r, o + r.U16(o + 4));
                int classCount = r.U16(o + 6);
                int markArray = o + r.U16(o + 8), baseArray = o + r.U16(o + 10);
                var marks = new (int cls, Anchor? a)[r.U16(markArray)];
                for (int i = 0; i < marks.Length; i++)
                    marks[i] = (r.U16(markArray + 2 + i * 4), ReadAnchor(markArray + r.U16(markArray + 4 + i * 4)));
                var mp = new MarkPos { Kind = type, MarkCov = markCov, BaseCov = baseCov, ClassCount = classCount, Marks = marks };
                if (type == 5)
                {
                    int n = r.U16(baseArray);
                    mp.LigAnchors = new Anchor?[n][,];
                    for (int i = 0; i < n; i++)
                    {
                        int la = baseArray + r.U16(baseArray + 2 + i * 2);
                        int comps = r.U16(la);
                        var arr = new Anchor?[comps, classCount];
                        for (int c = 0; c < comps; c++)
                            for (int k = 0; k < classCount; k++)
                            {
                                int off = r.U16(la + 2 + (c * classCount + k) * 2);
                                arr[c, k] = off == 0 ? null : ReadAnchor(la + off);
                            }
                        mp.LigAnchors[i] = arr;
                    }
                }
                else
                {
                    int n = r.U16(baseArray);
                    mp.BaseAnchors = new Anchor?[n, classCount];
                    for (int i = 0; i < n; i++)
                        for (int k = 0; k < classCount; k++)
                        {
                            int off = r.U16(baseArray + 2 + (i * classCount + k) * 2);
                            mp.BaseAnchors[i, k] = off == 0 ? null : ReadAnchor(baseArray + off);
                        }
                }
                return mp;
            }
            case 7: return ParseContext(o, false);
            case 8: return ParseContext(o, true);
            default: return null; // cursive attachment (3) is not needed for Khmer
        }
    }

    // ---------------------------------------------------------------- (chaining) context, shared by GSUB/GPOS

    private ContextSubtable ParseContext(int o, bool chaining)
    {
        var r = _r;
        int fmt = r.U16(o);
        var cs = new ContextSubtable { Format = fmt };
        (int, int)[] Records(int p, int n) { Charge(n); return Enumerable.Range(0, n).Select(i => (r.U16(p + i * 4), r.U16(p + 2 + i * 4))).ToArray(); }
        int[] Arr(int p, int n) { Charge(n); return Enumerable.Range(0, n).Select(i => r.U16(p + i * 2)).ToArray(); }

        if (fmt == 3)
        {
            int p = o + 2;
            var rule = new ContextRule();
            if (chaining)
            {
                int bc = r.U16(p); cs.BtCov = Arr(p + 2, bc).Select(x => Coverage.Parse(r, o + x)).ToArray(); p += 2 + bc * 2;
                int ic = r.U16(p); cs.InCov = Arr(p + 2, ic).Select(x => Coverage.Parse(r, o + x)).ToArray(); p += 2 + ic * 2;
                int lc = r.U16(p); cs.LaCov = Arr(p + 2, lc).Select(x => Coverage.Parse(r, o + x)).ToArray(); p += 2 + lc * 2;
                int sc = r.U16(p); rule.Records = Records(p + 2, sc);
            }
            else
            {
                int ic = r.U16(p), sc = r.U16(p + 2);
                cs.InCov = Arr(p + 4, ic).Select(x => Coverage.Parse(r, o + x)).ToArray();
                cs.BtCov = Array.Empty<Coverage>(); cs.LaCov = Array.Empty<Coverage>();
                rule.Records = Records(p + 4 + ic * 2, sc);
            }
            cs.Rule3 = rule;
            return cs;
        }

        cs.Cov = Coverage.Parse(r, o + r.U16(o + 2));
        int setsAt;
        if (fmt == 2)
        {
            if (chaining)
            {
                cs.BtCd = ClassDef.Parse(r, r.U16(o + 4) == 0 ? 0 : o + r.U16(o + 4));
                cs.InCd = ClassDef.Parse(r, r.U16(o + 6) == 0 ? 0 : o + r.U16(o + 6));
                cs.LaCd = ClassDef.Parse(r, r.U16(o + 8) == 0 ? 0 : o + r.U16(o + 8));
                setsAt = o + 10;
            }
            else
            {
                cs.InCd = ClassDef.Parse(r, o + r.U16(o + 4));
                setsAt = o + 6;
            }
        }
        else setsAt = o + 4;

        int setCount = r.U16(setsAt);
        cs.RuleSets = new ContextRule[setCount][];
        for (int i = 0; i < setCount; i++)
        {
            int so = r.U16(setsAt + 2 + i * 2);
            if (so == 0) { cs.RuleSets[i] = Array.Empty<ContextRule>(); continue; }
            so += o;
            int rc = r.U16(so);
            Charge(rc);
            var rules = new ContextRule[rc];
            for (int k = 0; k < rc; k++)
            {
                int ro = so + r.U16(so + 2 + k * 2);
                var rule = new ContextRule();
                if (chaining)
                {
                    int p = ro;
                    int bc = r.U16(p); rule.Backtrack = Arr(p + 2, bc); p += 2 + bc * 2;
                    int ic = r.U16(p); rule.Input = Arr(p + 2, Math.Max(0, ic - 1)); p += 2 + Math.Max(0, ic - 1) * 2;
                    int lc = r.U16(p); rule.Lookahead = Arr(p + 2, lc); p += 2 + lc * 2;
                    int sc = r.U16(p); rule.Records = Records(p + 2, sc);
                }
                else
                {
                    int ic = r.U16(ro), sc = r.U16(ro + 2);
                    rule.Input = Arr(ro + 4, Math.Max(0, ic - 1));
                    rule.Records = Records(ro + 4 + Math.Max(0, ic - 1) * 2, sc);
                }
                rules[k] = rule;
            }
            cs.RuleSets[i] = rules;
        }
        return cs;
    }
}

// ---------------------------------------------------------------- subtable models

internal sealed class SingleSubst : Subtable
{
    public Coverage Cov = Coverage.Empty;
    public int Delta;
    public int[]? Subst;
}

internal sealed class MultipleSubst : Subtable
{
    public Coverage Cov = Coverage.Empty;
    public int[][] Sequences = Array.Empty<int[]>();
}

internal sealed class AlternateSubst : Subtable
{
    public Coverage Cov = Coverage.Empty;
    public int[][] Alternates = Array.Empty<int[]>();
}

internal sealed class LigatureSubst : Subtable
{
    public Coverage Cov = Coverage.Empty;
    public (int lig, int[] comps)[][] Sets = Array.Empty<(int, int[])[]>();
}

internal sealed class ContextRule
{
    public int[] Backtrack = Array.Empty<int>(), Input = Array.Empty<int>(), Lookahead = Array.Empty<int>();
    public (int seq, int lookup)[] Records = Array.Empty<(int, int)>();
}

internal sealed class ContextSubtable : Subtable
{
    public int Format;
    public Coverage Cov = Coverage.Empty;
    public ClassDef BtCd = ClassDef.Empty, InCd = ClassDef.Empty, LaCd = ClassDef.Empty;
    public ContextRule[][] RuleSets = Array.Empty<ContextRule[]>();
    public Coverage[] BtCov = Array.Empty<Coverage>(), InCov = Array.Empty<Coverage>(), LaCov = Array.Empty<Coverage>();
    public ContextRule? Rule3;
}

internal struct ValueRecord
{
    public short XPlacement, YPlacement, XAdvance, YAdvance;
}

internal sealed record Anchor(int X, int Y);

internal sealed class SinglePos : Subtable
{
    public Coverage Cov = Coverage.Empty;
    public ValueRecord[] Values = Array.Empty<ValueRecord>();
    public bool Shared;
}

internal sealed class PairPos : Subtable
{
    public Coverage Cov = Coverage.Empty;
    public int Format;
    public bool HasSecond;
    public Dictionary<int, (ValueRecord, ValueRecord)>[]? Sets;
    public ClassDef Cd1 = ClassDef.Empty, Cd2 = ClassDef.Empty;
    public int C1, C2;
    public (ValueRecord, ValueRecord)[,]? Matrix;
}

internal sealed class MarkPos : Subtable
{
    public int Kind; // 4 base, 5 ligature, 6 mark
    public Coverage MarkCov = Coverage.Empty, BaseCov = Coverage.Empty;
    public int ClassCount;
    public (int cls, Anchor? a)[] Marks = Array.Empty<(int, Anchor?)>();
    public Anchor?[,]? BaseAnchors;
    public Anchor?[][,]? LigAnchors;
}
