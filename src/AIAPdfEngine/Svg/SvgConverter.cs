using System.Text;
using AIAPdfEngine.Html;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Layout.Element;

namespace AIAPdfEngine.Svg.Converter;

/// <summary>Options for <see cref="SvgConverter"/>: base folder for relative images, resource retriever and fonts.</summary>
public class SvgConverterProperties
{
    private string? _baseUri;
    private IResourceRetriever? _retriever;
    private FontProvider? _fontProvider;

    /// <summary>Folder that relative image references resolve against (default: none, only data: URIs).</summary>
    public SvgConverterProperties SetBaseUri(string baseUri) { _baseUri = baseUri; return this; }
    public string? GetBaseUri() => _baseUri;
    /// <summary>Loads referenced images (default: <see cref="LocalResourceRetriever"/> of the base folder).</summary>
    public SvgConverterProperties SetResourceRetriever(IResourceRetriever retriever) { _retriever = retriever; return this; }
    public IResourceRetriever? GetResourceRetriever() => _retriever;
    /// <summary>Fonts for &lt;text&gt; (default: the standard fonts plus installed system fonts).</summary>
    public SvgConverterProperties SetFontProvider(FontProvider provider) { _fontProvider = provider; return this; }
    public FontProvider? GetFontProvider() => _fontProvider;
}

/// <summary>
/// Converts SVG into PDF vector graphics, like iText's <c>SvgConverter</c>: a form XObject, a layout
/// <see cref="Image"/> or a drawing on a canvas. Supported: svg/g/use/symbol/defs, rect/circle/ellipse/line/polyline/
/// polygon/path (all commands), text/tspan, image (PNG/JPEG/BMP/SVG), linear and radial gradients, clipPath, transforms,
/// opacity, dashes, &lt;style&gt; sheets, presentation attributes and the style attribute. Not supported: filters, masks,
/// patterns, markers, textPath, animation and scripts.
/// </summary>
public static class SvgConverter
{
    /// <summary>Converts the SVG into a form XObject sized like the root svg (width/height or viewBox, in px → pt).</summary>
    public static PdfFormXObject ConvertToXObject(string svg, PdfDocument pdf, SvgConverterProperties? props = null)
    {
        var (form, draw) = Prepare(svg, props, null, null);
        draw(new PdfCanvas(form, pdf));
        return form;
    }

    public static PdfFormXObject ConvertToXObject(Stream svg, PdfDocument pdf, SvgConverterProperties? props = null) =>
        ConvertToXObject(Read(svg), pdf, props);

    /// <summary>Converts the SVG into a layout image (vector, scalable like any <see cref="Image"/>).</summary>
    public static Image ConvertToImage(string svg, PdfDocument pdf, SvgConverterProperties? props = null) =>
        new(ConvertToXObject(svg, pdf, props));

    public static Image ConvertToImage(Stream svg, PdfDocument pdf, SvgConverterProperties? props = null) =>
        ConvertToImage(Read(svg), pdf, props);

    /// <summary>Draws the SVG on a canvas with its bottom-left corner at (x, y) in points.</summary>
    public static void DrawOnCanvas(string svg, PdfCanvas canvas, float x, float y, SvgConverterProperties? props = null)
    {
        var form = ConvertToXObject(svg, canvas.GetDocument(), props);
        canvas.AddXObjectAt(form, x, y);
    }

    public static void DrawOnCanvas(Stream svg, PdfCanvas canvas, float x, float y, SvgConverterProperties? props = null) =>
        DrawOnCanvas(Read(svg), canvas, x, y, props);

    /// <summary>Draws the SVG on a page of the document with its bottom-left corner at (x, y).</summary>
    public static void DrawOnPage(string svg, PdfPage page, float x, float y, SvgConverterProperties? props = null) =>
        DrawOnCanvas(svg, new PdfCanvas(page), x, y, props);

    private static string Read(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static HtmlNode? RootOf(string svg)
    {
        var doc = HtmlParser.Parse(svg);
        return doc.Tag == "svg" ? doc : doc.Descendants().FirstOrDefault(d => d.Tag == "svg");
    }

    private static (PdfFormXObject form, Action<PdfCanvas> draw) Prepare(string svg, SvgConverterProperties? props, float? w, float? h)
    {
        var root = RootOf(svg) ?? throw new ArgumentException("no <svg> element");
        var (wPx, hPx) = SvgRenderer.ResolveSize(root, w, h, 300);
        var fonts = props?.GetFontProvider() ?? new DefaultFontProvider();
        var baseDir = props?.GetBaseUri();
        var retriever = props?.GetResourceRetriever() ?? (baseDir != null ? new LocalResourceRetriever(baseDir) : null);
        var renderer = new SvgRenderer(root, null,
            (fam, b, i) => fonts.Find(Generic(fam), b, i, out _, out _),
            fonts.EmbeddedFallbacks(false).Concat(fonts.StandardFallbacks()).ToList(),
            url => HtmlBuilder.FetchUrl(url, baseDir ?? "", retriever));
        var form = new PdfFormXObject(new Rectangle(0, 0, wPx * 0.75f, hPx * 0.75f));
        return (form, cv => renderer.Draw(cv, wPx, hPx));
    }

    internal static string Generic(string family) => family.Trim().ToLowerInvariant() switch
    {
        "sans-serif" or "system-ui" or "ui-sans-serif" => "Helvetica",
        "serif" or "ui-serif" => "Times",
        "monospace" or "ui-monospace" => "Courier",
        _ => family,
    };
}
