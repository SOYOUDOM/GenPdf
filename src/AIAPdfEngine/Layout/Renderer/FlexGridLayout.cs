using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Layout.Renderer;

/// <summary>CSS flexbox (Flexible Box Layout 1, simplified) and grid (Grid Layout 1, simplified) layout.</summary>
internal static partial class LayoutEngine
{
    // ================================================================ shared helpers

    private static (float l, float r, float t, float b) Margins(Ctx ic) =>
        (ic.OwnF(Property.MARGIN_LEFT), ic.OwnF(Property.MARGIN_RIGHT), ic.OwnF(Property.MARGIN_TOP), ic.OwnF(Property.MARGIN_BOTTOM));

    /// <summary>Lays out an item at x with the given outer (margin box) width, optionally stretched to an outer height.</summary>
    private static List<LItem> LayoutItem(IBlockElement el, Ctx c, float x, float outerW, float? stretchOuterH = null, bool mainSize = false)
    {
        // a flex item's width is its resolved main size, not its own (percentage) width again
        if (mainSize && el is not Image && el.GetOwnProperty(Property.WIDTH) is { } w)
        {
            el.DeleteOwnProperty(Property.WIDTH);
            try { return LayoutItem(el, c, x, outerW, stretchOuterH); }
            finally { el.SetProperty(Property.WIDTH, w); }
        }
        if (stretchOuterH == null || el is Image) return LayoutBlock(el, c, x, outerW);
        var ic = c.Child(el);
        var (_, _, mt, mb) = Margins(ic);
        var old = el.GetOwnProperty(Property.MIN_HEIGHT);
        float want = stretchOuterH.Value - mt - mb;
        if (old is float of && of >= want) return LayoutBlock(el, c, x, outerW);
        el.SetProperty(Property.MIN_HEIGHT, want);
        try { return LayoutBlock(el, c, x, outerW); }
        finally { if (old == null) el.DeleteOwnProperty(Property.MIN_HEIGHT); else el.SetProperty(Property.MIN_HEIGHT, old); }
    }

    /// <summary>The definite inner height of a container (CSS height), or null.</summary>
    private static float? DefiniteInnerHeight(Ctx c)
    {
        if (c.Own(Property.MAX_HEIGHT) is not float max || c.Own(Property.MIN_HEIGHT) is not float min || Math.Abs(max - min) > 0.01f) return null;
        float frame = c.OwnF(Property.PADDING_TOP) + c.OwnF(Property.PADDING_BOTTOM)
            + ((c.Own(Property.BORDER_TOP) as Borders.Border)?.GetWidth() ?? 0) + ((c.Own(Property.BORDER_BOTTOM) as Borders.Border)?.GetWidth() ?? 0);
        return Math.Max(0, min - frame);
    }

    /// <summary>A row drawing several laid-out boxes at offsets below its top.</summary>
    private static LRow BoxesRow(float height, List<(List<LItem> items, float dy)> boxes) => new()
    {
        Height = height,
        Draw = (dc, top) => { foreach (var (items, dy) in boxes) new Paginator(dc, top - dy, -100000, null).Place(items); }
    };

    private static bool Stretches(string? self, string items, IPropertyContainer el) =>
        (self ?? items) is "stretch" or "normal" && el.GetOwnProperty(Property.HEIGHT) == null && el is not Image
        && !(el.GetOwnProperty(Property.MAX_HEIGHT) is float mh && el.GetOwnProperty(Property.MIN_HEIGHT) is float mn && Math.Abs(mh - mn) < 0.01f);

    private static float AlignOffset(string? a, float room) => a switch
    {
        "center" => room / 2,
        "flex-end" or "end" or "self-end" or "bottom" or "right" => room,
        _ => 0
    };

    /// <summary>Start offset and spacing between items for justify-content with the given free space.</summary>
    private static (float start, float between) Justify(string j, float free, int n, float gap)
    {
        if (free <= 0) return (j is "center" or "safe center" ? 0 : 0, gap);
        return j switch
        {
            "flex-end" or "end" or "right" => (free, gap),
            "center" => (free / 2, gap),
            "space-between" => n > 1 ? (0, gap + free / (n - 1)) : (0, gap),
            "space-around" => (free / n / 2, gap + free / n),
            "space-evenly" => (free / (n + 1), gap + free / (n + 1)),
            _ => (0, gap)
        };
    }

    // ================================================================ flexbox

    private static List<LItem> LayoutFlex(FlexContainer f, Ctx c, float x, float width) =>
        Frame(c, x, width, (ix, iw) => f.Column ? FlexColumn(f, c, ix, iw) : FlexRows(f, c, ix, iw));

    private sealed class FlexBox
    {
        public FlexItem It = null!;
        public float Hyp, Min, Size, H;
        public bool Frozen;
    }

    private static List<FlexItem> Ordered(FlexContainer f) =>
        f.Items.Select((it, i) => (it, i)).OrderBy(p => p.it.Order).ThenBy(p => p.i).Select(p => p.it).ToList();

    private static List<LItem> FlexRows(FlexContainer f, Ctx c, float ix, float iw)
    {
        var boxes = new List<FlexBox>();
        foreach (var it in Ordered(f))
        {
            var ic = c.Child(it.El);
            var (ml, mr, _, _) = Margins(ic);
            var (mi, ma) = Intrinsic(it.El, ic);
            float hyp;
            if (it.Basis != null) hyp = it.Basis.Resolve(iw) + (it.Basis.IsPercentValue() ? it.BasisExtra : 0) + ml + mr;
            else if (ic.Own(Property.WIDTH) is UnitValue uw) hyp = uw.Resolve(iw) + ml + mr;
            else hyp = ma;
            // automatic minimum size: the min-content size, at most the specified size (CSS Flexbox 4.5)
            float min = ic.Own(Property.WIDTH) is UnitValue sw ? Math.Min(mi, sw.Resolve(iw) + ml + mr) : mi;
            if (it.El is Image) min = Math.Min(min, hyp);
            boxes.Add(new FlexBox { It = it, Hyp = hyp, Min = min });
        }
        float gap = f.ColumnGap;
        // break into lines
        var lines = new List<List<FlexBox>>();
        var cur = new List<FlexBox>();
        float used = 0;
        foreach (var b in boxes)
        {
            float add = b.Hyp + (cur.Count > 0 ? gap : 0);
            if (f.Wrap && cur.Count > 0 && used + add > iw + 0.01f) { lines.Add(cur); cur = new List<FlexBox>(); used = 0; add = b.Hyp; }
            cur.Add(b); used += add;
        }
        if (cur.Count > 0) lines.Add(cur);
        if (f.WrapReverse) lines.Reverse();
        float? definite = DefiniteInnerHeight(c);

        var res = new List<LItem>();
        for (int li = 0; li < lines.Count; li++)
        {
            var line = lines[li];
            ResolveFlexible(line, iw - gap * (line.Count - 1), grow: line.Sum(b => b.Hyp) + gap * (line.Count - 1) <= iw);
            // main axis: auto margins take the free space first, else justify-content
            float free = iw - line.Sum(b => b.Size) - gap * (line.Count - 1);
            int autos = line.Sum(b => (b.It.AutoStart ? 1 : 0) + (b.It.AutoEnd ? 1 : 0));
            var order = f.Reverse ? Enumerable.Reverse(line).ToList() : line;
            float pos, between;
            if (free > 0 && autos > 0) { pos = 0; between = gap; }
            else
            {
                var j = f.Justify;
                if (f.Reverse) j = j switch { "flex-start" or "start" => "flex-end", "flex-end" or "end" => "flex-start", _ => j };
                (pos, between) = Justify(j, free, line.Count, gap);
            }
            float autoShare = free > 0 && autos > 0 ? free / autos : 0;
            // The main-axis positions do not depend on the heights: lay every item out once at its final position,
            // then again only when align-items: stretch makes it taller than its content. (Laying each item out
            // twice – to measure, then to place – doubled the work per nesting level: nested flex boxes took
            // exponential time.)
            var laid = new List<(FlexBox b, float x, List<LItem> items)>();
            foreach (var b in order)
            {
                if (b.It.AutoStart) pos += autoShare;
                var items = LayoutItem(b.It.El, c, ix + pos, b.Size, mainSize: true);
                b.H = Height(items);
                laid.Add((b, ix + pos, items));
                pos += b.Size + between;
                if (b.It.AutoEnd) pos += autoShare;
            }
            float lineH = line.Max(b => b.H);
            if (lines.Count == 1 && definite != null) lineH = Math.Max(lineH, definite.Value);
            var placed = new List<(List<LItem>, float)>();
            foreach (var (b, bx, first) in laid)
            {
                // align-items: stretch (the default) makes the item as tall as the line
                bool stretch = Stretches(b.It.AlignSelf, f.AlignItems, b.It.El) && b.H < lineH - 0.01f;
                var items = stretch ? LayoutItem(b.It.El, c, bx, b.Size, lineH, mainSize: true) : first;
                float dy = AlignOffset(b.It.AlignSelf ?? f.AlignItems, lineH - Height(items));
                placed.Add((items, dy));
            }
            if (li > 0 && f.RowGap > 0) res.Add(LRow.Space(f.RowGap));
            res.Add(BoxesRow(lineH, placed));
        }
        return res;
    }

    /// <summary>Resolves flexible lengths of one line (CSS Flexbox 9.7): grow into free space or shrink weighted by basis.</summary>
    private static void ResolveFlexible(List<FlexBox> line, float avail, bool grow)
    {
        foreach (var b in line) { b.Size = b.Hyp; b.Frozen = false; }
        for (int iter = 0; iter <= line.Count; iter++)
        {
            float free = avail - line.Sum(b => b.Frozen ? b.Size : b.Hyp);
            var open = line.Where(b => !b.Frozen).ToList();
            if (open.Count == 0) break;
            if (grow)
            {
                float sum = open.Sum(b => b.It.Grow);
                if (sum <= 0 || free <= 0) { foreach (var b in open) b.Size = b.Hyp; break; }
                if (sum < 1) free *= sum;
                foreach (var b in open) b.Size = b.Hyp + free * b.It.Grow / sum;
            }
            else
            {
                float sum = open.Sum(b => b.It.Shrink * b.Hyp);
                if (sum <= 0) { foreach (var b in open) b.Size = b.Hyp; break; }
                foreach (var b in open) b.Size = b.Hyp + free * b.It.Shrink * b.Hyp / sum;
            }
            bool clamped = false;
            foreach (var b in open)
                if (b.Size < b.Min - 0.001f) { b.Size = b.Min; b.Frozen = true; clamped = true; }
            if (!clamped) break;
        }
    }

    private static List<LItem> FlexColumn(FlexContainer f, Ctx c, float ix, float iw)
    {
        var order = Ordered(f);
        if (f.Reverse) order.Reverse();
        var boxes = new List<(FlexItem it, float x, float w, List<LItem> items, float h)>();
        foreach (var it in order)
        {
            var ic = c.Child(it.El);
            float w = iw;
            string align = it.AlignSelf ?? f.AlignItems;
            if (!(align is "stretch" or "normal") && ic.Own(Property.WIDTH) == null)
            {
                var (mi, ma) = Intrinsic(it.El, ic);
                w = Math.Max(Math.Min(ma, iw), Math.Min(mi, iw));
            }
            float bx = ix + AlignOffset(align, iw - w);
            var items = LayoutItem(it.El, c, bx, w);
            boxes.Add((it, bx, w, items, Height(items)));
        }
        float gap = f.RowGap;
        float? definite = DefiniteInnerHeight(c);
        float total = boxes.Sum(b => b.h) + gap * Math.Max(0, boxes.Count - 1);
        float start = 0, between = gap;
        if (definite != null)
        {
            float free = definite.Value - total;
            float growSum = boxes.Sum(b => b.it.Grow);
            if (free > 0 && growSum > 0)
            {
                float share = growSum < 1 ? free * growSum : free;
                for (int i = 0; i < boxes.Count; i++)
                {
                    var b = boxes[i];
                    if (b.it.Grow <= 0) continue;
                    float h = b.h + share * b.it.Grow / growSum;
                    var items = LayoutItem(b.it.El, c, b.x, b.w, h);
                    boxes[i] = (b.it, b.x, b.w, items, Height(items));
                }
            }
            else if (free > 0)
            {
                var j = f.Justify;
                if (f.Reverse) j = j switch { "flex-start" => "flex-end", "flex-end" => "flex-start", _ => j };
                (start, between) = Justify(j, free, boxes.Count, gap);
            }
        }
        var res = new List<LItem>();
        if (start > 0) res.Add(LRow.Space(start));
        for (int i = 0; i < boxes.Count; i++)
        {
            if (i > 0 && between > 0) res.Add(LRow.Space(between));
            res.AddRange(boxes[i].items);
        }
        return res;
    }

    private static (float min, float max) FlexIntrinsic(FlexContainer f, Ctx c)
    {
        float min = 0, max = 0;
        int n = 0;
        foreach (var it in f.Items)
        {
            var (mi, ma) = Intrinsic(it.El, c.Child(it.El));
            if (f.Column) { min = Math.Max(min, mi); max = Math.Max(max, ma); }
            else
            {
                min = f.Wrap ? Math.Max(min, mi) : min + mi;
                max += ma;
            }
            n++;
        }
        if (!f.Column && n > 1) { max += f.ColumnGap * (n - 1); if (!f.Wrap) min += f.ColumnGap * (n - 1); }
        return (min, max);
    }

    // ================================================================ grid

    private static List<LItem> LayoutGrid(GridContainer g, Ctx c, float x, float width) =>
        Frame(c, x, width, (ix, iw) => GridContent(g, c, ix, iw));

    private static List<GridTrack> ColumnTracks(GridContainer g, float iw)
    {
        var cols = g.Columns.ToList();
        if (g.AutoRepeat is { } rep)
        {
            float size = TrackFixed(rep, iw) ?? TrackFixed(rep.Min, iw) ?? 0;
            float fixedRest = cols.Sum(t => TrackFixed(t, iw) ?? 0) + g.ColumnGap * cols.Count;
            int count = size <= 0 ? 1 : Math.Max(1, (int)Math.Floor((iw - fixedRest + g.ColumnGap) / (size + g.ColumnGap) + 0.0001f));
            cols.InsertRange(Math.Min(g.AutoRepeatAt, cols.Count), Enumerable.Range(0, count).Select(_ => rep));
        }
        if (cols.Count == 0) cols.Add(new GridTrack { Fr = 1 });
        return cols;
    }

    private static float? TrackFixed(GridTrack? t, float basis) =>
        t == null ? null : t.Length ?? (t.Percent != null ? t.Percent.Value / 100f * basis : null);

    private sealed class Placed
    {
        public GridItem It = null!;
        public int R, C, RS, CS;
        public List<LItem> Items = null!;
        public float X, W, H;
    }

    /// <summary>Places items on the grid: named areas, explicit lines, then auto-placement in row (or column) order.</summary>
    private static List<Placed> PlaceGridItems(GridContainer g, int nCols)
    {
        var placed = new List<Placed>();
        var occupied = new HashSet<(int, int)>();
        bool Free(int r, int col, int rs, int cs)
        {
            if (col + cs > nCols) return false;
            for (int i = r; i < r + rs; i++) for (int k = col; k < col + cs; k++) if (occupied.Contains((i, k))) return false;
            return true;
        }
        void Take(Placed p) { for (int i = p.R; i < p.R + p.RS; i++) for (int k = p.C; k < p.C + p.CS; k++) occupied.Add((i, k)); placed.Add(p); }
        int Line(int? v, int count) => v == null ? -1 : v.Value > 0 ? v.Value - 1 : Math.Max(0, count + 1 + v.Value);

        var auto = new List<GridItem>();
        foreach (var it in g.Items)
        {
            if (it.Area != null && g.Areas != null && FindArea(g.Areas, it.Area) is { } a) { Take(new Placed { It = it, R = a.r, C = a.c, RS = a.rs, CS = a.cs }); continue; }
            int c0 = Line(it.ColStart, nCols), r0 = Line(it.RowStart, 0);
            int cs = it.ColEnd != null && c0 >= 0 ? Math.Max(1, Line(it.ColEnd, nCols) - c0) : it.ColSpan;
            int rs = it.RowEnd != null && r0 >= 0 ? Math.Max(1, Line(it.RowEnd, 0) - r0) : it.RowSpan;
            cs = Math.Min(cs, nCols);
            if (c0 >= 0 && r0 >= 0) { Take(new Placed { It = it, R = r0, C = Math.Min(c0, nCols - cs), RS = rs, CS = cs }); continue; }
            auto.Add(it);
        }
        int cr = 0, cc = 0;
        foreach (var it in auto)
        {
            int c0 = Line(it.ColStart, nCols), r0 = Line(it.RowStart, 0);
            int cs = Math.Min(it.ColEnd != null && c0 >= 0 ? Math.Max(1, Line(it.ColEnd, nCols) - c0) : it.ColSpan, nCols);
            int rs = it.RowEnd != null && r0 >= 0 ? Math.Max(1, Line(it.RowEnd, 0) - r0) : it.RowSpan;
            if (c0 >= 0)
            {
                c0 = Math.Min(c0, nCols - cs);
                int r = c0 < cc ? cr + 1 : cr;
                while (!Free(r, c0, rs, cs)) r++;
                Take(new Placed { It = it, R = r, C = c0, RS = rs, CS = cs });
                cr = r; cc = c0 + cs;
                continue;
            }
            if (r0 >= 0)
            {
                int k = 0;
                while (!Free(r0, k, rs, cs)) k++;
                Take(new Placed { It = it, R = r0, C = k, RS = rs, CS = cs });
                continue;
            }
            for (int guard = 0; guard < 100000; guard++)
            {
                if (cc + cs > nCols) { cr++; cc = 0; }
                if (Free(cr, cc, rs, cs)) break;
                cc++;
            }
            Take(new Placed { It = it, R = cr, C = cc, RS = rs, CS = cs });
            cc += cs;
        }
        return placed;
    }

    private static (int r, int c, int rs, int cs)? FindArea(List<string[]> areas, string name)
    {
        int r0 = -1, c0 = -1, r1 = -1, c1 = -1;
        for (int r = 0; r < areas.Count; r++)
            for (int k = 0; k < areas[r].Length; k++)
                if (areas[r][k] == name)
                {
                    if (r0 < 0) { r0 = r; c0 = k; }
                    r1 = Math.Max(r1, r); c1 = Math.Max(c1, k); c0 = Math.Min(c0, k);
                }
        return r0 < 0 ? null : (r0, c0, r1 - r0 + 1, c1 - c0 + 1);
    }

    private static List<LItem> GridContent(GridContainer g, Ctx c, float ix, float iw)
    {
        var tracks = ColumnTracks(g, iw);
        int n = tracks.Count;
        var placed = PlaceGridItems(g, n);
        float gap = g.ColumnGap;

        // ---- column sizes (CSS Grid 11.4–11.7, simplified)
        var size = new float[n];
        var minC = new float[n];
        var maxC = new float[n];
        foreach (var p in placed.Where(p => p.CS == 1))
        {
            var (mi, ma) = Intrinsic(p.It.El, c.Child(p.It.El));
            minC[p.C] = Math.Max(minC[p.C], mi);
            maxC[p.C] = Math.Max(maxC[p.C], ma);
        }
        float avail = iw - gap * (n - 1);
        var flexible = new bool[n];
        float fixedUsed = 0;
        for (int k = 0; k < n; k++)
        {
            var t = tracks[k];
            if (TrackFixed(t, iw) is float fx) { size[k] = fx; fixedUsed += fx; continue; }
            if (t.IsFlexible) { flexible[k] = true; size[k] = t.Min != null ? TrackFixed(t.Min, iw) ?? (t.Min.Keyword == "min-content" || t.Min.Keyword == "auto" ? minC[k] : 0) : minC[k]; continue; }
            if (t.Min != null || t.Max != null)
            {
                float lo = TrackFixed(t.Min, iw) ?? (t.Min?.Keyword == "max-content" ? maxC[k] : minC[k]);
                float hi = TrackFixed(t.Max, iw) ?? (t.Max?.Keyword == "min-content" ? minC[k] : maxC[k]);
                size[k] = lo; maxC[k] = Math.Max(lo, hi); minC[k] = lo;
                continue;
            }
            if (t.FitContent is float fc) { size[k] = minC[k]; maxC[k] = Math.Max(minC[k], Math.Min(maxC[k], fc)); continue; }
            size[k] = t.Keyword == "max-content" ? maxC[k] : minC[k];
        }
        // grow content-sized tracks toward their max-content
        float free = avail - size.Sum();
        var growable = Enumerable.Range(0, n).Where(k => !flexible[k] && TrackFixed(tracks[k], iw) == null && maxC[k] > size[k]).ToList();
        if (free > 0 && growable.Count > 0)
        {
            float want = growable.Sum(k => maxC[k] - size[k]);
            float give = Math.Min(free, want);
            foreach (var k in growable) size[k] += give * (maxC[k] - size[k]) / want;
            free -= give;
        }
        // fr tracks share what is left (each at least its minimum); without fr tracks auto tracks stretch
        if (flexible.Any(f => f))
        {
            float frSum = Enumerable.Range(0, n).Where(k => flexible[k]).Sum(k => tracks[k].Fr > 0 ? tracks[k].Fr : tracks[k].Max!.Fr);
            float rest = avail - Enumerable.Range(0, n).Where(k => !flexible[k]).Sum(k => size[k]);
            // tracks whose minimum exceeds their share are frozen at it (CSS "find the size of an fr")
            var open = Enumerable.Range(0, n).Where(k => flexible[k]).ToList();
            for (int iter = 0; iter < n && open.Count > 0; iter++)
            {
                float sum = open.Sum(k => tracks[k].Fr > 0 ? tracks[k].Fr : tracks[k].Max!.Fr);
                float unit = Math.Max(0, rest) / Math.Max(sum < 1 ? 1 : sum, 0.0001f);
                var tooSmall = open.Where(k => unit * (tracks[k].Fr > 0 ? tracks[k].Fr : tracks[k].Max!.Fr) < size[k] - 0.001f).ToList();
                if (tooSmall.Count == 0) { foreach (var k in open) size[k] = unit * (tracks[k].Fr > 0 ? tracks[k].Fr : tracks[k].Max!.Fr); break; }
                foreach (var k in tooSmall) { rest -= size[k]; open.Remove(k); }
            }
            _ = frSum;
        }
        else if (free > 0)
        {
            var autos = Enumerable.Range(0, n).Where(k => tracks[k].Keyword == "auto" && tracks[k].Min == null).ToList();
            foreach (var k in autos) size[k] += free / autos.Count;
        }
        var colX = new float[n + 1];
        for (int k = 0; k < n; k++) colX[k + 1] = colX[k] + size[k] + gap;

        // ---- lay out items in their areas
        foreach (var p in placed)
        {
            float areaX = ix + colX[p.C], areaW = colX[p.C + p.CS] - colX[p.C] - gap;
            var ic = c.Child(p.It.El);
            string js = p.It.JustifySelf ?? g.JustifyItems;
            float w = areaW;
            if (!(js is "stretch" or "normal") || p.It.El is Image)
            {
                var (mi, ma) = Intrinsic(p.It.El, ic);
                w = Math.Max(Math.Min(ma, areaW), Math.Min(mi, areaW));
            }
            p.X = areaX + AlignOffset(js, areaW - w);
            p.W = w;
            p.Items = LayoutItem(p.It.El, c, p.X, w);
            p.H = Height(p.Items);
        }

        // ---- row sizes
        int rows = placed.Count == 0 ? 0 : placed.Max(p => p.R + p.RS);
        rows = Math.Max(rows, g.Rows.Count);
        var rowH = new float[rows];
        float? definite = DefiniteInnerHeight(c);
        GridTrack RowTrack(int r) => r < g.Rows.Count ? g.Rows[r] : g.AutoRowTrack;
        for (int r = 0; r < rows; r++)
        {
            var t = RowTrack(r);
            if (TrackFixed(t, definite ?? 0) is float fx && (t.Percent == null || definite != null)) rowH[r] = fx;
            else if (TrackFixed(t.Min, definite ?? 0) is float mn) rowH[r] = mn;
        }
        foreach (var p in placed.Where(p => p.RS == 1))
            if (TrackFixed(RowTrack(p.R), definite ?? 0) == null || RowTrack(p.R).Percent != null && definite == null) rowH[p.R] = Math.Max(rowH[p.R], p.H);
        foreach (var p in placed.Where(p => p.RS > 1))
        {
            float have = Enumerable.Range(p.R, p.RS).Sum(r => rowH[r]) + g.RowGap * (p.RS - 1);
            if (p.H > have) rowH[p.R + p.RS - 1] += p.H - have;
        }
        if (definite != null && rows > 0)
        {
            float rest = definite.Value - rowH.Sum() - g.RowGap * (rows - 1);
            var frRows = Enumerable.Range(0, rows).Where(r => RowTrack(r).IsFlexible).ToList();
            if (rest > 0 && frRows.Count > 0)
            {
                float sum = frRows.Sum(r => RowTrack(r).Fr > 0 ? RowTrack(r).Fr : RowTrack(r).Max!.Fr);
                foreach (var r in frRows) rowH[r] += rest * (RowTrack(r).Fr > 0 ? RowTrack(r).Fr : RowTrack(r).Max!.Fr) / sum;
            }
        }
        var rowY = new float[rows + 1];
        for (int r = 0; r < rows; r++) rowY[r + 1] = rowY[r] + rowH[r] + g.RowGap;

        // ---- stretch / align in the row direction
        foreach (var p in placed)
        {
            float areaH = rowY[p.R + p.RS] - rowY[p.R] - g.RowGap;
            if (Stretches(p.It.AlignSelf, g.AlignItems, p.It.El) && p.H < areaH - 0.01f) { p.Items = LayoutItem(p.It.El, c, p.X, p.W, areaH); p.H = Height(p.Items); }
        }

        // ---- rows that no item spans across become separate (page-breakable) rows
        var res = new List<LItem>();
        int start = 0;
        while (start < rows)
        {
            int end = start + 1;
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var p in placed)
                    if (p.R >= start && p.R < end && p.R + p.RS > end) { end = p.R + p.RS; grew = true; }
            }
            float top = rowY[start];
            float bandH = rowY[end] - rowY[start] - g.RowGap;
            var boxes = new List<(List<LItem>, float)>();
            foreach (var p in placed.Where(p => p.R >= start && p.R < end))
            {
                float areaH = rowY[p.R + p.RS] - rowY[p.R] - g.RowGap;
                float dy = rowY[p.R] - top + AlignOffset(p.It.AlignSelf ?? g.AlignItems, Math.Max(0, areaH - p.H));
                boxes.Add((p.Items, dy));
            }
            if (start > 0 && g.RowGap > 0) res.Add(LRow.Space(g.RowGap));
            res.Add(BoxesRow(Math.Max(0, bandH), boxes));
            start = end;
        }
        return res;
    }

    private static (float min, float max) GridIntrinsic(GridContainer g, Ctx c)
    {
        int n = Math.Max(1, g.Columns.Count + (g.AutoRepeat != null ? 1 : 0));
        var minC = new float[n];
        var maxC = new float[n];
        int i = 0;
        foreach (var it in g.Items)
        {
            var (mi, ma) = Intrinsic(it.El, c.Child(it.El));
            int k = i++ % n;
            minC[k] = Math.Max(minC[k], mi); maxC[k] = Math.Max(maxC[k], ma);
        }
        float min = 0, max = 0;
        for (int k = 0; k < n; k++)
        {
            var t = k < g.Columns.Count ? g.Columns[k] : g.AutoRepeat;
            if (t?.Length is float l) { min += l; max += l; continue; }
            min += minC[k]; max += maxC[k];
        }
        float gaps = g.ColumnGap * (n - 1);
        return (min + gaps, max + gaps);
    }

    // ================================================================ multi-column

    private static List<LItem> LayoutColumns(Div d, ColumnSettings cs, Ctx c, float x, float width) =>
        Frame(c, x, width, (ix, iw) =>
        {
            float gap = cs.Gap;
            int n = cs.Count ?? 1;
            if (cs.Width is float cw0 && cw0 > 0)
            {
                // column-width is a minimum: as many columns as fit (at most column-count)
                int fit = Math.Max(1, (int)Math.Floor((iw + gap) / (cw0 + gap) + 0.0001f));
                n = cs.Count is int k ? Math.Min(k, fit) : fit;
            }
            n = Math.Max(1, n);
            float colW = Math.Max(1, (iw - gap * (n - 1)) / n);
            var items = LayoutChildren(d.Children, c, ix, colW);
            if (n == 1) return items;
            var rows = items.OfType<LRow>().ToList();
            float total = Height(items);
            float maxRow = rows.Count == 0 ? 0 : rows.Max(r => r.Height);
            // the number of columns the content needs at column height h, and the tallest column used (the real
            // paginator without drawing)
            (int used, float tallest) Fill(float h)
            {
                int used = 1;
                float tallest = 0;
                Paginator? dry = null;
                dry = new Paginator(null!, 0, -h - 0.02f, (size, last) => { tallest = Math.Max(tallest, -dry!.Y); used++; return (null!, 0, -h - 0.02f); })
                    { DryRun = true, IgnoreLineGroups = true, KeepMarginsAtBreaks = cs.KeepMargins };
                dry.Place(items);
                return (used, Math.Max(tallest, -dry.Y));
            }
            int Columns(float h) => Fill(h).used;
            float H = total;
            if (cs.Balance)
            {
                // the smallest height at which the content fits into n columns
                float lo = Math.Max(maxRow, total / n), hi = Math.Max(lo, total);
                for (int iter = 0; iter < 30 && hi - lo > 0.05f; iter++)
                {
                    float mid = (lo + hi) / 2;
                    if (Columns(mid) <= n) hi = mid; else lo = mid;
                }
                // like Blink: the initial guess is total / n (trailing margins included) and only grows on shortage
                H = Math.Max(Math.Max(maxRow, total / n), Math.Min(hi, Fill(hi).tallest + 0.01f));
            }
            float step = colW + gap;
            var rule = cs.Rule;
            return new List<LItem> { new LRow { Height = H, Draw = (dc, top) =>
            {
                int col = 0;
                var pg = new Paginator(dc, top, top - H - 0.02f, (size, last) =>
                {
                    if (col > 0) dc.PopScope();
                    col++;
                    // after the last column the content keeps flowing in it (overflow)
                    float bottom = col >= n - 1 ? -100000 : top - H - 0.02f;
                    var t = Kernel.Geom.AffineTransform.Translate(Math.Min(col, n - 1) * step, 0);
                    dc.PushScope(cv => cv.ConcatMatrix(t), t);
                    return (dc, top, bottom);
                }) { IgnoreLineGroups = true, KeepMarginsAtBreaks = cs.KeepMargins };
                pg.Place(items);
                if (col > 0) dc.PopScope();
                if (rule != null && rule.GetWidth() > 0)
                    for (int k = 1; k <= Math.Min(col, n - 1); k++)
                    {
                        float rx = ix + k * step - gap / 2;
                        rule.DrawLine(dc.Canvas, rx, top, rx, top - H);
                    }
            } } };
        });
}
