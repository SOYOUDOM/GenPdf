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
    public int LineIndex;
    public static LRow Space(float h, bool collapsible = false) => new() { Height = h, Spacer = true, Collapsible = collapsible };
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
    public float X;
}

internal sealed class LBlockEnd : LItem
{
    public LBlockStart Start = null!;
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

    public bool HasBackground => Bg != null || BgImage != null;
    public bool IsEmpty => Bg == null && BgImage == null && Visible(Top) == null && Visible(Right) == null && Visible(Bottom) == null && Visible(Left) == null;
    private static Border? Visible(Border? b) => b == null || b.GetWidth() <= 0 ? null : b;

    public void DrawBackground(PdfCanvas c, float top, float bottom)
    {
        DrawBackgroundColor(c, top, bottom);
        if (BgImage != null && top - bottom > 0)
        {
            float wl = Visible(Left)?.GetWidth() ?? 0, wr = Visible(Right)?.GetWidth() ?? 0, wt = Visible(Top)?.GetWidth() ?? 0, wb = Visible(Bottom)?.GetWidth() ?? 0;
            BgImage.Draw(c, X + wl, bottom + wb, Width - wl - wr, top - bottom - wt - wb, X, bottom, Width, top - bottom);
        }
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

    /// <summary>Table cells: borders centred on the cell edges so neighbouring cells share one line.</summary>
    public void DrawCollapsedBorders(PdfCanvas c, float top, float bottom)
    {
        float x1 = X, x2 = X + Width;
        Top?.DrawLine(c, x1, top, x2, top);
        Bottom?.DrawLine(c, x1, bottom, x2, bottom);
        Left?.DrawLine(c, x1, top, x1, bottom);
        Right?.DrawLine(c, x2, top, x2, bottom);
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
        if (first && Top != null) Top.DrawLine(c, x1, top - t / 2, x2, top - t / 2);
        if (last && Bottom != null) Bottom.DrawLine(c, x1, bottom + b / 2, x2, bottom + b / 2);
        Left?.DrawLine(c, x1 + l / 2, top, x1 + l / 2, bottom);
        Right?.DrawLine(c, x2 - r / 2, top, x2 - r / 2, bottom);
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

    /// <summary>When set (HTML), the top of the page area: text baselines are painted on whole CSS pixels below it (Chrome).</summary>
    public float SnapTop = float.NaN;

    public DrawContext(PdfDocument pdf, PdfPage? page, PdfCanvas canvas) { Pdf = pdf; Page = page; Canvas = canvas; }

    /// <summary>Rounds a y coordinate to whole CSS pixels below <see cref="SnapTop"/> (no-op when not snapping).</summary>
    public float SnapY(float y) => float.IsNaN(SnapTop) ? y : SnapTop - MathF.Round((SnapTop - y) / 0.75f, MidpointRounding.AwayFromZero) * 0.75f;

    public long NextKey() => ++_seq;
    public void AddUnder(long key, Action<PdfCanvas> a) => _under.Add((key, a));

    /// <summary>Writes the deferred backgrounds (of blocks split across pages) under the page content.</summary>
    public void FlushUnder()
    {
        if (_under.Count == 0) return;
        var target = Page != null ? new PdfCanvas(Page, true) : Canvas;
        foreach (var (_, a) in _under.OrderBy(u => u.key)) a(target);
        _under.Clear();
    }

    public void AddLink(Rectangle rect, PdfAction action)
    {
        if (Page == null) return;
        Page.AddAnnotation(new Kernel.Pdf.Annot.PdfLinkAnnotation(rect).SetAction(action));
    }

    public void AddDestination(string name, float x, float y)
    {
        if (Page == null) return;
        Pdf.AddNamedDestination(name, PdfExplicitDestination.CreateXYZ(Page, x, y, 0).GetPdfObject());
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

    public DrawContext Ctx;
    public float Top, Bottom, Y;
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
                        if (need > Y - Bottom + 0.01f && need <= Top - Bottom) Break(null, false);
                    }
                    if (s.Destination != null) Ctx.AddDestination(s.Destination, s.X, Y);
                    var o = new Open { Start = s, SegTop = Y, Key = Ctx.NextKey() };
                    if (s.Deco != null && s.Deco.HasBackground && (Static || s.Total <= Y - Bottom + 0.01f))
                    {
                        o.Eager = true;
                        s.Deco.DrawBackground(Ctx.Canvas, Y, Y - s.Total);
                    }
                    _open.Add(o);
                    break;
                }
                case LBlockEnd e:
                {
                    int idx = _open.FindLastIndex(x => ReferenceEquals(x.Start, e.Start));
                    if (idx < 0) break;
                    CloseSegment(_open[idx], last: true);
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
    private void PlanLines(LineGroup g, int start)
    {
        float avail = Y - Bottom + 0.01f, used = 0;
        int fit = 0, rest = g.Lines.Count - start;
        for (int i = start; i < g.Lines.Count && used + g.Lines[i].Height <= avail; i++) { used += g.Lines[i].Height; fit++; }
        if (fit >= rest) return;
        int keep = fit;
        if (rest - keep < g.Widows && fit - (rest - g.Widows) <= g.MaxMove) keep = rest - g.Widows;
        if (keep < g.Orphans) keep = AtTop ? fit : 0;
        if (keep <= 0)
        {
            if (AtTop) return;
            Break(null, false);
            PlanLines(g, start);
            return;
        }
        _breakBefore = g.Lines[start + keep];
    }

    private void PlaceRow(LRow r)
    {
        if (r.Spacer)
        {
            if (!Static && AtTop && r.Collapsible && !_keepTopMargins) return;
            Y -= Static ? r.Height : Math.Min(r.Height, Math.Max(0, Y - Bottom));
            return;
        }
        if (!Static && r.Group is { } g)
        {
            if (ReferenceEquals(r, _breakBefore))
            {
                _breakBefore = null;
                if (!AtTop) Break(null, false);
                PlanLines(g, r.LineIndex);
            }
            else if (r.LineIndex == 0) PlanLines(g, 0);
        }
        if (!Static && r.Height + r.FooterHeight > Y - Bottom + 0.01f && !AtTop)
        {
            if (r.Footer != null) foreach (var f in r.Footer) { f.Draw?.Invoke(Ctx, Y); Y -= f.Height; }
            Break(null, false);
            if (r.Header != null) foreach (var h in r.Header) { h.Draw?.Invoke(Ctx, Y); Y -= h.Height; }
        }
        r.Draw?.Invoke(Ctx, Y);
        Y -= r.Height;
    }

    private void CloseSegment(Open o, bool last)
    {
        var deco = o.Start.Deco;
        if (deco == null) return;
        float top = o.SegTop, bottom = Y;
        if (!o.Eager && deco.HasBackground)
        {
            var d = deco;
            Ctx.AddUnder(o.Key, c => d.DrawBackground(c, top, bottom));
        }
        deco.DrawBorders(Ctx.Canvas, top, bottom, o.First, last);
    }

    public void Break(PageSize? size, bool toLast)
    {
        if (_newPage == null) return;
        foreach (var o in _open) CloseSegment(o, last: false);
        Ctx.FlushUnder();
        (Ctx, Top, Bottom) = _newPage(size, toLast);
        Y = Top;
        _keepTopMargins = false;
        foreach (var o in _open) { o.SegTop = Y; o.First = false; o.Eager = false; o.Key = Ctx.NextKey(); }
    }

    public void Finish() => Ctx.FlushUnder();
}
