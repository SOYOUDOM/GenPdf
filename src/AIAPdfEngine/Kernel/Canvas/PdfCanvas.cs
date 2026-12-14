using System.Text;
using AIAPdfEngine.IO.Image;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;

namespace AIAPdfEngine.Kernel.Pdf.Canvas;

public enum LineCapStyle { BUTT = 0, ROUND = 1, PROJECTING_SQUARE = 2 }
public enum LineJoinStyle { MITER = 0, ROUND = 1, BEVEL = 2 }

public static class TextRenderingMode
{
    public const int FILL = 0, STROKE = 1, FILL_STROKE = 2, INVISIBLE = 3, FILL_CLIP = 4, STROKE_CLIP = 5, FILL_STROKE_CLIP = 6, CLIP = 7;
}

/// <summary>
/// Low level drawing surface over a page or form XObject content stream (PDF graphics and text operators).
/// </summary>
public class PdfCanvas
{
    private readonly MemoryStream _buf;
    private readonly PdfResources _resources;
    private readonly PdfDocument _doc;
    private PdfFont? _font;
    private float _fontSize, _rise;
    private readonly Stack<(PdfFont? font, float size, float rise)> _states = new();
    private static readonly double Kappa = 0.5522847498;

    /// <summary>Draws on top of the existing content of <paramref name="page"/>.</summary>
    public PdfCanvas(PdfPage page) : this(page, false) { }

    /// <summary>Draws on a page; when <paramref name="underContent"/> is true the drawing goes under the existing content.</summary>
    public PdfCanvas(PdfPage page, bool underContent)
    {
        var stream = underContent ? page.NewContentStreamBefore() : page.NewContentStreamAfter();
        _buf = page.GetBuffer(stream);
        _resources = page.GetResources();
        _doc = page.GetDocument();
    }

    public PdfCanvas(PdfFormXObject form, PdfDocument document)
    {
        _buf = form.Buffer;
        _resources = form.GetResources();
        _doc = document;
        form.RegisterFlush(document);
    }

    public PdfDocument GetDocument() => _doc;
    public PdfResources GetResources() => _resources;

    // ---- raw output ---------------------------------------------------------------------------

    private static string N(double v) => PdfNumber.Format(v);

    private PdfCanvas Op(string s)
    {
        var b = NetCompat.Latin1.GetBytes(s);
        _buf.Write(b);
        _buf.WriteByte((byte)'\n');
        return this;
    }

    /// <summary>Writes raw content stream operators.</summary>
    public PdfCanvas WriteLiteral(string s) => Op(s);

    // ---- graphics state -------------------------------------------------------------------------

    public PdfCanvas SaveState() { _states.Push((_font, _fontSize, _rise)); return Op("q"); }
    public PdfCanvas RestoreState()
    {
        if (_states.Count > 0) (_font, _fontSize, _rise) = _states.Pop();
        return Op("Q");
    }
    public PdfCanvas ConcatMatrix(double a, double b, double c, double d, double e, double f) => Op($"{N(a)} {N(b)} {N(c)} {N(d)} {N(e)} {N(f)} cm");
    public PdfCanvas ConcatMatrix(AffineTransform t) => ConcatMatrix(t.A, t.B, t.C, t.D, t.E, t.F);
    public PdfCanvas SetLineWidth(float w) => Op($"{N(w)} w");
    public PdfCanvas SetLineCapStyle(LineCapStyle s) => Op($"{(int)s} J");
    public PdfCanvas SetLineJoinStyle(LineJoinStyle s) => Op($"{(int)s} j");
    public PdfCanvas SetMiterLimit(float m) => Op($"{N(m)} M");
    public PdfCanvas SetLineDash(float phase) => Op($"[] {N(phase)} d");
    public PdfCanvas SetLineDash(float unitsOn, float phase) => Op($"[{N(unitsOn)}] {N(phase)} d");
    public PdfCanvas SetLineDash(float unitsOn, float unitsOff, float phase) => Op($"[{N(unitsOn)} {N(unitsOff)}] {N(phase)} d");
    public PdfCanvas SetLineDash(float[] array, float phase) => Op($"[{string.Join(" ", array.Select(x => N(x)))}] {N(phase)} d");

    public PdfCanvas SetFillColor(Color c) => Op(c.ToFillOp());
    public PdfCanvas SetStrokeColor(Color c) => Op(c.ToStrokeOp());
    public PdfCanvas SetFillColorRgb(float r, float g, float b) => SetFillColor(new DeviceRgb(r, g, b));
    public PdfCanvas SetStrokeColorRgb(float r, float g, float b) => SetStrokeColor(new DeviceRgb(r, g, b));
    public PdfCanvas SetFillColorGray(float g) => SetFillColor(new DeviceGray(g));
    public PdfCanvas SetStrokeColorGray(float g) => SetStrokeColor(new DeviceGray(g));
    public PdfCanvas SetFillColorCmyk(float c, float m, float y, float k) => SetFillColor(new DeviceCmyk(c, m, y, k));
    public PdfCanvas SetStrokeColorCmyk(float c, float m, float y, float k) => SetStrokeColor(new DeviceCmyk(c, m, y, k));
    public PdfCanvas ResetFillColorRgb() => Op("0 g");
    public PdfCanvas ResetStrokeColorRgb() => Op("0 G");

    public PdfCanvas SetExtGState(PdfExtGState gs) => Op($"/{_resources.AddExtGState(gs).Value} gs");

    // ---- path construction ------------------------------------------------------------------------

    public PdfCanvas MoveTo(double x, double y) => Op($"{N(x)} {N(y)} m");
    public PdfCanvas LineTo(double x, double y) => Op($"{N(x)} {N(y)} l");
    public PdfCanvas CurveTo(double x1, double y1, double x2, double y2, double x3, double y3) =>
        Op($"{N(x1)} {N(y1)} {N(x2)} {N(y2)} {N(x3)} {N(y3)} c");
    public PdfCanvas CurveTo(double x2, double y2, double x3, double y3) => Op($"{N(x2)} {N(y2)} {N(x3)} {N(y3)} v");
    public PdfCanvas ClosePath() => Op("h");
    public PdfCanvas Rectangle(double x, double y, double w, double h) => Op($"{N(x)} {N(y)} {N(w)} {N(h)} re");
    public PdfCanvas Rectangle(Rectangle r) => Rectangle(r.GetX(), r.GetY(), r.GetWidth(), r.GetHeight());

    public PdfCanvas RoundRectangle(double x, double y, double w, double h, double r)
    {
        if (w < 0) { x += w; w = -w; }
        if (h < 0) { y += h; h = -h; }
        r = Math.Min(Math.Abs(r), Math.Min(w, h) / 2);
        double b = r * (1 - Kappa);
        MoveTo(x + r, y);
        LineTo(x + w - r, y);
        CurveTo(x + w - b, y, x + w, y + b, x + w, y + r);
        LineTo(x + w, y + h - r);
        CurveTo(x + w, y + h - b, x + w - b, y + h, x + w - r, y + h);
        LineTo(x + r, y + h);
        CurveTo(x + b, y + h, x, y + h - b, x, y + h - r);
        LineTo(x, y + r);
        CurveTo(x, y + b, x + b, y, x + r, y);
        return ClosePath();
    }

    public PdfCanvas Circle(double x, double y, double r) => Ellipse(x - r, y - r, x + r, y + r);

    public PdfCanvas Ellipse(double x1, double y1, double x2, double y2)
    {
        double cx = (x1 + x2) / 2, cy = (y1 + y2) / 2, rx = Math.Abs(x2 - x1) / 2, ry = Math.Abs(y2 - y1) / 2;
        double kx = rx * Kappa, ky = ry * Kappa;
        MoveTo(cx + rx, cy);
        CurveTo(cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry);
        CurveTo(cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy);
        CurveTo(cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry);
        CurveTo(cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy);
        return ClosePath();
    }

    /// <summary>Elliptical arc inside the rectangle (x1,y1)-(x2,y2), starting at startAng degrees, sweeping extent degrees.</summary>
    public PdfCanvas Arc(double x1, double y1, double x2, double y2, double startAng, double extent, bool moveToStart = true)
    {
        var pts = BezierArc(x1, y1, x2, y2, startAng, extent);
        if (pts.Count == 0) return this;
        var f = pts[0];
        if (moveToStart) MoveTo(f[0], f[1]); else LineTo(f[0], f[1]);
        foreach (var c in pts) CurveTo(c[2], c[3], c[4], c[5], c[6], c[7]);
        return this;
    }

    /// <summary>Pie slice / wedge from the centre of the ellipse.</summary>
    public PdfCanvas Wedge(double x1, double y1, double x2, double y2, double startAng, double extent)
    {
        MoveTo((x1 + x2) / 2, (y1 + y2) / 2);
        Arc(x1, y1, x2, y2, startAng, extent, moveToStart: false);
        return ClosePath();
    }

    internal static List<double[]> BezierArc(double x1, double y1, double x2, double y2, double startAng, double extent)
    {
        if (x1 > x2) (x1, x2) = (x2, x1);
        if (y2 > y1) (y1, y2) = (y2, y1);
        int segments = (int)Math.Ceiling(Math.Abs(extent) / 90.0);
        if (segments == 0) return new List<double[]>();
        double frag = extent / segments;
        double xc = (x1 + x2) / 2, yc = (y1 + y2) / 2, rx = (x2 - x1) / 2, ry = (y2 - y1) / 2;
        double halfAng = frag * Math.PI / 360.0;
        double kappa = Math.Abs(4.0 / 3.0 * (1.0 - Math.Cos(halfAng)) / Math.Sin(halfAng));
        var list = new List<double[]>();
        for (int i = 0; i < segments; i++)
        {
            double t1 = (startAng + i * frag) * Math.PI / 180.0, t2 = (startAng + (i + 1) * frag) * Math.PI / 180.0;
            double c1 = Math.Cos(t1), s1 = Math.Sin(t1), c2 = Math.Cos(t2), s2 = Math.Sin(t2);
            if (frag > 0)
                list.Add(new[] { xc + rx * c1, yc + ry * s1, xc + rx * (c1 - kappa * s1), yc + ry * (s1 + kappa * c1),
                    xc + rx * (c2 + kappa * s2), yc + ry * (s2 - kappa * c2), xc + rx * c2, yc + ry * s2 });
            else
                list.Add(new[] { xc + rx * c1, yc + ry * s1, xc + rx * (c1 + kappa * s1), yc + ry * (s1 - kappa * c1),
                    xc + rx * (c2 - kappa * s2), yc + ry * (s2 + kappa * c2), xc + rx * c2, yc + ry * s2 });
        }
        return list;
    }

    // ---- path painting -----------------------------------------------------------------------------

    public PdfCanvas Stroke() => Op("S");
    public PdfCanvas ClosePathStroke() => Op("s");
    public PdfCanvas Fill() => Op("f");
    public PdfCanvas EoFill() => Op("f*");
    public PdfCanvas FillStroke() => Op("B");
    public PdfCanvas ClosePathFillStroke() => Op("b");
    public PdfCanvas EndPath() => Op("n");
    public PdfCanvas Clip() => Op("W");
    public PdfCanvas EoClip() => Op("W*");

    /// <summary>Paints a shading (gradient) across the current clipping area.</summary>
    public PdfCanvas PaintShading(PdfShading shading) => Op($"/{_resources.AddShading(shading.GetPdfObject()).Value} sh");

    // ---- text ------------------------------------------------------------------------------------------

    public PdfCanvas BeginText() => Op("BT");
    public PdfCanvas EndText() => Op("ET");

    public PdfCanvas SetFontAndSize(PdfFont font, float size)
    {
        _font = font;
        _fontSize = size;
        var name = _resources.AddFont(_doc, font);
        return Op($"/{name.Value} {N(size)} Tf");
    }

    public PdfCanvas MoveText(double x, double y) => Op($"{N(x)} {N(y)} Td");
    public PdfCanvas SetTextMatrix(double a, double b, double c, double d, double x, double y) => Op($"{N(a)} {N(b)} {N(c)} {N(d)} {N(x)} {N(y)} Tm");
    public PdfCanvas SetTextMatrix(double x, double y) => SetTextMatrix(1, 0, 0, 1, x, y);
    public PdfCanvas SetLeading(float leading) => Op($"{N(leading)} TL");
    public PdfCanvas SetCharacterSpacing(float s) => Op($"{N(s)} Tc");
    public PdfCanvas SetWordSpacing(float s) => Op($"{N(s)} Tw");
    public PdfCanvas SetHorizontalScaling(float percent) => Op($"{N(percent)} Tz");
    public PdfCanvas SetTextRise(float rise) { _rise = rise; return Op($"{N(rise)} Ts"); }
    public PdfCanvas SetTextRenderingMode(int mode) => Op($"{mode} Tr");
    public PdfCanvas NewlineText() => Op("T*");

    private string Encode(string text)
    {
        if (_font == null) throw new InvalidOperationException("Call SetFontAndSize before showing text.");
        return NetCompat.Latin1.GetString(PdfString.SerializeBytes(_font.ConvertToBytes(text), _font.UsesHexStrings));
    }

    /// <summary>Shows text. Complex scripts (Khmer) are shaped with the font's OpenType tables automatically.</summary>
    public PdfCanvas ShowText(string text)
    {
        if (_font is PdfType0Font t0 && Font.Shaping.TextShaper.NeedsShaping(text)) return Op(t0.ShapedOperators(text, _fontSize, _rise));
        return Op(Encode(text) + " Tj");
    }

    /// <summary>Shows text without its own /ActualText span (shaped glyphs only) – for extra ink inside a span that
    /// already gives the text, e.g. the offset copies of synthetic bold.</summary>
    internal PdfCanvas ShowTextGlyphsOnly(string text)
    {
        if (_font is PdfType0Font t0 && Font.Shaping.TextShaper.NeedsShaping(text)) return Op(t0.ShapedOperators(text, _fontSize, _rise, actualText: false));
        return Op(Encode(text) + " Tj");
    }

    /// <summary>Starts a span whose replacement text is empty: what is drawn inside is ink only, text extraction
    /// returns nothing for it (ISO 32000-1 14.9.4).</summary>
    internal PdfCanvas BeginInkOnlySpan() => Op("/Span <</ActualText ()>> BDC");

    public PdfCanvas NewlineShowText(string text)
    {
        if (_font is PdfType0Font && Font.Shaping.TextShaper.NeedsShaping(text)) { Op("T*"); return ShowText(text); }
        return Op(Encode(text) + " '");
    }

    /// <summary>TJ operator: strings interleaved with position adjustments (thousandths of text space, positive moves left).</summary>
    public PdfCanvas ShowText(IEnumerable<object> parts)
    {
        var sb = new StringBuilder("[");
        foreach (var p in parts)
        {
            if (p is string s) sb.Append(Encode(s));
            else sb.Append(' ').Append(N(Convert.ToDouble(p))).Append(' ');
        }
        return Op(sb.Append("] TJ").ToString());
    }

    public PdfFont? GetFont() => _font;
    public float GetFontSize() => _fontSize;

    // ---- marked content -------------------------------------------------------------------------------------

    public PdfCanvas BeginMarkedContent(string tag) => Op($"/{tag} BMC");
    public PdfCanvas EndMarkedContent() => Op("EMC");

    // ---- images & XObjects ---------------------------------------------------------------------------------

    public PdfImageXObject GetImageXObject(ImageData image) => PdfImageXObject.For(image);

    /// <summary>Draws an image with its lower-left corner at (x, y) using 1 pixel = 1 point (or its DPI if available).</summary>
    public PdfCanvas AddImageAt(ImageData image, float x, float y, bool asInline = false)
    {
        var (w, h) = PdfImageXObject.NaturalSize(image);
        return AddImageWithTransformationMatrix(image, w, 0, 0, h, x, y);
    }

    public PdfCanvas AddImageFittedIntoRectangle(ImageData image, Rectangle rect, bool asInline = false) =>
        AddImageWithTransformationMatrix(image, rect.GetWidth(), 0, 0, rect.GetHeight(), rect.GetX(), rect.GetY());

    public PdfCanvas AddImageWithTransformationMatrix(ImageData image, float a, float b, float c, float d, float e, float f)
    {
        var xo = PdfImageXObject.For(image);
        var name = _resources.AddImage(xo);
        SaveState();
        ConcatMatrix(a, b, c, d, e, f);
        Op($"/{name.Value} Do");
        return RestoreState();
    }

    public PdfCanvas AddXObjectAt(PdfXObject xobject, float x, float y)
    {
        if (xobject is PdfImageXObject img) return AddXObjectWithTransformationMatrix(img, img.GetWidth(), 0, 0, img.GetHeight(), x, y);
        return AddXObjectWithTransformationMatrix(xobject, 1, 0, 0, 1, x, y);
    }

    public PdfCanvas AddXObjectFittedIntoRectangle(PdfXObject xobject, Rectangle rect)
    {
        if (xobject is PdfImageXObject) return AddXObjectWithTransformationMatrix(xobject, rect.GetWidth(), 0, 0, rect.GetHeight(), rect.GetX(), rect.GetY());
        var form = (PdfFormXObject)xobject;
        var bbox = form.GetBBox();
        float sx = rect.GetWidth() / bbox.GetWidth(), sy = rect.GetHeight() / bbox.GetHeight();
        return AddXObjectWithTransformationMatrix(form, sx, 0, 0, sy, rect.GetX() - bbox.GetX() * sx, rect.GetY() - bbox.GetY() * sy);
    }

    public PdfCanvas AddXObjectWithTransformationMatrix(PdfXObject xobject, float a, float b, float c, float d, float e, float f)
    {
        if (xobject is PdfFormXObject { Deferred: { } deferred } fx)
        {
            // content drawn when the form is first used (needs the document, e.g. SVG converted without one)
            fx.Deferred = null;
            deferred(new PdfCanvas(fx, _doc));
        }
        PdfName name = xobject is PdfImageXObject img ? _resources.AddImage(img) : _resources.AddForm((PdfFormXObject)xobject);
        SaveState();
        ConcatMatrix(a, b, c, d, e, f);
        Op($"/{name.Value} Do");
        return RestoreState();
    }

    public void Release() { }
}

public abstract class PdfXObject
{
    public abstract PdfStream GetPdfObject();
    public abstract float GetWidth();
    public abstract float GetHeight();
}

/// <summary>Image XObject (one per <see cref="ImageData"/>, shared by every page using it).</summary>
public class PdfImageXObject : PdfXObject
{
    private readonly PdfStream _stream;
    private readonly ImageData _image;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageData, PdfImageXObject> Cache = new();

    public static PdfImageXObject For(ImageData image) => Cache.GetValue(image, i => new PdfImageXObject(i));

    public PdfImageXObject(ImageData image)
    {
        _image = image;
        _stream = new PdfStream().MakeIndirect();
        _stream.Put(PdfName.Type, PdfName.XObject);
        _stream.Put(PdfName.Subtype, PdfName.Image);
        _stream.Put(PdfName.Width, new PdfNumber(image.Width));
        _stream.Put(PdfName.Height, new PdfNumber(image.Height));
        _stream.Put(PdfName.ColorSpace, image.ColorSpace);
        _stream.Put(PdfName.BitsPerComponent, new PdfNumber(image.BitsPerComponent));
        if (image.IsDct)
        {
            _stream.SetEncodedBytes(image.Data);
            _stream.Put(PdfName.Filter, new PdfName("DCTDecode"));
        }
        else _stream.SetData(image.Data, true);
        if (image.Decode != null) _stream.Put("Decode", image.Decode);
        if (image.ColorKeyMask != null) _stream.Put("Mask", image.ColorKeyMask);
        if (image.Alpha != null)
        {
            var smask = new PdfStream(image.Alpha, true).MakeIndirect();
            smask.Put(PdfName.Type, PdfName.XObject);
            smask.Put(PdfName.Subtype, PdfName.Image);
            smask.Put(PdfName.Width, new PdfNumber(image.Width));
            smask.Put(PdfName.Height, new PdfNumber(image.Height));
            smask.Put(PdfName.ColorSpace, new PdfName("DeviceGray"));
            smask.Put(PdfName.BitsPerComponent, new PdfNumber(8));
            _stream.Put("SMask", smask);
        }
    }

    public override PdfStream GetPdfObject() => _stream;
    public override float GetWidth() => _image.Width;
    public override float GetHeight() => _image.Height;
    public ImageData GetImageData() => _image;

    /// <summary>Natural size in points: pixels at 72 dpi unless the image declares a resolution.</summary>
    internal static (float w, float h) NaturalSize(ImageData img)
    {
        float w = img.DpiX > 0 ? img.Width * 72f / img.DpiX : img.Width;
        float h = img.DpiY > 0 ? img.Height * 72f / img.DpiY : img.Height;
        return (w, h);
    }
}

/// <summary>Form XObject: a reusable piece of content ("template").</summary>
public class PdfFormXObject : PdfXObject
{
    private readonly PdfStream _stream;
    internal MemoryStream Buffer { get; } = new();
    private bool _registered;
    /// <summary>Draws the content when the form is first placed on a canvas (the document is known then).</summary>
    internal Action<PdfCanvas>? Deferred;

    public PdfFormXObject(Rectangle bbox)
    {
        _stream = new PdfStream().MakeIndirect();
        _stream.Put(PdfName.Type, PdfName.XObject);
        _stream.Put(PdfName.Subtype, PdfName.Form);
        _stream.Put(PdfName.BBox, new PdfArray(bbox));
        _stream.Put(PdfName.Resources, new PdfDictionary());
    }

    /// <summary>Wraps an existing form XObject stream (e.g. a field appearance read from a file).</summary>
    public PdfFormXObject(PdfStream stream)
    {
        _stream = stream;
        _stream.MakeIndirect();
        _registered = true; // content already present
        if (_stream.GetAsDictionary(PdfName.Resources) == null) _stream.Put(PdfName.Resources, new PdfDictionary());
    }

    internal void RegisterFlush(PdfDocument doc)
    {
        if (_registered) return;
        _registered = true;
        doc.CloseHooks.Add(Flush);
    }

    internal void Flush() => _stream.SetData(Buffer.ToArray(), true);

    public PdfResources GetResources() => new(_stream.GetAsDictionary(PdfName.Resources)!);
    public Rectangle GetBBox() => _stream.GetAsArray(PdfName.BBox)!.ToRectangle();
    public PdfFormXObject SetBBox(Rectangle r) { _stream.Put(PdfName.BBox, new PdfArray(r)); return this; }
    public override PdfStream GetPdfObject() { if (!_registered) Flush(); return _stream; }
    public override float GetWidth() => GetBBox().GetWidth();
    public override float GetHeight() => GetBBox().GetHeight();
}

/// <summary>Extended graphics state (transparency, blend modes, ...).</summary>
public class PdfExtGState
{
    private readonly PdfDictionary _dict = new PdfDictionary().MakeIndirect();
    public PdfExtGState() => _dict.Put(PdfName.Type, PdfName.ExtGState);
    public PdfDictionary GetPdfObject() => _dict;
    public PdfExtGState SetFillOpacity(float a) { _dict.Put("ca", new PdfNumber(a)); return this; }
    public PdfExtGState SetStrokeOpacity(float a) { _dict.Put("CA", new PdfNumber(a)); return this; }
    /// <summary>Blend mode name, e.g. Normal, Multiply, Screen, Overlay, Darken, Lighten.</summary>
    public PdfExtGState SetBlendMode(string mode) { _dict.Put("BM", new PdfName(mode)); return this; }
    public PdfExtGState SetLineWidth(float w) { _dict.Put("LW", new PdfNumber(w)); return this; }
}

/// <summary>Axial (linear) and radial gradients between two RGB colors or through several color stops.</summary>
public class PdfShading
{
    private readonly PdfDictionary _dict;
    private PdfShading(PdfDictionary d) => _dict = d;
    public PdfDictionary GetPdfObject() => _dict;

    private static PdfDictionary Function(Color c0, Color c1)
    {
        var (r0, g0, b0) = c0.ToRgb();
        var (r1, g1, b1) = c1.ToRgb();
        return new PdfDictionary().Put("FunctionType", new PdfNumber(2)).Put("Domain", new PdfArray(0, 1))
            .Put("C0", new PdfArray(r0, g0, b0)).Put("C1", new PdfArray(r1, g1, b1)).Put("N", new PdfNumber(1));
    }

    /// <summary>A function over [0, 1] through color stops (offsets ascending in [0, 1]): stitched linear segments.</summary>
    private static PdfDictionary Function(float[] offsets, Color[] colors)
    {
        if (offsets.Length != colors.Length || colors.Length == 0) throw new ArgumentException("one offset per color");
        var o = new List<float>(); var c = new List<Color>();
        for (int i = 0; i < colors.Length; i++)
        {
            float v = NetCompat.Clamp(offsets[i], 0f, 1f);
            if (o.Count > 0 && v < o[^1]) v = o[^1];
            o.Add(v); c.Add(colors[i]);
        }
        if (o[0] > 0) { o.Insert(0, 0); c.Insert(0, c[0]); }
        if (o[^1] < 1) { o.Add(1); c.Add(c[^1]); }
        if (o.Count == 2) return Function(c[0], c[1]);
        var functions = new PdfArray(); var bounds = new PdfArray(); var encode = new PdfArray();
        for (int i = 0; i + 1 < o.Count; i++)
        {
            functions.Add(Function(c[i], c[i + 1]));
            if (i > 0) bounds.Add(new PdfNumber(o[i]));
            encode.Add(new PdfNumber(0)).Add(new PdfNumber(1));
        }
        return new PdfDictionary().Put("FunctionType", new PdfNumber(3)).Put("Domain", new PdfArray(0, 1))
            .Put("Functions", functions).Put("Bounds", bounds).Put("Encode", encode);
    }

    /// <summary>Linear gradient through several color stops (offsets 0..1 along the axis).</summary>
    public static PdfShading CreateAxial(float x0, float y0, float x1, float y1, float[] offsets, Color[] colors, bool extend = true) =>
        new(new PdfDictionary().Put("ShadingType", new PdfNumber(2)).Put(PdfName.ColorSpace, new PdfName("DeviceRGB"))
            .Put("Coords", new PdfArray(x0, y0, x1, y1)).Put("Function", Function(offsets, colors))
            .Put("Extend", new PdfArray().Add(new PdfBoolean(extend)).Add(new PdfBoolean(extend))).MakeIndirect());

    /// <summary>Radial gradient through several color stops from circle 0 (offset 0) to circle 1 (offset 1).</summary>
    public static PdfShading CreateRadial(float x0, float y0, float r0, float x1, float y1, float r1, float[] offsets, Color[] colors, bool extend = true) =>
        new(new PdfDictionary().Put("ShadingType", new PdfNumber(3)).Put(PdfName.ColorSpace, new PdfName("DeviceRGB"))
            .Put("Coords", new PdfArray(x0, y0, r0, x1, y1, r1)).Put("Function", Function(offsets, colors))
            .Put("Extend", new PdfArray().Add(new PdfBoolean(extend)).Add(new PdfBoolean(extend))).MakeIndirect());

    public static PdfShading CreateAxial(float x0, float y0, Color c0, float x1, float y1, Color c1, bool extend = true) =>
        new(new PdfDictionary().Put("ShadingType", new PdfNumber(2)).Put(PdfName.ColorSpace, new PdfName("DeviceRGB"))
            .Put("Coords", new PdfArray(x0, y0, x1, y1)).Put("Function", Function(c0, c1))
            .Put("Extend", new PdfArray().Add(new PdfBoolean(extend)).Add(new PdfBoolean(extend))).MakeIndirect());

    public static PdfShading CreateRadial(float x0, float y0, float r0, Color c0, float x1, float y1, float r1, Color c1, bool extend = true) =>
        new(new PdfDictionary().Put("ShadingType", new PdfNumber(3)).Put(PdfName.ColorSpace, new PdfName("DeviceRGB"))
            .Put("Coords", new PdfArray(x0, y0, r0, x1, y1, r1)).Put("Function", Function(c0, c1))
            .Put("Extend", new PdfArray().Add(new PdfBoolean(extend)).Add(new PdfBoolean(extend))).MakeIndirect());
}
