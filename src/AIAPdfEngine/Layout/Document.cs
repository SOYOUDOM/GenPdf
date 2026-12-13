using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;
using AIAPdfEngine.Layout.Renderer;

namespace AIAPdfEngine.Layout;

/// <summary>Root of the property tree: document-wide defaults (font, size, color...).</summary>
public abstract class RootElement<T> : ElementPropertyContainer<T>, IHasDefaults where T : RootElement<T>
{
    public virtual object? GetDefaultProperty(Property p) => p switch
    {
        Property.FONT => LayoutEngine.DefaultFont,
        Property.FONT_SIZE => 12f,
        Property.FONT_COLOR => Kernel.Colors.ColorConstants.BLACK,
        Property.TEXT_ALIGNMENT => TextAlignment.LEFT,
        _ => null
    };

    private protected virtual Ctx RootCtx => new(this, null);

    /// <summary>Text width with the current document defaults (handy for manual layouts).</summary>
    public float MeasureText(string text, PdfFont? font = null, float? size = null)
    {
        var f = font ?? GetOwnProperty(Property.FONT) as PdfFont ?? LayoutEngine.DefaultFont;
        return f.GetWidth(text, size ?? (GetOwnProperty(Property.FONT_SIZE) as float? ?? 12f));
    }

    private protected static void ShowTextAlignedCore(Ctx root, DrawContext ctx, Paragraph p, float x, float y, TextAlignment align, VerticalAlignment vAlign, double radAngle)
    {
        if (!p.HasOwnProperty(Property.MARGIN_TOP)) p.SetMargins(0, 0, 0, 0);
        if (!p.HasOwnProperty(Property.TEXT_ALIGNMENT)) p.SetTextAlignment(align);
        var pc = root.Child(p);
        float w = LayoutEngine.UnwrappedWidth(p, pc) + 0.5f;
        var items = LayoutEngine.LayoutBlock(p, root, 0, w + pc.OwnF(Property.PADDING_LEFT) + pc.OwnF(Property.PADDING_RIGHT));
        float total = LayoutEngine.Height(items);
        var firstRow = items.OfType<LRow>().FirstOrDefault(r => !r.Spacer);
        float spacerBefore = 0;
        foreach (var it in items) { if (it is LRow r && !r.Spacer) break; if (it is LRow sp) spacerBefore += sp.Height; }
        float baseOff = spacerBefore + (firstRow?.Baseline ?? 0);
        float totalW = w + pc.OwnF(Property.PADDING_LEFT) + pc.OwnF(Property.PADDING_RIGHT);
        float lx = align == TextAlignment.CENTER ? -totalW / 2 : align == TextAlignment.RIGHT ? -totalW : 0;
        float top = vAlign switch { VerticalAlignment.TOP => 0, VerticalAlignment.MIDDLE => total / 2, _ => baseOff };
        var c = ctx.Canvas;
        c.SaveState();
        c.ConcatMatrix(Math.Cos(radAngle), Math.Sin(radAngle), -Math.Sin(radAngle), Math.Cos(radAngle), x, y);
        c.ConcatMatrix(1, 0, 0, 1, lx, 0);
        var pg = new Paginator(ctx, top, -100000, null);
        pg.Place(items);
        c.RestoreState();
    }
}

/// <summary>
/// High level document: add Paragraphs, Tables, Lists, Images... and they flow over pages automatically.
/// </summary>
public class Document : RootElement<Document>, IDisposable
{
    private readonly PdfDocument _pdf;
    private PageSize _pageSize;
    private float _top = 36, _right = 36, _bottom = 36, _left = 36;
    /// <summary>Paint text baselines on whole CSS pixels from the top of the page area, like Chrome (set by the HTML converter).</summary>
    internal bool SnapToCssPixels;
    /// <summary>HTML: content wider than its container overflows it up to the right edge of the page area like in a browser (set by the HTML converter).</summary>
    internal bool CssOverflow;

    private protected override Ctx RootCtx => CssOverflow ? new(this, null, null, ContentX + ContentWidth + LayoutEngine.OverflowTolerance) : new(this, null);
    /// <summary>
    /// Margins (top, right, bottom, left) of page 1 when they differ from the other pages (CSS <c>@page :first</c>, set by
    /// the HTML converter). Page 1 gets its own top and bottom, its content is moved by the difference of the left margins
    /// and page-level absolutely positioned boxes take its width; in-flow text keeps the width of the other pages.
    /// </summary>
    internal float[]? FirstPageMargins;
    /// <summary>pdfHTML: every page's part of a split box is a whole box (see <c>Paginator.CloneSplitBoxes</c>; set by the HTML converter).</summary>
    internal bool CloneSplitBoxes;
    private Paginator? _paginator;
    private int _pageNumber;
    private readonly List<IBlockElement> _pendingKeepWithNext = new();
    private bool _closed;

    public Document(PdfDocument pdf) : this(pdf, pdf.GetDefaultPageSize()) { }
    public Document(PdfDocument pdf, PageSize pageSize, bool immediateFlush = true)
    {
        _pdf = pdf;
        _pageSize = pageSize;
        pdf.SetDefaultPageSize(pageSize);
    }

    public PdfDocument GetPdfDocument() => _pdf;
    public PageSize GetPageSize() => _pageSize;

    public new Document SetMargins(float top, float right, float bottom, float left)
    {
        _top = top; _right = right; _bottom = bottom; _left = left;
        return this;
    }
    public void SetTopMargin(float v) => _top = v;
    public void SetRightMargin(float v) => _right = v;
    public void SetBottomMargin(float v) => _bottom = v;
    public void SetLeftMargin(float v) => _left = v;
    public float GetTopMargin() => _top;
    public float GetRightMargin() => _right;
    public float GetBottomMargin() => _bottom;
    public float GetLeftMargin() => _left;

    /// <summary>The page area inside the margins.</summary>
    public Rectangle GetPageEffectiveArea(PageSize size) =>
        new(size.GetLeft() + _left, size.GetBottom() + _bottom, size.GetWidth() - _left - _right, size.GetHeight() - _top - _bottom);

    /// <summary>Remaining free area on the current page.</summary>
    public Rectangle GetCurrentArea()
    {
        var p = EnsurePaginator();
        var area = GetPageEffectiveArea(CurrentPageSize());
        return new Rectangle(area.GetX(), p.Bottom, area.GetWidth(), Math.Max(0, p.Y - p.Bottom));
    }

    /// <summary>Number of the page currently being filled.</summary>
    public int GetCurrentPageNumber() { EnsurePaginator(); return _pageNumber; }

    private PageSize CurrentPageSize() => _pageNumber > 0 && _pageNumber <= _pdf.GetNumberOfPages() ? new PageSize(_pdf.GetPage(_pageNumber).GetPageSize()) : _pageSize;

    private (DrawContext, float, float) NextPage(PageSize? size, bool toLast)
    {
        if (size != null) _pageSize = size;
        PdfPage page;
        if (toLast && _pdf.GetNumberOfPages() > 0) page = _pdf.GetLastPage();
        else if (size == null && _pageNumber + 1 <= _pdf.GetNumberOfPages()) page = _pdf.GetPage(_pageNumber + 1);
        else page = _pdf.AddNewPage(_pageSize);
        _pageNumber = _pdf.GetPageNumber(page);
        var ctx = new DrawContext(_pdf, page, new PdfCanvas(page));
        var ps = page.GetPageSize();
        float top = _top, bottom = _bottom;
        if (_pageNumber == 1 && FirstPageMargins is { } f)
        {
            top = f[0]; bottom = f[2];
            ctx.WidthDelta = (_left + _right) - (f[1] + f[3]);
            ctx.SetPageOffset(f[3] - _left);
        }
        if (SnapToCssPixels) ctx.SnapTop = ps.GetTop() - top;
        return (ctx, ps.GetTop() - top, ps.GetBottom() + bottom);
    }

    private Paginator EnsurePaginator()
    {
        if (_paginator != null) return _paginator;
        var (ctx, top, bottom) = NextPage(null, false);
        _paginator = new Paginator(ctx, top, bottom, NextPage) { CloneSplitBoxes = CloneSplitBoxes };
        return _paginator;
    }

    private float ContentX => _left + CurrentPageSize().GetX();
    private float ContentWidth => CurrentPageSize().GetWidth() - _left - _right;

    public Document Add(IBlockElement element)
    {
        if (_closed) throw new InvalidOperationException("Document is closed.");
        if (element.GetOwnProperty(Property.FIXED_POSITION) is FixedPosition fp) { AddFixed(element, fp); return this; }
        var pg = EnsurePaginator();
        if (element.GetOwnProperty(Property.KEEP_WITH_NEXT) is true && element is not AreaBreak)
        {
            _pendingKeepWithNext.Add(element);
            return this;
        }
        var root = RootCtx;
        if (_pendingKeepWithNext.Count > 0)
        {
            var group = new List<LItem>();
            foreach (var e in _pendingKeepWithNext) group.AddRange(LayoutEngine.LayoutBlock(e, root, ContentX, ContentWidth));
            float keepH = LayoutEngine.Height(group);
            var next = LayoutEngine.LayoutBlock(element, root, ContentX, ContentWidth);
            // keep the pending elements together with the first unbreakable row of the next element
            foreach (var it in next) { if (it is LRow r) { keepH += r.Height; if (!r.Spacer) break; } }
            var start = new LBlockStart { KeepTogether = true, KeepHeight = keepH };
            var all = new List<LItem> { start };
            all.AddRange(group); all.AddRange(next);
            all.Add(new LBlockEnd { Start = start });
            _pendingKeepWithNext.Clear();
            LayoutEngine.ComputeTotals(all);
            pg.Place(all);
            return this;
        }
        pg.Place(LayoutEngine.LayoutBlock(element, root, ContentX, ContentWidth));
        return this;
    }

    public Document Add(AreaBreak areaBreak) => Add((IBlockElement)areaBreak);
    public Document Add(Image image) => Add((IBlockElement)image);

    private void AddFixed(IElement element, FixedPosition fp)
    {
        EnsurePaginator();
        int pageNum = fp.PageNumber > 0 ? fp.PageNumber : _pageNumber;
        while (_pdf.GetNumberOfPages() < pageNum) _pdf.AddNewPage(_pageSize);
        var page = _pdf.GetPage(pageNum);
        float width = fp.Width?.Resolve(page.GetPageSize().GetWidth()) ?? (element is Image img ? img.GetImageScaledWidth() : page.GetPageSize().GetWidth() - fp.Left);
        if (element is Image im && fp.Width != null && !im.ScaledW.HasValue) im.ScaleToFit(width, 100000);
        element.DeleteOwnProperty(Property.FIXED_POSITION);
        try
        {
            if (element is Paragraph p && !p.HasOwnProperty(Property.MARGIN_TOP)) p.SetMargins(0, 0, 0, 0);
            var items = LayoutEngine.LayoutBlock(element, RootCtx, fp.Left, width);
            float h = LayoutEngine.Height(items);
            var ctx = new DrawContext(_pdf, page, new PdfCanvas(page));
            var pg = new Paginator(ctx, fp.Bottom + h, fp.Bottom, null);
            pg.Place(items);
            pg.Finish();
        }
        finally { element.SetProperty(Property.FIXED_POSITION, fp); }
    }

    /// <summary>Writes a single line of text at an absolute position (y = baseline for BOTTOM alignment).</summary>
    public Document ShowTextAligned(string text, float x, float y, TextAlignment textAlign, VerticalAlignment vertAlign = VerticalAlignment.BOTTOM, float radAngle = 0) =>
        ShowTextAligned(new Paragraph(text), x, y, _pageNumber == 0 ? 1 : _pageNumber, textAlign, vertAlign, radAngle);

    public Document ShowTextAligned(Paragraph p, float x, float y, TextAlignment textAlign, VerticalAlignment vertAlign = VerticalAlignment.BOTTOM, float radAngle = 0) =>
        ShowTextAligned(p, x, y, _pageNumber == 0 ? 1 : _pageNumber, textAlign, vertAlign, radAngle);

    public Document ShowTextAligned(Paragraph p, float x, float y, int pageNumber, TextAlignment textAlign, VerticalAlignment vertAlign, float radAngle)
    {
        EnsurePaginator();
        while (_pdf.GetNumberOfPages() < pageNumber) _pdf.AddNewPage(_pageSize);
        var page = _pdf.GetPage(pageNumber);
        var ctx = new DrawContext(_pdf, page, new PdfCanvas(page));
        ShowTextAlignedCore(RootCtx, ctx, p, x, y, textAlign, vertAlign, radAngle);
        return this;
    }

    /// <summary>Forces pending keep-with-next elements to be laid out.</summary>
    public void Flush()
    {
        if (_pendingKeepWithNext.Count > 0)
        {
            var pending = _pendingKeepWithNext.ToList();
            _pendingKeepWithNext.Clear();
            foreach (var e in pending) { e.DeleteOwnProperty(Property.KEEP_WITH_NEXT); Add(e); }
        }
    }

    public void Close()
    {
        if (_closed) return;
        Flush();
        EnsurePaginator().Finish();
        _closed = true;
        _pdf.Close();
    }

    public void Dispose() => Close();
}

/// <summary>Lays out elements inside a fixed rectangle of a page or form XObject (no page breaks).</summary>
public class Canvas : RootElement<Canvas>, IDisposable
{
    private readonly DrawContext _ctx;
    private readonly Rectangle _area;
    private readonly Paginator _pg;

    public Canvas(PdfCanvas canvas, Rectangle rootArea)
    {
        _ctx = new DrawContext(canvas.GetDocument(), null, canvas);
        _area = rootArea;
        _pg = new Paginator(_ctx, rootArea.GetTop(), rootArea.GetBottom(), null);
    }

    public Canvas(PdfPage page, Rectangle rootArea)
    {
        _ctx = new DrawContext(page.GetDocument(), page, new PdfCanvas(page));
        _area = rootArea;
        _pg = new Paginator(_ctx, rootArea.GetTop(), rootArea.GetBottom(), null);
    }

    public Canvas(PdfFormXObject form, PdfDocument pdf) : this(new PdfCanvas(form, pdf), form.GetBBox()) { }

    public Rectangle GetRootArea() => _area;
    public PdfCanvas GetPdfCanvas() => _ctx.Canvas;

    public Canvas Add(IBlockElement element)
    {
        _pg.Place(LayoutEngine.LayoutBlock(element, RootCtx, _area.GetX(), _area.GetWidth()));
        return this;
    }
    public Canvas Add(Image image) => Add((IBlockElement)image);

    public Canvas ShowTextAligned(string text, float x, float y, TextAlignment textAlign, VerticalAlignment vertAlign = VerticalAlignment.BOTTOM, float radAngle = 0) =>
        ShowTextAligned(new Paragraph(text), x, y, textAlign, vertAlign, radAngle);

    public Canvas ShowTextAligned(Paragraph p, float x, float y, TextAlignment textAlign, VerticalAlignment vertAlign = VerticalAlignment.BOTTOM, float radAngle = 0)
    {
        ShowTextAlignedCore(RootCtx, _ctx, p, x, y, textAlign, vertAlign, radAngle);
        return this;
    }

    public void Close() => _pg.Finish();
    public void Dispose() => Close();
}
