using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Layout.Renderer;

internal abstract class LItem { }

/// <summary>An unbreakable horizontal slice of content.</summary>
internal sealed class LRow : LItem
{
    public float Height;
    public Action<DrawContext, float>? Draw;      // (ctx, yTop)
    public bool Spacer;
    public bool OutOfFlow;                         // absolutely positioned content (pdfHTML): takes no height
    public bool Anchored;                          // OutOfFlow row already moved to its parent's padding box
    public bool Collapsible;                       // margins: dropped at the top of a page after an unforced break
    public float Baseline = -1;                    // distance from top to the first baseline
    public List<LRow>? Header;                     // table header rows repeated after a page break
    public List<LRow>? Footer;                     // table footer rows drawn before a page break
    public float FooterHeight;
    public LineGroup? Group;                       // the paragraph this line belongs to (orphans/widows control)
    public AbsRow? Abs;                            // an absolutely positioned box waiting for its containing block
    public float NeedSpace;                        // floats: room needed below the row's position (moves to the next page)
    public int LineIndex;
    public static LRow Space(float h, bool collapsible = false) => new() { Height = h, Spacer = true, Collapsible = collapsible };
    /// <summary>Empty space that belongs to a box's content (CSS height/min-height): what does not fit on a page continues on the next (CSS Fragmentation).</summary>
    public bool Fragmentable;
    /// <summary>Rows of a row-span group placed one by one when the group does not fit on the page (pdfHTML tables).</summary>
    public List<LRow>? Parts;
    /// <summary>Height that must fit on the page when it is less than <see cref="Height"/> (pdfHTML text lines), else 0.</summary>
    public float FitHeight;
    public float NeedHeight => FitHeight > 0 ? FitHeight : Height;
}

/// <summary>
/// The top and bottom margins an element had before the HTML converter collapsed margins statically (moved a first or
/// last child's margin into its parent, shortened a sibling's): a page's part of a split box repeats its own margins
/// (pdfHTML, <see cref="Paginator.CloneSplitBoxes"/>), not the ones it took over from its children.
/// </summary>
internal static class OwnMargins
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, float[]> Table = new();

    /// <summary>Remembers the element's current margins unless they were remembered before.</summary>
    public static void Remember(object e)
    {
        if (Table.TryGetValue(e, out _) || e is not IPropertyContainer pc) return;
        Table.Add(e, new[] { pc.GetOwnProperty(Property.MARGIN_TOP) as float? ?? 0, pc.GetOwnProperty(Property.MARGIN_BOTTOM) as float? ?? 0 });
    }

    public static (float top, float bottom)? Of(object e) => Table.TryGetValue(e, out var m) ? (m[0], m[1]) : null;
}

/// <summary>An absolutely positioned box, laid out once its containing block is known.</summary>
internal sealed class AbsRow
{
    public AbsPosition Pos = null!;
    public float StaticX, StaticW;
    /// <summary>(x, available width, shrink-to-fit width or null) → the box's items (margins included).</summary>
    public Func<float, float, List<LItem>> Layout = null!;
    /// <summary>Min/max-content width of the box (margins included).</summary>
    public Func<(float min, float max)> Intrinsic = null!;
    public bool OwnWidth;
    /// <summary>The initial containing block (page area x, width) when the box has no positioned ancestor.</summary>
    public (float x, float w)? Icb;
    /// <summary>The measuring pass's overflow probe (Chrome mode): an absolute box past the page area widens the document.</summary>
    public OverflowProbe? Probe;

    /// <summary>
    /// Positions the box in a containing block (padding box x, width, height; <paramref name="staticTop"/> = distance of
    /// its static position below the padding box top) and returns a zero-height row drawing it on a z-index layer.
    /// </summary>
    public LRow Resolve(float cbX, float cbW, float cbH, float staticTop, float cbContentW, float pageWidthDelta = 0)
    {
        var p = Pos;
        if (Icb is { } icb && !p.PdfHtml) { cbX = icb.x; cbW = icb.w + pageWidthDelta; cbContentW = cbW; }
        float? l = p.Left?.Resolve(cbW), r = p.Right?.Resolve(cbW), t = p.Top?.Resolve(cbH), b = p.Bottom?.Resolve(cbH);
        float x, avail;
        if (l != null && r != null) { x = cbX + l.Value; avail = Math.Max(1, cbW - l.Value - r.Value); }
        else if (p.PdfHtml)
        {
            // iText: an auto width fills the containing block's content width less the offsets
            avail = Math.Max(1, (l == null && r == null ? StaticW + pageWidthDelta : cbContentW) - (l ?? 0) - (r ?? 0));
            x = l != null ? cbX + l.Value : r != null ? cbX + cbW - r.Value - avail : StaticX;
        }
        else
        {
            float room = l != null ? cbW - l.Value : r != null ? cbW - r.Value : cbX + cbW - StaticX;
            float w = room;
            if (!OwnWidth)
            {
                var (mi, ma) = Intrinsic();
                w = Math.Min(Math.Max(mi, room), ma);   // shrink-to-fit (CSS 2.1 10.3.7)
            }
            avail = Math.Max(1, w);
            x = l != null ? cbX + l.Value : r != null ? cbX + cbW - r.Value - avail : StaticX;
        }
        var items = Layout(x, avail);
        if (OwnWidth && l == null && r != null && !p.PdfHtml)
        {
            // right-anchored box with its own width: align its border box to the right offset
            float bx = items.OfType<LBlockStart>().FirstOrDefault()?.Deco?.X ?? x, bw = items.OfType<LBlockStart>().FirstOrDefault()?.Deco?.Width ?? avail;
            float shift = cbX + cbW - r.Value - (bx + bw);
            if (Math.Abs(shift) > 0.01f) items = Layout(x + shift, avail);
        }
        if (Probe != null)
        {
            var deco = items.OfType<LBlockStart>().FirstOrDefault()?.Deco;
            Probe.Record(deco != null ? deco.X + deco.Width : x + avail);
        }
        float h = LayoutEngine.Height(items);
        float y = t ?? (b != null ? cbH - b.Value - h : staticTop);
        int z = p.Z;
        return new LRow { Height = 0, OutOfFlow = true, Anchored = true, Draw = (dc, top) =>
        {
            float boxTop = top - y;
            dc.AddLayer(z, d => new Paginator(d, boxTop, -100000, null).Place(items));
        } };
    }
}

/// <summary>The line rows of one paragraph, for orphans/widows control.</summary>
internal sealed class LineGroup
{
    public readonly List<LRow> Lines = new();
    public int Orphans = 1, Widows = 1, MaxMove = int.MaxValue;
}

internal sealed class LBlockStart : LItem
{
    public Deco? Deco;
    public bool KeepTogether;
    public float Total;
    public float KeepHeight = -1;
    public string? Destination;
    public float X, Width;
    /// <summary>The box's top margin, top border + padding, bottom padding + border and bottom margin (for <see cref="Paginator.CloneSplitBoxes"/>).</summary>
    public float MarginTop, InsetTop, InsetBottom, MarginBottom;
    /// <summary>Called once the box is drawn (e.g. to draw a form control or add a form field).</summary>
    public Action<PlacedBox>? Placed;
}

/// <summary>A drawn box: <see cref="Canvas"/> draws in the box's coordinates (<see cref="Local"/> = its border box);
/// <see cref="OnPage"/> is the border box in page coordinates (its bounding box when transformed).</summary>
internal sealed class PlacedBox
{
    public readonly PdfDocument Pdf;
    public readonly PdfPage Page;
    public readonly PdfCanvas Canvas;
    public readonly Rectangle Local, OnPage;
    public PlacedBox(PdfDocument pdf, PdfPage page, PdfCanvas canvas, Rectangle local, Rectangle onPage)
    { Pdf = pdf; Page = page; Canvas = canvas; Local = local; OnPage = onPage; }
}

internal sealed class LBlockEnd : LItem
{
    public LBlockStart Start = null!;
}

/// <summary>
/// Start of a box drawn with a transform, a relative offset, a clip and/or an opacity (CSS transform, position: relative,
/// overflow: hidden, opacity). The box starts at the current position; <see cref="Total"/> is its height.
/// </summary>
internal sealed class LEffectStart : LItem
{
    public float X, Width, Total;
    public Transform? Transform;
    public float Dx, Dy;                // relative offset, y down
    public bool Clip;
    public float ClipL, ClipT, ClipR, ClipB;   // clip insets from the border box (borders)
    public float Opacity = 1;
}

internal sealed class LEffectEnd : LItem
{
    public LEffectStart Start = null!;
}

internal sealed class LPageBreak : LItem
{
    public PageSize? Size;
    public bool ToLast;
}

/// <summary>Background and borders of a block box.</summary>
internal sealed class Deco
{
    public float X, Width;
    public Background? Bg;
    public BackgroundImage? BgImage;
    public Border? Top, Right, Bottom, Left;
    public float Radius;
    public BoxShadow[]? Shadows;

    public bool HasBackground => Bg != null || BgImage != null || Shadows != null;
    public bool IsEmpty => Bg == null && BgImage == null && Shadows == null && Visible(Top) == null && Visible(Right) == null && Visible(Bottom) == null && Visible(Left) == null;
    private static Border? Visible(Border? b) => b == null || b.GetWidth() <= 0 ? null : b;

    public void DrawBackground(PdfCanvas c, float top, float bottom)
    {
        if (Shadows != null) DrawShadows(c, top, bottom, inset: false);
        DrawBackgroundColor(c, top, bottom);
        if (BgImage != null && top - bottom > 0)
        {
            float wl = Visible(Left)?.GetWidth() ?? 0, wr = Visible(Right)?.GetWidth() ?? 0, wt = Visible(Top)?.GetWidth() ?? 0, wb = Visible(Bottom)?.GetWidth() ?? 0;
            BgImage.Draw(c, X + wl, bottom + wb, Width - wl - wr, top - bottom - wt - wb, X, bottom, Width, top - bottom);
        }
        if (Shadows != null) DrawShadows(c, top, bottom, inset: true);
    }

    private void DrawBackgroundColor(PdfCanvas c, float top, float bottom)
    {
        if (Bg == null || top - bottom <= 0) return;
        c.SaveState();
        if (Bg.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(Bg.Opacity));
        c.SetFillColor(Bg.Color);
        float x = X - Bg.ExtraLeft, w = Width + Bg.ExtraLeft + Bg.ExtraRight, b = bottom - Bg.ExtraBottom, h = top - bottom + Bg.ExtraTop + Bg.ExtraBottom;
        if (Radius > 0) c.RoundRectangle(x, b, w, h, Radius); else c.Rectangle(x, b, w, h);
        c.Fill().RestoreState();
    }

    /// <summary>
    /// Outer shadows (painted last to first, outside the border box only); inset shadows inside the padding box.
    /// A blur is approximated by stacked translucent rectangles (a Gaussian edge of about blur/2 on each side).
    /// </summary>
    private void DrawShadows(PdfCanvas c, float top, float bottom, bool inset)
    {
        float h = top - bottom;
        if (h <= 0) return;
        for (int i = Shadows!.Length - 1; i >= 0; i--)
        {
            var s = Shadows[i];
            if (s.Opacity <= 0 || s.Inset != inset) continue;
            c.SaveState();
            if (!s.Inset)
            {
                // clip out the border box: shadows show only outside it (CSS)
                float big = 10000;
                c.Rectangle(X - big, bottom - big, Width + 2 * big, h + 2 * big);
                if (Radius > 0) c.RoundRectangle(X, bottom, Width, h, Radius); else c.Rectangle(X, bottom, Width, h);
                c.EoClip().EndPath();
                ShadowRect(c, s, X - s.Spread + s.OffsetX, bottom - s.Spread - s.OffsetY, Width + 2 * s.Spread, h + 2 * s.Spread, Radius > 0 ? Radius + s.Spread : 0);
            }
            else
            {
                float wl = Visible(Left)?.GetWidth() ?? 0, wr = Visible(Right)?.GetWidth() ?? 0, wt = Visible(Top)?.GetWidth() ?? 0, wb = Visible(Bottom)?.GetWidth() ?? 0;
                float px = X + wl, py = bottom + wb, pw = Width - wl - wr, ph = h - wt - wb;
                if (pw <= 0 || ph <= 0) { c.RestoreState(); continue; }
                c.Rectangle(px, py, pw, ph).Clip().EndPath();
                // the shadow is the padding box minus the inner (offset, shrunk) box
                float ix = px + s.Spread + s.OffsetX, iy = py + s.Spread - s.OffsetY, iw = pw - 2 * s.Spread, ih = ph - 2 * s.Spread;
                int steps = s.Blur > 0 ? Math.Min(12, Math.Max(2, (int)(s.Blur / 0.75f))) : 1;
                for (int k = 0; k < steps; k++)
                {
                    float f = steps == 1 ? 0 : s.Blur * ((float)k / (steps - 1) - 0.5f);
                    c.SaveState();
                    c.SetExtGState(new PdfExtGState().SetFillOpacity(s.Opacity / steps));
                    c.SetFillColor(s.Color);
                    c.Rectangle(px - 10000, py - 10000, pw + 20000, ph + 20000);
                    if (iw + 2 * f > 0 && ih + 2 * f > 0) c.Rectangle(ix - f, iy - f, iw + 2 * f, ih + 2 * f);
                    c.EoFill().RestoreState();
                }
            }
            c.RestoreState();
        }
    }

    private static void ShadowRect(PdfCanvas c, BoxShadow s, float x, float y, float w, float h, float r)
    {
        if (s.Blur <= 0)
        {
            if (s.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(s.Opacity));
            c.SetFillColor(s.Color);
            if (w > 0 && h > 0) { if (r > 0) c.RoundRectangle(x, y, w, h, r); else c.Rectangle(x, y, w, h); c.Fill(); }
            return;
        }
        // stacked rectangles from blur/2 outside to blur/2 inside the shadow edge; their alphas add up to a ramp
        int steps = Math.Min(16, Math.Max(3, (int)(s.Blur / 0.75f)));
        float a = 1 - (float)Math.Pow(1 - s.Opacity, 1.0 / steps);
        c.SetExtGState(new PdfExtGState().SetFillOpacity(a));
        c.SetFillColor(s.Color);
        for (int k = 0; k < steps; k++)
        {
            float e = s.Blur * (0.5f - (k + 0.5f) / steps);
            float rx = x - e, ry = y - e, rw = w + 2 * e, rh = h + 2 * e;
            if (rw <= 0 || rh <= 0) continue;
            float rr = Math.Min(Math.Max(0, r + e) + Math.Max(0, e), Math.Min(rw, rh) / 2);
            if (rr > 0) c.RoundRectangle(rx, ry, rw, rh, rr); else c.Rectangle(rx, ry, rw, rh);
            c.Fill();
        }
    }

    /// <summary>Table cells: borders centred on the cell edges so neighbouring cells share one line.</summary>
    public void DrawCollapsedBorders(PdfCanvas c, float top, float bottom)
    {
        float x1 = X, x2 = X + Width;
        Top?.DrawSide(c, BorderSide.Top, x1, top, x2, top);
        Bottom?.DrawSide(c, BorderSide.Bottom, x1, bottom, x2, bottom);
        Left?.DrawSide(c, BorderSide.Left, x1, top, x1, bottom);
        Right?.DrawSide(c, BorderSide.Right, x2, top, x2, bottom);
    }

    public void DrawBorders(PdfCanvas c, float top, float bottom, bool first, bool last)
    {
        if (Radius > 0 && Top != null && first && last && Top.GetWidth() > 0)
        {
            float tw = Top.GetWidth();
            Top.DrawRoundRect(c, X + tw / 2, bottom + tw / 2, Width - tw, top - bottom - tw, Radius);
            return;
        }
        float t = Top?.GetWidth() ?? 0, r = Right?.GetWidth() ?? 0, b = Bottom?.GetWidth() ?? 0, l = Left?.GetWidth() ?? 0;
        float x1 = X, x2 = X + Width;
        if (first && Top != null) Top.DrawSide(c, BorderSide.Top, x1, top - t / 2, x2, top - t / 2);
        if (last && Bottom != null) Bottom.DrawSide(c, BorderSide.Bottom, x1, bottom + b / 2, x2, bottom + b / 2);
        Left?.DrawSide(c, BorderSide.Left, x1 + l / 2, top, x1 + l / 2, bottom);
        Right?.DrawSide(c, BorderSide.Right, x2 - r / 2, top, x2 - r / 2, bottom);
    }
}

/// <summary>Per-page drawing state.</summary>
internal sealed class DrawContext
{
    public PdfDocument Pdf;
    public PdfPage? Page;
    public PdfCanvas Canvas;
    private readonly List<(long key, Action<PdfCanvas> draw)> _under = new();
    private long _seq;

    /// <summary>Active effect scopes (transform/clip/opacity), outermost first; replayed for deferred under-content.</summary>
    private readonly List<(Action<PdfCanvas> apply, AffineTransform m)> _scopes = new();
    /// <summary>Current transformation of the drawing (identity outside effect scopes), for link annotations.</summary>
    public AffineTransform Matrix { get; private set; } = AffineTransform.Identity;

    public void PushScope(Action<PdfCanvas> apply, AffineTransform m)
    {
        Canvas.SaveState();
        apply(Canvas);
        _scopes.Add((apply, m));
        Matrix = m.Multiply(Matrix);
    }

    public void PopScope()
    {
        if (_scopes.Count == 0) return;
        Canvas.RestoreState();
        _scopes.RemoveAt(_scopes.Count - 1);
        Matrix = AffineTransform.Identity;
        foreach (var (_, m) in _scopes) Matrix = m.Multiply(Matrix);
    }

    /// <summary>How much wider this page's area is than the width the content was laid out at (CSS <c>@page :first</c>).</summary>
    public float WidthDelta;
    private bool _pageOffset;

    /// <summary>Moves everything drawn on this page horizontally (a page whose left margin differs, CSS <c>@page :first</c>).</summary>
    public void SetPageOffset(float dx)
    {
        if (Math.Abs(dx) < 0.001f || Page == null) return;
        PushScope(c => c.ConcatMatrix(1, 0, 0, 1, dx, 0), AffineTransform.Translate(dx, 0));
        _pageOffset = true;
    }

    /// <summary>When set (HTML), the top of the page area: text baselines are painted on whole CSS pixels below it (Chrome).</summary>
    public float SnapTop = float.NaN;

    public DrawContext(PdfDocument pdf, PdfPage? page, PdfCanvas canvas) { Pdf = pdf; Page = page; Canvas = canvas; }

    /// <summary>Rounds a y coordinate to whole CSS pixels below <see cref="SnapTop"/> (no-op when not snapping).</summary>
    public float SnapY(float y) => float.IsNaN(SnapTop) ? y : SnapTop - MathF.Round((SnapTop - y) / 0.75f, MidpointRounding.AwayFromZero) * 0.75f;

    public long NextKey() => ++_seq;

    private readonly List<(int z, long seq, Action<PdfCanvas>[] scopes, Action<DrawContext> draw)> _layers = new();

    /// <summary>
    /// Positioned content painted after the in-flow content of the page (z ≥ 0, CSS painting order) or below it (z &lt; 0),
    /// in z-index then document order.
    /// </summary>
    public void AddLayer(int z, Action<DrawContext> draw) => _layers.Add((z, NextKey(), _scopes.Select(sc => sc.apply).ToArray(), draw));

    private void FlushLayers()
    {
        for (int guard = 0; _layers.Count > 0 && guard < 20; guard++)
        {
            var batch = _layers.OrderBy(l => l.z).ThenBy(l => l.seq).ToList();
            _layers.Clear();
            foreach (var (z, seq, scopes, draw) in batch)
            {
                if (z < 0 && Page != null)
                {
                    // below the in-flow content: drawn into the under-content stream
                    var saved = Canvas;
                    Canvas = new PdfCanvas(Page, true);
                    Canvas.SaveState(); foreach (var ap in scopes) ap(Canvas);
                    draw(this);
                    Canvas.RestoreState();
                    Canvas = saved;
                    continue;
                }
                Canvas.SaveState(); foreach (var ap in scopes) ap(Canvas);
                draw(this);
                Canvas.RestoreState();
            }
        }
    }
    public void AddUnder(long key, Action<PdfCanvas> a)
    {
        if (_scopes.Count == 0) { _under.Add((key, a)); return; }
        var scopes = _scopes.Select(sc => sc.apply).ToArray();
        _under.Add((key, c =>
        {
            c.SaveState();
            foreach (var ap in scopes) ap(c);
            a(c);
            c.RestoreState();
        }));
    }

    /// <summary>Writes the deferred backgrounds (of blocks split across pages) under the page content.</summary>
    public void FlushUnder()
    {
        // the page offset scope is still open on the page canvas; layers and under-content replay it themselves
        if (_pageOffset) { while (_scopes.Count > 0) PopScope(); _pageOffset = false; }
        FlushLayers();
        if (_under.Count == 0) return;
        var target = Page != null ? new PdfCanvas(Page, true) : Canvas;
        foreach (var (_, a) in _under.OrderBy(u => u.key)) a(target);
        _under.Clear();
    }

    public void AddLink(Rectangle rect, PdfAction action)
    {
        if (Page == null) return;
        Page.AddAnnotation(new Kernel.Pdf.Annot.PdfLinkAnnotation(ToPage(rect)).SetAction(action));
    }

    /// <summary>The bounding box of a rectangle of the current drawing scope in page coordinates.</summary>
    public Rectangle ToPage(Rectangle rect)
    {
        if (Matrix == AffineTransform.Identity) return rect;
        var pts = new[] { Matrix.Transform(rect.GetX(), rect.GetY()), Matrix.Transform(rect.GetRight(), rect.GetY()),
            Matrix.Transform(rect.GetX(), rect.GetTop()), Matrix.Transform(rect.GetRight(), rect.GetTop()) };
        double x0 = pts.Min(p => p.x), y0 = pts.Min(p => p.y), x1 = pts.Max(p => p.x), y1 = pts.Max(p => p.y);
        return new Rectangle((float)x0, (float)y0, (float)(x1 - x0), (float)(y1 - y0));
    }

    public void AddDestination(string name, float x, float y)
    {
        if (Page == null) return;
        var (tx, ty) = Matrix.Transform(x, y);
        Pdf.AddNamedDestination(name, PdfExplicitDestination.CreateXYZ(Page, (float)tx, (float)ty, 0).GetPdfObject());
    }
}

/// <summary>Places layout items onto pages (or a single static area when no page factory is given).</summary>
internal sealed class Paginator
{
    private sealed class Open
    {
        public LBlockStart Start = null!;
        public float SegTop;
        public bool First = true;
        public bool Eager;
        public long Key;
    }

    private sealed class EffectOpen
    {
        public LEffectStart Start = null!;
        public float BoxTop;    // y of the box top on the current page (above the page for continuations)
    }

    public DrawContext Ctx;
    public float Top, Bottom, Y;
    /// <summary>Only computes the breaks (nothing is drawn): used to balance columns.</summary>
    public bool DryRun;
    /// <summary>Lines break between columns without orphans/widows control (Chrome's multi-column layout).</summary>
    public bool IgnoreLineGroups;
    /// <summary>Keep collapsible margins at the top of a page/column after an automatic break (pdfHTML columns).</summary>
    public bool KeepMarginsAtBreaks;
    /// <summary>
    /// pdfHTML: every page's part of a box that splits is a whole box - the content of the first part stops where the
    /// box's bottom padding, border and margin still fit, the part gets its bottom border, and the next page starts with
    /// the box's top margin, border and padding again (iText lays each part out in an area reduced by them).
    /// </summary>
    public bool CloneSplitBoxes;

    /// <summary>Space below the current position available to content rows (minus the open boxes' bottom parts when cloning).</summary>
    private float Room
    {
        get
        {
            float r = Y - Bottom;
            if (CloneSplitBoxes) foreach (var o in _open) r -= o.Start.InsetBottom + Math.Max(0, o.Start.MarginBottom);
            return r;
        }
    }
    private readonly List<object> _scopes = new();   // Open and EffectOpen, outermost first
    private readonly Func<PageSize?, bool, (DrawContext ctx, float top, float bottom)>? _newPage;
    private readonly List<Open> _open = new();

    public Paginator(DrawContext ctx, float top, float bottom, Func<PageSize?, bool, (DrawContext, float, float)>? newPage)
    {
        Ctx = ctx; Top = top; Bottom = bottom; Y = top; _newPage = newPage;
    }

    private bool AtTop => Y >= Top - 0.01f;
    // CSS fragmentation (and Chrome): margins at the top of a page are truncated after an unforced break only; at the
    // start of the document and after a forced break (AreaBreak, CSS break-before: page) they are kept
    private bool _keepTopMargins = true;
    private float _spacerBefore;
    public bool Static => _newPage == null;

    public void Place(IList<LItem> items)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case LBlockStart s:
                {
                    if (!Static && s.KeepTogether && !AtTop)
                    {
                        float need = s.KeepHeight >= 0 ? s.KeepHeight : s.Total;
                        if (need > Room + 0.01f && need <= Top - Bottom) Break(null, false);
                    }
                    if (s.Destination != null && !DryRun) Ctx.AddDestination(s.Destination, s.X, Y);
                    var o = new Open { Start = s, SegTop = Y, Key = DryRun ? 0 : Ctx.NextKey() };
                    if (!DryRun && s.Deco != null && s.Deco.HasBackground && (Static || s.Total <= Y - Bottom + 0.01f))
                    {
                        o.Eager = true;
                        s.Deco.DrawBackground(Ctx.Canvas, Y, Y - s.Total);
                    }
                    _open.Add(o);
                    _scopes.Add(o);
                    break;
                }
                case LEffectStart es:
                {
                    var eo = new EffectOpen { Start = es, BoxTop = Y };
                    if (!DryRun) ApplyEffect(eo);
                    _scopes.Add(eo);
                    break;
                }
                case LEffectEnd ee:
                {
                    int idx = _scopes.FindLastIndex(x => x is EffectOpen eo && ReferenceEquals(eo.Start, ee.Start));
                    if (idx < 0) break;
                    if (!DryRun) Ctx.PopScope();
                    _scopes.RemoveAt(idx);
                    break;
                }
                case LBlockEnd e:
                {
                    int idx = _open.FindLastIndex(x => ReferenceEquals(x.Start, e.Start));
                    if (idx < 0) break;
                    CloseSegment(_open[idx], last: true);
                    _scopes.Remove(_open[idx]);
                    _open.RemoveAt(idx);
                    break;
                }
                case LPageBreak pb:
                    if (!Static) { Break(pb.Size, pb.ToLast); _keepTopMargins = true; }
                    break;
                case LRow r:
                    PlaceRow(r);
                    break;
            }
        }
    }

    private LRow? _breakBefore;

    /// <summary>
    /// Orphans/widows: when the remaining lines of a paragraph do not fit, choose the line that starts the next page so
    /// that at least <c>Orphans</c> lines stay here and <c>Widows</c> lines move on; else move the whole rest.
    /// </summary>
    /// <param name="afterBreak">true when called right after its own page break: the lines then start here whatever
    /// room is left (a margin carried over to the new page can leave less room than the orphans need; breaking again
    /// would never end).</param>
    private void PlanLines(LineGroup g, int start, bool afterBreak = false)
    {
        float avail = Room + 0.01f, used = 0;
        int fit = 0, rest = g.Lines.Count - start;
        for (int i = start; i < g.Lines.Count && used + g.Lines[i].NeedHeight <= avail; i++) { used += g.Lines[i].Height; fit++; }
        if (fit >= rest) return;
        int keep = fit;
        if (rest - keep < g.Widows && fit - (rest - g.Widows) <= g.MaxMove) keep = rest - g.Widows;
        if (keep < g.Orphans) keep = AtTop || afterBreak ? fit : 0;
        if (keep <= 0)
        {
            if (AtTop || afterBreak) return;
            Break(null, false);
            PlanLines(g, start, afterBreak: true);
            return;
        }
        _breakBefore = g.Lines[start + keep];
    }

    private void PlaceRow(LRow r)
    {
        if (r.Abs != null && DryRun) return;
        if (r.Abs != null)
        {
            // no containing block in the layout (the root): the box is placed at its static position
            // its containing block is the page area, which may be wider or narrower on this page (CSS @page :first)
            r.Abs.Resolve(r.Abs.StaticX, r.Abs.StaticW + Ctx.WidthDelta, Math.Max(0, Y - Bottom), 0, r.Abs.StaticW + Ctx.WidthDelta, Ctx.WidthDelta).Draw!(Ctx, Y);
            return;
        }
        if (r.Spacer)
        {
            if (!Static && AtTop && r.Collapsible && !_keepTopMargins) return;
            if (!Static && r.Fragmentable)
            {
                float rest = r.Height;
                while (rest > Room + 0.01f && Room > 0.01f && rest - Room <= rest)
                {
                    rest -= Room; Y -= Room;
                    Break(null, false);
                }
                Y -= Math.Min(rest, Math.Max(0, Y - Bottom));
                _spacerBefore = 0;
                return;
            }
            Y -= Static ? r.Height : Math.Min(r.Height, Math.Max(0, Y - Bottom));
            _spacerBefore = KeepMarginsAtBreaks ? r.Height : 0; // the last margin (the next box's own top margin)
            return;
        }
        if (!Static && r.Parts != null && r.Height + r.FooterHeight > Room + 0.01f)
        {
            foreach (var part in r.Parts)
            {
                part.Header = r.Header; part.Footer = r.Footer; part.FooterHeight = r.FooterHeight;
                PlaceRow(part);
            }
            return;
        }
        if (!Static && r.NeedSpace > 0 && r.NeedSpace > Room + 0.01f && !AtTop && r.NeedSpace <= Top - Bottom) Break(null, false);
        if (!Static && !IgnoreLineGroups && r.Group is { } g)
        {
            if (ReferenceEquals(r, _breakBefore))
            {
                _breakBefore = null;
                if (!AtTop) Break(null, false);
                PlanLines(g, r.LineIndex);
            }
            else if (r.LineIndex == 0) PlanLines(g, 0);
        }
        if (!Static && r.NeedHeight + r.FooterHeight > Room + 0.01f && !AtTop)
        {
            if (r.Footer != null) foreach (var f in r.Footer) { if (!DryRun) f.Draw?.Invoke(Ctx, Y); Y -= f.Height; }
            Break(null, false);
            if (r.Header != null) foreach (var h in r.Header) { if (!DryRun) h.Draw?.Invoke(Ctx, Y); Y -= h.Height; }
        }
        if (!DryRun) r.Draw?.Invoke(Ctx, Y);
        Y -= r.Height;
        _spacerBefore = 0;
    }

    private void CloseSegment(Open o, bool last, bool bottomBorder = false)
    {
        var deco = o.Start.Deco;
        if (DryRun) return;
        float top = o.SegTop, bottom = Y;
        if (deco != null)
        {
            if (!o.Eager && deco.HasBackground)
            {
                var d = deco;
                Ctx.AddUnder(o.Key, c => d.DrawBackground(c, top, bottom));
            }
            deco.DrawBorders(Ctx.Canvas, top, bottom, o.First, last || bottomBorder);
        }
        if (last && o.Start.Placed != null && Ctx.Page != null)
        {
            var local = new Rectangle(o.Start.X, bottom, o.Start.Width, top - bottom);
            o.Start.Placed(new PlacedBox(Ctx.Pdf, Ctx.Page, Ctx.Canvas, local, Ctx.ToPage(local)));
        }
    }

    public void Break(PageSize? size, bool toLast)
    {
        if (_newPage == null) return;
        float breakY = Y;
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            if (_scopes[i] is Open o)
            {
                if (CloneSplitBoxes)
                {
                    // the part ends with the box's bottom padding and border; its bottom margin is left free
                    Y -= o.Start.InsetBottom;
                    CloseSegment(o, last: false, bottomBorder: true);
                    Y -= Math.Max(0, o.Start.MarginBottom);
                }
                else CloseSegment(o, last: false);
            }
            else if (!DryRun) Ctx.PopScope();
        }
        if (!DryRun) Ctx.FlushUnder();
        (Ctx, Top, Bottom) = _newPage(size, toLast);
        Y = Top;
        _keepTopMargins = KeepMarginsAtBreaks;
        // pdfHTML: the margin above the row that moved on moves with it
        if (KeepMarginsAtBreaks && _spacerBefore > 0) { Y -= _spacerBefore; _spacerBefore = 0; }
        foreach (var sc in _scopes)
        {
            if (sc is Open o)
            {
                if (CloneSplitBoxes) Y -= Math.Max(0, o.Start.MarginTop);
                o.SegTop = Y; o.First = CloneSplitBoxes; o.Eager = false; o.Key = DryRun ? 0 : Ctx.NextKey();
                if (CloneSplitBoxes) Y -= o.Start.InsetTop;
            }
            else if (sc is EffectOpen eo) { eo.BoxTop = Top + (eo.BoxTop - breakY); if (!DryRun) ApplyEffect(eo); }
        }
    }

    public void Finish() => Ctx.FlushUnder();

    /// <summary>Opens the graphics state of an effect box whose top is at <c>eo.BoxTop</c> on the current page.</summary>
    private void ApplyEffect(EffectOpen eo)
    {
        var e = eo.Start;
        float top = eo.BoxTop, h = e.Total;
        var m = AffineTransform.Translate(e.Dx, -e.Dy);
        if (e.Transform != null)
        {
            // CSS matrix (y down) about the origin -> PDF (y up): flip, transform, flip back
            float ox = e.X + e.Transform.OriginX.Resolve(e.Width), oy = top - e.Transform.OriginY.Resolve(h);
            var t = e.Transform.Matrix(e.Width, h);
            var pdf = new AffineTransform(t.A, -t.B, -t.C, t.D, t.E, -t.F);
            m = AffineTransform.Translate(-ox, -oy).Multiply(pdf).Multiply(AffineTransform.Translate(ox, oy)).Multiply(m);
        }
        bool identity = m == AffineTransform.Identity;
        Ctx.PushScope(c =>
        {
            if (!identity) c.ConcatMatrix(m);
            if (e.Clip)
            {
                float x0 = e.X + e.ClipL, w = e.Width - e.ClipL - e.ClipR;
                float y1 = top - e.ClipT, y0 = top - h + e.ClipB;
                c.Rectangle(x0, y0, Math.Max(0, w), Math.Max(0, y1 - y0)).Clip().EndPath();
            }
            if (e.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(e.Opacity).SetStrokeOpacity(e.Opacity));
        }, m);
    }
}
