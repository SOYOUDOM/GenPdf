using System.Globalization;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Layout.Renderer;

/// <summary>Property resolution: own → style → parent (for inherited properties) → element default.</summary>
internal sealed class Ctx
{
    public readonly IPropertyContainer El;
    public readonly Ctx? Parent;
    /// <summary>Set on a measuring pass: collects how far content sticks out to the right (CSS layout overflow).</summary>
    public readonly OverflowProbe? Probe;
    /// <summary>
    /// HTML: content wider than its container may overflow it up to this x (the right edge of the page area) like in a
    /// browser, instead of being squeezed (a table is never narrower than its min-content width, words do not split).
    /// </summary>
    public readonly float? OverflowLimit;
    public Ctx(IPropertyContainer el, Ctx? parent, OverflowProbe? probe = null, float? overflowLimit = null)
    {
        El = el; Parent = parent; Probe = probe ?? parent?.Probe; OverflowLimit = overflowLimit ?? parent?.OverflowLimit;
    }
    public Ctx Child(IPropertyContainer el) => new(el, this);

    // ---- floats: vertical positions inside the block formatting context (y down from its content top)
    /// <summary>This element establishes a block formatting context (its floats stay inside, its content does not wrap around outside floats).</summary>
    public bool Bfc;
    /// <summary>The y of this element's margin top in its formatting context is known (<see cref="Y"/>).</summary>
    public bool YKnown;
    public float Y;
    /// <summary>y of the content top (for its lines and children); set by Frame.</summary>
    public float ContentY;
    public bool ContentYKnown;
    /// <summary>Set by LayoutChildren: the y of the next child's margin top.</summary>
    public float NextChildY;
    private FloatContext? _floats;

    /// <summary>The floats this element's content flows around (null when positions are not tracked).</summary>
    public FloatContext? FloatArea
    {
        get
        {
            for (var k = this; k != null; k = k.Parent)
            {
                if (k.Bfc || k.Parent == null) return k._floats ??= new FloatContext();
                if (!k.YKnown) return null;
            }
            return null;
        }
    }

    public void ResetFloats() => _floats = null;

    public object? Get(Property p)
    {
        var v = El.GetOwnProperty(p);
        if (v != null) return v;
        if (PropertyInfo.IsInherited(p) && Parent != null)
        {
            v = Parent.Get(p);
            if (v != null) return v;
        }
        return (El as IHasDefaults)?.GetDefaultProperty(p);
    }

    public T Get<T>(Property p, T def) => Get(p) is T t ? t : def;
    public float F(Property p, float def = 0) => Get(p) switch { float f => f, double d => (float)d, int i => i, _ => def };
    public bool B(Property p) => Get(p) is true;
    /// <summary>Non-inherited lookup (own + defaults only).</summary>
    public object? Own(Property p) => El.GetOwnProperty(p) ?? (El as IHasDefaults)?.GetDefaultProperty(p);
    public float OwnF(Property p, float def = 0) => Own(p) switch { float f => f, double d => (float)d, int i => i, _ => def };
}

/// <summary>Floats placed in a block formatting context (x in page coordinates, y down from its content top).</summary>
internal sealed class FloatContext
{
    private readonly List<(float x0, float x1, float y0, float y1, bool left)> _f = new();
    private float _lastTop;
    public bool HasFloats => _f.Count > 0;

    /// <summary>Free band [left, right) for a box at y with height h, and where it next changes.</summary>
    public (float left, float right, float? next) Band(float y, float h, float cx, float cw)
    {
        float l = cx, r = cx + cw;
        float? next = null;
        float bottom = y + Math.Max(h, 0.01f);
        foreach (var f in _f)
        {
            if (f.y0 >= bottom - 0.001f || f.y1 <= y + 0.001f) continue;
            if (f.left) l = Math.Max(l, f.x1); else r = Math.Min(r, f.x0);
            if (next == null || f.y1 < next) next = f.y1;
        }
        return (l, Math.Max(l, r), next);
    }

    /// <summary>Places a float of margin-box size w × h at or below y (CSS 2.1 9.5.1); returns its top and left.</summary>
    public (float y, float x) Place(float y, float w, float h, bool left, float cx, float cw)
    {
        float top = Math.Max(y, _lastTop);
        float x = left ? cx : cx + cw - w;
        for (int guard = 0; guard < 1000; guard++)
        {
            var (l, r, next) = Band(top, h, cx, cw);
            if (r - l >= w - 0.01f || next == null) { x = left ? l : r - w; break; }
            top = next.Value;
        }
        _f.Add((x, x + w, top, top + h, left));
        _lastTop = top;
        return (top, x);
    }

    /// <summary>The y below the floats of the given side(s) (CSS clear).</summary>
    public float ClearY(ClearPropertyValue side)
    {
        float y = float.NegativeInfinity;
        foreach (var f in _f)
            if (side == ClearPropertyValue.BOTH || (side == ClearPropertyValue.LEFT) == f.left) y = Math.Max(y, f.y1);
        return y;
    }

    public float Bottom => _f.Count == 0 ? float.NegativeInfinity : _f.Max(f => f.y1);
}

/// <summary>
/// Right edge of the content that does not fit its container (a table at its min-content width, a word longer than
/// the line), like a browser's layout overflow. Used by the HTML converter for Chrome's print shrink-to-fit.
/// </summary>
internal sealed class OverflowProbe
{
    public float Right = float.NegativeInfinity;
    public void Record(float right) { if (right > Right) Right = right; }
}

internal static partial class LayoutEngine
{
    // ================================================================ dispatch

    public static List<LItem> LayoutBlock(IElement el, Ctx parent, float x, float width)
    {
        var c = parent.Child(el);
        c.YKnown = parent.ContentYKnown;
        c.Y = parent.NextChildY;
        c.Bfc = parent.Parent == null || EstablishesBfc(el, c);
        if (el is Div { Abs: { } abs } ad)
        {
            var root = c;
            while (root.Parent != null) root = root.Parent;
            (float, float)? icb = root.El is Document doc
                ? (doc.GetLeftMargin(), doc.GetPageSize().GetWidth() - doc.GetLeftMargin() - doc.GetRightMargin())
                : c.Probe != null && c.OverflowLimit is float lim ? (0f, lim - OverflowTolerance) : null;   // measuring pass: the area
            var row = new AbsRow
            {
                Pos = abs, StaticX = x, StaticW = width, OwnWidth = c.Own(Property.WIDTH) != null, Icb = abs.Initial ? icb : null, Probe = abs.PdfHtml ? null : c.Probe,
                Intrinsic = () => IntrinsicNoAbs(ad, c),
                Layout = (ax, aw) => WithEffects(ad, c, ax, aw, Frame(c, ax, aw, (ix, iw) => LayoutChildren(ad.Children, c, ix, iw)))
            };
            // measuring pass (Chrome shrink-to-fit): a box without a positioned ancestor is only placed when drawn, so
            // resolve it now to record how far it overflows (Chrome counts it in the document's scroll width)
            if (row.Probe != null && row.Icb != null) row.Resolve(x, width, 0, 0, width);
            return new List<LItem> { new LRow { Height = 0, OutOfFlow = true, Abs = row } };
        }
        return WithEffects(el, c, x, width, el switch
        {
            Paragraph p => LayoutParagraph(p, c, x, width),
            FlexContainer fc => LayoutFlex(fc, c, x, width),
            GridContainer gc => LayoutGrid(gc, c, x, width),
            Table t => LayoutTable(t, c, x, width),
            List l => LayoutList(l, c, x, width),
            Div { OutOfFlow: true } d => OutOfFlowRow(Frame(c, x, width, (ix, iw) => LayoutChildren(d.Children, c, ix, iw))),
            Div { Columns: { } cols } d => LayoutColumns(d, cols, c, x, width),
            Div d => Frame(c, x, width, (ix, iw) => LayoutChildren(d.Children, c, ix, iw)),
            Image i => LayoutImage(i, c, x, width),
            LineSeparator ls => LayoutLineSeparator(ls, c, x, width),
            AreaBreak ab => new List<LItem> { new LPageBreak { Size = ab.PageSize, ToLast = ab.Type == AreaBreakType.LAST_PAGE } },
            Cell cell => Frame(c, x, width, (ix, iw) => LayoutChildren(cell.Children, c, ix, iw)),
            _ => new List<LItem>()
        });
    }

    /// <summary>
    /// Wraps the border box of a laid-out block (its items without the leading/trailing margin spacers) in effect items
    /// when it has a transform, a relative offset, overflow clipping or (containers) an opacity.
    /// </summary>
    internal static List<LItem> WithEffects(IPropertyContainer el, Ctx c, float x, float width, List<LItem> items)
    {
        var tr = c.Own(Property.TRANSFORM) as Transform;
        float dx = 0, dy = 0;
        if (c.Own(Property.POSITION) is int pos && pos == LayoutPosition.RELATIVE)
        {
            if (c.Own(Property.LEFT) is float l) dx = l; else if (c.Own(Property.RIGHT) is float r) dx = -r;
            if (c.Own(Property.TOP) is float t) dy = t; else if (c.Own(Property.BOTTOM) is float b) dy = -b;
        }
        bool clip = (c.Own(Property.OVERFLOW_X) is OverflowPropertyValue.HIDDEN || c.Own(Property.OVERFLOW_Y) is OverflowPropertyValue.HIDDEN);
        // an image applies its own opacity
        float opacity = el is Image ? 1 : c.OwnF(Property.OPACITY, 1);
        if (tr == null && dx == 0 && dy == 0 && !clip && opacity >= 1) return items;
        if (items.Count == 0) return items;

        int first = 0, last = items.Count - 1;
        while (first <= last && items[first] is LRow { Spacer: true, Collapsible: true }) first++;
        while (last >= first && items[last] is LRow { Spacer: true, Collapsible: true }) last--;
        if (first > last) return items;
        var box = items.Skip(first).Take(last - first + 1).ToList();
        var bs = box.OfType<LBlockStart>().FirstOrDefault();
        float bx = x + c.OwnF(Property.MARGIN_LEFT), bw = width - c.OwnF(Property.MARGIN_LEFT) - c.OwnF(Property.MARGIN_RIGHT);
        if (bs?.Deco != null) { bx = bs.Deco.X; bw = bs.Deco.Width; }
        else if (bs != null) bx = bs.X;
        var es = new LEffectStart { X = bx, Width = bw, Total = Height(box), Transform = tr, Dx = dx, Dy = dy, Clip = clip, Opacity = opacity };
        var res = new List<LItem>(items.Count + 2);
        res.AddRange(items.Take(first));
        res.Add(es);
        res.AddRange(box);
        res.Add(new LEffectEnd { Start = es });
        res.AddRange(items.Skip(last + 1));
        return res;
    }

    /// <summary>
    /// iText places an absolutely positioned box without offsets with top = 0, i.e. at the top of its parent's padding
    /// box, whatever precedes it: moves the parent's direct out-of-flow rows up by the content above them plus
    /// <paramref name="paddingTop"/> (the content of the parent starts that far below the padding box top).
    /// </summary>
    private static List<LItem> AnchorOutOfFlow(List<LItem> items, float paddingTop)
    {
        if (!items.Any(it => it is LRow { OutOfFlow: true, Anchored: false, Abs: null })) return items;
        var res = new List<LItem>(items.Count);
        float above = 0;
        foreach (var it in items)
        {
            if (it is LRow { OutOfFlow: true, Anchored: false, Abs: null } r)
            {
                float up = above + paddingTop;
                res.Add(new LRow { Height = 0, OutOfFlow = true, Anchored = true, Draw = (dc, t) => r.Draw!(dc, t + up) });
                continue;
            }
            if (it is LRow row) above += row.Height;
            res.Add(it);
        }
        return res;
    }

    /// <summary>Content drawn from the current position that takes no height (and is never split across pages).</summary>
    private static List<LItem> OutOfFlowRow(List<LItem> items) =>
        new() { new LRow { Height = 0, OutOfFlow = true, Draw = (ctx, top) => new Paginator(ctx, top, -100000, null).Place(items) } };

    private static bool EstablishesBfc(IElement el, Ctx c) =>
        el is Cell or Table or Image || el is Div { Abs: not null } or Div { OutOfFlow: true } or Div { ContainingBlock: true, FlowRoot: true }
        || c.Own(Property.FLOAT) is FloatPropertyValue.LEFT or FloatPropertyValue.RIGHT
        || c.Own(Property.OVERFLOW_X) is OverflowPropertyValue.HIDDEN || c.Own(Property.OVERFLOW_Y) is OverflowPropertyValue.HIDDEN
        || el is Div { FlowRoot: true } || c.Parent?.El is Paragraph;

    private static List<LItem> LayoutChildren(IEnumerable<IElement> children, Ctx c, float x, float w)
    {
        var all = new List<LItem>();
        var fa = c.ContentYKnown ? c.FloatArea : null;
        float y = c.ContentY;
        foreach (var ch in children)
        {
            if (fa != null && ch.GetOwnProperty(Property.CLEAR) is ClearPropertyValue clear && clear != ClearPropertyValue.NONE)
            {
                float cy = fa.ClearY(clear);
                if (cy > y + 0.01f) { all.Add(LRow.Space(cy - y)); y = cy; }
            }
            if (fa != null && ch.GetOwnProperty(Property.FLOAT) is FloatPropertyValue fv && fv != FloatPropertyValue.NONE && ch is not AreaBreak)
            {
                all.Add(PlaceFloat(ch, c, fa, y, x, w, fv == FloatPropertyValue.LEFT));
                continue;
            }
            float bx = x, bw = w;
            if (fa is { HasFloats: true } && (ch is Table || ch is Div { FlowRoot: true }
                || ch.GetOwnProperty(Property.OVERFLOW_X) is OverflowPropertyValue.HIDDEN || ch.GetOwnProperty(Property.OVERFLOW_Y) is OverflowPropertyValue.HIDDEN))
            {
                // a box that establishes a formatting context is placed beside the floats, or below them when too narrow
                float min = Intrinsic(ch, c.Child(ch)).min;
                for (int guard = 0; guard < 100; guard++)
                {
                    var (l, r, next) = fa.Band(y, 1, x, w);
                    if (r - l >= min - 0.01f || next == null) { bx = l; bw = r - l; break; }
                    all.Add(LRow.Space(next.Value - y)); y = next.Value;
                }
            }
            c.NextChildY = y;
            var items = LayoutBlock(ch, c, bx, bw);
            y += Height(items);
            all.AddRange(items);
        }
        return all;
    }

    /// <summary>
    /// A float: laid out at its shrink-to-fit width, placed in the first band where it fits at or below y, drawn from a
    /// zero-height row (the content that follows flows around it).
    /// </summary>
    private static LRow PlaceFloat(IElement el, Ctx c, FloatContext fa, float y, float x, float w, bool left)
    {
        var cc = c.Child(el);
        float fw = w;
        var (mi, ma) = Intrinsic(el, cc);
        if (el is Image || cc.Own(Property.WIDTH) is not UnitValue { } uv || uv.IsPointValue())
            fw = Math.Min(Math.Max(mi, Math.Min(ma, w)), Math.Max(ma, mi));
        if (cc.Own(Property.WIDTH) is UnitValue pv && pv.IsPercentValue()) fw = pv.Resolve(w) + cc.OwnF(Property.MARGIN_LEFT) + cc.OwnF(Property.MARGIN_RIGHT);
        c.NextChildY = y;
        var items = LayoutBlock(el, c, x, fw);
        float h = Height(items);
        var (fy, fx) = fa.Place(y, fw, h, left, x, w);
        float dx = fx - x, down = fy - y;
        var t = AffineTransform.Translate(dx, 0);
        return new LRow
        {
            Height = 0, OutOfFlow = true, Anchored = true, NeedSpace = down + h,
            Draw = (dc, top) =>
            {
                if (dx != 0) dc.PushScope(cv => cv.ConcatMatrix(t), t);
                new Paginator(dc, top - down, -100000, null).Place(items);
                if (dx != 0) dc.PopScope();
            }
        };
    }

    /// <summary>
    /// Lays the elements out at <paramref name="width"/> without drawing them and returns the right edge of the content
    /// that overflows (relative to the left of the area; negative infinity when everything fits).
    /// </summary>
    internal static float MeasureOverflow(IPropertyContainer root, IEnumerable<IBlockElement> elements, float width)
    {
        var probe = new OverflowProbe();
        var rc = new Ctx(root, null, probe, width + OverflowTolerance);
        foreach (var e in elements)
            if (e.GetOwnProperty(Property.FIXED_POSITION) == null)
                LayoutBlock(e, rc, 0, width);
        return probe.Right;
    }

    /// <summary>Content may overflow the page area by up to 1 CSS px (shrink-to-fit rounds the page width down to whole px).</summary>
    internal const float OverflowTolerance = 0.75f;

    // ================================================================ generic block frame

    /// <summary>Wraps content with margins, borders, padding, background, width/height and alignment.</summary>
    internal static List<LItem> Frame(Ctx c, float x, float avail, Func<float, float, List<LItem>> content, bool useOwnWidth = true, float? forcedWidth = null)
    {
        float mt = c.OwnF(Property.MARGIN_TOP), mb = c.OwnF(Property.MARGIN_BOTTOM), ml = c.OwnF(Property.MARGIN_LEFT), mr = c.OwnF(Property.MARGIN_RIGHT);
        float pt = c.OwnF(Property.PADDING_TOP), pb = c.OwnF(Property.PADDING_BOTTOM), pl = c.OwnF(Property.PADDING_LEFT), pr = c.OwnF(Property.PADDING_RIGHT);
        var bt = c.Own(Property.BORDER_TOP) as Border; var bb = c.Own(Property.BORDER_BOTTOM) as Border;
        var bl = c.Own(Property.BORDER_LEFT) as Border; var br = c.Own(Property.BORDER_RIGHT) as Border;
        float wt = bt?.GetWidth() ?? 0, wb = bb?.GetWidth() ?? 0, wl = bl?.GetWidth() ?? 0, wr = br?.GetWidth() ?? 0;

        float boxAvail = Math.Max(1, avail - ml - mr);
        float boxW = boxAvail;
        if (forcedWidth.HasValue) boxW = forcedWidth.Value;
        else if (useOwnWidth && c.Own(Property.WIDTH) is UnitValue uw) boxW = Math.Min(uw.Resolve(boxAvail), uw.IsPercentValue() ? boxAvail : float.MaxValue);
        float boxX = x + ml;
        if (boxW < boxAvail - 0.01f)
        {
            var ha = c.Own(Property.HORIZONTAL_ALIGNMENT) is HorizontalAlignment h ? h : HorizontalAlignment.LEFT;
            if (ha == HorizontalAlignment.CENTER) boxX += (boxAvail - boxW) / 2;
            else if (ha == HorizontalAlignment.RIGHT) boxX += boxAvail - boxW;
        }
        if (c.Probe != null && boxX + boxW > x + avail + 0.01f) c.Probe.Record(boxX + boxW);
        float innerX = boxX + wl + pl, innerW = Math.Max(1, boxW - wl - pl - pr - wr);
        // boxes laid out outside a tracked flow (table cells, list items) start their own formatting context
        if (!c.YKnown || c.El is Cell) c.Bfc = true;
        if (c.Bfc) { c.ResetFloats(); c.ContentY = 0; c.ContentYKnown = true; }
        else { c.ContentY = c.Y + mt + wt + pt; c.ContentYKnown = c.YKnown; }
        var inner = AnchorOutOfFlow(content(innerX, innerW), pt);
        // a formatting context root grows to contain its floats (CSS 2.1 10.6.7)
        if (c.Bfc && c.Parent != null && c.FloatArea is { HasFloats: true } own)
        {
            float fb = own.Bottom - Height(inner);
            if (fb > 0.01f) inner.Add(LRow.Space(fb));
        }

        float contentH = Height(inner);
        float frameH = wt + pt + contentH + pb + wb;
        float minH = Math.Max(c.OwnF(Property.MIN_HEIGHT), c.OwnF(Property.HEIGHT));
        // max-height (border box): content that does not fit overflows the box (drawn, or clipped by overflow: hidden)
        if (c.Own(Property.MAX_HEIGHT) is float maxH && frameH > maxH + 0.01f && maxH >= minH)
        {
            float room = Math.Max(0, maxH - wt - pt - pb - wb);
            var all = inner;
            inner = new List<LItem> { new LRow { Height = room, Draw = (ctx, top) => new Paginator(ctx, top, -100000, null).Place(all) } };
            contentH = room;
            frameH = wt + pt + contentH + pb + wb;
        }
        float filler = minH > frameH ? minH - frameH : 0;
        if (c.El is Div { ContainingBlock: true } or Cell && inner.Any(it => it is LRow { Abs: not null }))
            inner = ResolveAbsolute(inner, boxX + wl, boxW - wl - wr, pt + contentH + filler + pb, pt, innerW);

        var deco = new Deco { X = boxX, Width = boxW, Bg = c.Own(Property.BACKGROUND) as Background, BgImage = c.Own(Property.BACKGROUND_IMAGE) as BackgroundImage, Top = bt, Bottom = bb, Left = bl, Right = br,
            Radius = (c.Own(Property.BORDER_RADIUS) as BorderRadius)?.Radius ?? 0, Shadows = c.Own(Property.BOX_SHADOW) as BoxShadow[] };
        var start = new LBlockStart { Deco = deco.IsEmpty ? null : deco, KeepTogether = c.Own(Property.KEEP_TOGETHER) is true,
            Destination = c.Own(Property.DESTINATION) as string, X = boxX, Width = boxW, Placed = (c.El as Div)?.OnPlaced,
            MarginTop = OwnMargins.Of(c.El)?.top ?? mt, InsetTop = wt + pt, InsetBottom = pb + wb, MarginBottom = OwnMargins.Of(c.El)?.bottom ?? mb };
        var items = new List<LItem>();
        // negative margins (CSS) and paddings (pdfHTML accepts them) pull the following content up
        if (mt != 0) items.Add(LRow.Space(mt, true));
        items.Add(start);
        if (wt + pt != 0) items.Add(LRow.Space(wt + pt));
        items.AddRange(inner);
        if (filler > 0) { var f = LRow.Space(filler); f.Fragmentable = true; items.Add(f); }
        if (wb + pb != 0) items.Add(LRow.Space(wb + pb));
        items.Add(new LBlockEnd { Start = start });
        if (mb != 0) items.Add(LRow.Space(mb, true));
        ComputeTotals(items);
        return items;
    }

    internal static float Height(IEnumerable<LItem> items) => items.OfType<LRow>().Sum(r => r.Height);

    /// <summary>Positions the absolutely positioned boxes of a containing block (its padding box x, width and height).</summary>
    private static List<LItem> ResolveAbsolute(List<LItem> inner, float cbX, float cbW, float cbH, float paddingTop, float contentW)
    {
        var res = new List<LItem>(inner.Count);
        float above = 0;
        foreach (var it in inner)
        {
            if (it is LRow { Abs: { } a })
            {
                // the row's own top is `above` below the content top; the box is drawn relative to the padding box top
                float staticTop = a.Pos.PdfHtml ? 0 : paddingTop + above, up = paddingTop + above;
                var r = a.Resolve(cbX, cbW, cbH, staticTop, contentW);
                var draw = r.Draw!;
                res.Add(new LRow { Height = 0, OutOfFlow = true, Anchored = true, Draw = (dc, t) => draw(dc, t + up) });
                continue;
            }
            if (it is LRow row) above += row.Height;
            res.Add(it);
        }
        return res;
    }

    /// <summary>Intrinsic widths of an absolutely positioned box (its own Abs marker does not make it zero).</summary>
    private static (float min, float max) IntrinsicNoAbs(Div d, Ctx c)
    {
        var abs = d.Abs;
        d.Abs = null;
        try { return Intrinsic(d, c); }
        finally { d.Abs = abs; }
    }


    /// <summary>Fills LBlockStart.Total for every block in the list.</summary>
    internal static void ComputeTotals(List<LItem> items)
    {
        var stack = new Stack<(LBlockStart s, float acc)>();
        float running = 0;
        foreach (var it in items)
        {
            if (it is LBlockStart s) stack.Push((s, running));
            else if (it is LRow r) running += r.Height;
            else if (it is LBlockEnd e && stack.Count > 0)
            {
                var (st, acc) = stack.Pop();
                st.Total = running - acc;
            }
        }
    }

    // ================================================================ paragraphs / text

    internal sealed class Run
    {
        public string Text = "";
        public PdfFont Font = null!;
        public float Size, CharSpacing, WordSpacing, Rise, HScale = 100, Opacity = 1;
        public Color Color = ColorConstants.BLACK;
        public bool BoldSim, ItalicSim;
        /// <summary>Bold was asked for: a part drawn in a font without a bold weight is emboldened (<see cref="Property.FONT_SYNTHESIS_BOLD"/>).</summary>
        public bool SynthBold;
        /// <summary>U+00A0 is measured and drawn with the space glyph (<see cref="Property.NBSP_AS_SPACE"/>).</summary>
        public bool NbspAsSpace;
        /// <summary>The characters whose glyphs are drawn for <paramref name="s"/>: U+00A0 becomes U+0020 when <see cref="NbspAsSpace"/>.</summary>
        public string Glyphs(string s) => NbspAsSpace && s.IndexOf('\u00A0') >= 0 ? s.Replace('\u00A0', ' ') : s;
        public List<Underline>? Underlines;
        public Background? Bg;
        public PdfAction? Action;
        public string? Destination;
        public int? RenderMode;
        public Color? StrokeColor;
        public float? StrokeWidth;
        public Image? Img;
        /// <summary>An inline-block box (laid out again where it is drawn) and the context it was measured in.</summary>
        public InlineBox? Box;
        public Ctx? BoxCtx;
        /// <summary>An atomic inline box (image or inline-block): sized by ImgW/ImgH and the Img* margins.</summary>
        public bool IsBox => Img != null || Box != null;
        public float ImgW, ImgH;
        public float InlineStart, InlineEnd;          // space before / after the text: an inline box's start / end margin, border and padding
        public float ImgMT, ImgMR, ImgMB, ImgML;    // margins of an inline image (negative ones too): its margin box sits on the line
        public VerticalAlignment? ImgVAlign;        // CSS vertical-align top / middle / bottom of an inline image (null = baseline)
        public bool IsTab;
        /// <summary>The inline box's own line-height (HTML); null = the paragraph's.</summary>
        public Leading? Lead;
        /// <summary>The font the style asked for when <see cref="Font"/> is a fallback (both count for line-height: normal).</summary>
        public PdfFont? Primary;
        public Run Clone() => (Run)MemberwiseClone();

        public float Measure(string s)
        {
            if (IsBox) return ImgML + ImgW + ImgMR;
            s = Glyphs(s);
            float w = Font.GetWidth(s, Size);
            int n = s.Length;
            if (CharSpacing != 0) w += CharSpacing * n;
            if (WordSpacing != 0) w += WordSpacing * s.Count(ch => ch == ' ');
            return w * HScale / 100f;
        }
        public float Ascent => IsBox ? ImgMT + ImgH + ImgMB : Font.GetAscent(Size) + Rise;
        public float Descent => IsBox ? 0 : Font.GetDescent(Size) + Rise;
    }

    private static readonly Dictionary<string, PdfFont> StdVariants = new();

    internal static PdfFont ResolveFont(Ctx c, out bool boldSim, out bool italicSim)
    {
        var font = c.Get(Property.FONT) as PdfFont ?? DefaultFont;
        boldSim = c.B(Property.BOLD_SIMULATION);
        italicSim = c.B(Property.ITALIC_SIMULATION);
        if ((boldSim || italicSim) && font is PdfType1Font t1)
        {
            string n = t1.GetFontName();
            string family = n.StartsWith("Times") ? "Times" : n.StartsWith("Courier") ? "Courier" : n.StartsWith("Helvetica") ? "Helvetica" : "";
            if (family.Length > 0)
            {
                bool bold = boldSim || t1.IsBold(), italic = italicSim || t1.IsItalic();
                string name = family switch
                {
                    "Times" => bold && italic ? "Times-BoldItalic" : bold ? "Times-Bold" : italic ? "Times-Italic" : "Times-Roman",
                    _ => family + (bold && italic ? "-BoldOblique" : bold ? "-Bold" : italic ? "-Oblique" : "")
                };
                lock (StdVariants)
                {
                    if (!StdVariants.TryGetValue(name, out var f)) StdVariants[name] = f = PdfFontFactory.CreateFont(name);
                    font = f;
                }
                boldSim = italicSim = false;
            }
        }
        return font;
    }

    internal static PdfFont DefaultFont
    {
        get
        {
            lock (StdVariants)
            {
                if (!StdVariants.TryGetValue(StandardFonts.HELVETICA, out var f)) StdVariants[StandardFonts.HELVETICA] = f = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
                return f;
            }
        }
    }

    internal static Run MakeRun(Ctx c, string text)
    {
        var r = new Run { Text = text };
        r.Font = ResolveFont(c, out r.BoldSim, out r.ItalicSim);
        r.SynthBold = c.B(Property.FONT_SYNTHESIS_BOLD);
        if (r.SynthBold && !r.Font.IsBold()) r.BoldSim = true;
        r.NbspAsSpace = c.B(Property.NBSP_AS_SPACE);
        r.Size = c.F(Property.FONT_SIZE, 12);
        r.Color = c.Get(Property.FONT_COLOR) as Color ?? ColorConstants.BLACK;
        r.Opacity = c.F(Property.FONT_OPACITY, 1) * c.OwnF(Property.OPACITY, 1);
        r.CharSpacing = c.F(Property.CHARACTER_SPACING);
        r.WordSpacing = c.F(Property.WORD_SPACING);
        r.HScale = c.F(Property.HORIZONTAL_SCALING, 1) * 100;
        r.Rise = c.OwnF(Property.TEXT_RISE);
        r.Underlines = c.Get(Property.UNDERLINE) as List<Underline>;
        r.Bg = c.El.GetOwnProperty(Property.TEXT_BACKGROUND) as Background;
        r.Action = c.Own(Property.ACTION) as PdfAction;
        r.Destination = c.El is Text ? c.Own(Property.DESTINATION) as string : null;
        r.RenderMode = c.Get(Property.TEXT_RENDERING_MODE) as int?;
        r.StrokeColor = c.Get(Property.STROKE_COLOR) as Color;
        r.StrokeWidth = c.Get(Property.STROKE_WIDTH) as float?;
        if (c.El is Text) { r.InlineStart = c.OwnF(Property.INLINE_START_SPACING); r.InlineEnd = c.OwnF(Property.INLINE_END_SPACING); r.Lead = c.Own(Property.LEADING) as Leading; }
        return r;
    }

    /// <summary>
    /// Uses the FONT_FALLBACK fonts for characters the primary font cannot display; Khmer that none of them can draw
    /// uses the built-in Hanuman (never "?" or empty boxes, also with the default Helvetica).
    /// </summary>
    private static IEnumerable<Run> SplitByFontCoverage(Run run, Ctx c)
    {
        var fallbacks = c.Get(Property.FONT_FALLBACK) as PdfFont[] ?? Array.Empty<PdfFont>();
        bool Uncovered(int cp) => !run.Font.ContainsGlyph(cp) && !fallbacks.Any(f => f.ContainsGlyph(cp));
        if (run.Text.Length == 0 || fallbacks.Length == 0 && !run.Text.Any(ch => BuiltInFonts.IsKhmer(ch) && Uncovered(ch)))
        {
            yield return run;
            yield break;
        }
        bool bold = run.Font.IsBold() || run.BoldSim;
        PdfFont Pick(int cp)
        {
            if (cp < 0x20 || cp == 0x200B || cp == 0x200C || cp == 0x200D || run.Font.ContainsGlyph(cp)) return run.Font;
            foreach (var f in fallbacks) if (f.ContainsGlyph(cp)) return f;
            return BuiltInFonts.IsKhmer(cp) ? BuiltInFonts.Khmer(bold) : run.Font;
        }
        var text = run.Text;
        var sb = new System.Text.StringBuilder();
        PdfFont? current = null;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            int len = cp > 0xFFFF ? 2 : 1;
            // combining marks and Khmer signs stay with their base character's font
            bool attach = current != null && (NetCompat.GetUnicodeCategory(cp) is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark || cp == 0x17D2 || (cp == ' ' && sb.Length > 0));
            var f = attach ? current! : Pick(cp);
            if (current != null && f != current && sb.Length > 0)
            {
                yield return CloneRun(run, sb.ToString(), current);
                sb.Clear();
            }
            current = f;
            sb.Append(text, i, len);
            i += len - 1;
        }
        if (sb.Length > 0) yield return CloneRun(run, sb.ToString(), current!);
    }

    private static Run CloneRun(Run r, string text, PdfFont font)
    {
        var n = r.Clone();
        n.Text = text;
        if (font != r.Font) n.Primary = r.Primary ?? r.Font;
        n.Font = font;
        if (n.SynthBold) n.BoldSim = !font.IsBold();
        else if (BuiltInFonts.IsKhmerBold(font)) n.BoldSim = false; // the built-in Hanuman Bold is a real bold face
        return n;
    }

    /// <param name="widthsOnly">Only the widths are needed (min/max-content): inline-block heights are not laid out.
    /// Laying them out here made nested inline-blocks take exponential time.</param>
    internal static List<Run> BuildRuns(Paragraph p, Ctx pc, float avail, bool widthsOnly = false)
    {
        var runs = new List<Run>();
        foreach (var child in p.Children)
        {
            var cc = pc.Child(child);
            switch (child)
            {
                case Text t:
                {
                    var pieces = SplitByFontCoverage(MakeRun(cc, t.GetText().Replace("\r\n", "\n").Replace('\r', '\n')), cc).ToList();
                    // the inline box's start / end spacing belongs to its first / last piece only
                    for (int k = 0; k < pieces.Count; k++)
                    {
                        if (k > 0) pieces[k].InlineStart = 0;
                        if (k < pieces.Count - 1) pieces[k].InlineEnd = 0;
                    }
                    runs.AddRange(pieces);
                    break;
                }
                case Tab:
                {
                    var r = MakeRun(cc, " ");
                    r.IsTab = true;
                    runs.Add(r);
                    break;
                }
                case Image img:
                {
                    var r = MakeRun(cc, "￼");
                    var (w, h) = ImageSize(img, avail, float.MaxValue);
                    r.Img = img; r.ImgW = w; r.ImgH = h;
                    r.ImgMT = cc.OwnF(Property.MARGIN_TOP); r.ImgMR = cc.OwnF(Property.MARGIN_RIGHT);
                    r.ImgMB = cc.OwnF(Property.MARGIN_BOTTOM); r.ImgML = cc.OwnF(Property.MARGIN_LEFT);
                    r.ImgVAlign = cc.Own(Property.VERTICAL_ALIGNMENT) as VerticalAlignment?;
                    runs.Add(r);
                    break;
                }
                case InlineBox ib:
                {
                    // shrink-to-fit width (CSS 2.1 10.3.9): min(max(min-content, available), max-content); margins included
                    var r = MakeRun(cc, "￼");
                    var (mi, ma) = BoxIntrinsic(ib, cc);
                    float w = Math.Min(Math.Max(mi, avail), ma);
                    r.Box = ib; r.BoxCtx = cc; r.ImgW = w; r.ImgH = widthsOnly ? 0 : BoxHeight(ib, cc, w);
                    r.Rise -= ib.Baseline;
                    r.ImgVAlign = cc.Own(Property.VERTICAL_ALIGNMENT) as VerticalAlignment?;
                    runs.Add(r);
                    break;
                }
            }
        }
        return runs;
    }

    /// <summary>Min/max-content of an inline-block (cached per layout pass).</summary>
    private static (float min, float max) BoxIntrinsic(InlineBox ib, Ctx cc)
    {
        if (ib.Intrinsic is { } v && ReferenceEquals(ib.IntrinsicProbe, cc.Probe) && ib.IntrinsicLimit == cc.OverflowLimit) return v;
        var r = Intrinsic(ib.Box, cc.Child(ib.Box));
        ib.Intrinsic = r; ib.IntrinsicProbe = cc.Probe; ib.IntrinsicLimit = cc.OverflowLimit;
        return r;
    }

    /// <summary>Height of an inline-block laid out at the given width (cached per width and layout pass).</summary>
    private static float BoxHeight(InlineBox ib, Ctx cc, float w)
    {
        if (ib.MeasuredW == w && ReferenceEquals(ib.MeasuredProbe, cc.Probe) && ib.MeasuredLimit == cc.OverflowLimit) return ib.MeasuredH;
        float h = Height(LayoutBlock(ib.Box, cc, 0, w));
        ib.MeasuredW = w; ib.MeasuredH = h; ib.MeasuredProbe = cc.Probe; ib.MeasuredLimit = cc.OverflowLimit;
        return h;
    }

    internal sealed class Atom
    {
        public Run R = null!;
        public string Text = "";
        public float Width;
        public bool Space, Newline;
        /// <summary>No break opportunity before this atom: it continues the previous atom's word in another run (CSS: line
        /// breaking ignores inline box boundaries, "PREMIUM&lt;sup&gt;PAYOR&lt;/sup&gt;" is one word).</summary>
        public bool Glued;
        public float YOff;     // images: bottom of the margin box relative to the baseline (vertical-align)
        /// <summary>Empty space of an inline box's start or end (margin + border + padding): no break opportunity at it.</summary>
        public bool Spacer;
    }

    internal sealed class Line
    {
        public readonly List<Atom> Atoms = new();
        public float Width, Ascent, Descent, Height, Baseline;
        /// <summary>Height that must fit on the page (pdfHTML: the text without the leading below; else the height).</summary>
        public float FitHeight;
        public bool HardBreak, IsLast;
        public float Indent;
        /// <summary>Floats: offset of the line from the left of the paragraph, its width (null = full) and the space above it.</summary>
        public float X, Gap;
        public float? W;
    }

    /// <summary>
    /// Available band for a line beside floats: given its offset below the paragraph's content top and its height, the
    /// left offset and width it may use, and the offset where the band next changes (null = never).
    /// </summary>
    internal delegate (float x, float w, float? next) LineBand(float y, float h);

    private static bool IsCjk(char ch) => (ch >= 0x2E80 && ch <= 0x9FFF) || (ch >= 0xAC00 && ch <= 0xD7AF) || (ch >= 0xF900 && ch <= 0xFAFF) || (ch >= 0xFF00 && ch <= 0xFFEF);

    internal static List<Atom> Tokenize(List<Run> runs)
    {
        var atoms = new List<Atom>();
        bool open = false; // the previous run ended inside a word: no break opportunity before the next one
        foreach (var r in runs)
        {
            if (r.IsBox || r.IsTab) { atoms.Add(new Atom { R = r, Text = r.Text, Width = r.IsTab ? 0 : r.Measure(r.Text) }); open = false; continue; }
            if (r.InlineStart != 0)
            {
                // the start spacing sticks to the following text; a break opportunity before it stays (space before the box)
                atoms.Add(new Atom { R = r, Text = "", Width = r.InlineStart, Spacer = true, Glued = open });
                open = true;
            }
            if (r.Text.Length == 0)
            {
                if (r.InlineEnd != 0) atoms.Add(new Atom { R = r, Text = "", Width = r.InlineEnd, Spacer = true, Glued = open });
                continue;
            }
            var word = new System.Text.StringBuilder();
            bool glue = open;
            void Flush()
            {
                if (word.Length == 0) return;
                var s = word.ToString();
                atoms.Add(new Atom { R = r, Text = s, Width = r.Measure(s), Glued = glue });
                glue = false;
                word.Clear();
            }
            void Break() { Flush(); glue = false; }
            var khmerBreaks = TextBreaking.KhmerLineBreaking switch
            {
                KhmerLineBreakMode.Dictionary => KhmerWordBreaker.BreakOpportunities(r.Text),
                KhmerLineBreakMode.SyllableBoundaries => Kernel.Font.Shaping.KhmerShaper.SyllableBreakOpportunities(r.Text),
                _ => null
            };
            for (int ci = 0; ci < r.Text.Length; ci++)
            {
                char ch0 = r.Text[ci];
                char ch = ch0 == '\t' ? ' ' : ch0;
                if (khmerBreaks != null && khmerBreaks[ci]) Break();
                if (ch == '\u200B') { Break(); atoms.Add(new Atom { R = r, Text = "", Width = 0, Space = true }); } // a break opportunity, never drawn (fonts often lack the glyph)
                else if (ch is '\u2060' or '\uFEFF') { } // word joiner: invisible, no break
                else if (ch == '\n') { Break(); atoms.Add(new Atom { R = r, Newline = true }); }
                else if (ch == ' ') { Break(); atoms.Add(new Atom { R = r, Text = " ", Width = r.Measure(" "), Space = true }); }
                else if (IsCjk(ch)) { Break(); word.Append(ch); Break(); }
                // UAX #14 (LB25, as in browsers): no break between '-' or '/' and a following digit ("17/07/2036", "-5")
                else if (ch is '-' or '/' && ci + 1 < r.Text.Length && char.IsDigit(r.Text[ci + 1])) word.Append(ch);
                else if (ch == '-' || ch == '–' || ch == '/' || ch == '­') { word.Append(ch); Break(); }
                else if (ch is ',' or ';' or ')' or ']' or '}' && ci + 1 < r.Text.Length && r.Text[ci + 1] is '(' or '[' or '{') { word.Append(ch); Break(); }
                else word.Append(ch);
            }
            open = word.Length > 0;
            Flush();
            if (r.InlineEnd != 0)
            {
                atoms.Add(new Atom { R = r, Text = "", Width = r.InlineEnd, Spacer = true, Glued = open });
                open = true;
            }
        }
        return atoms;
    }

    /// <summary>An image that shrinks with its container: auto-scaled, or sized in percent in HTML.</summary>
    private static bool Compressible(Image img) =>
        img.AutoScaleW || img.CssCompressible == true || img.GetOwnProperty(Property.WIDTH) is UnitValue u && u.IsPercentValue();

    /// <summary>Widest unbreakable unit of text: an atom together with the atoms glued to it.</summary>
    private static float WidestWord(List<Atom> atoms)
    {
        float best = 0, cur = 0;
        foreach (var a in atoms)
        {
            if (a.Space || a.Newline || a.R.IsTab) { cur = 0; continue; }
            cur = a.Glued ? cur + a.Width : a.Width;
            best = Math.Max(best, cur);
        }
        return best;
    }

    /// <summary>Pieces a word wider than the line may be split into: Khmer syllables, otherwise grapheme clusters.</summary>
    private static IEnumerable<string> SplitUnits(string text)
    {
        var syl = Kernel.Font.Shaping.KhmerShaper.SyllableBreakOpportunities(text);
        int start = 0;
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            int end = elements.ElementIndex + ((string)elements.Current).Length;
            // inside Khmer text, only cut where a new syllable starts
            if (syl != null && end < text.Length && Kernel.Font.Shaping.KhmerShaper.IsKhmer(text[end]) && !syl[end]) continue;
            yield return text[start..end];
            start = end;
        }
        if (start < text.Length) yield return text[start..];
    }

    /// <summary>Rounds a length (in points) to whole CSS pixels, as browsers do with font metrics.</summary>
    private static float RoundPx(float pt) => MathF.Floor(pt / 0.75f + 0.5f) * 0.75f;
    private static float FloorPx(float pt) => MathF.Floor(pt / 0.75f + 0.001f) * 0.75f;
    /// <summary>A length in points truncated to Blink's LayoutUnit precision (1/64 CSS px).</summary>
    private static float LayoutUnit(float pt) => MathF.Floor(pt / 0.75f * 64 + 0.001f) / 64 * 0.75f;
    private static float CeilLayoutUnit(float pt) => MathF.Ceiling(pt / 0.75f * 64 - 0.001f) / 64 * 0.75f;

    /// <param name="overflowRoom">how far a word longer than the line may stick out of it (HTML) before it is split</param>
    internal static List<Line> BreakLines(List<Atom> atoms, float width, float firstIndent, float tabWidth, Leading leading, float defaultSize, Run? defaultRun, float overflowRoom = 0, LineBand? band = null)
    {
        var lines = new List<Line>();
        var line = new Line { Indent = firstIndent };
        float avail = width - firstIndent;
        float used = 0, strut = 0;
        if (band != null) { var s0 = new Line(); Metrics(s0); strut = s0.Height; }

        // beside floats: the line uses the band free at its position (CSS 2.1 9.5)
        void Band()
        {
            if (band == null) return;
            var (bx, bw, _) = band(used + line.Gap, strut);
            line.X = bx; line.W = bw;
            avail = bw - line.Indent;
        }
        // nothing fits next to the floats: the line moves down to where the band changes
        bool MoveDown()
        {
            if (band == null || line.W == null || line.W >= width - 0.01f) return false;
            var (_, _, next) = band(used + line.Gap, strut);
            if (next == null || next.Value <= used + line.Gap + 0.01f) return false;
            line.Gap = next.Value - used;
            Band();
            return true;
        }

        void Finish(bool hard)
        {
            // pdfHTML keeps a space before a forced break (<br>): it counts when the line is centred or right-aligned
            if (!(hard && leading.PdfHtml))
            while (line.Atoms.Count > 0 && line.Atoms[^1].Space) { line.Width -= line.Atoms[^1].Width; line.Atoms.RemoveAt(line.Atoms.Count - 1); }
            line.HardBreak = hard;
            Metrics(line);
            lines.Add(line);
            used += line.Gap + line.Height;
            line = new Line();
            avail = width;
            Band();
        }
        Band();

        for (int i = 0; i < atoms.Count; i++)
        {
            var a = atoms[i];
            if (a.Newline)
            {
                if (line.Atoms.Count == 0) line.Atoms.Add(new Atom { R = a.R, Text = "", Width = 0 });
                Finish(true);
                continue;
            }
            if (a.R.IsTab)
            {
                float pos = line.Width;
                float next = (float)(Math.Floor(pos / tabWidth) + 1) * tabWidth;
                a = new Atom { R = a.R, Text = "", Width = next - pos, Space = true };
                if (next > avail) { Finish(false); continue; }
            }
            if (a.Space && line.Atoms.Count == 0 && lines.Count > 0 && !lines[^1].HardBreak) continue; // no leading spaces after a soft wrap
            // a word that continues in the next runs (inline boxes) without a break opportunity moves as one unit
            int last = i;
            float gw = a.Width;
            if (!a.Space) while (last + 1 < atoms.Count && atoms[last + 1].Glued) gw += atoms[++last].Width;
            void AddGroup() { for (int k = i; k <= last; k++) { line.Atoms.Add(atoms[k]); line.Width += atoms[k].Width; } i = last; }
            if (line.Width + gw <= avail + 0.001f || a.Space) { AddGroup(); continue; }
            if (line.Atoms.Any(x => !x.Space)) Finish(false);
            while (gw > avail + 0.001f && line.Atoms.Count == 0 && MoveDown()) { }
            if (gw <= avail + overflowRoom + 0.001f) { AddGroup(); continue; }
            // a word longer than the whole line: its pieces in different runs may break apart, then it splits by characters
            if (last > i && a.Width <= avail + overflowRoom + 0.001f) { line.Atoms.Add(a); line.Width += a.Width; continue; }
            if (a.R.IsBox) { line.Atoms.Add(a); line.Width += a.Width; Finish(false); continue; }
            var sb = new System.Text.StringBuilder();
            foreach (var te in SplitUnits(a.Text))
            {
                float w = a.R.Measure(sb + te);
                if (w > avail - line.Width && sb.Length > 0)
                {
                    var s = sb.ToString();
                    var part = new Atom { R = a.R, Text = s, Width = a.R.Measure(s) };
                    line.Atoms.Add(part); line.Width += part.Width;
                    Finish(false);
                    sb.Clear();
                }
                sb.Append(te);
            }
            if (sb.Length > 0) { var s = sb.ToString(); var part = new Atom { R = a.R, Text = s, Width = a.R.Measure(s) }; line.Atoms.Add(part); line.Width += part.Width; }
        }
        if (line.Atoms.Count > 0 || lines.Count == 0) Finish(false);
        if (lines.Count > 0) lines[^1].IsLast = true;
        return lines;

        void Metrics(Line l)
        {
            float asc = 0, desc = 0, maxSize = 0;
            var used = l.Atoms.Count > 0 ? l.Atoms.Select(x => x.R).Distinct() : (defaultRun != null ? new[] { defaultRun } : Array.Empty<Run>());
            foreach (var r in used)
            {
                asc = Math.Max(asc, r.Ascent);
                desc = Math.Min(desc, r.Descent);
                maxSize = Math.Max(maxSize, r.IsBox ? 0 : r.Size);
            }
            if (maxSize == 0) maxSize = defaultSize;
            if (leading.Type == Leading.NORMAL || leading.Css)
            {
                // CSS line box (Blink): the strut and every inline box are line-height tall, with the font's rounded
                // ascent A and descent D inside and the half-leading above them floored to whole px; line-height: normal
                // is A + D + line gap of each font used on the line (fallback fonts included), else only the box's
                // primary font counts. The line box spans the highest and the lowest of these boxes.
                float up = 0, down = 0, contentA = 0, contentD = 0;
                bool content = false, boxes = false;
                void Add(float u, float d) { up = Math.Max(up, u); down = Math.Max(down, d); }
                void AddFont(PdfFont f, float size, float rise, Leading? own = null)
                {
                    var lp = own != null && own.PdfHtml == leading.PdfHtml ? own : leading;
                    var (a, d, g) = f.GetLineMetrics();
                    if (lp.PdfHtml)
                    {
                        // iText LineHeightHelper: no pixel rounding, half-leading split evenly; standard fonts use their AFM metrics
                        (a, d) = f.GetITextMetrics();
                        float fa = a * size, fd = d * size;
                        float flh = lp.Type switch { Leading.NORMAL => Math.Max(1.15f * size, fa + fd), Leading.FIXED => lp.Value, _ => lp.Value * size };
                        float half = (flh - fa - fd) / 2;
                        // text rise (sup, sub) moves the glyphs but not the line box (LineHeightHelper ignores it)
                        Add(fa + half, fd + half);
                        if (content) { contentA = Math.Max(contentA, fa); contentD = Math.Max(contentD, fd); }
                        return;
                    }
                    float A = RoundPx(a * size), D = RoundPx(d * size);
                    // a factor applies to the font size as a LayoutUnit (1/64 px, truncated) and truncates again (Blink)
                    float lh = lp.Type switch { Leading.NORMAL => A + D + RoundPx(g * size), Leading.FIXED => lp.Value, _ => LayoutUnit(lp.Value * LayoutUnit(size)) };
                    float above = A + FloorPx((lh - A - D) / 2);
                    Add(above + rise, lh - above - rise);
                }
                if (defaultRun != null && !defaultRun.IsBox) AddFont(defaultRun.Font, defaultRun.Size, 0);
                content = true;
                float xMid = defaultRun != null && !defaultRun.IsBox ? defaultRun.Font.GetXHeightRatio() * defaultRun.Size / 2 : 0;
                foreach (var r in used)
                {
                    if (r.IsBox)
                    {
                        boxes = true;
                        float ih = r.Ascent;
                        if (r.ImgVAlign == VerticalAlignment.MIDDLE) Add(ih / 2 + xMid, ih / 2 - xMid);
                        else if (r.ImgVAlign == null) Add(ih + r.Rise, -r.Rise);
                        continue;
                    }
                    var rl = r.Lead ?? leading;
                    if (rl.Type != Leading.NORMAL && !leading.PdfHtml) { AddFont(r.Primary ?? r.Font, r.Size, r.Rise, r.Lead); continue; }
                    AddFont(r.Font, r.Size, r.Rise, r.Lead);
                    if (r.Primary != null) AddFont(r.Primary, r.Size, r.Rise, r.Lead);
                }
                // boxes aligned to the line box (vertical-align top / bottom) only grow it when taller than the rest
                foreach (var r in used)
                    if (r.IsBox && r.ImgVAlign is VerticalAlignment.TOP or VerticalAlignment.BOTTOM && r.Ascent > up + down)
                    {
                        if (r.ImgVAlign == VerticalAlignment.TOP) down = r.Ascent - up; else up = r.Ascent - down;
                    }
                foreach (var a in l.Atoms)
                    if (a.R.IsBox)
                        a.YOff = a.R.ImgVAlign switch
                        {
                            VerticalAlignment.TOP => up - a.R.Ascent,
                            VerticalAlignment.BOTTOM => -down,
                            VerticalAlignment.MIDDLE => xMid - a.R.Ascent / 2,
                            _ => a.R.Rise
                        };
                l.Ascent = asc; l.Descent = desc; l.Height = up + down; l.Baseline = up;
                // pdfHTML: a line fits on the page when its text (ascent + descent of its fonts) fits below the line's top;
                // the leading below it may run past the page area (iText lays a line out before applying line-height)
                l.FitHeight = leading.PdfHtml && !boxes && contentA + contentD > 0 ? Math.Min(l.Height, contentA + contentD) : l.Height;
                return;
            }
            bool hasImage = l.Atoms.Any(x => x.R.IsBox);
            float h = leading.Type == Leading.FIXED ? leading.Value : leading.Value * maxSize;
            if (hasImage) h = Math.Max(h, asc - desc + maxSize * (leading.Value - 1));
            l.Ascent = asc; l.Descent = desc; l.Height = h;
            l.Baseline = (h - (asc - desc)) / 2 + asc;
        }
    }

    private static List<LItem> LayoutParagraph(Paragraph p, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            var runs = BuildRuns(p, c, iw);
            var defaultRun = MakeRun(c, "");
            var lead = c.Get(Property.LEADING) as Leading ?? new Leading(Leading.MULTIPLIED, 1.35f);
            var atoms = Tokenize(runs);
            if (c.Probe != null)
            {
                // a word longer than the line overflows it in a browser (AIAPdfEngine splits it)
                float widest = WidestWord(atoms);
                if (widest > iw + 0.01f) c.Probe.Record(ix + widest);
            }
            float room = c.OverflowLimit is float lim ? Math.Max(0, lim - (ix + iw)) : 0;
            LineBand? band = null;
            if (c.FloatArea is { HasFloats: true } fa)
            {
                float y0 = c.ContentY, cx = ix, cw = iw;
                band = (y, h) => { var (l, r, next) = fa.Band(y0 + y, h, cx, cw); return (l - cx, r - l, next - y0); };
            }
            var lines = BreakLines(atoms, iw, c.OwnF(Property.FIRST_LINE_INDENT), p.TabWidth, lead, defaultRun.Size, defaultRun, room, band);
            var align = c.Get(Property.TEXT_ALIGNMENT) is TextAlignment ta ? ta : TextAlignment.LEFT;
            var rows = new List<LItem>();
            int orphans = (c.Get(Property.ORPHANS_CONTROL) as ParagraphOrphansControl)?.GetMinOrphans() ?? 1;
            var widowsControl = c.Get(Property.WIDOWS_CONTROL) as ParagraphWidowsControl;
            int widows = widowsControl?.GetMinWidows() ?? 1;
            var group = lines.Count > 1 && (orphans > 1 || widows > 1)
                ? new LineGroup { Orphans = orphans, Widows = widows, MaxMove = widowsControl?.GetMaxLinesToMove() ?? int.MaxValue } : null;
            foreach (var line in lines)
            {
                var l = line;
                var row = new LRow { Height = l.Gap + l.Height, Baseline = l.Gap + l.Baseline, FitHeight = l.FitHeight > 0 ? l.Gap + l.FitHeight : 0,
                    Draw = (ctx, top) => DrawLine(ctx, l, ix + l.X, l.W ?? iw, top - l.Gap - l.Baseline, align) };
                if (group != null) { row.Group = group; row.LineIndex = group.Lines.Count; group.Lines.Add(row); }
                rows.Add(row);
            }
            return rows;
        });
    }

    private sealed class Segment
    {
        public Run R = null!;
        public string Text = "";
        public float X, Width, YOff;
    }

    internal static void DrawLine(DrawContext ctx, Line line, float x, float width, float baseline, TextAlignment align)
    {
        float rawBaseline = baseline;
        baseline = ctx.SnapY(baseline);
        float free = width - line.Indent - line.Width;
        float startX = x + line.Indent;
        float extraPerSpace = 0;
        bool justify = (align == TextAlignment.JUSTIFIED && !line.IsLast && !line.HardBreak) || align == TextAlignment.JUSTIFIED_ALL;
        if (align == TextAlignment.CENTER) startX += Math.Max(0, free) / 2; // an overflowing line stays start-aligned (CSS)
        else if (align == TextAlignment.RIGHT) startX += Math.Max(0, free);
        else if (justify && free > 0)
        {
            int spaces = line.Atoms.Count(a => a.Space);
            if (spaces > 0) extraPerSpace = free / spaces;
        }

        // Merge atoms into segments drawn with a single Tj.
        var segs = new List<Segment>();
        float cx = startX;
        Segment? cur = null;
        foreach (var a in line.Atoms)
        {
            float w = a.Width + (a.Space ? extraPerSpace : 0);
            if (a.Spacer) { cx += w; cur = null; continue; }
            bool breakSeg = cur == null || cur.R != a.R || a.R.IsBox || a.R.IsTab || ((extraPerSpace != 0 || a.R.WordSpacing != 0) && (a.Space || cur.Text.EndsWith(' ')));
            if (a.Space && (extraPerSpace != 0 || a.R.IsTab))
            {
                // spaces are only advanced, but keep underline / background continuous
                if (a.R.Underlines != null || a.R.Bg != null || a.R.Action != null) segs.Add(new Segment { R = a.R, Text = "", X = cx, Width = w });
                cx += w; cur = null; continue;
            }
            if (breakSeg) { cur = new Segment { R = a.R, Text = a.Text, X = cx, Width = w, YOff = a.YOff }; segs.Add(cur); }
            else { cur!.Text += a.Text; cur.Width += w; }
            cx += w;
        }

        var c = ctx.Canvas;
        foreach (var s in segs)
        {
            var r = s.R;
            float asc = r.IsBox ? r.Ascent : r.Font.GetAscent(r.Size), desc = r.IsBox ? 0 : r.Font.GetDescent(r.Size);
            if (r.Bg != null)
            {
                c.SaveState();
                if (r.Bg.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(r.Bg.Opacity));
                c.SetFillColor(r.Bg.Color).Rectangle(s.X - r.Bg.ExtraLeft, baseline + r.Rise + desc - r.Bg.ExtraBottom,
                    s.Width + r.Bg.ExtraLeft + r.Bg.ExtraRight, asc - desc + r.Bg.ExtraTop + r.Bg.ExtraBottom).Fill().RestoreState();
            }
            if (r.Img != null)
            {
                // images are boxes: their top edge is snapped on its own, not moved with the text baseline
                float imgTop = ctx.SnapY(rawBaseline + s.YOff + r.ImgMB + r.ImgH);
                c.AddXObjectFittedIntoRectangle(r.Img.XObject, new Rectangle(s.X + r.ImgML, imgTop - r.ImgH, r.ImgW, r.ImgH));
            }
            else if (r.Box != null)
            {
                float boxTop = ctx.SnapY(rawBaseline + s.YOff + r.ImgMB + r.ImgH);
                new Paginator(ctx, boxTop, -100000, null).Place(LayoutBlock(r.Box.Box, r.BoxCtx!, s.X + r.ImgML, r.ImgW));
            }
            else if (s.Text.Length > 0)
            {
                c.SaveState();
                if (r.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(r.Opacity).SetStrokeOpacity(r.Opacity));
                c.SetFillColor(r.Color);
                bool synth = r.BoldSim && r.SynthBold && r.StrokeWidth == null;
                // synthetic bold of a TrueType font: the same font with emboldened outlines, drawn as ordinary text, so every
                // viewer anti-aliases it like regular text (GlyphEmbolden; advances unchanged)
                var boldFont = synth && r.Font is PdfType0Font t0 ? t0.GetSyntheticBold(SyntheticBoldUnits(t0)) : null;
                c.BeginText().SetFontAndSize(boldFont ?? r.Font, r.Size);
                if (r.CharSpacing != 0) c.SetCharacterSpacing(r.CharSpacing);
                if (r.WordSpacing != 0 && r.Font is PdfType1Font) c.SetWordSpacing(r.WordSpacing);
                if (Math.Abs(r.HScale - 100) > 0.01) c.SetHorizontalScaling(r.HScale);
                if (r.Rise != 0) c.SetTextRise(r.Rise);
                float sk = r.ItalicSim ? 0.21f : 0;
                if (boldFont != null) synth = false;   // emboldened outlines: drawn as ordinary filled text, nothing else
                if (synth)
                {
                    // fonts whose outlines cannot be emboldened (CFF): the text and 8 offset copies are added to the clipping
                    // path (Tr 7: the union of all glyph shapes) and that union is filled once. Not a stroke: viewers draw thin
                    // strokes at least one device pixel wide. The copies sit in an ActualText span with empty text, so the
                    // text is extracted once.
                    float e = SyntheticBoldOutset(r.Size);
                    c.SetTextRenderingMode(TextRenderingMode.CLIP);
                    c.BeginInkOnlySpan();
                    for (int k = 0; k < 8; k++)
                    {
                        double a = k * Math.PI / 4;
                        c.SetTextMatrix(1, 0, sk, 1, s.X + (float)(e * Math.Cos(a)), baseline + (float)(e * Math.Sin(a)));
                        c.ShowTextGlyphsOnly(r.Glyphs(s.Text));
                    }
                    c.EndMarkedContent();
                }
                else if (r.BoldSim && boldFont == null)
                {
                    c.SetTextRenderingMode(TextRenderingMode.FILL_STROKE).SetStrokeColor(r.StrokeColor ?? r.Color).SetLineWidth(r.StrokeWidth ?? r.Size / 30f);
                }
                else if (r.RenderMode.HasValue)
                {
                    c.SetTextRenderingMode(r.RenderMode.Value);
                    if (r.StrokeColor != null) c.SetStrokeColor(r.StrokeColor);
                    if (r.StrokeWidth.HasValue) c.SetLineWidth(r.StrokeWidth.Value);
                }
                c.SetTextMatrix(1, 0, sk, 1, s.X, baseline);
                c.ShowText(r.Glyphs(s.Text));
                c.EndText();
                // the clip is the emboldened glyph union: fill a box that surely covers it (Khmer stacks reach far
                // above the ascent and below the descent)
                if (synth) c.Rectangle(s.X - r.Size, baseline + r.Rise - 2 * r.Size, s.Width + 2 * r.Size, 4 * r.Size).Fill();
                c.RestoreState();
            }
            if (r.Underlines != null)
                foreach (var u in r.Underlines)
                {
                    float th = u.Thickness + u.ThicknessMul * r.Size;
                    float uy = baseline + r.Rise + u.YPosition + u.YPositionMul * r.Size;
                    c.SaveState().SetStrokeColor(u.Color ?? r.Color).SetLineWidth(th).MoveTo(s.X, uy).LineTo(s.X + s.Width, uy).Stroke().RestoreState();
                }
            if (r.Action != null) ctx.AddLink(new Rectangle(s.X, baseline + desc, s.Width, asc - desc), r.Action);
            if (r.Destination != null) ctx.AddDestination(r.Destination, s.X, baseline + asc);
        }
    }

    /// <summary>How far synthetic bold grows a glyph outline on each side, in points (fraction of the font size).</summary>
    internal static float SyntheticBoldOutset(float sizePt) => sizePt * SyntheticBoldEm;

    /// <summary>Synthetic bold strength: outline growth on each side in em. See CLAUDE.md "Synthetic bold".</summary>
    internal const float SyntheticBoldEm = 1 / 64f;

    /// <summary><see cref="SyntheticBoldEm"/> in the font's units (the emboldened font variant is size independent).</summary>
    private static int SyntheticBoldUnits(PdfType0Font f) => Math.Max(1, (int)Math.Round(f.Ttf.UnitsPerEm * SyntheticBoldEm));

    /// <summary>Width of the paragraph's text without wrapping (longest hard line).</summary>
    internal static float UnwrappedWidth(Paragraph p, Ctx c) => TextWidths(p, c).max;

    /// <summary>Widest unbreakable word (minimum content width).</summary>
    internal static float MinWordWidth(Paragraph p, Ctx c) => TextWidths(p, c).min;

    /// <summary>Widest unbreakable word and longest hard line of the paragraph's text.</summary>
    private static (float min, float max) TextWidths(Paragraph p, Ctx c)
    {
        var runs = BuildRuns(p, c, 100000, widthsOnly: true);
        var atoms = Tokenize(runs);
        // white space at the end of a line is removed (CSS Text 4.1.3), so it does not count for the max-content width
        float best = 0, cur = 0, trail = 0;
        foreach (var a in atoms)
        {
            if (a.Newline) { best = Math.Max(best, cur - trail); cur = trail = 0; continue; }
            // an image sized in percent counts with its auto size here and not at all for the min-content width
            if (a.R.Img is { } im && Compressible(im)) { cur += a.Width - a.R.ImgW + im.GetImageScaledWidth(); a.Width = 0; trail = 0; continue; }
            float w = a.R.IsTab ? p.TabWidth : a.Width;
            cur += w;
            if (a.Space && !a.R.IsTab) trail += w;
            else if (!a.Spacer) trail = 0;
        }
        return (WidestWord(atoms), Math.Max(best, cur - trail));
    }

    /// <summary>
    /// Min-content and max-content contribution of a block to its container (CSS Sizing 3, as used by table cells):
    /// its margin box at the narrowest width at which nothing overflows and at the width at which nothing wraps.
    /// </summary>
    internal static (float min, float max) Intrinsic(IElement el, Ctx c)
    {
        if (el is Div { OutOfFlow: true } or Div { Abs: not null }) return (0, 0);
        float BorderW(Property p) => (c.Own(p) as Border)?.GetWidth() ?? 0;
        float margins = c.OwnF(Property.MARGIN_LEFT) + c.OwnF(Property.MARGIN_RIGHT);
        float frame = c.OwnF(Property.PADDING_LEFT) + c.OwnF(Property.PADDING_RIGHT) + BorderW(Property.BORDER_LEFT) + BorderW(Property.BORDER_RIGHT);
        switch (el)
        {
            case AreaBreak:
                return (0, 0);
            case Image img:
            {
                bool scalable = Compressible(img) || img.AutoScaleH;
                float w = scalable ? img.GetImageScaledWidth() : ImageSize(img, float.MaxValue, 700).w;
                // HTML: an image is as wide as its CSS size unless that is a percentage (CSS Sizing "compressible");
                // otherwise AIAPdfEngine shrinks images that do not fit (down to 30pt in a table cell)
                float wmin = scalable ? 0 : img.CssCompressible == false ? w : Math.Min(w, 30);
                return (wmin + frame + margins, w + frame + margins);
            }
            case Table t:
            {
                var (mi, ma) = TableIntrinsic(t, c);
                return (mi + margins, ma + margins);
            }
        }
        if (el is FlexContainer or GridContainer && !(c.Own(Property.WIDTH) is UnitValue { } fw0 && fw0.IsPointValue()))
        {
            var (mi, ma) = el is FlexContainer f ? FlexIntrinsic(f, c) : GridIntrinsic((GridContainer)el, c);
            return (mi + frame + margins, ma + frame + margins);
        }
        if (c.Own(Property.WIDTH) is UnitValue own && own.IsPointValue()) return (own.GetValue() + margins, own.GetValue() + margins);
        float min = 0, max = 0;
        switch (el)
        {
            case Paragraph p:
                (min, max) = TextWidths(p, c);
                max += Math.Max(0, c.OwnF(Property.FIRST_LINE_INDENT));
                break;
            case List l:
            {
                var (items, _, indent) = ListSymbols(l, c);
                foreach (var it in items) { var (mi, ma) = Intrinsic(it, c.Child(it)); min = Math.Max(min, mi); max = Math.Max(max, ma); }
                min += indent; max += indent;
                break;
            }
            case Div d:
                foreach (var ch in d.Children) { var (mi, ma) = Intrinsic(ch, c.Child(ch)); min = Math.Max(min, mi); max = Math.Max(max, ma); }
                break;
            case Cell cell:
                foreach (var ch in cell.Children) { var (mi, ma) = Intrinsic(ch, c.Child(ch)); min = Math.Max(min, mi); max = Math.Max(max, ma); }
                break;
        }
        return (min + frame + margins, max + frame + margins);
    }

    // ================================================================ images & separators

    internal static (float w, float h) ImageSize(Image img, float availW, float availH)
    {
        float w = img.ScaledW ?? img.NaturalWidth, h = img.ScaledH ?? img.NaturalHeight;
        if (img.GetOwnProperty(Property.WIDTH) is UnitValue uw)
        {
            float nw = uw.Resolve(availW);
            if (img.GetOwnProperty(Property.HEIGHT) is not float) h = h * nw / w;
            w = nw;
        }
        if (img.GetOwnProperty(Property.HEIGHT) is float fh)
        {
            if (img.GetOwnProperty(Property.WIDTH) is not UnitValue) w = w * fh / h;
            h = fh;
        }
        if (img.AutoScaleW || img.AutoScaleH)
        {
            float f = img.AutoScaleW ? availW / w : float.MaxValue;
            if (img.AutoScaleH && availH < float.MaxValue / 2) f = Math.Min(f, availH / h);
            if (img.AutoScaleW && !img.AutoScaleH) f = availW / w;
            w *= f; h *= f;
        }
        else if (w > availW && !img.NoShrink)
        {
            // AIAPdfEngine shrinks images that would overflow the available width.
            h *= availW / w; w = availW;
        }
        return (w, h);
    }

    private static List<LItem> LayoutImage(Image img, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            var (w, h) = ImageSize(img, iw, 700);
            if (c.Probe != null && !Compressible(img) && !img.AutoScaleH)
            {
                float natural = ImageSize(img, float.MaxValue, 700).w; // AIAPdfEngine shrinks it, a browser lets it overflow
                if (natural > iw + 0.01f) c.Probe.Record(ix + natural);
            }
            double angle = img.GetOwnProperty(Property.ROTATION_ANGLE) is double a ? a : 0;
            float bw = w, bh = h;
            if (angle != 0)
            {
                bw = (float)(Math.Abs(w * Math.Cos(angle)) + Math.Abs(h * Math.Sin(angle)));
                bh = (float)(Math.Abs(w * Math.Sin(angle)) + Math.Abs(h * Math.Cos(angle)));
            }
            float ox = 0;
            var ha = img.GetOwnProperty(Property.HORIZONTAL_ALIGNMENT) is HorizontalAlignment hal ? hal : HorizontalAlignment.LEFT;
            if (ha == HorizontalAlignment.CENTER) ox = (iw - bw) / 2; else if (ha == HorizontalAlignment.RIGHT) ox = iw - bw;
            var action = img.GetOwnProperty(Property.ACTION) as PdfAction;
            float opacity = c.OwnF(Property.OPACITY, 1);
            return new List<LItem>
            {
                new LRow
                {
                    Height = bh,
                    Draw = (ctx, top) =>
                    {
                        float left = ix + ox, bottom = top - bh;
                        var cv = ctx.Canvas;
                        cv.SaveState();
                        if (opacity < 1) cv.SetExtGState(new PdfExtGState().SetFillOpacity(opacity));
                        if (angle != 0)
                        {
                            float cx = left + bw / 2, cy = bottom + bh / 2;
                            cv.ConcatMatrix(1, 0, 0, 1, cx, cy).ConcatMatrix(Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), 0, 0);
                            cv.AddXObjectFittedIntoRectangle(img.XObject, new Rectangle(-w / 2, -h / 2, w, h));
                        }
                        else cv.AddXObjectFittedIntoRectangle(img.XObject, new Rectangle(left, bottom, w, h));
                        cv.RestoreState();
                        if (action != null) ctx.AddLink(new Rectangle(left, bottom, bw, bh), action);
                    }
                }
            };
        }, useOwnWidth: false);
    }

    private static List<LItem> LayoutLineSeparator(LineSeparator ls, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            float lw = ls.Drawer.GetLineWidth();
            return new List<LItem> { new LRow { Height = lw, Draw = (ctx, top) => ls.Drawer.Draw(ctx.Canvas, ix, ix + iw, top - lw / 2) } };
        });
    }

    // ================================================================ lists

    /// <summary>The list's items, their marker runs and the indent of the item content.</summary>
    private static (List<ListItem> items, List<Run> symRuns, float indent) ListSymbols(List list, Ctx c)
    {
        var items = list.Children.OfType<ListItem>().ToList();
        var symbols = new List<(string text, Ctx ctx)>();
        int n = list.StartIndex;
        foreach (var it in items)
        {
            var ic = c.Child(it);
            object sym = it.Symbol ?? list.Symbol;
            string text = sym switch
            {
                ListNumberingType t => list.PreSymbol + List.Number(t, n) + list.PostSymbol,
                Text tx => tx.GetText(),
                string s => s,
                _ => "•"
            };
            symbols.Add((text, sym is Text st ? ic.Child(st) : ic));
            if (n < int.MaxValue) n++; // saturate like browsers instead of wrapping to negative numbers
        }
        var symRuns = symbols.Select(s => SplitByFontCoverage(MakeRun(s.ctx, s.text), s.ctx).First()).ToList();
        // a symbol the font cannot show (e.g. a bullet in a Khmer font) uses the first fallback font that can
        foreach (var r in symRuns)
            if (r.Text.Length > 0 && !r.Font.ContainsGlyph(r.Text[0]) && c.Get(Property.FONT_FALLBACK) is PdfFont[] fb)
                r.Font = fb.FirstOrDefault(f => f.ContainsGlyph(r.Text[0])) ?? r.Font;
        float indent = list.SymbolIndent ?? (symRuns.Count == 0 ? 12 : symRuns.Max(r => r.Measure(r.Text)) + 6);
        return (items, symRuns, indent);
    }

    private static List<LItem> LayoutList(List list, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            var (items, symRuns, indent) = ListSymbols(list, c);
            var result = new List<LItem>();
            for (int i = 0; i < items.Count; i++)
            {
                var itemItems = LayoutBlock(items[i], c, ix + indent, Math.Max(1, iw - indent));
                var run = symRuns[i];
                var first = itemItems.OfType<LRow>().FirstOrDefault(r => !r.Spacer);
                if (first != null)
                {
                    var orig = first.Draw;
                    float baseOff = first.Baseline >= 0 ? first.Baseline : run.Font.GetAscent(run.Size);
                    float symW = run.Measure(run.Text);
                    float itemLeft = ix + indent + c.Child(items[i]).OwnF(Property.MARGIN_LEFT);
                    if (list.MarkerShape != null && items[i].Symbol == null && list.SymbolAlignment == HorizontalAlignment.RIGHT)
                    {
                        // CSS disc/circle/square markers are painted as shapes like Chrome does (Blink ListMarker:
                        // InlineMarginsForOutside + RelativeSymbolMarkerRect): with the primary font's ascent a in whole px,
                        // offset = 2a/3, the bullet is (offset + 1) / 2 px square, starts offset + 7 px before the text and
                        // 3(a - offset)/2 px below the top of the line's text box (baseline - a)
                        var primary = MakeRun(c.Child(items[i]), "");
                        float px = primary.Size / 0.75f;
                        int ascent = (int)MathF.Round(primary.Font.GetLineMetrics().Ascent * px), offset = ascent * 2 / 3;
                        float bullet = (offset + 1) / 2 * 0.75f, bx = itemLeft - (offset + 7) * 0.75f, down = 3 * (ascent - offset) / 2 * 0.75f;
                        float topOff = first.Baseline >= 0 ? first.Baseline - ascent * 0.75f : 0;
                        string shape = list.MarkerShape;
                        var color = primary.Color;
                        float opacity = primary.Opacity;
                        first.Draw = (ctx, top) =>
                        {
                            orig?.Invoke(ctx, top);
                            var cv = ctx.Canvas;
                            float y = ctx.SnapY(top - topOff - down) - bullet; // bottom of the bullet box, top edge on a whole px
                            cv.SaveState();
                            if (opacity < 1) cv.SetExtGState(new PdfExtGState().SetFillOpacity(opacity).SetStrokeOpacity(opacity));
                            if (shape == "circle")
                                cv.SetStrokeColor(color).SetLineWidth(0.75f).Ellipse(bx, y, bx + bullet, y + bullet).Stroke();
                            else if (shape == "square")
                                cv.SetFillColor(color).Rectangle(bx, y, bullet, bullet).Fill();
                            else
                                cv.SetFillColor(color).Ellipse(bx, y, bx + bullet, y + bullet).Fill();
                            cv.RestoreState();
                        };
                    }
                    else
                    {
                        float sx = list.SymbolAlignment != HorizontalAlignment.RIGHT ? ix
                            : itemLeft - (list.SymbolGapIsSpace ? run.Measure(" ") : 6) - symW; // "1. ": one space before the text like CSS markers
                        var line = new Line { Width = symW, IsLast = true };
                        line.Atoms.Add(new Atom { R = run, Text = run.Text, Width = symW });
                        first.Draw = (ctx, top) =>
                        {
                            orig?.Invoke(ctx, top);
                            DrawLine(ctx, line, sx, symW + 1, top - baseOff, TextAlignment.LEFT);
                        };
                    }
                }
                result.AddRange(itemItems);
            }
            return result;
        });
    }

    // ================================================================ tables

    private sealed class CellLayout
    {
        public Cell Cell = null!;
        public int Row, Col, RowSpan, ColSpan;
        public List<LItem> Content = new();
        public float ContentHeight, Height;
        public Ctx Ctx = null!;
        public float PT, PB, BT, BB, BL, BR, PL, PR;
        public bool Separate;
    }

    /// <summary>
    /// Border widths every cell reserves inside its box. Separate model: the cell's own borders. Collapsed model
    /// (CSS 2.1 17.6.2, iText): each edge is shared with the neighbouring cell, the wider border wins and both
    /// sides reserve half of it; at the table edge the other half lies in the table box.
    /// </summary>
    private static Dictionary<Cell, (float T, float R, float B, float L)> BorderInsets(Table t, Ctx c, bool separate)
    {
        var res = new Dictionary<Cell, (float T, float R, float B, float L)>();
        var placed = new List<(Cell cell, int row, int rowEnd, int col, int colEnd, float t, float r, float b, float l)>();
        int offset = 0;
        foreach (var sec in new[] { t.Header, t.Body, t.Footer })
        {
            if (sec.Count == 0) continue;
            foreach (var cell in sec)
            {
                var cc = c.Child(cell);
                float W(Property p) => (cc.Own(p) as Border)?.GetWidth() ?? 0;
                placed.Add((cell, offset + cell.Row, offset + cell.Row + cell.GetRowspan(), cell.Col, Math.Min(t.NumColumns, cell.Col + t.EffectiveColspan[cell]),
                    W(Property.BORDER_TOP), W(Property.BORDER_RIGHT), W(Property.BORDER_BOTTOM), W(Property.BORDER_LEFT)));
            }
            offset += sec.Max(cl => cl.Row + cl.GetRowspan());
        }
        if (separate)
        {
            foreach (var p in placed) res[p.cell] = (p.t, p.r, p.b, p.l);
            return res;
        }
        // occupancy grid for neighbour lookups (header, body and footer rows stacked)
        var grid = new int[offset, t.NumColumns];
        for (int i = 0; i < placed.Count; i++)
            for (int r = placed[i].row; r < placed[i].rowEnd && r < offset; r++)
                for (int k = placed[i].col; k < placed[i].colEnd; k++) grid[r, k] = i + 1;
        foreach (var p in placed)
        {
            float top = p.t, bottom = p.b, left = p.l, right = p.r;
            for (int k = p.col; k < p.colEnd; k++)
            {
                if (p.row > 0 && grid[p.row - 1, k] is int a and > 0) top = Math.Max(top, placed[a - 1].b);
                if (p.rowEnd < offset && grid[p.rowEnd, k] is int b and > 0) bottom = Math.Max(bottom, placed[b - 1].t);
            }
            for (int r = p.row; r < p.rowEnd && r < offset; r++)
            {
                if (p.col > 0 && grid[r, p.col - 1] is int a and > 0) left = Math.Max(left, placed[a - 1].r);
                if (p.colEnd < t.NumColumns && grid[r, p.colEnd] is int b and > 0) right = Math.Max(right, placed[b - 1].l);
            }
            res[p.cell] = (top / 2, right / 2, bottom / 2, left / 2);
        }
        return res;
    }

    /// <summary>Border model, spacing, collapsed outer half borders and per-cell border insets of a table.</summary>
    private sealed class TableGeometry
    {
        public bool Separate;
        public float Hs, Vs, OuterT, OuterB, OuterL, OuterR;
        /// <summary>Width inside the table box that belongs to no column (border spacing or the outer half borders).</summary>
        public float Reserved;
        public Dictionary<Cell, (float T, float R, float B, float L)> Insets = null!;
    }

    private static TableGeometry Geometry(Table t, Ctx c)
    {
        int n = t.NumColumns;
        var g = new TableGeometry { Separate = c.Own(Property.BORDER_COLLAPSE) is BorderCollapsePropertyValue.SEPARATE };
        if (g.Separate) { g.Hs = c.OwnF(Property.HORIZONTAL_BORDER_SPACING); g.Vs = c.OwnF(Property.VERTICAL_BORDER_SPACING); }
        else
        {
            // collapsed borders: the outer halves of the edge cells' borders lie inside the table box (CSS, iText)
            var sections = new[] { t.Header, t.Body, t.Footer }.Where(s => s.Count > 0).ToList();
            float Half(Cell cell, Property p) => ((c.Child(cell).Own(p) as Border)?.GetWidth() ?? 0) / 2;
            foreach (var cell in sections.SelectMany(s => s))
            {
                if (cell.Col == 0) g.OuterL = Math.Max(g.OuterL, Half(cell, Property.BORDER_LEFT));
                if (cell.Col + t.EffectiveColspan[cell] >= n) g.OuterR = Math.Max(g.OuterR, Half(cell, Property.BORDER_RIGHT));
            }
            if (sections.Count > 0)
            {
                foreach (var cell in sections[0].Where(cl => cl.Row == 0)) g.OuterT = Math.Max(g.OuterT, Half(cell, Property.BORDER_TOP));
                var lastSec = sections[^1];
                int lastRow = lastSec.Max(cl => cl.Row + cl.GetRowspan());
                foreach (var cell in lastSec.Where(cl => cl.Row + cl.GetRowspan() >= lastRow)) g.OuterB = Math.Max(g.OuterB, Half(cell, Property.BORDER_BOTTOM));
            }
        }
        // in the separate model (HTML) the table width is its border box
        g.Reserved = g.Separate ? g.Hs * (n + 1) : g.OuterL + g.OuterR;
        g.Insets = BorderInsets(t, c, g.Separate);
        return g;
    }

    /// <summary>Min-content and max-content width of a table's border box (automatic layout), or its fixed width.</summary>
    internal static (float min, float max) TableIntrinsic(Table t, Ctx c)
    {
        var g = Geometry(t, c);
        float extra = g.Reserved + FrameExtra(c);
        float? fixedW = c.Own(Property.WIDTH) is UnitValue uw && uw.IsPointValue() ? uw.GetValue() : null;
        if (t.ColumnWidths != null)
        {
            float w = fixedW ?? t.ColumnWidths.Where(u => u.IsPointValue()).Sum(u => u.GetValue()) + extra;
            return (w, w);
        }
        var (min, max) = ColumnMinMax(t, c, g.Separate, g.Insets);
        float mi = min.Sum() + extra, ma = max.Sum() + extra;
        if (fixedW is float fw) { fw = Math.Max(fw, mi); return (fw, fw); }
        return (mi, ma);
    }

    private static List<LItem> LayoutTable(Table t, Ctx c, float x, float width)
    {
        float ml = c.OwnF(Property.MARGIN_LEFT), mr = c.OwnF(Property.MARGIN_RIGHT);
        float avail = Math.Max(1, width - ml - mr);
        int n = t.NumColumns;
        var g = Geometry(t, c);
        bool separate = g.Separate;
        float hs = g.Hs, vs = g.Vs, outerT = g.OuterT, outerB = g.OuterB, outerL = g.OuterL;
        float reserved = g.Reserved;
        float inset = reserved + (separate ? FrameExtra(c) : 0);
        var insets = g.Insets;
        // HTML: a table at its min-content width may overflow its container up to the page edge instead of being squeezed
        float room = c.OverflowLimit is float lim ? Math.Max(avail, lim - (x + ml)) : avail;
        var widths = ResolveColumns(t, c, avail, room, inset, separate, insets, out float minSum);
        float colsW = widths.Sum();
        // a browser never makes a table narrower than its min-content width: it overflows its container instead
        if (c.Probe != null && minSum > colsW + 0.01f) c.Probe.Record(x + ml + minSum + reserved + FrameExtra(c));
        var items = Frame(c, x, width, (ix, iw) =>
        {
            float scale = colsW > 0 ? Math.Max(0, iw - reserved) / colsW : 1;
            float[] colL = new float[n], colR = new float[n];
            float cx = ix + (separate ? hs : outerL);
            for (int i = 0; i < n; i++) { colL[i] = cx; colR[i] = cx + widths[i] * scale; cx = colR[i] + hs; }

            var header = LayoutSection(t, t.Header, c, colL, colR, separate, vs, insets);
            var footer = LayoutSection(t, t.Footer, c, colL, colR, separate, vs, insets);
            var body = LayoutSection(t, t.Body, c, colL, colR, separate, vs, insets);
            float footerH = footer.Sum(r => r.Height);
            var rows = new List<LItem>();
            if (outerT > 0) rows.Add(LRow.Space(outerT));
            if (!t.SkipFirstHeader) rows.AddRange(header);
            if (t.KeepHeaderTogether && !t.SkipFirstHeader && header.Count > 0)
                header[0].NeedSpace = header.Sum(r => r.Height) + (body.Count > 0 ? body[0].Height + footerH : footer.Sum(r => r.Height));
            foreach (var r in body)
            {
                if (header.Count > 0) r.Header = header;
                if (footer.Count > 0) { r.Footer = footer; r.FooterHeight = footerH; }
                rows.Add(r);
            }
            if (!t.SkipLastFooter) rows.AddRange(footer);
            if (vs + outerB > 0) rows.Add(LRow.Space(vs + outerB));
            return rows;
        }, forcedWidth: colsW + reserved + FrameExtra(c));
        // the outer half borders (collapsed) / the spacing below the last row belong to the table box's edges: a page's
        // part of a split table starts and ends with them too (pdfHTML, Paginator.CloneSplitBoxes)
        if (items.OfType<LBlockStart>().FirstOrDefault() is { } box) { box.InsetTop += outerT; box.InsetBottom += vs + outerB; }
        return items;
    }

    /// <summary>Horizontal border + padding of a block (added to a table's column sum).</summary>
    private static float FrameExtra(Ctx c) =>
        c.OwnF(Property.PADDING_LEFT) + c.OwnF(Property.PADDING_RIGHT) +
        ((c.Own(Property.BORDER_LEFT) as Border)?.GetWidth() ?? 0) + ((c.Own(Property.BORDER_RIGHT) as Border)?.GetWidth() ?? 0);

    /// <param name="inset">width inside the table box that is not available to columns (border spacing, outer half borders, ...)</param>
    /// <param name="minSum">sum of the columns' min-content widths (automatic layout), 0 for fixed column widths</param>
    /// <param name="room">width the table may take at most (≥ <paramref name="avail"/>) before its columns are squeezed below min-content</param>
    private static float[] ResolveColumns(Table t, Ctx c, float avail, float room, float inset, bool separate, Dictionary<Cell, (float T, float R, float B, float L)> insets, out float minSum)
    {
        int n = t.NumColumns;
        minSum = 0;
        float? tableW = c.Own(Property.WIDTH) is UnitValue uw ? Math.Max(1, Math.Min(uw.Resolve(avail), avail * 4) - inset) : null;
        avail = Math.Max(1, avail - inset);
        room = Math.Max(avail, room - inset);
        if (t.ColumnWidths != null)
        {
            bool anyPercent = t.ColumnWidths.Any(u => u.IsPercentValue());
            float total = tableW ?? (anyPercent || t.UseAllWidth ? avail : t.ColumnWidths.Sum(u => u.GetValue()));
            float pointSum = t.ColumnWidths.Where(u => u.IsPointValue()).Sum(u => u.GetValue());
            var w = t.ColumnWidths.Select(u => u.IsPercentValue() ? u.Resolve(total - (anyPercent ? 0 : 0)) : u.GetValue()).ToArray();
            if (anyPercent && pointSum > 0)
            {
                float pctTotal = Math.Max(0, total - pointSum);
                float pctSum = t.ColumnWidths.Where(u => u.IsPercentValue()).Sum(u => u.GetValue());
                for (int i = 0; i < n; i++) if (t.ColumnWidths[i].IsPercentValue()) w[i] = pctTotal * t.ColumnWidths[i].GetValue() / Math.Max(1, pctSum);
            }
            float s = w.Sum();
            if ((tableW.HasValue || t.UseAllWidth) && s > 0) w = w.Select(v => v * total / s).ToArray();
            return w;
        }
        if (t.ITextWidths) return ITextTableWidths.Resolve(t, c, tableW ?? (t.UseAllWidth ? avail : null), avail, separate, insets, out minSum);
        // automatic layout from content
        var (min, max) = ColumnMinMax(t, c, separate, insets);
        minSum = min.Sum();
        if (t.ColumnHints is { } hints && hints.Length == n && hints.Any(h => h.pt != null || h.pct != null))
            return DistributeWithHints(hints, min, max, tableW, t.UseAllWidth, avail, room);
        float target = tableW ?? (t.UseAllWidth ? avail : Math.Min(avail, max.Sum()));
        float sumMax = max.Sum(), sumMin = min.Sum();
        var res = new float[n];
        if (sumMax <= target)
        {
            for (int i = 0; i < n; i++) res[i] = max[i] + (target - sumMax) * (max[i] / sumMax);
        }
        else if (sumMin <= target)
        {
            float flex = sumMax - sumMin;
            for (int i = 0; i < n; i++) res[i] = min[i] + (target - sumMin) * (flex > 0 ? (max[i] - min[i]) / flex : 1f / n);
        }
        else
        {
            // a table is never narrower than the min-content widths of its columns (CSS); it only shrinks to fit the page
            float f = sumMin > room ? room / sumMin : 1;
            for (int i = 0; i < n; i++) res[i] = min[i] * f;
        }
        return res;
    }

    /// <summary>
    /// Min-content and max-content width of every column (CSS 2.1 17.5.2.2, Blink): the widest cell contribution of the
    /// column (content + padding + reserved borders, rounded up to LayoutUnits); cells spanning several columns widen the
    /// spanned columns when those are too narrow for them.
    /// </summary>
    private static (float[] min, float[] max) ColumnMinMax(Table t, Ctx c, bool separate, Dictionary<Cell, (float T, float R, float B, float L)> insets)
    {
        int n = t.NumColumns;
        float spanGap = separate ? c.OwnF(Property.HORIZONTAL_BORDER_SPACING) : 0;
        var min = new float[n]; var max = new float[n];
        (float min, float max, float pad) CellWidths(Cell cell)
        {
            var cc = c.Child(cell);
            var bi = insets[cell];
            float pad = cc.OwnF(Property.PADDING_LEFT) + cc.OwnF(Property.PADDING_RIGHT) + bi.L + bi.R;
            float cmin = 0, cmax = 0;
            foreach (var ch in cell.Children)
            {
                var (mi, ma) = Intrinsic(ch, cc.Child(ch));
                cmin = Math.Max(cmin, mi); cmax = Math.Max(cmax, ma);
            }
            return (cmin, cmax, pad);
        }
        foreach (var cell in t.Header.Concat(t.Body).Concat(t.Footer))
        {
            if (t.EffectiveColspan[cell] != 1 || cell.NoWidth) continue;
            var (cmin, cmax, pad) = CellWidths(cell);
            // content widths round up to Blink's LayoutUnit (1/64 px) so that the text fits exactly
            max[cell.Col] = Math.Max(max[cell.Col], CeilLayoutUnit(cmax + pad));
            min[cell.Col] = Math.Max(min[cell.Col], CeilLayoutUnit(cmin + pad));
        }
        for (int i = 0; i < n; i++) { if (max[i] <= 0) max[i] = 20; if (min[i] <= 0) min[i] = Math.Min(20, max[i]); }
        // cells spanning several columns: grow the spanned columns when they are too narrow
        foreach (var cell in t.Header.Concat(t.Body).Concat(t.Footer))
        {
            int span = t.EffectiveColspan[cell];
            if (span <= 1 || cell.NoWidth) continue;
            var (cmin, cmax, pad) = CellWidths(cell);
            float gaps = (span - 1) * spanGap; // spacing between the spanned columns belongs to the cell
            cmax = CeilLayoutUnit(cmax + pad) - gaps; cmin = CeilLayoutUnit(cmin + pad) - gaps;
            int from = cell.Col, to = Math.Min(n, cell.Col + span);
            float smax = 0, smin = 0;
            for (int k = from; k < to; k++) { smax += max[k]; smin += min[k]; }
            if (cmax > smax) for (int k = from; k < to; k++) max[k] += (cmax - smax) * (smax > 0 ? max[k] / smax : 1f / span);
            if (cmin > smin) for (int k = from; k < to; k++) min[k] += (cmin - smin) * (smin > 0 ? min[k] / smin : 1f / span);
        }
        return (min, max);
    }

    /// <summary>
    /// Browser-like automatic table layout with width hints (modelled on Blink's auto table layout):
    /// every column gets its min-content width, then percent columns their percentage, fixed columns their width,
    /// auto columns up to their max-content width; what is left goes to auto columns (else fixed, else percent ones).
    /// When the hints do not fit, auto, then fixed, then percent columns shrink back towards their minimum.
    /// </summary>
    internal static float[] DistributeWithHints((float? pt, float? pct)[] hints, float[] min, float[] max, float? tableW, bool useAll, float avail, float? room = null)
    {
        int n = min.Length;
        bool IsPct(int i) => hints[i].pct != null;
        bool IsFixed(int i) => hints[i].pct == null && hints[i].pt != null;
        bool IsAuto(int i) => hints[i].pct == null && hints[i].pt == null;
        // percentages add up to at most 100%: the columns after that lose the excess (Chrome)
        var pcts = new float[n];
        float pctSum = 0;
        for (int i = 0; i < n; i++) if (IsPct(i)) { pcts[i] = NetCompat.Clamp(hints[i].pct!.Value, 0, 100 - pctSum); pctSum += pcts[i]; }
        float Pct(int i) => pcts[i];
        var effMax = new float[n];
        for (int i = 0; i < n; i++) effMax[i] = IsFixed(i) ? Math.Max(min[i], hints[i].pt!.Value) : Math.Max(min[i], max[i]);

        float W;
        if (tableW != null) W = tableW.Value;
        else if (useAll) W = avail;
        else
        {
            // shrink-to-fit width, enlarged so that percent columns can get their share
            float want = effMax.Sum();
            float nonPct = Enumerable.Range(0, n).Where(i => !IsPct(i)).Sum(i => effMax[i]);
            for (int i = 0; i < n; i++) if (IsPct(i) && Pct(i) > 0) want = Math.Max(want, effMax[i] * 100 / Pct(i));
            if (pctSum > 0 && pctSum < 100) want = Math.Max(want, nonPct * 100 / (100 - pctSum));
            else if (pctSum > 0 && nonPct > 0) want = avail;
            W = Math.Min(avail, want);
        }

        var calc = (float[])min.Clone();
        float available = W - min.Sum();
        if (available > 0)
            for (int i = 0; i < n; i++)
                if (IsPct(i)) { float w = Math.Max(min[i], Pct(i) * W / 100); available -= w - calc[i]; calc[i] = w; }
        if (available > 0)
            for (int i = 0; i < n; i++)
                if (IsFixed(i)) { float w = Math.Max(min[i], hints[i].pt!.Value); available -= w - calc[i]; calc[i] = w; }
        if (available > 0)
        {
            float need = Enumerable.Range(0, n).Where(IsAuto).Sum(i => Math.Max(0, max[i] - calc[i]));
            if (need > 0)
            {
                float f = Math.Min(1, available / need);
                for (int i = 0; i < n; i++) if (IsAuto(i)) { float add = Math.Max(0, max[i] - calc[i]) * f; calc[i] += add; available -= add; }
            }
        }
        if (available > 0.01f)
        {
            // expand: auto columns first (by max width), else fixed columns (by width), else percent columns (by percentage)
            Func<int, bool>? group = Enumerable.Range(0, n).Any(IsAuto) ? IsAuto : Enumerable.Range(0, n).Any(IsFixed) ? IsFixed : Enumerable.Range(0, n).Any(IsPct) ? IsPct : null;
            if (group != null)
            {
                var cols = Enumerable.Range(0, n).Where(group).ToList();
                float weight = cols.Sum(i => IsPct(i) ? Pct(i) : calc[i]);
                foreach (var i in cols) calc[i] += available * (weight > 0 ? (IsPct(i) ? Pct(i) : calc[i]) / weight : 1f / cols.Count);
                available = 0;
            }
        }
        else if (available < -0.01f)
        {
            // shrink: auto, then fixed, then percent columns, each towards its minimum
            foreach (Func<int, bool> group in new Func<int, bool>[] { IsAuto, IsFixed, IsPct })
            {
                if (available >= -0.01f) break;
                var cols = Enumerable.Range(0, n).Where(group).ToList();
                float slack = cols.Sum(i => calc[i] - min[i]);
                if (slack <= 0) continue;
                float take = Math.Min(slack, -available);
                foreach (var i in cols) calc[i] -= take * (calc[i] - min[i]) / slack;
                available += take;
            }
        }
        float total = calc.Sum(), limit = Math.Max(avail, room ?? avail);
        if (total > limit && total > 0) for (int i = 0; i < n; i++) calc[i] *= limit / total; // never wider than the page
        return calc;
    }

    private static List<LRow> LayoutSection(Table t, List<Cell> cells, Ctx tc, float[] colL, float[] colR, bool separate, float vs,
        Dictionary<Cell, (float T, float R, float B, float L)> insets)
    {
        var result = new List<LRow>();
        if (cells.Count == 0) return result;
        int rowCount = cells.Max(cl => cl.Row + cl.GetRowspan());
        int n = colL.Length;
        var layouts = new List<CellLayout>();
        foreach (var cell in cells)
        {
            var cc = tc.Child(cell);
            var L = new CellLayout { Cell = cell, Row = cell.Row, Col = cell.Col, RowSpan = cell.GetRowspan(), ColSpan = t.EffectiveColspan[cell], Ctx = cc, Separate = separate };
            L.PT = cc.OwnF(Property.PADDING_TOP); L.PB = cc.OwnF(Property.PADDING_BOTTOM); L.PL = cc.OwnF(Property.PADDING_LEFT); L.PR = cc.OwnF(Property.PADDING_RIGHT);
            (L.BT, L.BR, L.BB, L.BL) = insets[cell];
            float cx = colL[L.Col], cw = colR[Math.Min(n - 1, L.Col + L.ColSpan - 1)] - cx;
            float innerX = cx + L.BL + L.PL, innerW = Math.Max(1, cw - L.BL - L.BR - L.PL - L.PR);
            foreach (var ch in cell.Children) L.Content.AddRange(LayoutBlock(ch, cc, innerX, innerW));
            ComputeTotals(L.Content);
            L.ContentHeight = Height(L.Content);
            L.Height = Math.Max(Math.Max(L.ContentHeight, cell.ContentMinHeight) + L.PT + L.PB + L.BT + L.BB, Math.Max(cc.OwnF(Property.MIN_HEIGHT), cc.OwnF(Property.HEIGHT)));
            layouts.Add(L);
        }
        var heights = new float[rowCount];
        foreach (var L in layouts.Where(l => l.RowSpan == 1)) heights[L.Row] = Math.Max(heights[L.Row], L.Height);
        foreach (var L in layouts.Where(l => l.RowSpan > 1).OrderBy(l => l.RowSpan))
        {
            int last = Math.Min(rowCount, L.Row + L.RowSpan) - 1;
            float sum = (last - L.Row) * vs;
            for (int r = L.Row; r <= last; r++) sum += heights[r];
            if (L.Height > sum) heights[last] += L.Height - sum;
        }
        for (int r = 0; r < rowCount; r++) if (heights[r] <= 0) heights[r] = 0.01f;

        // group rows connected by row spans into unbreakable units
        int gStart = 0;
        while (gStart < rowCount)
        {
            int gEnd = gStart;
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var L in layouts)
                    if (L.Row >= gStart && L.Row <= gEnd && L.Row + L.RowSpan - 1 > gEnd) { gEnd = Math.Min(rowCount - 1, L.Row + L.RowSpan - 1); grew = true; }
            }
            int s0 = gStart, e0 = gEnd;
            var groupCells = layouts.Where(l => l.Row >= s0 && l.Row <= e0).ToList();
            // every row is preceded by the vertical border spacing (separate model)
            var rowTop = new float[e0 - s0 + 1];
            var rowBottom = new float[e0 - s0 + 1];
            float gh = 0;
            for (int r = s0; r <= e0; r++) { gh += vs; rowTop[r - s0] = gh; gh += heights[r]; rowBottom[r - s0] = gh; }
            var group = new LRow
            {
                Height = gh,
                Draw = (ctx, top) =>
                {
                    foreach (var L in groupCells)
                    {
                        float cTop = top - rowTop[L.Row - s0];
                        int lastRow = Math.Min(e0, L.Row + L.RowSpan - 1);
                        float cBottom = top - rowBottom[lastRow - s0];
                        float cx = colL[L.Col], cw = colR[Math.Min(n - 1, L.Col + L.ColSpan - 1)] - cx;
                        DrawCell(ctx, L, cx, cw, cTop, cBottom);
                    }
                }
            };
            if (t.SplitRowspans && e0 > s0) group.Parts = RowParts(groupCells, s0, e0, heights, vs, colL, colR);
            result.Add(group);
            gStart = gEnd + 1;
        }
        return result;
    }

    /// <summary>A spanning cell drawn row by row (<see cref="RowParts"/>): its part on the current page.</summary>
    private sealed class SpanPart
    {
        public AIAPdfEngine.Kernel.Pdf.PdfPage? Page;
        public PdfCanvas? Canvas;
        public float Top, Bottom;
        /// <summary>The part holds the cell's content (the first part); it is placed when the part's height is known.</summary>
        public bool Content;
    }

    /// <summary>
    /// The rows of a row-span group as separate rows, used when the group does not fit on the page (pdfHTML: a table breaks
    /// between any two rows; a cell spanning the break is drawn on both pages, each part with all its borders).
    /// </summary>
    private static List<LRow> RowParts(List<CellLayout> groupCells, int s0, int e0, float[] heights, float vs, float[] colL, float[] colR)
    {
        int n = colL.Length;
        var parts = new List<LRow>();
        var spans = groupCells.Where(L => Math.Min(e0, L.Row + L.RowSpan - 1) > L.Row).ToDictionary(L => L, _ => new SpanPart());
        for (int r = s0; r <= e0; r++)
        {
            int row = r;
            parts.Add(new LRow
            {
                Height = vs + heights[row],
                Draw = (ctx, top) =>
                {
                    float rowTop = top - vs, rowBottom = rowTop - heights[row];
                    foreach (var L in groupCells)
                    {
                        float cx = colL[L.Col], cw = colR[Math.Min(n - 1, L.Col + L.ColSpan - 1)] - cx;
                        if (!spans.TryGetValue(L, out var sp))
                        {
                            if (L.Row == row) DrawCell(ctx, L, cx, cw, rowTop, rowBottom);
                            continue;
                        }
                        int last = Math.Min(e0, L.Row + L.RowSpan - 1);
                        if (row < L.Row || row > last) continue;
                        var deco = CellDeco(L, cx, cw);
                        if (sp.Page != null && !ReferenceEquals(sp.Page, ctx.Page)) { ClosePart(ctx, L, deco, sp); sp.Page = null; } // the part on the previous page
                        bool first = sp.Page == null;
                        if (first) { sp.Page = ctx.Page; sp.Canvas = ctx.Canvas; sp.Top = rowTop; sp.Content = row == L.Row; }
                        float sliceTop = first ? rowTop : top;
                        ctx.AddUnder(ctx.NextKey(), c => deco.DrawBackground(c, sliceTop, rowBottom));
                        sp.Bottom = rowBottom;
                        if (row == last) { ClosePart(ctx, L, deco, sp); sp.Page = null; }
                    }
                }
            });
        }
        return parts;
    }

    /// <summary>Draws a spanning cell's part (its content when it is the first part, aligned in the part) and its borders.</summary>
    private static void ClosePart(DrawContext ctx, CellLayout L, Deco deco, SpanPart sp)
    {
        if (sp.Content)
        {
            float innerH = sp.Top - sp.Bottom - L.PT - L.PB - L.BT - L.BB, offset = 0;
            var va = L.Ctx.Own(Property.VERTICAL_ALIGNMENT) is VerticalAlignment v ? v : VerticalAlignment.TOP;
            if (va == VerticalAlignment.MIDDLE) offset = (innerH - L.ContentHeight) / 2;
            else if (va == VerticalAlignment.BOTTOM) offset = innerH - L.ContentHeight;
            float shift = Math.Max(0, offset);
            var canvas = ctx.Canvas;
            ctx.Canvas = sp.Canvas!;
            try { new Paginator(ctx, sp.Top - L.BT - L.PT - shift, -100000, null).Place(AnchorOutOfFlow(L.Content, L.PT + shift)); }
            finally { ctx.Canvas = canvas; }
        }
        DrawCellBorders(sp.Canvas!, L, deco, sp.Top, sp.Bottom);
    }

    private static Deco CellDeco(CellLayout L, float x, float w)
    {
        var c = L.Ctx;
        return new Deco { X = x, Width = w, Bg = c.Own(Property.BACKGROUND) as Background, BgImage = c.Own(Property.BACKGROUND_IMAGE) as BackgroundImage, Top = c.Own(Property.BORDER_TOP) as Border, Bottom = c.Own(Property.BORDER_BOTTOM) as Border,
            Left = c.Own(Property.BORDER_LEFT) as Border, Right = c.Own(Property.BORDER_RIGHT) as Border,
            Radius = (c.Own(Property.BORDER_RADIUS) as BorderRadius)?.Radius ?? 0, Shadows = c.Own(Property.BOX_SHADOW) as BoxShadow[] };
    }

    private static void DrawCellBorders(PdfCanvas canvas, CellLayout L, Deco deco, float top, float bottom)
    {
        if (L.Separate) deco.DrawBorders(canvas, top, bottom, true, true);
        else deco.DrawCollapsedBorders(canvas, top, bottom);
    }

    private static void DrawCell(DrawContext ctx, CellLayout L, float x, float w, float top, float bottom)
    {
        var c = L.Ctx;
        var deco = CellDeco(L, x, w);
        deco.DrawBackground(ctx.Canvas, top, bottom);
        float innerH = top - bottom - L.PT - L.PB - L.BT - L.BB;
        float offset = 0;
        var va = c.Own(Property.VERTICAL_ALIGNMENT) is VerticalAlignment v ? v : VerticalAlignment.TOP;
        if (va == VerticalAlignment.MIDDLE) offset = (innerH - L.ContentHeight) / 2;
        else if (va == VerticalAlignment.BOTTOM) offset = innerH - L.ContentHeight;
        float shift = Math.Max(0, offset);
        var pg = new Paginator(ctx, top - L.BT - L.PT - shift, bottom, null);
        // iText aligns only the cell's in-flow children: an absolutely positioned child stays at the top of the cell
        pg.Place(AnchorOutOfFlow(L.Content, L.PT + shift));
        DrawCellBorders(ctx.Canvas, L, deco, top, bottom);
    }
}
