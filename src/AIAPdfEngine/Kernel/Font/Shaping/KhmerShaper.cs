namespace AIAPdfEngine.Kernel.Font.Shaping;

/// <summary>
/// Khmer shaping model (port of HarfBuzz hb-ot-shaper-khmer): split-vowel decomposition, syllable
/// segmentation, dotted-circle insertion, Coeng+Ro / pre-base vowel reordering and the Khmer feature stages.
/// </summary>
internal static class KhmerShaper
{
    // Categories (same values as HarfBuzz's Khmer machine).
    internal const int Other = 0, C = 1, V = 2, ZWNJ = 5, ZWJ = 6, Placeholder = 10, DottedCircle = 11, Coeng = 14, Ra = 15,
        VAbv = 20, VBlw = 21, VPre = 22, VPst = 23, Robatic = 25, Xgroup = 26, Ygroup = 27;

    internal const int SylConsonant = 1, SylBroken = 2, SylOther = 3;

    // Feature masks
    private const uint Global = 1, Pref = 2, Blwf = 4, Abvf = 8, Pstf = 16, Cfar = 32;

    public static bool IsKhmer(int cp) => (cp >= 0x1780 && cp <= 0x17FF) || (cp >= 0x19E0 && cp <= 0x19FF);

    public static int Category(int u)
    {
        if (u >= 0x1780 && u <= 0x17A2) return u == 0x179A ? Ra : C;
        if (u >= 0x17A3 && u <= 0x17B3) return V;
        switch (u)
        {
            case 0x17B4: case 0x17B5: return Other; // inherent vowels: default ignorable
            case 0x17B6: return VPst;
            case 0x17B7: case 0x17B8: case 0x17B9: case 0x17BA: return VAbv;
            case 0x17BB: case 0x17BC: case 0x17BD: return VBlw;
            case 0x17BE: return VAbv;
            case 0x17BF: case 0x17C0: return VPst;
            case 0x17C1: case 0x17C2: case 0x17C3: return VPre;
            case 0x17C4: case 0x17C5: return VPst;
            case 0x17C6: return Xgroup;
            case 0x17C7: case 0x17C8: return Ygroup;
            case 0x17C9: case 0x17CA: case 0x17CC: return Robatic;
            case 0x17CB: case 0x17CD: case 0x17CE: case 0x17CF: case 0x17D0: case 0x17D1: return Xgroup;
            case 0x17D3: case 0x17DD: return Ygroup;
            case 0x17D9: return Placeholder;
            case 0x17D2: return Coeng;
            case 0x200C: return ZWNJ;
            case 0x200D: return ZWJ;
            case 0x25CC: return DottedCircle;
            case 0x00A0: case 0x00D7: case 0x2012: case 0x2013: case 0x2014: case 0x2015: case 0x2022:
            case 0x25FB: case 0x25FC: case 0x25FD: case 0x25FE:
                return Placeholder;
        }
        return Other;
    }

    // ------------------------------------------------------------------ syllables (Ragel grammar, hand written)

    private static bool IsC(int c) => c == C || c == Ra || c == V;
    private static bool IsJoiner(int c) => c == ZWJ || c == ZWNJ;

    private static int Cn(int[] cat, int p)
    {
        if (p >= cat.Length || !IsC(cat[p])) return -1;
        p++;
        if (p + 1 < cat.Length && IsJoiner(cat[p]) && cat[p + 1] == Robatic) return p + 2;
        if (p < cat.Length && cat[p] == Robatic) return p + 1;
        return p;
    }

    private static int At(int[] cat, int p) => p < cat.Length ? cat[p] : -1;

    private static int XGroup(int[] cat, int p)
    {
        while (true)
        {
            int q = p;
            while (IsJoiner(At(cat, q))) q++;
            if (At(cat, q) == Xgroup) { p = q + 1; continue; }
            return p;
        }
    }

    private static int Matra(int[] cat, int p)
    {
        if (At(cat, p) == VPre) p++;
        p = XGroup(cat, p);
        if (At(cat, p) == VBlw) p++;
        p = XGroup(cat, p);
        int q = p;
        if (IsJoiner(At(cat, q))) q++;
        if (At(cat, q) == VAbv) p = q + 1;
        p = XGroup(cat, p);
        if (At(cat, p) == VPst) p++;
        return p;
    }

    private static int Tail(int[] cat, int p)
    {
        p = XGroup(cat, p);
        p = Matra(cat, p);
        p = XGroup(cat, p);
        if (At(cat, p) == Coeng && IsC(At(cat, p + 1))) p += 2;
        while (At(cat, p) == Ygroup) p++;
        return p;
    }

    // Verified against HarfBuzz: a broken cluster may start with one robatic sign.
    private static int Broken(int[] cat, int p)
    {
        if (At(cat, p) == Robatic) p++;
        while (At(cat, p) == Coeng)
        {
            int q = Cn(cat, p + 1);
            if (q < 0) break;
            p = q;
        }
        int alt1 = At(cat, p) == Coeng ? p + 1 : p;
        int alt2 = Tail(cat, p);
        return Math.Max(alt1, alt2);
    }

    /// <summary>Splits the category string into syllables: (start, end, type).</summary>
    public static List<(int start, int end, int type)> FindSyllables(int[] cat)
    {
        var res = new List<(int, int, int)>();
        int p = 0;
        while (p < cat.Length)
        {
            // longest match wins; ties prefer consonant syllable, then broken cluster, then 'other'
            int best = p + 1, type = SylOther;
            int be = Broken(cat, p);
            if (be > p && be >= best) { best = be; type = SylBroken; }
            int b = Cn(cat, p);
            if (b < 0 && (At(cat, p) == Placeholder || At(cat, p) == DottedCircle)) b = p + 1;
            if (b >= 0)
            {
                int e = Broken(cat, b);
                if (e >= best) { best = e; type = SylConsonant; }
            }
            res.Add((p, best, type));
            p = best;
        }
        return res;
    }

    /// <summary>
    /// For each UTF-16 index: true when a line may break before it because a new Khmer syllable starts there
    /// (inside a run of Khmer letters). Returns null when the text has no Khmer.
    /// </summary>
    public static bool[]? SyllableBreakOpportunities(string text)
    {
        bool any = false;
        foreach (var ch in text) if (IsKhmer(ch)) { any = true; break; }
        if (!any) return null;
        var cats = new int[text.Length];
        for (int i = 0; i < text.Length; i++) cats[i] = Category(text[i]);
        var res = new bool[text.Length];
        foreach (var (start, _, type) in FindSyllables(cats))
        {
            if (start == 0 || type == SylOther) continue;
            // only between two Khmer letters/syllables, never before signs
            if (IsKhmer(text[start]) && IsKhmer(text[start - 1]) && (cats[start] == C || cats[start] == Ra || cats[start] == V)) res[start] = true;
        }
        return res;
    }

    // ------------------------------------------------------------------ shaping

    private static readonly string[] Stage1 = { "locl", "ccmp", "pref", "blwf", "abvf", "pstf", "cfar" };
    // HarfBuzz override_features_khmer: clig forced on, liga disabled.
    private static readonly string[] Stage2 = { "pres", "abvs", "blws", "psts", "rlig", "calt", "clig", "rclt" };
    private static readonly string[] ManualJoinerFeatures = { "pref", "blwf", "abvf", "pstf", "cfar", "pres", "abvs", "blws", "psts" };
    private static readonly string[] GposManualJoinerFeatures = { "mark", "mkmk" };
    private static readonly string[] GposFeatures = { "abvm", "blwm", "mark", "mkmk", "curs", "dist", "kern" };
    private static readonly string[] Scripts = { "khmr", "DFLT", "dflt", "latn" };

    private static uint MaskOf(string f) => f switch
    {
        "pref" => Pref, "blwf" => Blwf, "abvf" => Abvf, "pstf" => Pstf, "cfar" => Cfar, _ => Global
    };

    /// <summary>Shapes a run of Khmer text (may contain spaces/digits) starting at <paramref name="clusterBase"/>.</summary>
    public static List<ShapedGlyph> Shape(ShapingFont sf, string text, int clusterBase)
    {
        var font = sf.Font;
        var buf = new List<ShapedGlyph>();
        // 1. code points + split vowel decomposition (U+17BE..17C5 -> U+17C1 + vowel)
        for (int i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            int len = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { cp = char.ConvertToUtf32(text[i], text[i + 1]); len = 2; }
            string src = text.Substring(i, len);
            if (cp is 0x17BE or 0x17BF or 0x17C0 or 0x17C4 or 0x17C5 && font.HasGlyph(0x17C1) && font.HasGlyph(cp))
            {
                buf.Add(new ShapedGlyph { Codepoint = 0x17C1, Cluster = clusterBase + i, Source = "" });
                buf.Add(new ShapedGlyph { Codepoint = cp, Cluster = clusterBase + i, Source = src });
            }
            else buf.Add(new ShapedGlyph { Codepoint = cp, Cluster = clusterBase + i, Source = src });
            i += len - 1;
        }

        // 2. categories & syllables
        var cats = buf.Select(g => Category(g.Codepoint)).ToArray();
        var sylls = FindSyllables(cats);
        var withSyll = new List<ShapedGlyph>(buf.Count + 4);
        var types = new List<int>();
        int serial = 0;
        bool hasDotted = font.HasGlyph(0x25CC);
        foreach (var (s, e, type) in sylls)
        {
            serial++;
            if (type == SylBroken && hasDotted)
            {
                withSyll.Add(new ShapedGlyph { Codepoint = 0x25CC, Cluster = buf[s].Cluster, Category = DottedCircle, Syllable = serial, Source = "" });
                types.Add(type);
            }
            for (int k = s; k < e; k++)
            {
                buf[k].Category = cats[k];
                buf[k].Syllable = serial;
                withSyll.Add(buf[k]);
                types.Add(type);
            }
        }
        buf = withSyll;

        // 3. glyph mapping & properties
        var applier = new LookupApplier(sf, buf);
        foreach (var g in buf)
        {
            g.Gid = font.GetGlyph(g.Codepoint);
            g.Mask = Global;
            g.DefaultIgnorable = TextShaper.IsDefaultIgnorable(g.Codepoint);
            g.XAdvance = font.GetRawAdvance(g.Gid);
            applier.SetPropsFromGdef(g);
        }

        // 4. reorder consonant syllables / broken clusters, set masks
        int idx = 0;
        while (idx < buf.Count)
        {
            int end = idx + 1;
            while (end < buf.Count && buf[end].Syllable == buf[idx].Syllable) end++;
            int t = types[idx];
            if (t == SylConsonant || t == SylBroken) Reorder(buf, idx, end);
            idx = end;
        }

        // 5. GSUB
        if (sf.Gsub != null)
        {
            var manual = Lookups(sf.Gsub, ManualJoinerFeatures);
            applier.ApplyStage(sf.Gsub, Collect(sf.Gsub, Stage1), perSyllable: true, manual);
            applier.ApplyStage(sf.Gsub, Collect(sf.Gsub, Stage2), perSyllable: false, manual);
        }

        // 6. GPOS
        foreach (var g in buf) { g.XAdvance = font.GetRawAdvance(g.Gid); g.YAdvance = 0; g.XOffset = g.YOffset = 0; g.Mask |= Global; }
        if (sf.Gpos != null)
        {
            applier.ApplyStage(sf.Gpos, Collect(sf.Gpos, GposFeatures), perSyllable: false, Lookups(sf.Gpos, GposManualJoinerFeatures));
            applier.PropagateAttachments();
        }

        // 7. hide default ignorables (ZWJ, ZWNJ, ZWSP...)
        TextShaper.HideDefaultIgnorables(font, buf);
        return buf;
    }

    private static HashSet<int> Lookups(LayoutTable t, string[] features) =>
        features.SelectMany(f => t.FeatureLookups(Scripts, f)).ToHashSet();

    private static SortedDictionary<int, uint> Collect(LayoutTable t, string[] features)
    {
        var d = new SortedDictionary<int, uint>();
        foreach (var f in features)
            foreach (var li in t.FeatureLookups(Scripts, f))
                d[li] = d.TryGetValue(li, out var m) ? m | MaskOf(f) : MaskOf(f);
        return d;
    }

    /// <summary>reorder_consonant_syllable from HarfBuzz.</summary>
    private static void Reorder(List<ShapedGlyph> info, int start, int end)
    {
        for (int i = start + 1; i < end; i++) info[i].Mask |= Blwf | Abvf | Pstf;
        int numCoengs = 0;
        for (int i = start + 1; i < end; i++)
        {
            if (info[i].Category == Coeng && numCoengs <= 2 && i + 1 < end)
            {
                numCoengs++;
                if (info[i + 1].Category == Ra)
                {
                    info[i].Mask |= Pref;
                    info[i + 1].Mask |= Pref;
                    MergeClusters(info, start, i + 2);
                    var t0 = info[i];
                    var t1 = info[i + 1];
                    for (int k = i - 1; k >= start; k--) info[k + 2] = info[k];
                    info[start] = t0;
                    info[start + 1] = t1;
                    for (int j = i + 2; j < end; j++) info[j].Mask |= Cfar;
                    numCoengs = 2;
                }
            }
            else if (info[i].Category == VPre)
            {
                MergeClusters(info, start, i + 1);
                var t = info[i];
                for (int k = i - 1; k >= start; k--) info[k + 1] = info[k];
                info[start] = t;
            }
        }
    }

    private static void MergeClusters(List<ShapedGlyph> info, int start, int end)
    {
        int min = int.MaxValue;
        for (int k = start; k < end; k++) min = Math.Min(min, info[k].Cluster);
        for (int k = start; k < end; k++) info[k].Cluster = min;
    }
}

/// <summary>Entry point: splits text into script runs and shapes the Khmer runs with OpenType layout.</summary>
public static class TextShaper
{
    /// <summary>True when the text contains characters that need complex shaping (currently Khmer).</summary>
    public static bool NeedsShaping(string text)
    {
        foreach (var ch in text) if (KhmerShaper.IsKhmer(ch)) return true;
        return false;
    }

    internal static bool IsDefaultIgnorable(int u) =>
        u == 0x00AD || u == 0x034F || u == 0x061C || (u >= 0x115F && u <= 0x1160) || (u >= 0x17B4 && u <= 0x17B5) ||
        (u >= 0x180B && u <= 0x180E) || (u >= 0x200B && u <= 0x200F) || (u >= 0x202A && u <= 0x202E) || (u >= 0x2060 && u <= 0x206F) ||
        u == 0x3164 || (u >= 0xFE00 && u <= 0xFE0F) || u == 0xFEFF || u == 0xFFA0 || (u >= 0xE0000 && u <= 0xE0FFF);

    internal static void HideDefaultIgnorables(TrueTypeFont font, List<ShapedGlyph> buf)
    {
        int space = font.GetGlyph(' ');
        for (int i = buf.Count - 1; i >= 0; i--)
        {
            if (!buf[i].DefaultIgnorable) continue;
            if (space != 0) { buf[i].Gid = space; buf[i].XAdvance = 0; buf[i].YAdvance = 0; }
            else buf.RemoveAt(i);
        }
    }

    private static bool IsCommon(int cp) =>
        cp < 0x80 && !char.IsLetter((char)cp) || cp == 0xA0 || (cp >= 0x2000 && cp <= 0x206F) || cp == 0x25CC || cp == 0x3000;

    /// <summary>
    /// Shapes <paramref name="text"/> with <paramref name="font"/>. Khmer runs (including neighbouring spaces,
    /// digits and punctuation) go through the Khmer OpenType shaper; other text is mapped glyph by glyph.
    /// Positions are in font units.
    /// </summary>
    public static List<ShapedGlyph> Shape(TrueTypeFont font, string text)
    {
        var result = new List<ShapedGlyph>();
        // script itemisation: common characters join the surrounding run
        var isKhmer = new bool[text.Length];
        int? lastScript = null;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            if (KhmerShaper.IsKhmer(cp)) { isKhmer[i] = true; lastScript = 1; }
            else if (IsCommon(cp) || char.IsLowSurrogate(text[i])) isKhmer[i] = lastScript == 1;
            else { isKhmer[i] = false; lastScript = 0; }
        }
        // leading common characters take the script of the first strong character
        int firstStrong = Array.FindIndex(text.ToCharArray(), ch => !IsCommon(ch));
        if (firstStrong > 0) for (int i = 0; i < firstStrong; i++) isKhmer[i] = isKhmer[firstStrong];

        int start = 0;
        while (start < text.Length)
        {
            int end = start + 1;
            while (end < text.Length && isKhmer[end] == isKhmer[start]) end++;
            string run = text.Substring(start, end - start);
            if (isKhmer[start]) result.AddRange(KhmerShaper.Shape(font.ShapingData, run, start));
            else result.AddRange(Simple(font, run, start));
            start = end;
        }
        return result;
    }

    private static List<ShapedGlyph> Simple(TrueTypeFont font, string text, int clusterBase)
    {
        var list = new List<ShapedGlyph>();
        for (int i = 0; i < text.Length; i++)
        {
            int cp = text[i], len = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { cp = char.ConvertToUtf32(text[i], text[i + 1]); len = 2; }
            int gid = font.GetGlyph(cp == '\t' ? ' ' : cp);
            list.Add(new ShapedGlyph { Gid = gid, Codepoint = cp, Cluster = clusterBase + i, Source = text.Substring(i, len), XAdvance = font.GetRawAdvance(gid), DefaultIgnorable = IsDefaultIgnorable(cp) });
            i += len - 1;
        }
        HideDefaultIgnorables(font, list);
        return list;
    }
}
