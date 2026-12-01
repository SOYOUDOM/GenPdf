namespace MiniPdf.Kernel.Font.Shaping;

/// <summary>One glyph in the shaping buffer (HarfBuzz hb_glyph_info_t + hb_glyph_position_t).</summary>
public sealed class ShapedGlyph
{
    public int Gid;
    public int Cluster;          // index of the first source char (UTF-16) in the shaped string
    public int Codepoint;        // original Unicode scalar (before substitution)
    public string Source = "";   // characters this glyph represents (for ToUnicode)
    public int XAdvance, YAdvance, XOffset, YOffset; // font units

    internal uint Mask;
    internal int Syllable;
    internal int Category;
    internal int Props;          // Gdef.Base/Ligature/Mark | markAttachClass << 8
    internal int LigId, LigComp;
    internal bool Multiplied, Ligated, DefaultIgnorable;
    internal bool IsZwj => Codepoint == 0x200D;
    internal bool IsZwnj => Codepoint == 0x200C;
    internal int AttachChain, AttachType;

    internal ShapedGlyph Clone() => (ShapedGlyph)MemberwiseClone();
    public override string ToString() => $"g{Gid}@{Cluster} adv={XAdvance} off=({XOffset},{YOffset})";
}

/// <summary>Parsed layout tables of one font (cached per TrueTypeFont).</summary>
internal sealed class ShapingFont
{
    public readonly TrueTypeFont Font;
    public readonly Gdef Gdef;
    public readonly LayoutTable? Gsub, Gpos;

    public ShapingFont(TrueTypeFont font)
    {
        Font = font;
        Gdef = Gdef.Parse(font.GetTableBytes("GDEF"));
        Gsub = LayoutTable.Parse(font.GetTableBytes("GSUB"), false);
        Gpos = LayoutTable.Parse(font.GetTableBytes("GPOS"), true);
    }
}

/// <summary>Applies GSUB/GPOS lookups to a glyph buffer with HarfBuzz-compatible semantics.</summary>
internal sealed class LookupApplier
{
    private readonly ShapingFont _f;
    public readonly List<ShapedGlyph> Buf;
    private uint _mask;
    private int _props;
    private bool _perSyllable;
    private bool _autoZwj = true, _autoZwnj = true;
    private LayoutTable _table = null!;
    private int _nextLigId = 1;
    private int _depth;

    public LookupApplier(ShapingFont f, List<ShapedGlyph> buf) { _f = f; Buf = buf; }

    /// <summary>Debug hook: receives "lookup N: gids" after every lookup that changed the buffer.</summary>
    internal static Action<string>? Trace;

    public const int AttachMark = 1;

    // ------------------------------------------------------------------ glyph properties

    public void SetPropsFromGdef(ShapedGlyph g)
    {
        int keep = 0;
        if (_f.Gdef.HasGlyphClasses) g.Props = _f.Gdef.GlyphProps(g.Gid) | keep;
        else g.Props = IsUnicodeMark(g.Codepoint) ? Gdef.Mark : Gdef.Base;
    }

    private void ReplaceProps(ShapedGlyph g, int classGuess)
    {
        if (_f.Gdef.HasGlyphClasses) g.Props = _f.Gdef.GlyphProps(g.Gid);
        else if (classGuess != 0) g.Props = classGuess;
    }

    internal static bool IsUnicodeMark(int cp)
    {
        if (cp < 0 || cp > 0x10FFFF) return false;
        var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(cp);
        return cat is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark;
    }

    private bool IsMark(ShapedGlyph g) => (g.Props & Gdef.Mark) != 0;

    /// <summary>check_glyph_property: false when the lookup flags ignore this glyph.</summary>
    private bool CheckGlyph(ShapedGlyph g, int props)
    {
        if ((g.Props & props & 0x0E) != 0) return false;
        if ((g.Props & Gdef.Mark) != 0)
        {
            if ((props & 0x10) != 0) return _f.Gdef.MarkSetCovers(props >> 16, g.Gid);
            if ((props & 0xFF00) != 0) return (props & 0xFF00) == (g.Props & 0xFF00);
        }
        return true;
    }

    /// <summary>
    /// HarfBuzz skipping iterator: walks in <paramref name="dir"/> from <paramref name="pos"/>, skipping glyphs ignored by
    /// the lookup flags; default-ignorable glyphs (joiners) are "skip maybe": used when they match, skipped otherwise.
    /// </summary>
    private int Iter(int pos, int dir, int props, uint mask, int syll, Func<int, bool>? pred, bool ignZwnj, bool ignZwj)
    {
        for (int j = pos + dir; j >= 0 && j < Buf.Count; j += dir)
        {
            var g = Buf[j];
            int skip; // 0 no, 1 maybe, 2 yes
            if (!CheckGlyph(g, props)) skip = 2;
            else if (g.DefaultIgnorable && (ignZwnj || !g.IsZwnj) && (ignZwj || !g.IsZwj)) skip = 1;
            else skip = 0;
            if (skip == 2) continue;
            int match; // 0 no, 1 maybe, 2 yes
            if ((g.Mask & mask) == 0 || !MaySyll(g, syll)) match = 0;
            else if (pred == null) match = 1;
            else match = pred(j) ? 2 : 0;
            if (match == 2 || (match == 1 && skip == 0)) return j;
            if (skip == 0) return -1;
        }
        return -1;
    }

    private bool IsGpos => _table.IsGpos;

    private bool MaySyll(ShapedGlyph g, int syll) => syll < 0 || g.Syllable == syll;

    // ------------------------------------------------------------------ driver

    /// <summary>Applies the given lookups (sorted by index) with their masks over the whole buffer.</summary>
    /// <param name="manualJoiners">Lookups of features flagged F_MANUAL_JOINERS (ZWJ/ZWNJ are not skipped automatically).</param>
    public void ApplyStage(LayoutTable table, SortedDictionary<int, uint> lookups, bool perSyllable, ISet<int>? manualJoiners = null)
    {
        _table = table;
        foreach (var (index, mask) in lookups)
        {
            if (index >= table.Lookups.Count) continue;
            var lk = table.Lookups[index];
            _mask = mask; _props = lk.Props; _perSyllable = perSyllable && !table.IsGpos;
            _autoZwj = _autoZwnj = manualJoiners == null || !manualJoiners.Contains(index);
            string? before0 = Trace != null ? string.Join(",", Buf.Select(b => b.Gid)) : null;
            int i = 0;
            while (i < Buf.Count)
            {
                var g = Buf[i];
                if ((g.Mask & mask) != 0 && CheckGlyph(g, lk.Props))
                {
                    int before = Buf.Count;
                    if (ApplyOnce(lk, i, out int next))
                    {
                        // next == i is only legal when the glyph was deleted
                        i = next > i || Buf.Count < before ? next : i + 1;
                        continue;
                    }
                }
                i++;
            }
            if (Trace != null)
            {
                var after = string.Join(",", Buf.Select(b => b.Gid));
                if (after != before0) Trace($"{(table.IsGpos ? "GPOS" : "GSUB")} lookup {index}: {after}");
            }
        }
    }

    /// <summary>Tries each subtable of the lookup at position i; first one that applies wins.</summary>
    private bool ApplyOnce(Lookup lk, int i, out int next)
    {
        foreach (var st in lk.Subtables)
        {
            bool ok = st switch
            {
                SingleSubst s => ApplySingle(s, i, out next),
                MultipleSubst m => ApplyMultiple(m, i, out next),
                AlternateSubst a => ApplyAlternate(a, i, out next),
                LigatureSubst l => ApplyLigature(l, i, out next),
                ContextSubtable c => ApplyContext(c, i, out next),
                SinglePos sp => ApplySinglePos(sp, i, out next),
                PairPos pp => ApplyPair(pp, i, out next),
                MarkPos mp => ApplyMark(mp, i, out next),
                _ => Fail(out next)
            };
            if (ok) return true;
        }
        next = i + 1;
        return false;
    }

    private static bool Fail(out int next) { next = 0; return false; }

    // ------------------------------------------------------------------ GSUB

    private void Replace(int i, int gid)
    {
        var g = Buf[i];
        g.Gid = gid;
        g.DefaultIgnorable = false; // HarfBuzz: substituted glyphs are no longer default-ignorable
        ReplaceProps(g, 0);
    }

    private bool ApplySingle(SingleSubst s, int i, out int next)
    {
        next = i + 1;
        int idx = s.Cov.Get(Buf[i].Gid);
        if (idx < 0) return false;
        int gid = s.Subst != null ? (idx < s.Subst.Length ? s.Subst[idx] : Buf[i].Gid) : (Buf[i].Gid + s.Delta) & 0xFFFF;
        Replace(i, gid);
        return true;
    }

    private bool ApplyAlternate(AlternateSubst a, int i, out int next)
    {
        next = i + 1;
        int idx = a.Cov.Get(Buf[i].Gid);
        if (idx < 0 || idx >= a.Alternates.Length || a.Alternates[idx].Length == 0) return false;
        Replace(i, a.Alternates[idx][0]);
        return true;
    }

    private bool ApplyMultiple(MultipleSubst m, int i, out int next)
    {
        next = i + 1;
        int idx = m.Cov.Get(Buf[i].Gid);
        if (idx < 0 || idx >= m.Sequences.Length) return false;
        var seq = m.Sequences[idx];
        if (seq.Length == 1) { Replace(i, seq[0]); return true; }
        var orig = Buf[i];
        if (seq.Length == 0) { Buf.RemoveAt(i); next = i; return true; }
        int classGuess = (orig.Props & Gdef.Ligature) != 0 ? Gdef.Base : 0;
        var glyphs = new List<ShapedGlyph>();
        for (int k = 0; k < seq.Length; k++)
        {
            var g = orig.Clone();
            g.Gid = seq[k];
            g.DefaultIgnorable = false;
            g.Multiplied = true;
            g.LigId = 0; g.LigComp = k;
            g.Source = k == 0 ? orig.Source : "";
            ReplaceProps(g, classGuess);
            glyphs.Add(g);
        }
        Buf.RemoveAt(i);
        Buf.InsertRange(i, glyphs);
        next = i + seq.Length;
        return true;
    }

    private bool ApplyLigature(LigatureSubst l, int i, out int next)
    {
        next = i + 1;
        int idx = l.Cov.Get(Buf[i].Gid);
        if (idx < 0 || idx >= l.Sets.Length) return false;
        foreach (var (lig, comps) in l.Sets[idx])
        {
            var pos = MatchInput(i, comps.Length + 1, (k, j) => Buf[j].Gid == comps[k - 1], out _);
            if (pos == null) continue;
            Ligate(pos, lig);
            next = i + 1;
            return true;
        }
        return false;
    }

    private void Ligate(List<int> pos, int ligGid)
    {
        var first = Buf[pos[0]];
        bool markLig = pos.All(p => IsMark(Buf[p]));
        int ligId = markLig ? 0 : _nextLigId++;
        var src = new System.Text.StringBuilder();
        int minCluster = first.Cluster;
        foreach (var p in pos) { src.Append(Buf[p].Source); minCluster = Math.Min(minCluster, Buf[p].Cluster); }
        // marks skipped between components belong to the ligature component that precedes them
        for (int k = 0; k + 1 < pos.Count; k++)
            for (int j = pos[k] + 1; j < pos[k + 1]; j++)
            {
                Buf[j].LigId = ligId;
                Buf[j].LigComp = k + 1;
            }
        first.Gid = ligGid;
        first.DefaultIgnorable = false;
        first.Source = src.ToString();
        first.Cluster = minCluster;
        first.LigId = ligId; first.LigComp = 0;
        first.Ligated = true; first.Multiplied = false;
        ReplaceProps(first, Gdef.Ligature);
        for (int k = pos.Count - 1; k >= 1; k--) Buf.RemoveAt(pos[k]);
    }

    // ------------------------------------------------------------------ (chaining) context

    private List<int>? MatchInput(int start, int count, Func<int, int, bool> match, out int end)
    {
        var pos = new List<int> { start };
        int syll = _perSyllable ? Buf[start].Syllable : -1;
        int p = start;
        end = start + 1;
        for (int k = 1; k < count; k++)
        {
            int kk = k;
            int j = Iter(p, +1, _props, _mask, syll, x => match(kk, x), IsGpos, _autoZwj);
            if (j < 0) return null;
            pos.Add(j);
            p = j;
        }
        end = p + 1;
        return pos;
    }

    private bool MatchBacktrack(int start, int count, Func<int, int, bool> match, int syll)
    {
        int p = start;
        for (int k = 0; k < count; k++)
        {
            int kk = k;
            int j = Iter(p, -1, _props, uint.MaxValue, syll, x => match(kk, x), IsGpos || _autoZwnj, true);
            if (j < 0) return false;
            p = j;
        }
        return true;
    }

    private bool MatchLookahead(int last, int count, Func<int, int, bool> match, int syll)
    {
        int p = last;
        for (int k = 0; k < count; k++)
        {
            int kk = k;
            int j = Iter(p, +1, _props, uint.MaxValue, syll, x => match(kk, x), IsGpos || _autoZwnj, true);
            if (j < 0) return false;
            p = j;
        }
        return true;
    }

    private bool ApplyContext(ContextSubtable cs, int i, out int next)
    {
        next = i + 1;
        int gid = Buf[i].Gid;
        int syll = _perSyllable ? Buf[i].Syllable : -1;
        if (cs.Format == 3)
        {
            if (cs.InCov.Length == 0 || cs.InCov[0].Get(gid) < 0) return false;
            var pos = MatchInput(i, cs.InCov.Length, (k, j) => cs.InCov[k].Get(Buf[j].Gid) >= 0, out int end);
            if (pos == null) return false;
            if (!MatchBacktrack(i, cs.BtCov.Length, (k, j) => cs.BtCov[k].Get(Buf[j].Gid) >= 0, syll)) return false;
            if (!MatchLookahead(end - 1, cs.LaCov.Length, (k, j) => cs.LaCov[k].Get(Buf[j].Gid) >= 0, syll)) return false;
            next = ApplyRecords(pos, end, cs.Rule3!.Records);
            return true;
        }
        int ci = cs.Cov.Get(gid);
        if (ci < 0) return false;
        int setIndex = cs.Format == 2 ? cs.InCd.Get(gid) : ci;
        if (setIndex >= cs.RuleSets.Length) return false;
        Func<int, int, bool> inMatch, btMatch, laMatch;
        foreach (var rule in cs.RuleSets[setIndex])
        {
            var r = rule;
            if (cs.Format == 2)
            {
                inMatch = (k, j) => cs.InCd.Get(Buf[j].Gid) == r.Input[k - 1];
                btMatch = (k, j) => cs.BtCd.Get(Buf[j].Gid) == r.Backtrack[k];
                laMatch = (k, j) => cs.LaCd.Get(Buf[j].Gid) == r.Lookahead[k];
            }
            else
            {
                inMatch = (k, j) => Buf[j].Gid == r.Input[k - 1];
                btMatch = (k, j) => Buf[j].Gid == r.Backtrack[k];
                laMatch = (k, j) => Buf[j].Gid == r.Lookahead[k];
            }
            var pos = MatchInput(i, r.Input.Length + 1, inMatch, out int end);
            if (pos == null) continue;
            if (!MatchBacktrack(i, r.Backtrack.Length, btMatch, syll)) continue;
            if (!MatchLookahead(end - 1, r.Lookahead.Length, laMatch, syll)) continue;
            next = ApplyRecords(pos, end, r.Records);
            return true;
        }
        return false;
    }

    /// <summary>Port of HarfBuzz apply_lookup(): applies nested lookups and keeps match positions in sync.</summary>
    private int ApplyRecords(List<int> matchPositions, int end, (int seq, int lookup)[] records)
    {
        var mp = matchPositions;
        int count = mp.Count;
        if (_depth > 6) return end;
        foreach (var (seqIndex, lookupIndex) in records)
        {
            int idx = seqIndex;
            if (idx >= count) continue;
            int origLen = Buf.Count;
            int at = mp[idx];
            if (at >= Buf.Count) break;
            if (lookupIndex >= _table.Lookups.Count) continue;
            var nested = _table.Lookups[lookupIndex];
            int saveProps = _props;
            bool saveSyll = _perSyllable;
            _props = nested.Props;
            _depth++;
            bool applied = ApplyOnce(nested, at, out _);
            _depth--;
            _props = saveProps; _perSyllable = saveSyll;
            if (!applied) continue;

            int delta = Buf.Count - origLen;
            if (delta == 0) continue;
            end += delta;
            if (end < mp[idx]) { delta += mp[idx] - end; end = mp[idx]; }
            int nxt = idx + 1;
            if (delta > 0) { if (delta + count > 64) break; }
            else { delta = Math.Max(delta, nxt - count); nxt -= delta; }
            var arr = new int[Math.Max(count, count + delta) + 1];
            for (int k = 0; k < count; k++) arr[k] = mp[k];
            Array.Copy(arr, nxt, arr, nxt + delta, count - nxt);
            nxt += delta;
            count += delta;
            for (int j = idx + 1; j < nxt; j++) arr[j] = arr[j - 1] + 1;
            for (; nxt < count; nxt++) arr[nxt] += delta;
            mp = arr.Take(count).ToList();
        }
        return end;
    }

    // ------------------------------------------------------------------ GPOS

    private static void ApplyValue(ShapedGlyph g, ValueRecord v)
    {
        g.XOffset += v.XPlacement;
        g.YOffset += v.YPlacement;
        g.XAdvance += v.XAdvance;
    }

    private bool ApplySinglePos(SinglePos s, int i, out int next)
    {
        next = i + 1;
        int idx = s.Cov.Get(Buf[i].Gid);
        if (idx < 0) return false;
        ApplyValue(Buf[i], s.Shared ? s.Values[0] : idx < s.Values.Length ? s.Values[idx] : default);
        return true;
    }

    private bool ApplyPair(PairPos p, int i, out int next)
    {
        next = i + 1;
        int idx = p.Cov.Get(Buf[i].Gid);
        if (idx < 0) return false;
        int j = Iter(i, +1, _props, _mask, -1, null, true, _autoZwj);
        if (j < 0) return false;
        (ValueRecord a, ValueRecord b) v;
        if (p.Format == 1)
        {
            if (p.Sets == null || idx >= p.Sets.Length || !p.Sets[idx].TryGetValue(Buf[j].Gid, out v)) return false;
        }
        else
        {
            int c1 = p.Cd1.Get(Buf[i].Gid), c2 = p.Cd2.Get(Buf[j].Gid);
            if (c1 >= p.C1 || c2 >= p.C2) return false;
            v = p.Matrix![c1, c2];
        }
        ApplyValue(Buf[i], v.a);
        ApplyValue(Buf[j], v.b);
        next = p.HasSecond ? j + 1 : j;
        return true;
    }

    /// <summary>HarfBuzz MarkBasePos::accept – only attach to the first glyph of a MultipleSubst sequence.</summary>
    private bool Accept(int idx)
    {
        var g = Buf[idx];
        if (!g.Multiplied || g.LigComp == 0 || idx == 0) return true;
        var p = Buf[idx - 1];
        return IsMark(p) || !p.Multiplied || g.LigId != p.LigId || g.LigComp != p.LigComp + 1;
    }

    private bool ApplyMark(MarkPos m, int i, out int next)
    {
        next = i + 1;
        var cur = Buf[i];
        int markIndex = m.MarkCov.Get(cur.Gid);
        if (markIndex < 0 || markIndex >= m.Marks.Length) return false;
        int target;
        if (m.Kind == 6)
        {
            target = Iter(i, -1, _props & ~0x0E, _mask, -1, null, true, _autoZwj);
            if (target < 0 || !IsMark(Buf[target])) return false;
            var prev = Buf[target];
            bool good;
            if (cur.LigId == prev.LigId) good = cur.LigId == 0 || cur.LigComp == prev.LigComp;
            else good = (cur.LigId > 0 && cur.LigComp == 0) || (prev.LigId > 0 && prev.LigComp == 0);
            if (!good) return false;
        }
        else
        {
            target = -1;
            for (int j = i - 1; j >= 0; j--)
            {
                var g = Buf[j];
                if (!CheckGlyph(g, 0x08)) continue;          // skip marks
                if (g.DefaultIgnorable && (!g.IsZwj || _autoZwj)) continue; // joiners: ZWNJ always skipped in GPOS, ZWJ unless manual
                if ((g.Mask & _mask) == 0) continue;
                if (m.Kind == 4 && !Accept(j) && m.BaseCov.Get(g.Gid) < 0) continue;
                target = j;
                break;
            }
            if (target < 0) return false;
        }
        int baseIndex = m.BaseCov.Get(Buf[target].Gid);
        if (baseIndex < 0) return false;
        var (cls, markAnchor) = m.Marks[markIndex];
        if (markAnchor == null || cls >= m.ClassCount) return false;
        Anchor? baseAnchor;
        if (m.Kind == 5)
        {
            if (m.LigAnchors == null || baseIndex >= m.LigAnchors.Length) return false;
            var arr = m.LigAnchors[baseIndex];
            int comps = arr.GetLength(0);
            if (comps == 0) return false;
            var lig = Buf[target];
            int comp = lig.LigId != 0 && lig.LigId == cur.LigId && cur.LigComp > 0 ? Math.Min(comps, cur.LigComp) - 1 : comps - 1;
            baseAnchor = arr[comp, cls];
        }
        else
        {
            if (m.BaseAnchors == null || baseIndex >= m.BaseAnchors.GetLength(0)) return false;
            baseAnchor = m.BaseAnchors[baseIndex, cls];
        }
        if (baseAnchor == null) return false;
        cur.XOffset = baseAnchor.X - markAnchor.X;
        cur.YOffset = baseAnchor.Y - markAnchor.Y;
        cur.AttachType = AttachMark;
        cur.AttachChain = target - i;
        next = i + 1;
        return true;
    }

    /// <summary>propagate_attachment_offsets: makes mark offsets relative to the pen position of the mark itself.</summary>
    public void PropagateAttachments()
    {
        for (int i = 0; i < Buf.Count; i++) Propagate(i, 0);
    }

    private void Propagate(int i, int depth)
    {
        var g = Buf[i];
        int chain = g.AttachChain;
        if (chain == 0 || depth > 32) return;
        g.AttachChain = 0;
        int j = i + chain;
        if (j < 0 || j >= Buf.Count) return;
        Propagate(j, depth + 1);
        if (g.AttachType == AttachMark)
        {
            var p = Buf[j];
            g.XOffset += p.XOffset;
            g.YOffset += p.YOffset;
            if (j < i)
                for (int k = j; k < i; k++) { g.XOffset -= Buf[k].XAdvance; g.YOffset -= Buf[k].YAdvance; }
            else
                for (int k = i + 1; k <= j; k++) { g.XOffset += Buf[k].XAdvance; g.YOffset += Buf[k].YAdvance; }
        }
    }

    public int NextLigatureId() => _nextLigId++;
}
