using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using AIAPdfEngine.IO.Image;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Events;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Canvas.Draw;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;
using AIAPdfEngine.Layout.Renderer;

namespace AIAPdfEngine.Html;

/// <summary>Which renderer <see cref="HtmlConverter"/> imitates.</summary>
public enum HtmlRenderingMode
{
    /// <summary>Chrome / Edge / Brave "Print to PDF": print media, 28pt margins, shrink-to-fit, Blink line boxes.</summary>
    Chrome,
    /// <summary>
    /// iText pdfHTML (the default, like HtmlConverter.convertToPdf with default ConverterProperties): screen media, 36pt
    /// page margins, no shrink-to-fit, unknown tags (e.g. <c>&lt;page&gt;</c>) are transparent, iText line heights and
    /// table widths. Code that used pdfHTML gets the same pages without changes.
    /// </summary>
    PdfHtml,
}

/// <summary>Options for <see cref="HtmlConverter"/> (mirrors iText pdfHTML's ConverterProperties).</summary>
public class ConverterProperties
{
    internal HtmlRenderingMode Mode = HtmlRenderingMode.PdfHtml;
    /// <summary>Imitate iText pdfHTML (default) or Chrome's print-to-PDF. See <see cref="HtmlRenderingMode"/>.</summary>
    public ConverterProperties SetRenderingMode(HtmlRenderingMode mode) { Mode = mode; return this; }
    internal bool PdfHtml => Mode == HtmlRenderingMode.PdfHtml;
    /// <summary>
    /// CSS media type for @media rules and media attributes: "print" in Chrome mode; in pdfHTML mode the default device of
    /// pdfHTML (type "all": neither print nor screen rules apply, width and height 0) unless set (like pdfHTML's
    /// MediaDeviceDescription, e.g. "print" or "screen").
    /// </summary>
    public ConverterProperties SetMediaType(string mediaType) { Medium = mediaType.ToLowerInvariant(); return this; }
    internal string? Medium;
    internal string MediaType => Medium ?? (PdfHtml ? "all" : "print");
    internal string? BaseUri;
    internal FontProvider? Fonts;
    internal IResourceRetriever? Retriever;
    internal PageSize? PageSize;
    internal float? Margin;
    internal string? ExtraCss;

    /// <summary>Folder (or URL) used to resolve relative paths of images, stylesheets and fonts.</summary>
    public ConverterProperties SetBaseUri(string baseUri) { BaseUri = baseUri; return this; }
    public ConverterProperties SetFontProvider(FontProvider provider) { Fonts = provider; return this; }
    /// <summary>Registers a font file (creates a default font provider when needed).</summary>
    public ConverterProperties AddFont(string path, string? family = null)
    {
        Fonts ??= new DefaultFontProvider(registerShippedFonts: true);
        Fonts.AddFont(path, family);
        return this;
    }
    /// <summary>
    /// Loads images, stylesheets and fonts referenced by the HTML. Default: <see cref="LocalResourceRetriever"/> limited to
    /// the base URI folder – nothing outside it and nothing remote is read. Pass e.g.
    /// <c>new LocalResourceRetriever(htmlDir, fontsDir)</c> to allow more folders, or an own implementation (with an
    /// allow-list) to load http(s) resources. <c>data:</c> URIs are always decoded.
    /// </summary>
    public ConverterProperties SetResourceRetriever(IResourceRetriever retriever) { Retriever = retriever; return this; }
    /// <summary>Page size when the CSS has no @page size (default: the PdfDocument's default page size, A4 unless set).</summary>
    public ConverterProperties SetDefaultPageSize(PageSize size) { PageSize = size; return this; }
    /// <summary>
    /// Page margin in points when the CSS has no @page margin. Default: pdfHTML mode 36pt; Chrome mode 28pt (1cm truncated
    /// to whole points; like in Chrome, the page area starts at a whole CSS pixel and spans whole CSS pixels, A4: 720 x 1048 px).
    /// </summary>
    public ConverterProperties SetDefaultMargin(float points) { Margin = points; return this; }
    internal bool ShrinkToFit = true;
    /// <summary>
    /// Chrome mode only: when content is wider than the page (e.g. a 21cm wide wrapper plus padding), lay it out at its
    /// full width and scale every page down to fit, like Chrome's print-to-PDF (at most to 2/3, wider content is clipped).
    /// Default true. pdfHTML mode never shrinks.
    /// </summary>
    public ConverterProperties SetShrinkToFit(bool shrink) { ShrinkToFit = shrink; return this; }
    internal bool CreateAcroForm;
    /// <summary>
    /// true: HTML form controls (input, select, textarea, button) become interactive AcroForm fields that can be filled in
    /// a PDF viewer (like pdfHTML's setCreateAcroForm). Default false: they are drawn like a browser prints them.
    /// </summary>
    public ConverterProperties SetCreateAcroForm(bool create) { CreateAcroForm = create; return this; }
    /// <summary>Extra CSS applied after the document's own styles.</summary>
    public ConverterProperties AddCss(string css) { ExtraCss = (ExtraCss ?? "") + "\n" + css; return this; }
}

/// <summary>Converts HTML + CSS to PDF using the AIAPdfEngine layout engine (API modelled on iText pdfHTML).</summary>
public static class HtmlConverter
{
    public static void ConvertToPdf(string html, Stream pdfStream, ConverterProperties? props = null) =>
        ConvertToPdf(html, new PdfWriter(pdfStream), props);

    public static void ConvertToPdf(string html, PdfWriter writer, ConverterProperties? props = null)
    {
        var pdf = new PdfDocument(writer);
        ConvertToPdf(html, pdf, props);
    }

    /// <summary>Converts into an existing document and closes it.</summary>
    public static void ConvertToPdf(string html, PdfDocument pdf, ConverterProperties? props = null)
    {
        var doc = ConvertToDocument(html, pdf, props);
        doc.Close();
    }

    public static void ConvertToPdf(FileInfo htmlFile, FileInfo pdfFile, ConverterProperties? props = null)
    {
        props ??= new ConverterProperties();
        props.BaseUri ??= htmlFile.DirectoryName;
        using var fs = new FileStream(pdfFile.FullName, FileMode.Create, FileAccess.Write);
        ConvertToPdf(File.ReadAllText(htmlFile.FullName), fs, props);
    }

    // ---- iText overloads with the HTML as a stream (read as UTF-8 unless it has another byte order mark)
    public static void ConvertToPdf(Stream htmlStream, Stream pdfStream, ConverterProperties? props = null) =>
        ConvertToPdf(ReadHtml(htmlStream), pdfStream, props);
    public static void ConvertToPdf(Stream htmlStream, PdfWriter writer, ConverterProperties? props = null) =>
        ConvertToPdf(ReadHtml(htmlStream), writer, props);
    public static void ConvertToPdf(Stream htmlStream, PdfDocument pdf, ConverterProperties? props = null) =>
        ConvertToPdf(ReadHtml(htmlStream), pdf, props);

    /// <summary>Converts into a new document on <paramref name="writer"/> and returns the open <see cref="Document"/> (iText overload).</summary>
    public static Document ConvertToDocument(string html, PdfWriter writer, ConverterProperties? props = null) =>
        ConvertToDocument(html, new PdfDocument(writer), props);
    public static Document ConvertToDocument(Stream htmlStream, PdfWriter writer, ConverterProperties? props = null) =>
        ConvertToDocument(ReadHtml(htmlStream), new PdfDocument(writer), props);
    public static Document ConvertToDocument(Stream htmlStream, PdfDocument pdf, ConverterProperties? props = null) =>
        ConvertToDocument(ReadHtml(htmlStream), pdf, props);

    private static string ReadHtml(Stream s)
    {
        using var r = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        return r.ReadToEnd();
    }

    /// <summary>Converts and returns the open <see cref="Document"/> so more content can be added before closing.</summary>
    public static Document ConvertToDocument(string html, PdfDocument pdf, ConverterProperties? props = null)
    {
        // like pdfHTML: without CSS @page size (and ConverterProperties.SetDefaultPageSize) the pages take the PdfDocument's
        // default page size, e.g. pdfDoc.SetDefaultPageSize(PageSize.A4.Rotate()) for landscape
        var b = new HtmlBuilder(props ?? new ConverterProperties(), pdf.GetDefaultPageSize());
        var root = HtmlParser.Parse(html);
        b.Prepare(root);
        var real = b.PageSize;
        float avail = real.GetWidth() - b.MarginLeft - b.MarginRight;
        bool shrink = b.ShrinkToFit && !b.PdfHtml;
        float scale = shrink ? ShrinkScale(avail, b.RequiredWidth(root)) : 1;
        var elements = b.Build(root, avail / scale);
        if (shrink && scale > MinShrink + 0.0001f)
        {
            // Chrome lays the page out, measures how far its content overflows (a table is never narrower than its
            // min-content width, a long word does not wrap) and lays it out again that much wider, scaled to the paper
            float right = LayoutEngine.MeasureOverflow(new MeasureRoot(), elements, avail / scale);
            float s2 = ShrinkScale(avail, right);
            if (s2 < scale - 0.0001f) { scale = s2; elements = b.Build(root, avail / scale); }
        }
        var size = scale < 1 ? new PageSize(real.GetWidth() / scale, real.GetHeight() / scale) : real;
        pdf.SetDefaultPageSize(size);
        var doc = new Document(pdf, size) { SnapToCssPixels = !b.PdfHtml, CssOverflow = !b.PdfHtml, CloneSplitBoxes = b.PdfHtml };
        doc.SetMargins(b.MarginTop / scale, b.MarginRight / scale, b.MarginBottom / scale, b.MarginLeft / scale);
        if (b.FirstPageMargins is { } first) doc.FirstPageMargins = first.Select(m => m / scale).ToArray();
        b.RootHeight = () =>
        {
            if (b.RootCssHeight is float css) return css;
            // the flow height of the whole document: every full page area before the current page plus the used part of it
            int n = doc.GetCurrentPageNumber();
            float total = 0;
            for (int i = 1; i <= n && i <= pdf.GetNumberOfPages(); i++)
            {
                var area = doc.GetPageEffectiveArea(new PageSize(pdf.GetPage(i).GetPageSize()));
                total += i < n ? area.GetHeight() : area.GetTop() - doc.GetCurrentArea().GetTop();
            }
            return total;
        };
        b.InstallPageDecorations(pdf);
        b.InstallPositioned(pdf, b.MarginLeft / scale, b.MarginBottom / scale, b.MarginRight / scale, b.MarginTop / scale, doc.FirstPageMargins);
        if (scale < 1) InstallShrink(pdf, real, scale);
        if (b.Title != null) pdf.GetDocumentInfo().SetTitle(b.Title);
        foreach (var (k, v) in b.Meta)
        {
            if (k == "author") pdf.GetDocumentInfo().SetAuthor(v);
            else if (k == "description" || k == "subject") pdf.GetDocumentInfo().SetSubject(v);
            else if (k == "keywords") pdf.GetDocumentInfo().SetKeywords(v);
        }
        pdf.GetDocumentInfo().SetCreator("AIAPdfEngine HtmlConverter");
        foreach (var e in elements) doc.Add(e);
        HtmlBuilder.ResetViewport();
        return doc;
    }

    /// <summary>Chrome shrinks content wider than the page at most to 2/3 (and clips what is still wider).</summary>
    private const float MinShrink = 2f / 3f;

    /// <summary>
    /// Chrome's print shrink-to-fit: a document wider than the page area is laid out again on a page
    /// floor(min(document width, 1.5 × page width)) CSS px wide, which is then scaled down to the paper.
    /// </summary>
    private static float ShrinkScale(float avail, float need)
    {
        if (!(need > avail + 0.01f)) return 1;
        float w = MathF.Floor(Math.Min(need, avail / MinShrink) / CssValues.PxToPt + 0.001f) * CssValues.PxToPt;
        return w > avail + 0.01f ? avail / w : 1;
    }

    /// <summary>Root of the property tree for measuring (the defaults of a <see cref="Document"/>).</summary>
    private sealed class MeasureRoot : RootElement<MeasureRoot> { }

    /// <summary>Scales every page (laid out on an enlarged virtual page) down to the real paper size.</summary>
    private static void InstallShrink(PdfDocument pdf, PageSize real, float scale)
    {
        pdf.AddEventHandler(PdfDocumentEvent.END_PAGE, e =>
        {
            var page = e.GetPage();
            new PdfCanvas(page, true).SaveState().ConcatMatrix(scale, 0, 0, scale, 0, 0);
            new PdfCanvas(page).RestoreState();
            page.SetMediaBox(new Rectangle(0, 0, real.GetWidth(), real.GetHeight()));
            foreach (var annot in page.GetAnnotations())
                if (annot.GetAsArray(PdfName.Rect) is { } rect)
                    foreach (var v in rect.OfType<PdfNumber>()) v.SetValue(v.Value * scale);
        });
    }

    /// <summary>Converts HTML into layout elements (Paragraph, Table, List, Div, Image ...) without creating a PDF.</summary>
    public static IList<IBlockElement> ConvertToElements(string html, ConverterProperties? props = null)
    {
        var b = new HtmlBuilder(props ?? new ConverterProperties());
        var root = HtmlParser.Parse(html);
        b.Prepare(root);
        var result = b.Build(root, b.PageSize.GetWidth() - b.MarginLeft - b.MarginRight);
        HtmlBuilder.ResetViewport();
        return result;
    }
}

internal sealed partial class HtmlBuilder
{
    private readonly ConverterProperties _props;
    private readonly FontProvider _fonts;
    private readonly List<CssStyleSheet> _sheets = new();
    private StyleResolver _resolver = null!;
    private readonly Dictionary<HtmlNode, ComputedStyle> _styles = new();
    private readonly Dictionary<ComputedStyle, HtmlNode> _nodeOf = new(ReferenceEqualityComparer.Instance);
    private readonly CssStyleSheet _pageSheet = new();
    private string _baseDir;
    private readonly IResourceRetriever? _retriever;

    public PageSize PageSize = PageSize.A4;
    // page margins in points; NaN = not given by the CSS or the caller -> Chrome's default (see ApplyPageBox)
    public float MarginTop = float.NaN, MarginRight = float.NaN, MarginBottom = float.NaN, MarginLeft = float.NaN;
    public string? Title;
    public readonly List<(string, string)> Meta = new();
    private readonly Dictionary<string, List<CssDeclaration>> _marginBoxes = new();
    private readonly float[] _pagePadding = new float[4];
    private readonly Dictionary<string, List<CssDeclaration>> _firstMarginBoxes = new();
    private bool _firstHasBoxes;
    // @page :first margins and paddings (top, right, bottom, left); NaN = taken from @page
    private readonly float[] _firstMargin = { float.NaN, float.NaN, float.NaN, float.NaN }, _firstPadding = { float.NaN, float.NaN, float.NaN, float.NaN };
    /// <summary>Page 1's margins (top, right, bottom, left, padding included) when <c>@page :first</c> changes them, else null.</summary>
    public float[]? FirstPageMargins;

    public HtmlBuilder(ConverterProperties props, PageSize? documentPageSize = null)
    {
        _props = props;
        SetViewport(props.PageSize ?? documentPageSize ?? PageSize.A4, props.Margin ?? (props.PdfHtml ? 36 : 28), props.Margin ?? (props.PdfHtml ? 36 : 28), props.Margin ?? (props.PdfHtml ? 36 : 28), props.Margin ?? (props.PdfHtml ? 36 : 28));
        _fonts = props.Fonts?.ForDocument() ?? new DefaultFontProvider(registerShippedFonts: true);
        // Chrome mode always has the standard fonts; pdfHTML uses only the provider's fonts (new FontProvider() + AddDirectory:
        // unknown families get the best-ranked registered face, like iText's FontSelector) unless it has none at all
        if (props.PdfHtml ? !_fonts.GetFamilies().Any() : !_fonts.GetFamilies().Contains("helvetica")) _fonts.AddStandardPdfFonts();
        _baseDir = props.BaseUri ?? Directory.GetCurrentDirectory();
        // The default retriever is fixed to the base folder given by the caller; <base href> in the HTML cannot widen it.
        _retriever = props.Retriever ?? (IsRemote(_baseDir) ? null : new LocalResourceRetriever(_baseDir));
        PageSize = props.PageSize ?? documentPageSize ?? PageSize.A4;
        if (props.Margin is float m) MarginTop = MarginRight = MarginBottom = MarginLeft = m;
    }

    /// <summary>
    /// Viewport for vw/vh units and @media width/height: the page area (Chrome prints with the page area as the viewport).
    /// pdfHTML mode evaluates media features against pdfHTML's default device (all 0, see CssParser.MediaITextDevice).
    /// </summary>
    internal void SetViewport(PageSize size, float top, float right, float bottom, float left)
    {
        float w = Math.Max(1, size.GetWidth() - left - right), h = Math.Max(1, size.GetHeight() - top - bottom);
        CssValues.ViewportWidth = w; CssValues.ViewportHeight = h;
        CssParser.MediaWidth = w; CssParser.MediaHeight = h;
        CssParser.MediaITextDevice = _props.PdfHtml && _props.Medium == null;
    }

    internal static void ResetViewport()
    {
        CssValues.ViewportWidth = CssValues.ViewportHeight = 0;
        CssParser.MediaWidth = CssParser.MediaHeight = 0;
        CssParser.MediaITextDevice = false;
    }

    // ===================================================================== resources

    internal byte[]? Fetch(string url, string? baseDir = null) => FetchUrl(url, baseDir ?? _baseDir, _retriever);

    /// <summary>The bytes of a data: URI, or of a reference loaded through the retriever (relative to the base folder).</summary>
    internal static byte[]? FetchUrl(string url, string baseDir, IResourceRetriever? retriever)
    {
        try
        {
            url = url.Trim();
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = url.IndexOf(',');
                if (comma < 0) return null;
                var meta = url[5..comma];
                var payload = url[(comma + 1)..];
                return meta.Contains(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            }
            if (retriever == null) return null;
            var uri = ResolveUrl(url, baseDir);
            return uri == null ? null : retriever.GetByteArrayByUrl(uri);
        }
        catch (Exception) { return null; }
    }

    private static bool IsRemote(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>The absolute URL of a reference: relative ones are resolved against the base folder or base URL.</summary>
    private static Uri? ResolveUrl(string url, string baseDir)
    {
        if (url.StartsWith("//")) url = "https:" + url;
        // a scheme (at least 2 letters, so "C:\" stays a path): http:, https:, file:, ftp: ...
        if (Regex.IsMatch(url, @"^[A-Za-z][A-Za-z0-9+.\-]+:")) return Uri.TryCreate(url, UriKind.Absolute, out var abs) ? abs : null;
        if (IsRemote(baseDir)) return Uri.TryCreate(new Uri(baseDir.TrimEnd('/') + "/"), url, out var rel) ? rel : null;
        var local = Uri.UnescapeDataString(url.Split('?', '#')[0]);
        var path = Path.IsPathRooted(local) ? local : Path.Combine(baseDir, local);
        return new Uri(Path.GetFullPath(path));
    }

    private void AddStyleSheet(string css, string baseDir, int depth = 0)
    {
        var sheet = CssParser.Parse(css, null, _props.MediaType);
        foreach (var imp in sheet.Imports)
        {
            if (depth > 5) break;
            var data = Fetch(imp, baseDir);
            if (data != null) AddStyleSheet(Encoding.UTF8.GetString(data), ResolveDir(imp, baseDir), depth + 1);
        }
        _sheets.Add(sheet);
        _pageSheet.PageRules.AddRange(sheet.PageRules);
        foreach (var ff in sheet.FontFaces) RegisterFontFace(ff, baseDir);
    }

    private static string ResolveDir(string url, string baseDir)
    {
        if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.StartsWith("data:")) return baseDir;
        var p = Path.IsPathRooted(url) ? url : Path.Combine(baseDir, url);
        return Path.GetDirectoryName(p) ?? baseDir;
    }

    private void RegisterFontFace(List<CssDeclaration> decls, string baseDir)
    {
        string? family = null, src = null;
        bool bold = false, italic = false;
        foreach (var d in decls)
        {
            if (d.Property == "font-family") family = CssValues.Unquote(d.Value);
            else if (d.Property == "src") src = d.Value;
            else if (d.Property == "font-weight") bold = d.Value is "bold" or "bolder" || (int.TryParse(d.Value.Split(' ')[0], out var w) && w >= 600);
            else if (d.Property == "font-style") italic = d.Value is "italic" or "oblique";
        }
        if (family == null || src == null) return;
        foreach (Match m in Regex.Matches(src, @"url\(\s*['""]?([^'"")]+)['""]?\s*\)"))
        {
            var data = Fetch(m.Groups[1].Value, baseDir);
            if (data == null) continue;
            try { _fonts.AddFontFace(data, family, bold, italic); return; } catch { /* unreadable font: try the next src */ }
        }
    }

    // ===================================================================== preparation

    public void Prepare(HtmlNode root)
    {
        foreach (var n in root.Descendants().ToList())
        {
            if (n.Tag == "style" && CssParser.MediaMatches(n.Attr("media"), _props.MediaType))
                AddStyleSheet(n.InnerText, _baseDir);
            else if (n.Tag == "link" && (n.Attr("rel") ?? "").ToLowerInvariant().Contains("stylesheet") && n.Attr("href") is { } href)
            {
                if (!CssParser.MediaMatches(n.Attr("media"), _props.MediaType)) continue;
                var data = Fetch(href);
                if (data != null) AddStyleSheet(Encoding.UTF8.GetString(data), ResolveDir(href, _baseDir));
            }
            else if (n.Tag == "title") Title = n.InnerText.Trim();
            else if (n.Tag == "meta" && n.Attr("name") is { } name && n.Attr("content") is { } content) Meta.Add((name.ToLowerInvariant(), content));
            else if (n.Tag == "base" && n.Attr("href") is { } bh && !bh.StartsWith("http")) _baseDir = Path.IsPathRooted(bh) ? bh : Path.Combine(_baseDir, bh);
        }
        if (_props.ExtraCss != null) AddStyleSheet(_props.ExtraCss, _baseDir);
        _resolver = new StyleResolver(_sheets, _props.PdfHtml);
        var (size0, m0) = (PageSize, new[] { MarginTop, MarginRight, MarginBottom, MarginLeft });
        ApplyPageRules();
        ApplyPageBox();
        if (!_props.PdfHtml && (PageSize.GetWidth() - MarginLeft - MarginRight <= 0 || PageSize.GetHeight() - MarginTop - MarginBottom <= 0))
        {
            // Chrome ignores @page size, margins and padding that leave no page area (e.g. margin: 200mm on A4)
            PageSize = size0;
            (MarginTop, MarginRight, MarginBottom, MarginLeft) = (m0[0], m0[1], m0[2], m0[3]);
            Array.Clear(_pagePadding, 0, 4);
            for (int i = 0; i < 4; i++) _firstMargin[i] = _firstPadding[i] = float.NaN;
            ApplyPageBox();
        }
        SetViewport(PageSize, MarginTop, MarginRight, MarginBottom, MarginLeft);
        // every element's style is resolved before generated content is inserted (:first-child etc. see the source tree)
        foreach (var n in root.Descendants().ToList()) if (!n.IsText) Style(n);
        GenerateContent(root);
        if (_props.PdfHtml) UnwrapUnknownElements(root);
    }

    // ===================================================================== generated content (::before / ::after, counters)

    private readonly Dictionary<string, List<int>> _counters = new();
    private int _quoteDepth;

    /// <summary>Elements without ::before / ::after boxes (replaced and void elements).</summary>
    private static readonly HashSet<string> NoPseudo = new(StringComparer.Ordinal)
    {
        "img", "br", "wbr", "hr", "input", "select", "textarea", "svg", "canvas", "video", "audio", "iframe", "object", "embed",
        "col", "colgroup", "meta", "link", "style", "script", "title", "head", "base", "html", "#document", "option", "optgroup"
    };

    /// <summary>
    /// Inserts the ::before / ::after boxes (as child nodes "::before" / "::after" with their own style) and evaluates
    /// CSS counters (counter-reset / -set / -increment, counter(), counters(), list-item) and quotes in document order.
    /// </summary>
    private void GenerateContent(HtmlNode parent)
    {
        StackGuard.Check();
        var created = new List<string>();
        foreach (var child in parent.Children.ToList())
        {
            if (child.IsText || child.Tag == null || child.Tag.StartsWith("::")) continue;
            var st = Style(child);
            if (st.Display == "none") continue;
            // counter-reset creates a new counter for the element, its descendants and its following siblings
            foreach (var (name, v) in CounterList(st.Get("counter-reset"), 0)) { Counter(name).Add(v); created.Add(name); }
            if (child.Tag is "ol" or "ul" or "menu" or "dir" && !(st.Get("counter-reset") ?? "").Contains("list-item"))
            {
                int start = int.TryParse(child.Attr("start"), out var sv) ? Saturate(sv - 1L) : 0;
                Counter("list-item").Add(start); created.Add("list-item");
            }
            foreach (var (name, v) in CounterList(st.Get("counter-set"), 0)) { var c = Counter(name); if (c.Count == 0) { c.Add(0); created.Add(name); } c[^1] = v; }
            var inc = CounterList(st.Get("counter-increment"), 1).ToList();
            if (st.Display == "list-item" && !inc.Any(x => x.name == "list-item")) inc.Add(("list-item", 1));
            foreach (var (name, v) in inc) { var c = Counter(name); if (c.Count == 0) { c.Add(0); created.Add(name); } c[^1] = Saturate((long)c[^1] + v); }

            bool pseudo = !NoPseudo.Contains(child.Tag);
            if (pseudo) InsertPseudo(child, st, "before");
            GenerateContent(child);
            if (pseudo) InsertPseudo(child, st, "after");
        }
        foreach (var name in created) { var c = Counter(name); if (c.Count > 0) c.RemoveAt(c.Count - 1); }
    }

    /// <summary>Counter arithmetic clamps to the int range like Chrome (no wrap-around to negative numbers).</summary>
    private static int Saturate(long v) => (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, v));

    private List<int> Counter(string name)
    {
        if (!_counters.TryGetValue(name, out var c)) _counters[name] = c = new List<int>();
        return c;
    }

    private static IEnumerable<(string name, int value)> CounterList(string? v, int def)
    {
        if (string.IsNullOrWhiteSpace(v) || v!.Trim() == "none") yield break;
        var t = CssValues.Tokens(v);
        for (int i = 0; i < t.Count; i++)
        {
            var name = t[i];
            if (!Regex.IsMatch(name, @"^-?[A-Za-z_][\w-]*$") || name is "none" or "inherit" or "initial" or "unset") continue;
            int value = def;
            if (i + 1 < t.Count && int.TryParse(t[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) { value = n; i++; }
            yield return (name, value);
        }
    }

    private void InsertPseudo(HtmlNode el, ComputedStyle st, string which)
    {
        var ps = _resolver.Compute(el, st, which);
        var content = ps.Get("content")?.Trim();
        if (content == null || content is "normal" or "none" || ps.Display == "none") return;
        var node = new HtmlNode { Tag = "::" + which, Parent = el };
        var sb = new StringBuilder();
        void FlushText()
        {
            if (sb.Length == 0) return;
            node.Children.Add(new HtmlNode { Text = sb.ToString(), Parent = node });
            sb.Clear();
        }
        var quotes = QuotePairs(ps.Get("quotes"));
        foreach (var tok in CssValues.Tokens(content))
        {
            var t = tok.Trim();
            if (t.Length >= 2 && t[0] is '"' or '\'' && t[^1] == t[0]) sb.Append(CssUnescape(t[1..^1]));
            else if (t.StartsWith("attr(", StringComparison.OrdinalIgnoreCase)) sb.Append(el.Attr(t[5..^1].Trim().Split(' ')[0]) ?? "");
            else if (t.StartsWith("counters(", StringComparison.OrdinalIgnoreCase))
            {
                var args = CssParser.SplitTopLevel(t[9..^1], ',').Select(a => a.Trim()).ToList();
                var values = args.Count > 0 && _counters.TryGetValue(args[0], out var cv) && cv.Count > 0 ? cv : new List<int> { 0 };
                string sep = args.Count > 1 ? CssUnescape(CssValues.Unquote(args[1])) : "";
                string style = args.Count > 2 ? args[2] : "decimal";
                sb.Append(string.Join(sep, values.Select(v => FormatCounter(v, style))));
            }
            else if (t.StartsWith("counter(", StringComparison.OrdinalIgnoreCase))
            {
                var args = CssParser.SplitTopLevel(t[8..^1], ',').Select(a => a.Trim()).ToList();
                int v = args.Count > 0 && _counters.TryGetValue(args[0], out var cv) && cv.Count > 0 ? cv[^1] : 0;
                sb.Append(FormatCounter(v, args.Count > 1 ? args[1] : "decimal"));
            }
            else if (t == "open-quote") { if (quotes.Count > 0) sb.Append(quotes[Math.Min(_quoteDepth, quotes.Count - 1)].open); _quoteDepth++; }
            else if (t == "close-quote") { _quoteDepth = Math.Max(0, _quoteDepth - 1); if (quotes.Count > 0) sb.Append(quotes[Math.Min(_quoteDepth, quotes.Count - 1)].close); }
            else if (t == "no-open-quote") _quoteDepth++;
            else if (t == "no-close-quote") _quoteDepth = Math.Max(0, _quoteDepth - 1);
            else if (t.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && PageBackgroundUrl(t) is { } url)
            {
                FlushText();
                var img = new HtmlNode { Tag = "img", Parent = node };
                img.Attributes["src"] = url;
                node.Children.Add(img);
                var imgStyle = new ComputedStyle(ps) { FontSize = ps.FontSize };
                imgStyle.Specified["display"] = "inline";
                _styles[img] = imgStyle;
                _nodeOf[imgStyle] = img;
            }
        }
        FlushText();
        if (which == "before") el.Children.Insert(0, node); else el.Children.Add(node);
        _styles[node] = ps;
        _nodeOf[ps] = node;
    }

    private List<(string open, string close)> QuotePairs(string? v)
    {
        var res = new List<(string, string)>();
        // default quotes: Chrome (no lang) “ ” then ‘ ’; pdfHTML « » at every level
        if (v == null || v == "auto")
            return _props.PdfHtml ? new List<(string, string)> { ("\u00AB", "\u00BB") } : new List<(string, string)> { ("\u201C", "\u201D"), ("\u2018", "\u2019") };
        if (v == "none") return res;
        var t = CssValues.Tokens(v).Where(x => x.Length >= 2 && x[0] is '"' or '\'').Select(x => CssUnescape(x[1..^1])).ToList();
        for (int i = 0; i + 1 < t.Count; i += 2) res.Add((t[i], t[i + 1]));
        return res;
    }

    /// <summary>CSS string escapes: <c>\201C</c> (1–6 hex digits, one following space eaten), <c>\A</c> = line feed, <c>\x</c> = x.</summary>
    internal static string CssUnescape(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            int j = i + 1, start = j;
            while (j < s.Length && j - start < 6 && Uri.IsHexDigit(s[j])) j++;
            if (j > start)
            {
                int cp = int.Parse(s.Substring(start, j - start), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (cp == 0 || cp > 0x10FFFF || cp >= 0xD800 && cp <= 0xDFFF) cp = 0xFFFD;
                sb.Append(char.ConvertFromUtf32(cp));
                if (j < s.Length && s[j] == ' ') j++;
                i = j - 1;
            }
            else if (s[j] == '\n') i = j; // escaped newline: line continuation
            else { sb.Append(s[j]); i = j; }
        }
        return sb.ToString();
    }

    /// <summary>Elements pdfHTML has a tag worker for; others (custom tags such as <c>&lt;page&gt;</c>) produce no box.</summary>
    private static readonly HashSet<string> PdfHtmlTags = new(StringComparer.Ordinal)
    {
        "html", "head", "body", "title", "meta", "link", "style", "script", "base", "noscript",
        "div", "p", "span", "a", "b", "i", "u", "s", "em", "strong", "small", "big", "sub", "sup", "strike", "del", "ins",
        "mark", "q", "cite", "dfn", "abbr", "acronym", "code", "kbd", "samp", "var", "tt", "font", "center", "bdi", "bdo",
        "time", "label", "output", "nobr", "wbr", "br", "hr", "pre", "blockquote", "address", "article", "aside",
        "section", "header", "footer", "nav", "main", "figure", "figcaption", "details", "summary", "dialog",
        "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "dl", "dt", "dd",
        "table", "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th",
        "img", "svg", "object", "input", "button", "select", "option", "optgroup", "textarea", "form", "fieldset", "legend",
        "progress", "meter", "image", "math", "::before", "::after",
        // no pdfHTML tag workers, kept so that a video's poster and embedded images are shown (canvas / iframe stay empty)
        "video", "embed", "canvas", "iframe", "audio",
    };

    /// <summary>
    /// pdfHTML has no tag worker for unknown elements: their content is added to the parent as if the element were not
    /// there, so its own box properties (width, padding, margins, borders, background) are ignored. Inherited properties
    /// still reach the children (their styles are resolved before the element is removed).
    /// </summary>
    private void UnwrapUnknownElements(HtmlNode root)
    {
        foreach (var n in root.Descendants().ToList()) if (!n.IsText) Style(n);
        foreach (var n in root.Descendants().ToList())
        {
            if (n.IsText || n.Tag == null || n.Tag.StartsWith('#') || PdfHtmlTags.Contains(n.Tag) || n.Parent == null) continue;
            if (InSvg(n)) continue; // svg content is drawn by the SVG renderer
            var parent = n.Parent;
            int at = parent.Children.IndexOf(n);
            if (at < 0) continue;
            parent.Children.RemoveAt(at);
            parent.Children.InsertRange(at, n.Children);
            foreach (var c in n.Children) c.Parent = parent;
        }
    }

    private static bool InSvg(HtmlNode n)
    {
        for (var p = n.Parent; p != null; p = p.Parent) if (p.Tag == "svg") return true;
        return false;
    }

    /// <summary>
    /// Chrome's print-to-PDF page box: default margins are 28pt (1cm truncated to whole points); the page area starts at
    /// the margin rounded to whole CSS pixels and is laid out at the exact paper-minus-margins size rounded up to whole
    /// pixels. A4 with default margins: origin 37px, 720 x 1048 px; <c>@page { margin: 1.6cm }</c> (60.47px): origin 60px.
    /// </summary>
    private void ApplyPageBox()
    {
        var given = new[] { MarginTop, MarginRight, MarginBottom, MarginLeft };
        var all = PageBox(given, _pagePadding);
        // @page :first: what it does not set comes from @page
        var first = PageBox(given.Select((m, i) => float.IsNaN(_firstMargin[i]) ? m : _firstMargin[i]).ToArray(),
            _pagePadding.Select((p, i) => float.IsNaN(_firstPadding[i]) ? p : _firstPadding[i]).ToArray());
        (MarginTop, MarginRight, MarginBottom, MarginLeft) = (all[0], all[1], all[2], all[3]);
        FirstPageMargins = first.Where((v, i) => Math.Abs(v - all[i]) > 0.001f).Any() ? first : null;
    }

    /// <summary>The page area's margins (top, right, bottom, left) for the given @page margins (NaN = default) and paddings.</summary>
    private float[] PageBox(float[] margin, float[] padding)
    {
        if (_props.PdfHtml)
        {
            // pdfHTML: 36pt default margins (iText's Document default), used as they are; the content is laid out
            // inside the @page padding box (PageContextProcessor.computeLayoutMargins)
            const float itext = 36;
            return margin.Select((m, i) => (float.IsNaN(m) ? itext : m) + padding[i]).ToArray();
        }
        const float px = 0.75f, chromeDefault = 28;
        // the content lies inside the @page padding (Chrome 131+ applies page box padding)
        float t = (float.IsNaN(margin[0]) ? chromeDefault : margin[0]) + padding[0], r = (float.IsNaN(margin[1]) ? chromeDefault : margin[1]) + padding[1];
        float b = (float.IsNaN(margin[2]) ? chromeDefault : margin[2]) + padding[2], l = (float.IsNaN(margin[3]) ? chromeDefault : margin[3]) + padding[3];
        static float Origin(float m) => MathF.Round(m / px, MidpointRounding.AwayFromZero) * px;
        static float Area(float paper, float m1, float m2) => MathF.Ceiling((ExactPaper(paper) - m1 - m2) / px - 0.01f) * px;
        float left = Origin(l), top = Origin(t);
        return new[] { top, Math.Max(0, PageSize.GetWidth() - left - Area(PageSize.GetWidth(), l, r)),
            Math.Max(0, PageSize.GetHeight() - top - Area(PageSize.GetHeight(), t, b)), left };
    }

    /// <summary>The PageSize constants are ISO sizes rounded to whole points (A4 = 595 x 842); Chrome uses the exact millimetres.</summary>
    private static float ExactPaper(float pt)
    {
        foreach (var mm in new[] { 105f, 148, 176, 210, 250, 297, 353, 420, 594, 841, 1189 })
            if (Math.Abs(mm * 72 / 25.4f - pt) < 0.75f) return mm * 72 / 25.4f;
        return pt;
    }

    private void ApplyPageRules()
    {
        foreach (var rule in _pageSheet.PageRules)
        {
            var target = rule.Pseudo == "first" ? _firstMarginBoxes : _marginBoxes;
            if (rule.Pseudo == "first") _firstHasBoxes = true;
            if (rule.Pseudo == "first")
            {
                foreach (var d in rule.Declarations)
                    foreach (var (p, v) in StyleResolver.Expand(d.Property, d.Value))
                    {
                        var len = CssValues.Length(v, 12, 12, out var pct);
                        if (pct != null) len = pct.Value / 100f * PageSize.GetWidth();
                        if (len == null) continue;
                        int side = p.EndsWith("-top") ? 0 : p.EndsWith("-right") ? 1 : p.EndsWith("-bottom") ? 2 : p.EndsWith("-left") ? 3 : -1;
                        if (side < 0) continue;
                        if (p.StartsWith("margin-")) _firstMargin[side] = len.Value;
                        else if (p.StartsWith("padding-")) _firstPadding[side] = len.Value;
                    }
            }
            if (rule.Pseudo is null)
            {
                foreach (var d in rule.Declarations)
                {
                    if (d.Property == "size") PageSize = ParsePageSize(d.Value) ?? PageSize;
                    foreach (var (p, v) in StyleResolver.Expand(d.Property, d.Value))
                    {
                        var len = CssValues.Length(v, 12, 12, out var pct);
                        if (pct != null) len = pct.Value / 100f * PageSize.GetWidth();
                        if (len == null) continue;
                        switch (p)
                        {
                            case "margin-top": MarginTop = len.Value; break;
                            case "margin-right": MarginRight = len.Value; break;
                            case "margin-bottom": MarginBottom = len.Value; break;
                            case "margin-left": MarginLeft = len.Value; break;
                            case "padding-top": _pagePadding[0] = len.Value; break;
                            case "padding-right": _pagePadding[1] = len.Value; break;
                            case "padding-bottom": _pagePadding[2] = len.Value; break;
                            case "padding-left": _pagePadding[3] = len.Value; break;
                        }
                    }
                }
            }
            foreach (var kv in rule.MarginBoxes) target[kv.Key] = kv.Value;
        }
    }

    private static PageSize? ParsePageSize(string v)
    {
        var t = CssValues.Tokens(v.ToLowerInvariant());
        PageSize? size = null;
        bool landscape = t.Contains("landscape");
        var named = t.FirstOrDefault(x => x is "a0" or "a1" or "a2" or "a3" or "a4" or "a5" or "a6" or "b4" or "b5" or "letter" or "legal" or "ledger" or "tabloid" or "executive");
        if (named != null)
            size = named switch
            {
                "a0" => PageSize.A0, "a1" => PageSize.A1, "a2" => PageSize.A2, "a3" => PageSize.A3, "a5" => PageSize.A5, "a6" => PageSize.A6,
                "b4" => PageSize.B4, "b5" => PageSize.B5, "letter" => PageSize.LETTER, "legal" => PageSize.LEGAL, "ledger" => PageSize.LEDGER,
                "tabloid" => PageSize.TABLOID, "executive" => PageSize.EXECUTIVE, _ => PageSize.A4
            };
        else
        {
            var lens = t.Select(x => CssValues.Length(x, 12, 12, out _)).Where(x => x != null).Select(x => x!.Value).ToList();
            if (lens.Count == 1) size = new PageSize(lens[0], lens[0]);
            else if (lens.Count >= 2) size = new PageSize(lens[0], lens[1]);
        }
        if (size == null) return landscape ? PageSize.A4.Rotate() : t.Contains("portrait") ? PageSize.A4 : null;
        if (landscape && size.GetWidth() < size.GetHeight()) size = size.Rotate();
        return size;
    }

    /// <summary>CSS background-image (url) with background-size, -repeat and -position, or null.</summary>
    private BackgroundImage? BackgroundImageOf(ComputedStyle st, float avail)
    {
        var v = st.Get("background-image");
        if (v == null || PageBackgroundUrl(v) is not { Length: > 0 } url) return null;
        var data = Fetch(url);
        if (data == null || !ImageDataFactory.IsSupportedType(data)) return null;
        ImageData id;
        try { id = ImageDataFactory.Create(data); } catch { return null; }
        var bi = new BackgroundImage(id);
        var size = (st.Get("background-size") ?? "").Trim().ToLowerInvariant();
        if (size == "contain") bi.SetBackgroundSize(BackgroundSizeType.CONTAIN);
        else if (size == "cover") bi.SetBackgroundSize(BackgroundSizeType.COVER);
        else if (size.Length > 0 && size != "auto")
        {
            var parts = CssValues.Tokens(size);
            UnitValue? Dim(string t) => t == "auto" ? null : t.EndsWith("%") && float.TryParse(t.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pc)
                ? UnitValue.CreatePercentValue(pc) : CssValues.Length(t, st.FontSize, st.RootFontSize, out _) is float l ? UnitValue.CreatePointValue(l) : null;
            var w = Dim(parts[0]); var h = parts.Count > 1 ? Dim(parts[1]) : null;
            if (w != null || h != null) bi.SetBackgroundSize(w, h);
        }
        var rep = (st.Get("background-repeat") ?? "repeat").Trim().ToLowerInvariant();
        bi.SetBackgroundRepeat(rep is "repeat" or "repeat-x" or "round" or "space", rep is "repeat" or "repeat-y" or "round" or "space");
        var pos = CssValues.Tokens((st.Get("background-position") ?? "").Trim().ToLowerInvariant());
        if (pos.Count > 0)
        {
            // keywords: left/center/right and top/center/bottom in any order; otherwise x then y
            UnitValue? px = null, py = null;
            var rest = new List<string>();
            foreach (var t in pos)
            {
                if (t is "left") px = UnitValue.CreatePercentValue(0);
                else if (t is "right") px = UnitValue.CreatePercentValue(100);
                else if (t is "top") py = UnitValue.CreatePercentValue(0);
                else if (t is "bottom") py = UnitValue.CreatePercentValue(100);
                else rest.Add(t);
            }
            foreach (var t in rest)
            {
                UnitValue u = t == "center" ? UnitValue.CreatePercentValue(50)
                    : t.EndsWith("%") && float.TryParse(t.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pc) ? UnitValue.CreatePercentValue(pc)
                    : UnitValue.CreatePointValue(CssValues.Length(t, st.FontSize, st.RootFontSize, out _) ?? 0);
                if (px == null) px = u; else if (py == null) py = u;
            }
            bi.SetBackgroundPosition(px ?? UnitValue.CreatePercentValue(50), py ?? UnitValue.CreatePercentValue(50));
        }
        return bi;
    }

    private static string? PageBackgroundUrl(string v)
    {
        var m = Regex.Match(v, @"url\(\s*(['""]?)(.*?)\1\s*\)", RegexOptions.Singleline);
        return m.Success ? m.Groups[2].Value.Trim() : null;
    }

    /// <summary>The declarations of the @page rules for page 1 (<c>@page :first</c> after <c>@page</c>) or the other pages.</summary>
    private List<CssDeclaration> PageDeclarations(bool first)
    {
        var list = _pageSheet.PageRules.Where(r => r.Pseudo == null).SelectMany(r => r.Declarations).ToList();
        if (first) list.AddRange(_pageSheet.PageRules.Where(r => r.Pseudo == "first").SelectMany(r => r.Declarations));
        return list;
    }

    private sealed class PageBackground
    {
        public Color? Color;
        public ImageData? Image;
        public BackgroundImage? Css;
    }

    private PageBackground? PageBackgroundOf(List<CssDeclaration> decls)
    {
        var st = new ComputedStyle(null);
        foreach (var d in decls) foreach (var (p, v) in StyleResolver.Expand(d.Property, d.Value)) st.Specified[p] = v;
        var bg = new PageBackground();
        if (st.Get("background-color") is { } cv && CssValues.ParseColor(cv, out var alpha) is { } color && alpha > 0) bg.Color = color;
        if (st.Get("background-image") is { } iv && PageBackgroundUrl(iv) is { Length: > 0 } url && Fetch(url) is { } data && ImageDataFactory.IsSupportedType(data))
            try { bg.Image = ImageDataFactory.Create(data); } catch { bg.Image = null; }
        if (bg.Image != null) bg.Css = BackgroundImageOf(st, PageSize.GetWidth());
        return bg.Color == null && bg.Image == null ? null : bg;
    }

    /// <summary>
    /// pdfHTML and Chrome (131+) draw the @page background (colour, then image) under the content of every page; the
    /// colour fills the whole page. pdfHTML paints the image like any CSS background whose positioning area is the whole
    /// page (background-size lengths/percentages/cover/contain, -position, -repeat; verified with pdfHTML 5.0.2); page 1
    /// takes <c>@page :first</c> into account. Chrome: see the specifics below.
    /// </summary>
    /// <summary>Height of the root element in layout units once the document is laid out (Chrome @page backgrounds).</summary>
    internal Func<float>? RootHeight;
    /// <summary>The CSS height of the html element when it has one (points).</summary>
    internal float? RootCssHeight;

    private void InstallPageBackground(PdfDocument pdf)
    {
        var others = PageBackgroundOf(PageDeclarations(first: false));
        var firstPage = _pageSheet.PageRules.Any(r => r.Pseudo == "first") ? PageBackgroundOf(PageDeclarations(first: true)) : others;
        if (others == null && firstPage == null) return;
        pdf.AddEventHandler(PdfDocumentEvent.END_PAGE, e =>
        {
            var page = e.GetPage();
            var bg = e.GetDocument().GetPageNumber(page) == 1 ? firstPage : others;
            if (bg == null) return;
            var box = page.GetPageSize();
            var canvas = new PdfCanvas(page, true);
            canvas.SaveState();
            if (bg.Color != null)
                canvas.SetFillColor(bg.Color).Rectangle(box.GetX(), box.GetY(), box.GetWidth(), box.GetHeight()).Fill();
            if (bg.Css != null && PdfHtml)
                bg.Css.Draw(canvas, box.GetX(), box.GetY(), box.GetWidth(), box.GetHeight(), box.GetX(), box.GetY(), box.GetWidth(), box.GetHeight());
            else if (bg.Css != null)
            {
                // Chrome (verified with Chrome 158): the positioning area starts at the page margin edge (the @page
                // padding does not move it), is as wide as the page area minus the @page padding and as tall as the
                // root element (the whole document, not one page); size, position and repeat apply to it as to any
                // CSS background, the tiles cover the whole page. A zero height makes cover fit the width and
                // contain draw nothing.
                float s = box.GetWidth() / PageSize.GetWidth();   // layout units per paper point (shrink-to-fit)
                float ox = box.GetX() + (MarginLeft - _pagePadding[3]) * s, top = box.GetTop() - (MarginTop - _pagePadding[0]) * s;
                float aw = (PageSize.GetWidth() - MarginLeft - MarginRight) * s;
                float ah = Math.Max(RootHeight?.Invoke() ?? 0, 0.001f);
                bg.Css.Draw(canvas, ox, top - ah, aw, ah, box.GetX(), box.GetY(), box.GetWidth(), box.GetHeight());
            }
            canvas.RestoreState();
        });
    }

    /// <summary>Renders @page margin boxes (@top-center { content: "Page " counter(page) " of " counter(pages) } ...).</summary>
    public void InstallPageDecorations(PdfDocument pdf)
    {
        InstallPageBackground(pdf);
        if (_marginBoxes.Count == 0 && _firstMarginBoxes.Count == 0) return;
        pdf.AddEventHandler(PdfDocumentEvent.END_PAGE, e =>
        {
            var page = e.GetPage();
            int n = e.GetDocument().GetPageNumber(page), total = e.GetDocument().GetNumberOfPages();
            var boxes = n == 1 && _firstHasBoxes ? MergeFirst() : _marginBoxes;
            var size = page.GetPageSize();
            using var canvas = new Canvas(new PdfCanvas(page), size);
            foreach (var (name, decls) in boxes)
            {
                var content = decls.LastOrDefault(d => d.Property == "content")?.Value;
                if (content == null || content == "none") continue;
                var text = ContentText(content, n, total);
                if (text.Length == 0) continue;
                var st = new ComputedStyle(null);
                foreach (var d in decls) foreach (var (p, v) in StyleResolver.Expand(d.Property, d.Value)) st.Specified[p] = v;
                st.FontSize = CssValues.Length(st.Get("font-size"), 9, 12, out _) ?? 9;
                var para = new Paragraph();
                AddRun(para, text, st, null);
                bool top = name.StartsWith("top"), left = name.EndsWith("left"), right = name.EndsWith("right");
                var m = n == 1 && FirstPageMargins is { } fm ? fm : new[] { MarginTop, MarginRight, MarginBottom, MarginLeft };
                float x = left ? m[3] : right ? size.GetWidth() - m[1] : size.GetWidth() / 2;
                float y = top ? size.GetTop() - m[0] / 2 : m[2] / 2;
                var align = left ? TextAlignment.LEFT : right ? TextAlignment.RIGHT : TextAlignment.CENTER;
                canvas.ShowTextAligned(para, x, y, align, VerticalAlignment.MIDDLE);
            }
        });
    }

    private Dictionary<string, List<CssDeclaration>> MergeFirst()
    {
        var d = new Dictionary<string, List<CssDeclaration>>(_marginBoxes);
        foreach (var kv in _firstMarginBoxes) d[kv.Key] = kv.Value;
        return d;
    }

    private static string ContentText(string content, int page, int total)
    {
        var sb = new StringBuilder();
        foreach (Match m in Regex.Matches(content, @"""((?:[^""\\]|\\.)*)""|'((?:[^'\\]|\\.)*)'|counter\(\s*(pages?)\s*(?:,\s*([\w-]+))?\s*\)"))
        {
            if (m.Groups[1].Success || m.Groups[2].Success) sb.Append(CssUnescape(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value));
            else
            {
                int v = m.Groups[3].Value == "pages" ? total : page;
                var style = m.Groups[4].Success ? m.Groups[4].Value : "decimal";
                sb.Append(FormatCounter(v, style));
            }
        }
        return sb.ToString();
    }

    private static string FormatCounter(int v, string style) => style.Trim().ToLowerInvariant() switch
    {
        "none" => "",
        "disc" => "\u2022",
        "circle" => "\u25E6",
        "square" => "\u25AA",
        "decimal-leading-zero" => v.ToString("00", CultureInfo.InvariantCulture),
        "lower-greek" => List.Number(ListNumberingType.GREEK_LOWER, v),
        "lower-roman" => List.Number(ListNumberingType.ROMAN_LOWER, v),
        "upper-roman" => List.Number(ListNumberingType.ROMAN_UPPER, v),
        "lower-alpha" or "lower-latin" => List.Number(ListNumberingType.ENGLISH_LOWER, v),
        "upper-alpha" or "upper-latin" => List.Number(ListNumberingType.ENGLISH_UPPER, v),
        "khmer" => new string(v.ToString(CultureInfo.InvariantCulture).Select(c => c == '-' ? '-' : (char)('០' + (c - '0'))).ToArray()),
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    // ===================================================================== styles

    private ComputedStyle Style(HtmlNode n)
    {
        if (_styles.TryGetValue(n, out var s)) return s;
        var parent = n.Parent != null && n.Parent.Tag != "#document" ? Style(n.Parent) : null;
        if (n.IsText) return parent ?? new ComputedStyle(null);
        s = _resolver.Compute(n, parent);
        _styles[n] = s;
        _nodeOf[s] = n;
        return s;
    }

    private static readonly HashSet<string> BlockDisplays = new()
    {
        "block", "list-item", "table", "flex", "grid", "flow-root", "table-caption", "table-row-group", "table-header-group",
        "table-footer-group", "table-row", "table-cell", "inline-table"
    };

    private bool IsBlock(HtmlNode n)
    {
        if (n.IsText) return false;
        var d = Style(n).Display;
        if (BlockDisplays.Contains(d)) return true;
        // CSS 2.1 9.7: an absolutely positioned box is blockified (Chrome mode; pdfHTML keeps inline elements inline)
        if (!_props.PdfHtml && n.Tag is not ("br" or "img" or "svg") && Style(n).Get("position") is "absolute" or "fixed") return true;
        if (n.Tag == "img" || n.Tag == "br" || d == "inline-block") return false;
        // an inline element that contains blocks is laid out as a block
        return n.Children.Any(c => !c.IsText && Style(c).Display != "none" && IsBlock(c));
    }

    // ===================================================================== fonts

    private readonly Dictionary<(string, int, bool), (PdfFont font, bool sb, bool si, PdfFont[] fallbacks)> _fontCache = new();

    private (PdfFont font, bool simBold, bool simItalic, PdfFont[] fallbacks) FontFor(ComputedStyle st)
    {
        var families = st.Get("font-family") ?? "";
        bool bold = st.IsBold, italic = st.IsItalic;
        // pdfHTML does not compute relative weights: "bolder" / "lighter" select the normal face (FontCharacteristicsUtils)
        if (_props.PdfHtml && (st.Get("font-weight") ?? "").Trim().ToLowerInvariant() is "bolder" or "lighter") bold = false;
        // the numeric weight picks the face (900 = a Black face when the family has one); "bolder" in Chrome mode = bold
        int weight = CssWeight(st, bold);
        if (bold && weight < 600) weight = 700;
        if (!bold && weight >= 600) weight = 400;
        var key = (families, weight, italic);
        if (_fontCache.TryGetValue(key, out var c)) return c;
        PdfFont? primary = null;
        bool sb = false, si = false;
        var fallbacks = new List<PdfFont>();
        var names = _props.PdfHtml ? ITextFontFamilies(families) : CssParser.SplitTopLevel(families, ',').Select(CssValues.Unquote).ToList();
        foreach (var fam in names)
        {
            var f = _fonts.Find(fam, weight, italic, _props.PdfHtml, out var b1, out var i1);
            if (f == null) continue;
            if (primary == null) { primary = f; sb = b1; si = i1; }
            else if (!fallbacks.Contains(f)) fallbacks.Add(f);
        }
        // pdfHTML (FontSelector): without a registered face of the listed families or of the default family ("times", a
        // standard font when those are registered), the best-ranked registered face is used (new FontProvider() +
        // AddDirectory: an unknown family is drawn with the registered fonts, not with Times)
        if (primary == null && _props.PdfHtml && !_fonts.HasRegisteredDefault)
            primary = _fonts.RankedFallbacks(names, weight, italic).FirstOrDefault();
        primary ??= _fonts.GetDefault(bold, italic, out sb, out si);
        if (_props.PdfHtml) sb = false; // pdfHTML uses the regular face as it is when a family has no bold face
        // registered embedded fonts (e.g. a Khmer font) and the standard fonts cover remaining characters
        var more = _props.PdfHtml
            ? _fonts.RankedFallbacks(names, weight, italic)
            : _fonts.EmbeddedFallbacks(bold).Concat(_fonts.StandardFallbacks());
        foreach (var f in more)
            if (f != primary && !fallbacks.Contains(f)) fallbacks.Add(f);
        var r = (primary, sb, si, fallbacks.ToArray());
        _fontCache[key] = r;
        return r;
    }

    private static readonly Regex ITextFamily = new(@"^ *([A-Za-z0-9_-]+) *$"), ITextQuotedFamily = new(@"^ *(('[A-Za-z0-9_ -]+')|(""[A-Za-z0-9_ -]+"")) *$"),
        ITextQuotedSelect = new(@"[A-Za-z0-9_-]+( +[A-Za-z0-9_-]+)*");

    /// <summary>
    /// pdfHTML's font-family list (FontFamilySplitterUtil): a name without quotes must be one word, a quoted one may
    /// contain spaces; anything else (e.g. <c>font-family: AIA Everest</c> without quotes) is dropped.
    /// </summary>
    internal static List<string> ITextFontFamilies(string families)
    {
        var result = new List<string>();
        foreach (var name in families.Split(','))
        {
            if (ITextFamily.IsMatch(name)) result.Add(name.Trim());
            else if (ITextQuotedFamily.IsMatch(name)) result.Add(ITextQuotedSelect.Match(name).Value);
        }
        return result;
    }

    /// <summary>True when the style selects a bold weight (600 or more), the way <see cref="FontFor"/> decides it.</summary>
    private bool WantsBold(ComputedStyle st)
    {
        if (!st.IsBold) return false;
        return !(_props.PdfHtml && (st.Get("font-weight") ?? "").Trim().ToLowerInvariant() is "bolder" or "lighter");
    }

    /// <summary>CSS font-synthesis-weight (initial auto); the font-synthesis shorthand without "weight" turns it off.</summary>
    private static bool SynthesizesWeight(ComputedStyle st)
    {
        var w = (st.Get("font-synthesis-weight") ?? "").Trim().ToLowerInvariant();
        if (w == "none") return false;
        var fs = (st.Get("font-synthesis") ?? "").Trim().ToLowerInvariant();
        return fs.Length == 0 || fs is "initial" or "inherit" or "unset" || fs.Split(' ').Contains("weight");
    }

    /// <summary>The numeric CSS font weight (normal 400, bold 700, 100–900), as pdfHTML passes it to font selection.</summary>
    private static int CssWeight(ComputedStyle st, bool bold)
    {
        var v = (st.Get("font-weight") ?? "").Trim().ToLowerInvariant();
        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= 1000) return n;
        return v == "bold" ? 700 : bold && v != "normal" && v != "bolder" ? 700 : 400;
    }

    // ===================================================================== building

    internal bool ShrinkToFit => _props.ShrinkToFit;
    internal bool PdfHtml => _props.PdfHtml;

    /// <summary>Width the content needs: explicit (non-percent) widths plus the horizontal margins, borders and paddings around them.</summary>
    internal float RequiredWidth(HtmlNode root)
    {
        var body = root.Find("body") ?? root;
        return Required(body);
        float Required(HtmlNode n)
        {
            if (n.IsText) return 0;
            var st = Style(n);
            if (st.Display == "none" || st.Get("position") is "absolute" or "fixed") return 0;
            float L(string p) => st.Get(p) == "auto" || st.Percent(p) != null ? 0 : Math.Max(0, st.Length(p) ?? 0);
            float B(string side) => BorderOf(st, side)?.GetWidth() ?? 0;
            float frame = L("padding-left") + L("padding-right") + B("left") + B("right");
            float outer = L("margin-left") + L("margin-right");
            float inner = 0;
            if (st.Get("width") is { } wv && wv != "auto" && st.Percent("width") == null && st.Length("width") is float w)
                inner = (st.Get("box-sizing") ?? "content-box") == "border-box" ? Math.Max(0, w - frame) : w;
            if (st.Get("min-width") is not null && st.Percent("min-width") == null && st.Length("min-width") is float mw) inner = Math.Max(inner, mw);
            float children = 0;
            if (n.Tag is not ("table" or "tr" or "thead" or "tbody" or "tfoot" or "img" or "svg"))
                foreach (var c in n.Children) children = Math.Max(children, Required(c));
            float content = Math.Max(inner, children);
            if (content <= 0) return 0;
            if (n.Tag is "td" or "th") return content;
            return outer + frame + content;
        }
    }

    private float _contentWidth;

    public List<IBlockElement> Build(HtmlNode root, float contentWidth)
    {
        _contentWidth = contentWidth;
        var body = root.Find("body") ?? root.Find("html") ?? root;
        var bodyStyle = body == root ? new ComputedStyle(null) : Style(body);
        // an explicit height of the root element (html { height: 500px }) is its height for the @page background
        RootCssHeight = root.Find("html") is { } html && Style(html).Length("height") is float rh && rh >= 0 ? rh : null;
        // the body's content box (inside its margins, borders and padding) is what percentages of its children refer to
        var children = Blocks(body, bodyStyle, body == root ? contentWidth : InnerWidth(bodyStyle, contentWidth));
        if (body == root) return children;
        // body box: margins, padding, background
        var div = new Div();
        foreach (var c in children) div.Add(c);
        ApplyBox(div, bodyStyle, contentWidth, isBody: true);
        CollapseIntoParent(div, children, bodyStyle);
        return new List<IBlockElement> { div };
    }

    /// <summary>Converts the children of <paramref name="parent"/> into block elements.</summary>
    private List<IBlockElement> Blocks(HtmlNode parent, ComputedStyle parentStyle, float avail, bool collapseMargins = true)
    {
        StackGuard.Check();
        var result = new List<IBlockElement>();
        InlineCtx? inline = null;
        var savedSink = _floatSink;
        _floatSink = result;

        void FlushInline()
        {
            if (inline != null && inline.HasContent) result.Add(inline.P);
            inline = null;
        }

        foreach (var child in parent.Children)
        {
            if (child.IsText)
            {
                if (inline == null && IsHtmlWhiteSpace(child.Text) && !(parentStyle.Get("white-space") ?? "").StartsWith("pre")) continue;
                inline ??= NewInline(parentStyle);
                AddText(inline, child.Text, parentStyle);
                continue;
            }
            var st = Style(child);
            if (st.Display == "none" || st.Get("visibility") == "hidden" && child.Tag != "body") continue;
            if (st.Get("position") is "absolute" or "fixed" && child.Tag is not ("table" or "img")) { /* laid out in flow */ }
            if (!IsBlock(child) || child.Tag == "br" && inline != null)
            {
                inline ??= NewInline(parentStyle);
                AddInline(inline, child, st, avail);
                continue;
            }
            FlushInline();
            if (st.Get("page-break-before") == "always" && result.Count > 0) result.Add(new AreaBreak());
            else if (st.Get("page-break-before") == "always" && parent.Tag == "body") result.Add(new AreaBreak());
            var position = st.Get("position");
            // an absolutely positioned box without a positioned ancestor sizes against the initial containing block
            var block = Block(child, st, !_props.PdfHtml && position is "absolute" or "fixed" && (position == "fixed" || !HasPositionedAncestor(child))
                ? Math.Max(avail, _contentWidth) : avail);
            bool offsets = new[] { "top", "left", "right", "bottom" }.Any(p => st.Get(p) is not (null or "auto"));
            if (block != null && _props.PdfHtml && position == "absolute" && block.Count > 0 && !offsets)
            {
                // iText: an absolutely positioned box without offsets stays at its static position but out of the flow
                var d = block.Count == 1 && block[0] is Div only ? only : block.Aggregate(new Div(), (acc, b) => acc.Add(b));
                d.OutOfFlow = true;
                block = new List<IBlockElement> { d };
            }
            // pdfHTML 5 does not support position: fixed (laid out in flow)
            else if (block != null && block.Count > 0 && (position == "absolute" || position == "fixed" && !_props.PdfHtml))
            {
                var d = block.Count == 1 && block[0] is Div only ? only : block.Aggregate(new Div(), (acc, b) => acc.Add(b));
                var abs = new AbsPosition
                {
                    Top = OffsetValue(st, "top"), Right = OffsetValue(st, "right", avail), Bottom = OffsetValue(st, "bottom"), Left = OffsetValue(st, "left", avail),
                    Z = int.TryParse(st.Get("z-index"), out var z) ? z : 0, PdfHtml = _props.PdfHtml
                };
                d.ContainingBlock = true;
                if (position == "fixed" || offsets && !HasPositionedAncestor(child))
                {
                    // fixed: on every page, relative to the page area (Chrome print); absolute without a positioned
                    // ancestor: relative to the initial containing block (the page area of the first page)
                    _pageBoxes.Add((d, abs, position == "fixed"));
                    if (st.Get("page-break-after") == "always") result.Add(new AreaBreak());
                    continue;
                }
                abs.Initial = !HasPositionedAncestor(child);
                d.Abs = abs;
                block = new List<IBlockElement> { d };
            }
            if (block != null) result.AddRange(block);
            if (st.Get("page-break-after") == "always") result.Add(new AreaBreak());
        }
        FlushInline();
        _floatSink = savedSink;
        // a leading page break in body is meaningless (except to force page 2 on purpose)
        if (result.Count > 0 && result[0] is AreaBreak && parent.Tag == "body") result.RemoveAt(0);
        if (collapseMargins) CollapseSiblingMargins(result);
        return result;
    }

    private List<IBlockElement>? Block(HtmlNode n, ComputedStyle st, float avail)
    {
        StackGuard.Check();
        float inner = InnerWidth(st, avail);
        switch (n.Tag)
        {
            case "table":
                return WithCaption(n, st, avail, Table(n, st, avail));
            case "ul":
            case "ol":
            case "menu":
            case "dir":
                return new List<IBlockElement> { ListOf(n, st, avail) };
            case "hr":
                return new List<IBlockElement> { Hr(st, avail) };
            case "img":
            case "svg":
            {
                var img = n.Tag == "svg" ? SvgImageOf(n, st, inner, inline: false) : ImageOf(n, st, inner);
                if (img == null) return null;
                ApplyBox(img, st, avail, image: true);
                return new List<IBlockElement> { img };
            }
            case "input":
            case "select":
            case "textarea":
            case "button":
            case "progress":
            case "meter":
                // a blockified control (display: block, a flex or grid item) is its box
                return FormControl(n, st, avail) is { } control ? new List<IBlockElement> { control.Box } : null;
            case "canvas":
            case "video":
            case "iframe":
            case "object":
            case "embed":
            case "audio":
            {
                var rb = ReplacedBox(n, st, avail);
                if (rb?.Image is { } rimg) { ApplyBox(rimg, st, avail, image: true); return new List<IBlockElement> { rimg }; }
                return rb?.Box != null ? new List<IBlockElement> { rb.Box.Box } : null;
            }
        }
        if (st.Display == "table") return WithCaption(n, st, avail, Table(n, st, avail));
        if (st.Display is "flex" or "inline-flex") return FlexOf(n, st, avail);
        if (st.Display is "grid" or "inline-grid") return GridOf(n, st, avail);
        // floats inside the inline content: laid out as a block container so they stay inside this box
        var multiCol = ColumnsOf(st, inner);
        bool hasBlocks = multiCol != null || n.Children.Any(c => !c.IsText && Style(c).Display != "none"
            && (IsBlock(c) || c.Tag != "br" && Style(c).Get("float")?.Trim().ToLowerInvariant() is "left" or "right"));
        if (!hasBlocks)
        {
            var ctx = NewInline(st);
            foreach (var c in n.Children)
            {
                if (c.IsText) AddText(ctx, c.Text, st);
                else
                {
                    var cs = Style(c);
                    if (cs.Display == "none") continue;
                    AddInline(ctx, c, cs, inner);
                }
            }
            var p = ctx.P;
            ApplyBox(p, st, avail);
            if (n.Tag is "h1" or "h2" or "h3" or "h4" or "h5" or "h6") p.SetKeepWithNext(true);
            if (!ctx.HasContent)
            {
                // empty block: keep its box (height/borders/background) but no text line
                float minH = st.Length("height") ?? st.Length("min-height") ?? 0;
                // (vertical padding keeps the box too: its margins cannot collapse through it)
                float padV = (st.Length("padding-top", avail) ?? 0) + (st.Length("padding-bottom", avail) ?? 0);
                if (minH <= 0 && padV <= 0 && st.Color("background-color") == null && st.Get("background-image") == null && !HasBorder(st)) { return MarginOnly(st, avail); }
                if (ctx.P.Children.Count == 0)
                {
                    // nothing inline at all: the box only (a paragraph would still produce an empty line)
                    var box = new Div();
                    ApplyBox(box, st, avail);
                    return new List<IBlockElement> { box };
                }
            }
            return new List<IBlockElement> { p };
        }
        var div = new Div();
        // multi-column: the children are laid out at the column width
        var kids = Blocks(n, st, multiCol != null ? ColumnWidth(multiCol, inner) : inner, !(multiCol != null && _props.PdfHtml));
        if (multiCol != null && _props.PdfHtml)
        {
            // pdfHTML 5 counts the bottom margin of a multi-column container's children twice and collapses it with
            // the next top margin; at a column break only the next box's own top margin is kept (verified)
            for (int i = 0; i < kids.Count; i++)
                if (kids[i].GetOwnProperty(Property.MARGIN_BOTTOM) is float mb && mb > 0)
                {
                    float nextTop = i + 1 < kids.Count && kids[i + 1].GetOwnProperty(Property.MARGIN_TOP) is float nt ? nt : 0;
                    kids[i].SetProperty(Property.MARGIN_BOTTOM, Math.Max(0, 2 * mb - nextTop));
                }
        }
        foreach (var k in kids) div.Add(k);
        div.Columns = multiCol;
        if (multiCol != null) div.FlowRoot = true; // a multi-column container establishes a BFC
        ApplyBox(div, st, avail);
        if (multiCol == null) CollapseIntoParent(div, kids, st);
        ApplyTextProps(div, st);
        return new List<IBlockElement> { div };
    }

    private List<IBlockElement>? MarginOnly(ComputedStyle st, float avail)
    {
        float mt = st.Length("margin-top", avail) ?? 0, mb = st.Length("margin-bottom", avail) ?? 0;
        if (mt + mb <= 0) return null;
        var d = new Div();
        d.SetMargins(Math.Max(mt, mb), 0, 0, 0);
        return new List<IBlockElement> { d };
    }

    private List<IBlockElement> WithCaption(HtmlNode n, ComputedStyle st, float avail, IBlockElement table)
    {
        var list = new List<IBlockElement>();
        var cap = n.Children.FirstOrDefault(c => c.Tag == "caption");
        IBlockElement? capP = null;
        if (cap != null)
        {
            var cs = Style(cap);
            var ctx = NewInline(cs);
            foreach (var c in cap.Children) { if (c.IsText) AddText(ctx, c.Text, cs); else AddInline(ctx, c, Style(c), avail); }
            ApplyBox(ctx.P, cs, avail);
            capP = ctx.P;
        }
        bool bottom = cap != null && Style(cap).Get("caption-side") == "bottom";
        if (capP != null && !bottom) { capP.SetProperty(Property.KEEP_WITH_NEXT, true); list.Add(capP); }
        list.Add(table);
        if (capP != null && bottom) list.Add(capP);
        return list;
    }

    // ===================================================================== inline content

    private sealed class InlineCtx
    {
        public Paragraph P = null!;
        public bool LastSpace = true;
        public bool HasContent;
        public PdfAction? Link;
        public string? PendingDestination;
    }

    private InlineCtx NewInline(ComputedStyle st)
    {
        var p = new Paragraph();
        p.SetMargins(0, 0, 0, 0);
        ApplyTextProps(p, st);
        return new InlineCtx { P = p };
    }

    /// <summary>Paragraph-level text properties: alignment, line height, indent, base font for empty lines.</summary>
    private static readonly ParagraphOrphansControl CssOrphans = new(2);
    private static readonly ParagraphWidowsControl CssWidows = new(2, int.MaxValue, false);

    /// <summary>The CSS line-height of an element as a layout leading (null when it cannot be resolved).</summary>
    private Leading? LeadingOf(ComputedStyle st)
    {
        var lh = st.Get("line-height") ?? "normal";
        bool itext = _props.PdfHtml;
        if (lh == "normal") return new Leading(Leading.NORMAL, 1.2f) { PdfHtml = itext };
        if (float.TryParse(lh, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mul)) return new Leading(Leading.MULTIPLIED, mul) { Css = true, PdfHtml = itext };
        if (st.Length("line-height") is float fixedLh) return new Leading(Leading.FIXED, fixedLh) { Css = true, PdfHtml = itext };
        return null;
    }

    private void ApplyTextProps<T>(T el, ComputedStyle st) where T : ElementPropertyContainer<T>
    {
        // CSS orphans/widows (default 2): a paragraph never leaves a single line at the bottom or top of a page
        el.SetProperty(Property.ORPHANS_CONTROL, int.TryParse(st.Get("orphans"), out var orphans) && orphans > 0 && orphans != 2 ? new ParagraphOrphansControl(orphans) : CssOrphans);
        el.SetProperty(Property.WIDOWS_CONTROL, int.TryParse(st.Get("widows"), out var widows) && widows > 0 && widows != 2 ? new ParagraphWidowsControl(widows, int.MaxValue, false) : CssWidows);
        var align = (st.Get("text-align") ?? "left").ToLowerInvariant();
        el.SetTextAlignment(align switch { "center" => TextAlignment.CENTER, "right" or "end" => TextAlignment.RIGHT, "justify" => TextAlignment.JUSTIFIED, _ => TextAlignment.LEFT });
        if (LeadingOf(st) is { } leading) el.SetProperty(Property.LEADING, leading);
        var (font, _, _, fallbacks) = FontFor(st);
        el.SetFont(font).SetFontSize(st.FontSize).SetFontFallback(fallbacks);
        if (st.Color("color") is { } col) el.SetFontColor(col);
        if (el is Paragraph p && st.Length("text-indent", _contentWidth) is float ti && ti != 0) p.SetFirstLineIndent(ti);
    }

    /// <summary>True when the text holds only HTML white space (space, tab, LF, CR, FF): &amp;nbsp; is content.</summary>
    internal static bool IsHtmlWhiteSpace(string? text)
    {
        if (text == null) return true;
        foreach (var ch in text) if (ch is not (' ' or '\t' or '\n' or '\r' or '\f')) return false;
        return true;
    }

    private void AddText(InlineCtx ctx, string text, ComputedStyle st)
    {
        var ws = (st.Get("white-space") ?? "normal").ToLowerInvariant();
        string t = text;
        if (ws is "pre" or "pre-wrap" or "break-spaces")
        {
            t = t.Replace("\r\n", "\n").Replace('\r', '\n');
            if (ws == "pre") t = t.Replace(' ', ' ').Replace("\n", "\n");
        }
        else
        {
            if (ws == "pre-line") t = Regex.Replace(t.Replace("\r\n", "\n"), @"[ \t\f]+", " ");
            else t = Regex.Replace(t, @"[ \t\n\r\f]+", " ");
            if (ctx.LastSpace && t.StartsWith(' ')) t = t[1..];
            if (ws == "nowrap") t = t.Replace(' ', ' ');
        }
        if (t.Length == 0) return;
        t = (st.Get("text-transform") ?? "none") switch
        {
            "uppercase" => t.ToUpperInvariant(),
            "lowercase" => t.ToLowerInvariant(),
            "capitalize" => Regex.Replace(t, @"(^|[\s\- ])(\p{Ll})", m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant()),
            _ => t
        };
        ctx.LastSpace = t.EndsWith(' ') || t.EndsWith('\n');
        if (!IsHtmlWhiteSpace(t)) ctx.HasContent = true;
        var run = AddRun(ctx.P, t, st, ctx.Link);
        // U+00A0 draws as a space: always in Chrome mode (Blink shapes no-break spaces with the space glyph), and in both
        // modes where the no-break spaces stand for the document's spaces (white-space nowrap/pre - iText never converts them)
        if (!_props.PdfHtml || ws is "nowrap" or "pre") run.SetProperty(Property.NBSP_AS_SPACE, true);
        if (ctx.PendingDestination != null) { run.SetDestination(ctx.PendingDestination); ctx.PendingDestination = null; }
    }

    private Text AddRun(Paragraph p, string text, ComputedStyle st, PdfAction? link)
    {
        var run = new Text(text);
        var (font, simBold, simItalic, fallbacks) = FontFor(st);
        run.SetFont(font).SetFontSize(st.FontSize).SetFontFallback(WithLastResort(text, font, fallbacks, WantsBold(st)));
        // CSS: every inline box is as tall as its own line-height (inherited, so it differs from the block's only
        // when an inline element sets one)
        if (LeadingOf(st) is { } runLeading) run.SetProperty(Property.LEADING, runLeading);
        // CSS font-synthesis (browser behaviour, checked with Chrome 158), both modes: bold text whose font - the primary one
        // or a fallback that draws some of its characters, e.g. the Khmer font next to bold Latin text - has no bold weight
        // is emboldened without changing glyph advances, unless the document sets font-synthesis(-weight): none. pdfHTML
        // leaves such text regular; the user wants the browser's bold here (positions stay identical to pdfHTML's).
        if (WantsBold(st) && SynthesizesWeight(st)) run.SetProperty(Property.FONT_SYNTHESIS_BOLD, true);
        else if (simBold && font is PdfType1Font) run.SetBold();
        if (simItalic) run.SetItalic();
        float opacity = float.TryParse(st.Get("opacity"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var o) ? o : 1;
        var color = st.Color("color", out var alpha) ?? ColorConstants.BLACK;
        if (alpha * opacity < 1) run.SetFontColor(color, alpha * opacity); else run.SetFontColor(color);
        var deco = st.Get("text-decoration") ?? "";
        // text-decoration is not inherited in CSS but propagates to descendants; walk the ancestors
        for (var a = st; a != null && deco.Length == 0; a = a.Parent) deco = a.Specified.TryGetValue("text-decoration", out var dv) ? dv : "";
        if (_props.PdfHtml)
        {
            // pdfHTML 5: 0.75pt lines at -1/10 (underline), +1/4 (line-through) and +9/10 (overline) of the font size
            if (deco.Contains("underline")) run.SetUnderline(null, 0.75f, 0, 0, -0.1f);
            if (deco.Contains("line-through")) run.SetUnderline(null, 0.75f, 0, 0, 0.25f);
            if (deco.Contains("overline")) run.SetUnderline(null, 0.75f, 0, 0, 0.9f);
        }
        else
        {
            if (deco.Contains("underline")) run.SetUnderline();
            if (deco.Contains("line-through")) run.SetLineThrough();
            if (deco.Contains("overline")) run.SetUnderline(null, 0.75f, 0, 0, 0.8f);
        }
        var va = st.Get("vertical-align");
        float parentSize = st.Parent?.FontSize ?? st.FontSize;
        // pdfHTML (VerticalAlignmentApplierUtil): super +33% / sub -20% of the parent's font size, middle = x-height/2 - 0.3 em
        if (_props.PdfHtml && va == "super") run.SetTextRise(parentSize * 0.33f);
        else if (_props.PdfHtml && va == "sub") run.SetTextRise(-parentSize * 0.2f);
        else if (_props.PdfHtml && va == "middle" && st.Display == "inline") run.SetTextRise(parentSize / 4 - st.FontSize * 0.3f);
        else if (va == "super") run.SetTextRise(st.FontSize * 0.45f);
        else if (va == "sub") run.SetTextRise(-st.FontSize * 0.25f);
        else if (va != null && CssValues.Length(va, st.FontSize, st.RootFontSize, out _) is float rise && rise != 0) run.SetTextRise(rise);
        if (st.Length("letter-spacing") is float ls && ls != 0) run.SetCharacterSpacing(ls);
        if (st.Length("word-spacing") is float wsp && wsp != 0) run.SetWordSpacing(wsp);
        if (st.Display is "inline" or "inline-block" && st.Specified.ContainsKey("background-color") && st.Color("background-color", out var ba) is { } bg && ba > 0)
        {
            float pl = st.Length("padding-left") ?? 0, pr = st.Length("padding-right") ?? 0, pt = st.Length("padding-top") ?? 0, pb = st.Length("padding-bottom") ?? 0;
            if (pl + pr + pt + pb > 0) run.SetBackgroundColor(bg, pl, pt, pr, pb); else run.SetBackgroundColor(bg, ba);
        }
        if (link != null) run.SetAction(link);
        p.Add(run);
        return run;
    }

    /// <summary>Adds installed fonts for characters that neither the font nor its fallbacks can show (like a browser).</summary>
    private PdfFont[] WithLastResort(string text, PdfFont font, PdfFont[] fallbacks, bool bold)
    {
        List<PdfFont>? extra = null;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? char.ConvertToUtf32(text[i], text[++i]) : text[i];
            if (cp < 0x21 || cp is 0xA0 or 0xAD || cp >= 0x200B && cp <= 0x200F || cp is 0x2060 or 0xFEFF || cp >= 0xFE00 && cp <= 0xFE0F) continue;
            if (font.ContainsGlyph(cp) || fallbacks.Any(f => f.ContainsGlyph(cp)) || extra != null && extra.Any(f => f.ContainsGlyph(cp))) continue;
            if (_fonts.LastResort(cp, bold) is { } lr) (extra ??= new List<PdfFont>()).Add(lr);
        }
        return extra == null ? fallbacks : fallbacks.Concat(extra.Distinct()).ToArray();
    }

    /// <summary>Block list being built by <see cref="Blocks"/>: floats met inside inline content go there, before the paragraph.</summary>
    private List<IBlockElement>? _floatSink;

    private void AddInline(InlineCtx ctx, HtmlNode n, ComputedStyle st, float avail)
    {
        if (st.Display == "none") return;
        if (_floatSink != null && n.Tag != "br" && st.Get("float")?.Trim().ToLowerInvariant() is "left" or "right" && st.Get("position") is not ("absolute" or "fixed"))
        {
            // a float is a block taken out of the line: it starts at the top of the paragraph and the text wraps around it
            if (Block(n, st, avail) is { } fb) _floatSink.AddRange(fb);
            return;
        }
        if (n.Id.Length > 0) ctx.PendingDestination = n.Id;
        if (n.Tag == "a" && n.Attr("name") is { } aname && aname.Length > 0) ctx.PendingDestination = aname;
        switch (n.Tag)
        {
            case "br":
                ctx.P.Add(new Text("\n").SetFont(FontFor(st).font).SetFontSize(st.FontSize));
                ctx.LastSpace = true;
                ctx.HasContent = true;
                return;
            case "wbr":
                ctx.P.Add(new Text("​"));
                return;
            case "img":
            case "svg":
            {
                var img = n.Tag == "svg" ? SvgImageOf(n, st, avail, inline: true) : ImageOf(n, st, avail);
                if (img != null && n.Tag == "svg" && HasBoxDecoration(st))
                {
                    // borders, padding and background of an inline svg: an atomic inline box around the image
                    var div = new Div().Add(img);
                    ApplyBox(div, st, avail);
                    var ib = new InlineBox(div);
                    var vab = st.Get("vertical-align");
                    if (vab is "top" or "text-top") ib.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.TOP);
                    else if (vab is "bottom" or "text-bottom") ib.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.BOTTOM);
                    else if (vab == "middle") ib.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.MIDDLE);
                    ctx.P.Add(ib); ctx.HasContent = true; ctx.LastSpace = false;
                }
                else if (img != null)
                {
                    // an inline image's margin box (negative margins too) is what sits on the line, like in a browser
                    float M(string side) => st.Length("margin-" + side, avail) ?? 0;
                    img.SetMargins(M("top"), M("right"), M("bottom"), M("left"));
                    var va = st.Get("vertical-align");
                    if (va is "top" or "text-top") img.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.TOP);
                    else if (va is "bottom" or "text-bottom") img.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.BOTTOM);
                    else if (va == "middle") img.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.MIDDLE);
                    ctx.P.Add(img); ctx.HasContent = true; ctx.LastSpace = false;
                }
                else if (n.Attr("alt") is { Length: > 0 } alt) AddText(ctx, alt, st);
                return;
            }
            case "input":
            case "select":
            case "textarea":
            case "button":
            case "progress":
            case "meter":
            {
                if (FormControl(n, st, avail) is { } control) { ctx.P.Add(control); ctx.HasContent = true; ctx.LastSpace = false; }
                return;
            }
            case "canvas":
            case "video":
            case "audio":
            case "iframe":
            case "object":
            case "embed":
            {
                var rb = ReplacedBox(n, st, avail);
                if (rb?.Box != null) { ctx.P.Add(rb.Box); ctx.HasContent = true; ctx.LastSpace = false; }
                else if (rb?.Image is { } rimg)
                {
                    float M(string side) => st.Length("margin-" + side, avail) ?? 0;
                    rimg.SetMargins(M("top"), M("right"), M("bottom"), M("left"));
                    ctx.P.Add(rimg); ctx.HasContent = true; ctx.LastSpace = false;
                }
                return;
            }
        }
        if (st.Display == "inline-block" && Block(n, st, avail) is { Count: > 0 } blocks)
        {
            // an atomic inline: the element is laid out as a block and sits on the line as one box
            var box = new InlineBox(blocks.Count == 1 ? blocks[0] : blocks.Aggregate(new Div(), (acc, b) => acc.Add(b)));
            var va = st.Get("vertical-align");
            if (va is "top" or "text-top") box.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.TOP);
            else if (va is "bottom" or "text-bottom") box.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.BOTTOM);
            else if (va == "middle") box.SetProperty(Property.VERTICAL_ALIGNMENT, VerticalAlignment.MIDDLE);
            ctx.P.Add(box); ctx.HasContent = true; ctx.LastSpace = false;
            return;
        }
        var saveLink = ctx.Link;
        if (n.Tag == "a" && n.Attr("href") is { } href)
        {
            if (href.StartsWith('#')) ctx.Link = href.Length > 1 ? PdfAction.CreateGoTo(href[1..]) : null;
            else if (!href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) ctx.Link = PdfAction.CreateURI(href);
        }
        int first = ctx.P.Children.Count;
        foreach (var c in n.Children)
        {
            if (c.IsText) AddText(ctx, c.Text, st);
            else
            {
                var cs = Style(c);
                if (cs.Display == "none") continue;
                AddInline(ctx, c, cs, avail);
            }
        }
        ApplyInlineSpacing(ctx, n, st, first);
        ctx.Link = saveLink;
    }

    /// <summary>
    /// The horizontal margin, border and padding of an inline box (span, label, b ...) take space on the line before its
    /// first and after its last piece of text. pdfHTML also applies negative paddings.
    /// </summary>
    /// <summary>
    /// colspan / rowspan / span. Browsers use the HTML rules for non-negative integers (leading white space skipped,
    /// digits up to the first other character: "2 " = 2). pdfHTML for .NET (iText 7/8 .NET, what apps migrating to this
    /// library ran) parses with Convert.ToInt32: an optionally signed number with optional white space around it
    /// ("2 " = 2, "2px" invalid so the default 1 applies). Verified: the same HTML with "2 " gives the .NET production
    /// output only when read as 2 (Java pdfHTML's Integer.valueOf would reject it).
    /// </summary>
    private int? SpanAttr(string? value)
    {
        if (value == null) return null;
        if (_props.PdfHtml)
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var j) ? j : null;
        int i = 0;
        while (i < value.Length && value[i] is ' ' or '\t' or '\n' or '\r' or '\f') i++;
        int start = i;
        while (i < value.Length && value[i] >= '0' && value[i] <= '9') i++;
        return i > start && int.TryParse(value.Substring(start, Math.Min(i - start, 9)), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private void ApplyInlineSpacing(InlineCtx ctx, HtmlNode n, ComputedStyle st, int first)
    {
        if (n.Tag is "body" or "html" || st.Display is not ("inline" or "inline-block")) return;
        float Side(string side)
        {
            float m = st.Length("margin-" + side) ?? 0;
            float p = st.Length("padding-" + side) ?? 0;
            var bs = st.Get("border-" + side + "-style") ?? "none";
            float b = bs is "none" or "hidden" ? 0 : st.Length("border-" + side + "-width") ?? 2.25f;
            return m + p + b;
        }
        float start = Side("left"), end = Side("right");
        if (start == 0 && end == 0) return;
        var kids = ctx.P.Children;
        Text? firstText = null, lastText = null;
        for (int i = first; i < kids.Count; i++)
            if (kids[i] is Text t) { firstText ??= t; lastText = t; }
        if (firstText == null)
        {
            // an empty inline box still takes its horizontal space
            firstText = lastText = AddRun(ctx.P, "", st, ctx.Link);
        }
        firstText.SetProperty(Property.INLINE_START_SPACING, (firstText.GetOwnProperty(Property.INLINE_START_SPACING) as float? ?? 0) + start);
        lastText!.SetProperty(Property.INLINE_END_SPACING, (lastText.GetOwnProperty(Property.INLINE_END_SPACING) as float? ?? 0) + end);
        // white space still collapses across the box edges ("a </span> b" keeps one space, padding or not)
    }

    // ===================================================================== images

    private Image? ImageOf(HtmlNode n, ComputedStyle st, float avail)
    {
        var src = n.Attr("src");
        if (string.IsNullOrEmpty(src)) return null;
        var data = Fetch(src!);
        if (data != null && Svg.SvgRenderer.LooksLikeSvg(data))
        {
            var root = Svg.Converter.SvgConverter.RootOf(Encoding.UTF8.GetString(data));
            return root == null ? null : SvgImageOf(root, st, avail, inline: true, external: true);
        }
        if (data == null || !ImageDataFactory.IsSupportedType(data)) return null;
        ImageData id;
        try { id = ImageDataFactory.Create(data); } catch { return null; }
        var img = new Image(id);
        float natW = id.Width * CssValues.PxToPt, natH = id.Height * CssValues.PxToPt;
        float? w = st.Length("width", avail), h = st.Length("height");
        if (st.Get("width") == "auto") w = null;
        if (st.Get("height") == "auto") h = null;
        // percentages resolve against the real container at layout time; in a table cell such an image adds nothing to
        // the column's min-content width and only its auto size to the max-content width (CSS Sizing, Chrome)
        float? pctW = w != null ? st.Percent("width") : null;
        if (pctW != null) w = null;
        float? maxW = st.Length("max-width", avail);
        bool pctMax = maxW != null && st.Percent("max-width") != null;
        if (pctMax) maxW = null; // (the layout shrinks images that are wider than their container)
        if (w == null && h == null) { w = natW; h = natH; }
        else if (w == null) w = natW * h!.Value / natH;
        else if (h == null) h = natH * w.Value / natW;
        if (maxW is float mw && w > mw) { h = h * mw / w; w = mw; }
        img.ScaleAbsolute(w!.Value, h!.Value);
        if (pctW is float pw)
        {
            img.SetWidth(UnitValue.CreatePercentValue(pw));
            if (st.Get("height") is not (null or "auto") && st.Length("height") is float fh) img.SetHeight(fh);
        }
        img.CssCompressible = pctW != null || pctMax;
        img.NoShrink = _props.PdfHtml && !img.CssCompressible.Value;
        float opacity = float.TryParse(st.Get("opacity"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var o) ? o : 1;
        if (opacity < 1) img.SetOpacity(opacity);
        return img;
    }

    private bool HasBoxDecoration(ComputedStyle st) =>
        BorderOf(st, "top") != null || BorderOf(st, "right") != null || BorderOf(st, "bottom") != null || BorderOf(st, "left") != null
        || (st.Length("padding-top") ?? 0) > 0 || (st.Length("padding-right") ?? 0) > 0 || (st.Length("padding-bottom") ?? 0) > 0
        || (st.Length("padding-left") ?? 0) > 0 || st.Color("background-color") != null;

    /// <summary>
    /// An SVG (inline &lt;svg&gt; or an .svg file of an &lt;img&gt;) as a vector image: sized like a replaced element (CSS
    /// width/height, else the width/height attributes, else the viewBox ratio at the container width, else 300×150 px),
    /// drawn into a form XObject when it is first placed. Inline SVG is styled by the page's style sheets too.
    /// </summary>
    private Image? SvgImageOf(HtmlNode svg, ComputedStyle st, float avail, bool inline, bool external = false)
    {
        const float px = CssValues.PxToPt;
        float? Css(string prop, float? basis)
        {
            var v = st.Get(prop);
            if (v == null || v.Trim() == "auto") return null;
            if (st.Percent(prop) is float pct) return basis is float b ? b * pct / 100f / px : null;
            return st.Length(prop) is float l ? l / px : null;
        }
        float? cw = Css("width", avail), ch = Css("height", null);
        if (external && svg.Attr("width") is null && svg.Attr("height") is null && Svg.SvgRenderer.ParseViewBox(svg.Attr("viewBox")) is { } evb && cw == null && ch == null)
        {
            // an <img> of an svg with only a viewBox: its viewBox size (Chrome uses it as the natural size)
            cw = evb[2]; ch = evb[3];
        }
        var (wPx, hPx) = Svg.SvgRenderer.ResolveSize(svg, cw, ch, avail / px);
        if (st.Length("max-width", avail) is float mw && wPx * px > mw && wPx > 0) { hPx *= mw / px / wPx; wPx = mw / px; }
        if (wPx <= 0 || hPx <= 0) return null;
        var (font, _, _, fallbacks) = FontFor(st);
        var renderer = new Svg.SvgRenderer(svg, external ? null : _sheets,
            (fam, b, i) => _fonts.Find(Svg.Converter.SvgConverter.Generic(fam), b, i, out _, out _),
            fallbacks.Prepend(font).ToList(), url => Fetch(url))
        {
            InitialProperties = new Dictionary<string, string>
            {
                ["color"] = st.Get("color") ?? "black",
                ["font-family"] = st.Get("font-family") ?? "serif",
                ["font-size"] = (st.FontSize / px).ToString(CultureInfo.InvariantCulture) + "px",
                ["font-weight"] = st.Get("font-weight") ?? "normal",
                ["font-style"] = st.Get("font-style") ?? "normal",
            }
        };
        if (external && Svg.SvgRenderer.ParseViewBox(svg.Attr("viewBox")) == null && Svg.SvgRenderer.Intrinsic(svg) is { w: float iw, h: float ih })
            renderer.ViewBoxOverride = new[] { 0f, 0f, iw, ih };
        var form = new PdfFormXObject(new Rectangle(0, 0, wPx * px, hPx * px));
        form.Deferred = cv => renderer.Draw(cv, wPx, hPx);
        var img = new Image(form);
        img.ScaleAbsolute(wPx * px, hPx * px);
        float opacity = float.TryParse(st.Get("opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var o) ? o : 1;
        if (opacity < 1) img.SetOpacity(opacity);
        return img;
    }

    // ===================================================================== hr

    private IBlockElement Hr(ComputedStyle st, float avail)
    {
        if (_props.PdfHtml)
        {
            // pdfHTML: an empty block with the hr's borders (default.css: 1px inset, gray without a border colour)
            var d = new Div();
            ApplyBox(d, st, avail, hr: true);
            if (st.Get("margin-left") == "auto" && st.Get("margin-right") == "auto") d.SetHorizontalAlignment(HorizontalAlignment.CENTER);
            return d;
        }
        float width = st.Length("border-top-width") ?? 0.75f;
        if ((st.Get("border-top-style") ?? "solid") == "none") width = st.Length("height") ?? 0;
        var color = st.Color("border-top-color") ?? st.Color("background-color") ?? st.Color("color") ?? new DeviceRgb(0xA0, 0xA0, 0xA0);
        var line = new LineSeparator(new SolidLine(Math.Max(width, 0.01f)).SetColor(color));
        line.SetMargins(st.Length("margin-top") ?? 6, 0, st.Length("margin-bottom") ?? 6, 0);
        if (st.Length("width", avail) is float w)
        {
            line.SetWidth(st.Percent("width") is float pct ? UnitValue.CreatePercentValue(pct) : UnitValue.CreatePointValue(w));
            var ml = st.Get("margin-left");
            line.SetHorizontalAlignment(ml == "0" || ml == "0px" ? HorizontalAlignment.LEFT : HorizontalAlignment.CENTER);
        }
        return line;
    }

    // ===================================================================== lists

    private IBlockElement ListOf(HtmlNode n, ComputedStyle st, float avail)
    {
        var type = (st.Get("list-style-type") ?? (n.Tag == "ol" ? "decimal" : "disc")).ToLowerInvariant();
        var (font, _, _, _) = FontFor(st);
        List list = type switch
        {
            "decimal" => new List(ListNumberingType.DECIMAL),
            "decimal-leading-zero" => new List(ListNumberingType.DECIMAL_LEADING_ZERO),
            "lower-alpha" or "lower-latin" => new List(ListNumberingType.ENGLISH_LOWER),
            "upper-alpha" or "upper-latin" => new List(ListNumberingType.ENGLISH_UPPER),
            "lower-roman" => new List(ListNumberingType.ROMAN_LOWER),
            "upper-roman" => new List(ListNumberingType.ROMAN_UPPER),
            "lower-greek" => new List(ListNumberingType.GREEK_LOWER),
            "khmer" => new List(ListNumberingType.DECIMAL),
            _ => new List()
        };
        if (type == "circle") list.SetListSymbol(font.ContainsGlyph('◦') ? "◦" : "o");
        else if (type == "square") list.SetListSymbol(font.ContainsGlyph('▪') ? "▪" : "•");
        else if (type == "none") list.SetListSymbol("");
        else if (type == "disc") list.SetListSymbol("•");
        if (n.Attr("start") is { } start && int.TryParse(start, out var si)) list.SetItemStartIndex(si);
        ApplyTextProps(list, st);

        float padLeft = st.Length("padding-left", avail) ?? 30;
        float marginLeft = st.Length("margin-left", avail) ?? 0;
        float indent = type == "none" ? 0 : Math.Min(Math.Max(padLeft, 6), 18 + st.FontSize * 0.5f);
        list.SetSymbolIndent(indent);
        list.SetListSymbolAlignment(HorizontalAlignment.RIGHT);
        list.SymbolGapIsSpace = true;
        if (type is "disc" or "circle" or "square") list.MarkerShape = type;
        list.SetMargins(st.Length("margin-top", avail) ?? 0, st.Length("margin-right", avail) ?? 0, st.Length("margin-bottom", avail) ?? 0,
            Math.Max(0, marginLeft + padLeft - indent));
        if (st.Color("background-color") is { } bg) list.SetBackgroundColor(bg);
        float inner = Math.Max(10, avail - marginLeft - padLeft);
        foreach (var c in n.Children)
        {
            if (c.IsText) continue;
            var cs = Style(c);
            if (cs.Display == "none") continue;
            var item = new ListItem();
            bool isItem = c.Tag == "li" || cs.Display == "list-item";
            var blocks = isItem ? Blocks(c, cs, InnerWidth(cs, inner)) : Block(c, cs, inner) ?? new List<IBlockElement>();
            if (blocks.Count == 0) blocks.Add(new Paragraph(" ").SetMargin(0));
            if (blocks[0].GetOwnProperty(Property.MARGIN_TOP) is null) blocks[0].SetProperty(Property.MARGIN_TOP, 0f);
            foreach (var b in blocks) item.Add(b);
            if (isItem)
            {
                // the li box (margins, padding, borders, background); the marker stays outside it, like Chrome
                ApplyBox<Div>(item, cs, inner);
                if (c.Id.Length > 0) item.SetDestination(c.Id);
            }
            list.Add(item);
        }
        if (n.Id.Length > 0) list.SetDestination(n.Id);
        return list;
    }

    // ===================================================================== tables

    private sealed class CellInfo { public HtmlNode Node = null!; public int Row, Col, RowSpan, ColSpan; }

    private IBlockElement Table(HtmlNode n, ComputedStyle st, float avail)
    {
        // collect rows by section
        var sections = new List<(string kind, List<HtmlNode> rows)>();
        void CollectRows(HtmlNode parent, string kind)
        {
            var rows = new List<HtmlNode>();
            foreach (var c in parent.Children)
            {
                if (c.IsText || Style(c).Display == "none") continue;
                if (c.Tag == "tr" || Style(c).Display == "table-row") rows.Add(c);
                else if (c.Tag is "thead" or "tbody" or "tfoot") { if (rows.Count > 0) { sections.Add((kind, rows)); rows = new(); } CollectRows(c, c.Tag); }
            }
            if (rows.Count > 0) sections.Add((kind, rows));
        }
        CollectRows(n, "tbody");
        var header = sections.Where(s => s.kind == "thead").SelectMany(s => s.rows).ToList();
        var footer = sections.Where(s => s.kind == "tfoot").SelectMany(s => s.rows).ToList();
        var body = sections.Where(s => s.kind == "tbody").SelectMany(s => s.rows).ToList();
        // a table whose first rows contain only <th> (and no thead) repeats them like a header
        var firstCells = body.Count > 1 ? body[0].Children.Where(c => !c.IsText).ToList() : new List<HtmlNode>();
        if (header.Count == 0 && firstCells.Count > 0 && firstCells.All(c => c.Tag == "th") && firstCells.All(c => (c.Attr("rowspan") ?? "1") == "1"))
        { header.Add(body[0]); body.RemoveAt(0); }

        int numCols = 0;
        var layouts = new Dictionary<HtmlNode, List<CellInfo>>();
        foreach (var rows in new[] { header, body, footer })
        {
            var carry = new List<int>();
            for (int r = 0; r < rows.Count; r++)
            {
                var cells = new List<CellInfo>();
                int col = 0;
                foreach (var c in rows[r].Children.Where(c => !c.IsText && (c.Tag is "td" or "th" || Style(c).Display == "table-cell")))
                {
                    while (col < carry.Count && carry[col] > 0) col++;
                    int cs = NetCompat.Clamp(SpanAttr(c.Attr("colspan")) is int x ? x : 1, 1, 1000);
                    int rs = NetCompat.Clamp(SpanAttr(c.Attr("rowspan")) is int y ? (y == 0 ? rows.Count - r : y) : 1, 1, 1000);
                    cells.Add(new CellInfo { Node = c, Row = r, Col = col, RowSpan = rs, ColSpan = cs });
                    while (carry.Count < col + cs) carry.Add(0);
                    for (int k = col; k < col + cs; k++) carry[k] = Math.Max(carry[k], rs);
                    col += cs;
                }
                numCols = Math.Max(numCols, Math.Max(col, carry.Count));
                layouts[rows[r]] = cells;
                for (int k = 0; k < carry.Count; k++) if (carry[k] > 0) carry[k]--;
            }
        }
        numCols = Math.Max(1, numCols);

        // column widths as in Chrome: <col>/<colgroup> elements and every single-column cell with a specified width take
        // part; a percentage beats a fixed width and the largest value of each kind wins (whatever row it is in).
        // table-layout: fixed only looks at the <col> elements, else at the cells of the first row (CSS 2.1 17.5.2.1).
        float? tableW = st.Length("width", avail);
        if (st.Get("width") == "auto") tableW = null;
        bool fullWidth = st.Percent("width") is >= 99.5f;
        bool collapse = (st.Get("border-collapse") ?? "separate").Equals("collapse", StringComparison.OrdinalIgnoreCase);
        if (_props.PdfHtml && collapse && tableW != null)
        {
            // pdfHTML ignores the padding of a collapsed table for its position but still takes it off its width
            float pad = (st.Length("padding-left", avail) ?? 0) + (st.Length("padding-right", avail) ?? 0);
            if (pad > 0) { tableW = Math.Max(0, tableW.Value - pad); fullWidth = false; }
        }
        bool fixedLayout = (st.Get("table-layout") ?? "auto").Equals("fixed", StringComparison.OrdinalIgnoreCase) && tableW != null;
        var colW = new (float? pt, float? pct)[numCols];
        var colFrame = new float[numCols]; // padding + border of the cell whose width won (fixed layout adds it to percentages)
        var fromCol = new bool[numCols];
        void Hint(int col, ComputedStyle cs, float frame)
        {
            if (cs.Get("width") is null or "auto") return;
            if (cs.Percent("width") is float p)
            {
                if (p < 0 || colW[col].pct is float old && old >= p) return;
                colW[col] = (null, p); colFrame[col] = frame;
            }
            else if (cs.Length("width") is float w && w >= 0 && colW[col].pct == null && !(colW[col].pt is float oldPt && oldPt >= w + frame))
            { colW[col] = (w + frame, null); colFrame[col] = frame; }
        }
        // a cell's width is its content box: the column also holds its padding and its (half, when collapsed) borders
        float CellFrame(ComputedStyle cs) =>
            (cs.Length("padding-left") ?? 0) + (cs.Length("padding-right") ?? 0) +
            ((BorderOf(cs, "left")?.GetWidth() ?? 0) + (BorderOf(cs, "right")?.GetWidth() ?? 0)) * (collapse ? 0.5f : 1);
        HtmlNode? OwnerTable(HtmlNode x) { for (var p = x.Parent; p != null; p = p.Parent) if (p.Tag == "table") return p; return null; }
        int ci = 0;
        foreach (var cn in n.Descendants().Where(d => (d.Tag == "col" || d.Tag == "colgroup" && !d.Children.Any(c => c.Tag == "col")) && OwnerTable(d) == n))
        {
            int span = NetCompat.Clamp(SpanAttr(cn.Attr("span")) is int sp ? sp : 1, 1, 1000);
            for (int k = 0; k < span && ci < numCols; k++, ci++) { Hint(ci, Style(cn), 0); fromCol[ci] = colW[ci].pt != null || colW[ci].pct != null; }
        }
        var widthRows = fixedLayout ? header.Concat(body).Take(1) : header.Concat(body).Concat(footer);
        foreach (var row in widthRows)
            foreach (var cell in layouts[row].Where(c => c.ColSpan == 1 && c.Col < numCols && !(fixedLayout && fromCol[c.Col])))
            {
                var cs = Style(cell.Node);
                if (!_props.PdfHtml && IsAbsoluteCell(cs)) continue;   // out of flow (Chrome): no width hint
                Hint(cell.Col, cs, CellFrame(cs));
            }

        Table table;
        int unset = colW.Count(c => c.pt == null && c.pct == null);
        // fixed layout (Chrome): a percentage column is that share of the table plus the cell's padding and borders,
        // columns without a width share what is left; the widths are then scaled to fill the table
        var fixedWidths = new float[numCols];
        for (int i = 0; i < numCols; i++) fixedWidths[i] = colW[i].pct is float fp ? fp / 100f * (tableW ?? avail) + colFrame[i] : colW[i].pt ?? 0;
        float fixedRest = (tableW ?? avail) - fixedWidths.Sum();
        if (_props.PdfHtml)
        {
            // pdfHTML: iText's own column algorithm, fed with the cell and <col> widths (TableWidths)
            table = new Table(numCols) { ITextWidths = true, ITextFixedLayout = fixedLayout, KeepHeaderTogether = true, SplitRowspans = true };
            var cols = new UnitValue?[numCols];
            for (int i = 0; i < numCols; i++)
                if (fromCol[i]) cols[i] = colW[i].pct is float cp ? UnitValue.CreatePercentValue(cp) : colW[i].pt is float cpt ? UnitValue.CreatePointValue(cpt) : null;
            if (cols.Any(x => x != null)) table.ITextColumnWidths = cols;
            if (fullWidth) table.UseAllAvailableWidth();
            else if (tableW != null) table.SetWidth(UnitValue.CreatePointValue(tableW.Value));
        }
        else if (fixedLayout && unset < numCols && (unset == 0 || fixedRest >= unset))
        {
            for (int i = 0; i < numCols; i++) if (colW[i].pt == null && colW[i].pct == null) fixedWidths[i] = fixedRest / unset;
            table = new Table(UnitValue.CreatePointArray(fixedWidths));
            table.SetWidth(fullWidth ? UnitValue.CreatePercentValue(100) : UnitValue.CreatePointValue(tableW!.Value));
        }
        else
        {
            // automatic layout (CSS default): widths are hints, content min widths always win
            table = new Table(numCols);
            if (unset < numCols) table.ColumnHints = colW;
            if (fullWidth) table.UseAllAvailableWidth();
            else if (tableW != null) table.SetWidth(st.Percent("width") is float tp && !_props.PdfHtml ? UnitValue.CreatePercentValue(tp) : UnitValue.CreatePointValue(tableW.Value));
        }

        float cellAvail = (tableW ?? avail) / numCols;
        var edgeCells = new List<(Cell cell, bool top, bool bottom, bool left, bool right)>();
        int totalRows = header.Count + body.Count + footer.Count;
        void AddRows(List<HtmlNode> rows, Action<Cell> add, int baseRow)
        {
            var occupied = new HashSet<(int, int)>();
            for (int r = 0; r < rows.Count; r++)
            {
                var rowStyle = Style(rows[r]);
                foreach (var info in layouts[rows[r]])
                {
                    var cell = MakeCell(info, rowStyle, cellAvail * info.ColSpan);
                    add(cell);
                    int er = baseRow + r;
                    edgeCells.Add((cell, er == 0, er + info.RowSpan >= totalRows, info.Col == 0, info.Col + info.ColSpan >= numCols));
                    for (int rr = r; rr < r + info.RowSpan; rr++)
                        for (int cc = info.Col; cc < info.Col + info.ColSpan; cc++) occupied.Add((rr, cc));
                }
                // pad short rows so the next row starts in the right column
                for (int c = 0; c < numCols; c++)
                    if (!occupied.Contains((r, c)))
                    {
                        // a missing cell has no box (CSS tables, iText): it takes no width and draws nothing
                        var filler = new Cell().SetBorder(Border.NO_BORDER).SetPadding(0);
                        filler.Filler = true;
                        add(filler); occupied.Add((r, c));
                        edgeCells.Add((filler, baseRow + r == 0, baseRow + r + 1 >= totalRows, c == 0, c == numCols - 1));
                    }
            }
        }
        AddRows(header, c => table.AddHeaderCell(c), 0);
        AddRows(body, c => table.AddCell(c), header.Count);
        AddRows(footer, c => table.AddFooterCell(c), header.Count + body.Count);

        ApplyBox(table, st, avail, table: true);
        if (collapse)
        {
            // collapsing border model: tables have no padding; the table border merges into the outer cell borders
            table.SetPaddings(0, 0, 0, 0);
            Border? Wider(Border? a, Border? b) => a == null ? b : b == null ? a : b.GetWidth() > a.GetWidth() ? b : a;
            Border? bt = BorderOf(st, "top", _props.PdfHtml), bb = BorderOf(st, "bottom", _props.PdfHtml), bl = BorderOf(st, "left", _props.PdfHtml), br = BorderOf(st, "right", _props.PdfHtml);
            foreach (var (cell, top, bottom, left, right) in edgeCells)
            {
                Border? Own(Property prop) => cell.GetOwnProperty(prop) is Border b && b.GetWidth() > 0 ? b : null;
                if (top && bt != null) cell.SetBorderTop(Wider(Own(Property.BORDER_TOP), bt)!);
                if (bottom && bb != null) cell.SetBorderBottom(Wider(Own(Property.BORDER_BOTTOM), bb)!);
                if (left && bl != null) cell.SetBorderLeft(Wider(Own(Property.BORDER_LEFT), bl)!);
                if (right && br != null) cell.SetBorderRight(Wider(Own(Property.BORDER_RIGHT), br)!);
            }
            if (edgeCells.Count > 0) table.SetBorder(Border.NO_BORDER);
        }
        else
        {
            // separate border model (CSS default): cells keep their own borders and are border-spacing apart
            var parts = (st.Get("border-spacing") ?? "0").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            float Spacing(string v) => Math.Max(0, CssValues.Length(v, st.FontSize, st.RootFontSize, out _) ?? 0);
            float hsp = parts.Length > 0 ? Spacing(parts[0]) : 0, vsp = parts.Length > 1 ? Spacing(parts[1]) : hsp;
            table.SetBorderCollapse(BorderCollapsePropertyValue.SEPARATE).SetHorizontalBorderSpacing(hsp).SetVerticalBorderSpacing(vsp);
        }
        ApplyTextProps(table, st);
        if (st.Get("page-break-inside") == "avoid") table.SetKeepTogether(true);
        return table;
    }

    private Cell MakeCell(CellInfo info, ComputedStyle rowStyle, float avail)
    {
        var n = info.Node;
        var st = Style(n);
        var cell = new Cell(info.RowSpan, info.ColSpan);
        float inner = InnerWidth(st, avail);
        var blocks = Blocks(n, st, inner);
        foreach (var b in blocks) cell.Add(b);
        // pdfHTML keeps the margins of the first and last block inside a cell
        if (blocks.Count > 0 && !_props.PdfHtml)
        {
            if (blocks[0].GetOwnProperty(Property.MARGIN_TOP) is float) blocks[0].SetProperty(Property.MARGIN_TOP, 0f);
            if (blocks[^1].GetOwnProperty(Property.MARGIN_BOTTOM) is float) blocks[^1].SetProperty(Property.MARGIN_BOTTOM, 0f);
        }
        cell.SetPaddings(st.Length("padding-top", avail) ?? 0.75f, st.Length("padding-right", avail) ?? 0.75f, st.Length("padding-bottom", avail) ?? 0.75f, st.Length("padding-left", avail) ?? 0.75f);
        cell.SetBorderTop(BorderOf(st, "top", _props.PdfHtml) ?? Border.NO_BORDER);
        cell.SetBorderRight(BorderOf(st, "right", _props.PdfHtml) ?? Border.NO_BORDER);
        cell.SetBorderBottom(BorderOf(st, "bottom", _props.PdfHtml) ?? Border.NO_BORDER);
        cell.SetBorderLeft(BorderOf(st, "left", _props.PdfHtml) ?? Border.NO_BORDER);
        var bg = st.Color("background-color", out var ba) ?? (rowStyle.Specified.ContainsKey("background-color") ? rowStyle.Color("background-color", out ba) : null);
        if (bg != null && ba > 0) cell.SetBackgroundColor(bg, ba);
        if (BackgroundImageOf(st, avail) is { } cbi) cell.SetBackgroundImage(cbi);
        var va = (st.Get("vertical-align") ?? rowStyle.Get("vertical-align") ?? "middle").ToLowerInvariant();
        if (_props.PdfHtml) // VerticalAlignmentApplierUtil: only middle and bottom apply to cells, anything else (even "center") is top
            cell.SetVerticalAlignment(va == "middle" ? VerticalAlignment.MIDDLE : va == "bottom" ? VerticalAlignment.BOTTOM : VerticalAlignment.TOP);
        else cell.SetVerticalAlignment(va switch { "top" or "text-top" => VerticalAlignment.TOP, "bottom" or "text-bottom" => VerticalAlignment.BOTTOM, _ => VerticalAlignment.MIDDLE });
        if (_props.PdfHtml)
        {
            // pdfHTML: a cell's height is its content height (padding and borders come on top); a row's height is ignored
            if (st.Length("height") is float ch) cell.ContentMinHeight = ch;
        }
        else if ((st.Length("height") ?? rowStyle.Length("height")) is float h) cell.SetMinHeight(h);
        if (_props.PdfHtml && st.Get("width") is { } cw && cw != "auto")
        {
            if (st.Percent("width") is float wp) cell.CssWidth = UnitValue.CreatePercentValue(wp);
            else if (st.Length("width") is float wpt) cell.CssWidth = UnitValue.CreatePointValue(wpt);
        }
        ApplyTextProps(cell, st);
        // Chrome blockifies an absolutely positioned cell and takes it out of the table: its column slot stays but gets
        // no width from it (an otherwise empty column is an auto column and takes the spare width)
        if (!_props.PdfHtml && IsAbsoluteCell(st)) cell.NoWidth = true;
        return cell;
    }

    private static bool IsAbsoluteCell(ComputedStyle st) => st.Get("position") is "absolute" or "fixed";

    // ===================================================================== flex / grid (approximated with borderless tables)

    private List<HtmlNode> FlowItems(HtmlNode n) =>
        n.Children.Where(c => c.IsText ? !IsHtmlWhiteSpace(c.Text) : Style(c).Display != "none").ToList();


    /// <summary>CSS multi-column properties (columns, column-count, column-width, column-gap, column-rule), or null.</summary>
    private ColumnSettings? ColumnsOf(ComputedStyle st, float inner)
    {
        int? count = null; float? width = null;
        foreach (var t in CssValues.Tokens(st.Get("columns") ?? ""))
        {
            if (int.TryParse(t, out var k) && k > 0) count = k;
            else if (t != "auto" && CssValues.Length(t, st.FontSize, st.RootFontSize, out _) is float w && w > 0) width = w;
        }
        if (int.TryParse(st.Get("column-count")?.Trim(), out var cc) && cc > 0) count = cc;
        if (st.Get("column-width") is { } cwv && cwv.Trim() != "auto" && st.Length("column-width") is float cw && cw > 0) width = cw;
        if (count == null && width == null || count == 1 && width == null) return null;
        var gapV = st.Get("column-gap");
        float gap = gapV == null || gapV.Trim() == "normal" ? st.FontSize : st.Length("column-gap", inner) ?? st.FontSize;
        var cs = new ColumnSettings { Count = count, Width = width, Gap = gap, Balance = (st.Get("column-fill") ?? "balance").Trim() != "auto", KeepMargins = _props.PdfHtml };
        // column-rule: <width> <style> <color>
        var ruleTokens = CssValues.Tokens(st.Get("column-rule") ?? "");
        string style = st.Get("column-rule-style") ?? ruleTokens.FirstOrDefault(t => t is "solid" or "dashed" or "dotted" or "double" or "groove" or "ridge" or "inset" or "outset") ?? "none";
        if (style != "none")
        {
            var rs = new ComputedStyle(st);
            rs.FontSize = st.FontSize;
            rs.Specified["border-left-style"] = style;
            var widthTok = st.Get("column-rule-width") ?? ruleTokens.FirstOrDefault(t => CssValues.Length(t, st.FontSize, st.RootFontSize, out _) != null || t is "thin" or "medium" or "thick");
            rs.Specified["border-left-width"] = widthTok switch { "thin" => "1px", "thick" => "5px", null or "medium" => "3px", _ => widthTok };
            var colorTok = st.Get("column-rule-color") ?? ruleTokens.FirstOrDefault(t => CssValues.ParseColor(t, out _) != null);
            if (colorTok != null) rs.Specified["border-left-color"] = colorTok;
            cs.Rule = BorderOf(rs, "left");
        }
        return cs;
    }

    private static float ColumnWidth(ColumnSettings cs, float inner)
    {
        int n = cs.Count ?? 1;
        if (cs.Width is float w && w > 0)
        {
            int fit = Math.Max(1, (int)Math.Floor((inner + cs.Gap) / (w + cs.Gap) + 0.0001f));
            n = cs.Count is int k ? Math.Min(k, fit) : fit;
        }
        n = Math.Max(1, n);
        return Math.Max(1, (inner - cs.Gap * (n - 1)) / n);
    }

    /// <summary>A flex or grid item: its block box (text runs become an anonymous paragraph).</summary>
    private IBlockElement ItemBox(HtmlNode item, ComputedStyle parentSt, float avail)
    {
        if (item.IsText)
        {
            var ctx = NewInline(parentSt);
            AddText(ctx, item.Text, parentSt);
            return ctx.P;
        }
        var st = Style(item);
        // flex and grid items are blockified (an <img> or <span> becomes a block box)
        var blocks = Block(item, st, avail) ?? new List<IBlockElement>();
        if (blocks.Count == 1) return blocks[0];
        var d = new Div();
        foreach (var b in blocks) d.Add(b);
        return d;
    }

    private (float row, float col) Gaps(ComputedStyle st, float inner)
    {
        float? row = st.Length("row-gap", inner), col = st.Length("column-gap", inner);
        var g = st.Get("gap") ?? st.Get("grid-gap");
        if (g != null)
        {
            var t = CssValues.Tokens(g);
            float? L(string v) { var l = CssValues.Length(v, st.FontSize, st.RootFontSize, out var pct); return l ?? (pct != null ? pct.Value / 100f * inner : null); }
            if (t.Count > 0) { row ??= L(t[0]); col ??= L(t.Count > 1 ? t[1] : t[0]); }
        }
        return (row ?? 0, col ?? 0);
    }

    private static float Num(string? v, float def) =>
        float.TryParse(v?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : def;

    private List<IBlockElement> FlexOf(HtmlNode n, ComputedStyle st, float avail)
    {
        float inner = InnerWidth(st, avail);
        var f = new FlexContainer();
        var flow = CssValues.Tokens(st.Get("flex-flow") ?? "");
        var dir = (st.Get("flex-direction") ?? flow.FirstOrDefault(t => t.StartsWith("row") || t.StartsWith("column")) ?? "row").Trim().ToLowerInvariant();
        var wrap = (st.Get("flex-wrap") ?? flow.FirstOrDefault(t => t.Contains("wrap")) ?? "nowrap").Trim().ToLowerInvariant();
        f.Column = dir.StartsWith("column");
        f.Reverse = dir.EndsWith("-reverse");
        f.Wrap = wrap is "wrap" or "wrap-reverse";
        f.WrapReverse = wrap == "wrap-reverse";
        f.Justify = (st.Get("justify-content") ?? "flex-start").Trim().ToLowerInvariant().Replace("safe ", "").Replace("unsafe ", "");
        var place = CssValues.Tokens(st.Get("place-items") ?? "");
        f.AlignItems = (st.Get("align-items") ?? place.FirstOrDefault() ?? "stretch").Trim().ToLowerInvariant();
        (f.RowGap, f.ColumnGap) = Gaps(st, inner);
        foreach (var item in FlowItems(n))
        {
            var fi = new FlexItem { El = ItemBox(item, st, f.Column ? inner : inner) };
            if (!item.IsText)
            {
                var cs = Style(item);
                // flex: none | auto | <grow> [<shrink>] [<basis>]
                var flex = CssValues.Tokens((cs.Get("flex") ?? "").Trim().ToLowerInvariant());
                float grow = 0, shrink = 1;
                string? basis = null;
                if (flex.Count == 1 && flex[0] == "none") { shrink = 0; basis = "auto"; }
                else if (flex.Count == 1 && flex[0] == "auto") { grow = 1; basis = "auto"; }
                else if (flex.Count > 0 && flex[0] != "initial")
                {
                    var nums = flex.Where(t => float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)).ToList();
                    var len = flex.FirstOrDefault(t => !float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
                    grow = nums.Count > 0 ? Num(nums[0], 0) : 1;
                    shrink = nums.Count > 1 ? Num(nums[1], 1) : 1;
                    basis = len ?? "0%";
                }
                if (cs.Get("flex-grow") != null) grow = Num(cs.Get("flex-grow"), grow);
                if (cs.Get("flex-shrink") != null) shrink = Num(cs.Get("flex-shrink"), shrink);
                basis = cs.Get("flex-basis") ?? basis;
                fi.Grow = Math.Max(0, grow); fi.Shrink = Math.Max(0, shrink);
                if (basis != null && basis is not ("auto" or "content"))
                {
                    var l = CssValues.Length(basis, cs.FontSize, cs.RootFontSize, out var pct);
                    // like width: content box unless box-sizing: border-box
                    float pad = (cs.Get("box-sizing") ?? "").Trim() == "border-box" ? 0
                        : (cs.Length("padding-left", inner) ?? 0) + (cs.Length("padding-right", inner) ?? 0) + (BorderOf(cs, "left")?.GetWidth() ?? 0) + (BorderOf(cs, "right")?.GetWidth() ?? 0);
                    if (f.Column) pad = 0;
                    if (pct != null) { fi.Basis = UnitValue.CreatePercentValue(pct.Value); fi.BasisExtra = pad; }
                    else if (l != null) fi.Basis = UnitValue.CreatePointValue(l.Value + pad);
                }
                fi.Order = (int)Num(cs.Get("order"), 0);
                fi.AlignSelf = cs.Get("align-self") is { } asf && asf.Trim() != "auto" ? asf.Trim().ToLowerInvariant() : null;
                fi.AutoStart = cs.Get(f.Column ? "margin-top" : "margin-left") == "auto";
                fi.AutoEnd = cs.Get(f.Column ? "margin-bottom" : "margin-right") == "auto";
                // auto margins are resolved by the flex layout, not as block centring
                if (fi.AutoStart || fi.AutoEnd) fi.El.DeleteOwnProperty(Property.HORIZONTAL_ALIGNMENT);
                if (f.Column && fi.Basis != null && fi.El.GetOwnProperty(Property.MIN_HEIGHT) == null) fi.El.SetProperty(Property.MIN_HEIGHT, fi.Basis.IsPointValue() ? fi.Basis.GetValue() : 0f);
            }
            else fi.Grow = 0;
            f.Add(fi);
        }
        ApplyBox(f, st, avail);
        return new List<IBlockElement> { f };
    }

    /// <summary>Parses a track list: lengths, %, fr, auto, min/max-content, minmax(), fit-content(), repeat().</summary>
    private List<GridTrack> Tracks(string? v, ComputedStyle st, out GridTrack? autoRepeat, out int autoAt)
    {
        autoRepeat = null; autoAt = 0;
        var list = new List<GridTrack>();
        if (string.IsNullOrWhiteSpace(v) || v!.Trim() == "none") return list;
        v = Regex.Replace(v, @"\[[^\]]*\]", " ");   // line names
        foreach (var tok in CssValues.Tokens(v))
        {
            var t = tok.Trim().ToLowerInvariant();
            var rep = Regex.Match(t, @"^repeat\(\s*([^,]+)\s*,(.*)\)$");
            if (rep.Success)
            {
                var inner = Tracks(rep.Groups[2].Value, st, out _, out _);
                var count = rep.Groups[1].Value.Trim();
                if (count is "auto-fill" or "auto-fit") { if (inner.Count > 0) { autoRepeat = inner[0]; autoAt = list.Count; } continue; }
                int k = (int)Num(count, 1);
                for (int i = 0; i < Math.Min(k, 1000); i++) list.AddRange(inner);
                continue;
            }
            list.Add(Track(t, st));
        }
        return list;
    }

    private GridTrack Track(string t, ComputedStyle st)
    {
        var mm = Regex.Match(t, @"^minmax\((.*),(.*)\)$");
        if (mm.Success) return new GridTrack { Min = Track(mm.Groups[1].Value.Trim(), st), Max = Track(mm.Groups[2].Value.Trim(), st) };
        var fc = Regex.Match(t, @"^fit-content\((.*)\)$");
        if (fc.Success) return new GridTrack { Keyword = "auto", FitContent = CssValues.Length(fc.Groups[1].Value, st.FontSize, st.RootFontSize, out _) };
        if (t.EndsWith("fr")) return new GridTrack { Fr = Num(t.Substring(0, t.Length - 2), 1) };
        if (t is "auto" or "min-content" or "max-content") return new GridTrack { Keyword = t };
        var l = CssValues.Length(t, st.FontSize, st.RootFontSize, out var pct);
        if (pct != null) return new GridTrack { Percent = pct };
        return l != null ? new GridTrack { Length = l } : new GridTrack { Keyword = "auto" };
    }

    /// <summary>grid-column / grid-row: start [/ end] with line numbers or "span N".</summary>
    private static (int? start, int? end, int span) GridLines(string? v, string? startV, string? endV)
    {
        string? s0 = startV, e0 = endV;
        if (v != null)
        {
            var parts = v.Split('/');
            s0 = parts[0].Trim();
            e0 = parts.Length > 1 ? parts[1].Trim() : null;
        }
        int span = 1;
        int? Line(string? p)
        {
            if (p == null || p == "auto") return null;
            var m = Regex.Match(p, @"^span\s+(\d+)$");
            if (m.Success) { span = Math.Max(1, int.Parse(m.Groups[1].Value)); return null; }
            return int.TryParse(p, out var k) && k != 0 ? k : null;
        }
        var a = Line(s0);
        var b = Line(e0);
        return (a, b, span);
    }

    private List<IBlockElement> GridOf(HtmlNode n, ComputedStyle st, float avail)
    {
        float inner = InnerWidth(st, avail);
        var g = new GridContainer();
        g.Columns.AddRange(Tracks(st.Get("grid-template-columns"), st, out var rep, out var at));
        g.AutoRepeat = rep; g.AutoRepeatAt = at;
        g.Rows.AddRange(Tracks(st.Get("grid-template-rows"), st, out _, out _));
        if (st.Get("grid-auto-rows") is { } ar && Tracks(ar, st, out _, out _) is { Count: > 0 } art) g.AutoRowTrack = art[0];
        if (st.Get("grid-template-areas") is { } areas && areas.Trim() != "none")
        {
            g.Areas = Regex.Matches(areas, "\"([^\"]*)\"|'([^']*)'").Cast<Match>()
                .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)).ToList();
            if (g.Columns.Count == 0 && g.AutoRepeat == null && g.Areas.Count > 0)
                for (int i = 0; i < g.Areas.Max(r => r.Length); i++) g.Columns.Add(new GridTrack { Fr = 1 });
        }
        (g.RowGap, g.ColumnGap) = Gaps(st, inner);
        var place = CssValues.Tokens(st.Get("place-items") ?? "");
        g.AlignItems = (st.Get("align-items") ?? place.FirstOrDefault() ?? "stretch").Trim().ToLowerInvariant();
        g.JustifyItems = (st.Get("justify-items") ?? (place.Count > 1 ? place[1] : place.FirstOrDefault()) ?? "stretch").Trim().ToLowerInvariant();
        foreach (var item in FlowItems(n))
        {
            var gi = new GridItem { El = ItemBox(item, st, inner) };
            if (!item.IsText)
            {
                var cs = Style(item);
                var area = cs.Get("grid-area")?.Trim();
                if (area != null && area.Contains('/'))
                {
                    var p = area.Split('/').Select(x => x.Trim()).ToArray();
                    (gi.RowStart, gi.RowEnd, gi.RowSpan) = GridLines(null, p[0], p.Length > 2 ? p[2] : null);
                    (gi.ColStart, gi.ColEnd, gi.ColSpan) = GridLines(null, p.Length > 1 ? p[1] : null, p.Length > 3 ? p[3] : null);
                }
                else if (area != null && area != "auto") gi.Area = area;
                if (cs.Get("grid-column") != null || cs.Get("grid-column-start") != null || cs.Get("grid-column-end") != null)
                    (gi.ColStart, gi.ColEnd, gi.ColSpan) = GridLines(cs.Get("grid-column"), cs.Get("grid-column-start"), cs.Get("grid-column-end"));
                if (cs.Get("grid-row") != null || cs.Get("grid-row-start") != null || cs.Get("grid-row-end") != null)
                    (gi.RowStart, gi.RowEnd, gi.RowSpan) = GridLines(cs.Get("grid-row"), cs.Get("grid-row-start"), cs.Get("grid-row-end"));
                var ps = CssValues.Tokens(cs.Get("place-self") ?? "");
                gi.AlignSelf = (cs.Get("align-self") ?? ps.FirstOrDefault())?.Trim().ToLowerInvariant() is { } a1 && a1 != "auto" ? a1 : null;
                gi.JustifySelf = (cs.Get("justify-self") ?? (ps.Count > 1 ? ps[1] : ps.FirstOrDefault()))?.Trim().ToLowerInvariant() is { } j1 && j1 != "auto" ? j1 : null;
            }
            g.Add(gi);
        }
        ApplyBox(g, st, avail);
        return new List<IBlockElement> { g };
    }

    // ===================================================================== box model

    private static bool HasBorder(ComputedStyle st) =>
        new[] { "top", "right", "bottom", "left" }.Any(s => (st.Get($"border-{s}-style") ?? "none") is not ("none" or "hidden"));

    private static float InnerWidth(ComputedStyle st, float avail)
    {
        float w = st.Length("width", avail) is float ww && st.Get("width") != "auto" ? ww : avail - (st.Length("margin-left", avail) ?? 0) - (st.Length("margin-right", avail) ?? 0);
        w -= (st.Length("padding-left", avail) ?? 0) + (st.Length("padding-right", avail) ?? 0);
        w -= (BorderOf(st, "left")?.GetWidth() ?? 0) + (BorderOf(st, "right")?.GetWidth() ?? 0);
        return Math.Max(10, Math.Min(w, avail));
    }

    /// <param name="pdfHtml">
    /// pdfHTML: inset/outset/groove/ridge are iText's two-tone 3D borders; a border without a colour takes the element's
    /// colour, and without one (always for hr) iText's default: black, gray (212, 208, 200) for 3D borders.
    /// </param>
    internal static Border? BorderOf(ComputedStyle st, string side, bool pdfHtml = false, bool hr = false)
    {
        var style = (st.Get($"border-{side}-style") ?? "none").ToLowerInvariant();
        if (style is "none" or "hidden") return null;
        float width = CssValues.Length(st.Get($"border-{side}-width") ?? "medium", st.FontSize, st.RootFontSize, out _) ?? 2.25f;
        if (width <= 0) return null;
        if (pdfHtml && style is "inset" or "outset" or "groove" or "ridge")
        {
            var c3 = st.Color($"border-{side}-color", out var a3) ?? (hr ? null : st.Color("color", out a3));
            if (c3 == null) a3 = 1;
            return style switch
            {
                "inset" => new InsetBorder(c3, width, a3),
                "outset" => new OutsetBorder(c3, width, a3),
                "groove" => new GrooveBorder(c3, width, a3),
                _ => new RidgeBorder(c3, width, a3)
            };
        }
        var color = st.Color($"border-{side}-color", out var alpha) ?? (hr && pdfHtml ? null : st.Color("color")) ?? ColorConstants.BLACK;
        if (style is "inset" or "groove" && (side is "top" or "left") || style is "outset" or "ridge" && (side is "bottom" or "right"))
        {
            var (r, g, b) = color.ToRgb();
            color = new DeviceRgb(r * 0.6f, g * 0.6f, b * 0.6f);
        }
        return style switch
        {
            "dashed" => new DashedBorder(color, width, alpha),
            "dotted" => width >= 2 ? new RoundDotsBorder(color, width, alpha) : new DottedBorder(color, width, alpha),
            "double" => new DoubleBorder(color, width, alpha),
            _ => new SolidBorder(color, width, alpha)
        };
    }

    private void ApplyBox<T>(T el, ComputedStyle st, float avail, bool image = false, bool table = false, bool isBody = false, bool hr = false) where T : ElementPropertyContainer<T>
    {
        float M(string side) => st.Get($"margin-{side}") == "auto" ? 0 : st.Length($"margin-{side}", avail) ?? 0;
        float P(string side) => st.Length($"padding-{side}", avail) ?? 0;
        el.SetMargins(M("top"), M("right"), M("bottom"), M("left"));
        if (!image) el.SetPaddings(P("top"), P("right"), P("bottom"), P("left"));
        foreach (var side in new[] { "top", "right", "bottom", "left" })
        {
            var b = BorderOf(st, side, _props.PdfHtml, hr);
            if (b == null) continue;
            switch (side)
            {
                case "top": el.SetBorderTop(b); break;
                case "right": el.SetBorderRight(b); break;
                case "bottom": el.SetBorderBottom(b); break;
                default: el.SetBorderLeft(b); break;
            }
        }
        if (st.Color("background-color", out var alpha) is { } bg && alpha > 0) el.SetBackgroundColor(bg, alpha);
        if (!image && BackgroundImageOf(st, avail) is { } bimg) el.SetBackgroundImage(bimg);
        if (st.Length("border-radius", avail) is float radius && radius > 0) el.SetBorderRadius(radius);

        bool autoLeft = st.Get("margin-left") == "auto", autoRight = st.Get("margin-right") == "auto";
        if (!image && !table && st.Get("width") is { } wv && wv != "auto")
        {
            if (st.Percent("width") is float pct) el.SetWidth(UnitValue.CreatePercentValue(pct));
            else if (st.Length("width", avail) is float w)
            {
                if ((st.Get("box-sizing") ?? "content-box") != "border-box")
                    w += P("left") + P("right") + (BorderOf(st, "left")?.GetWidth() ?? 0) + (BorderOf(st, "right")?.GetWidth() ?? 0);
                // a length is used as given, wider than the container too (CSS 2.1 10.3.3: the box overflows)
                el.SetWidth(w);
            }
        }
        else if (!image && !table && st.Length("max-width", avail) is float mw && mw < avail)
            el.SetWidth(st.Percent("max-width") is float mp ? UnitValue.CreatePercentValue(mp) : UnitValue.CreatePointValue(mw));
        if (autoLeft && autoRight) el.SetHorizontalAlignment(HorizontalAlignment.CENTER);
        else if (autoLeft) el.SetHorizontalAlignment(HorizontalAlignment.RIGHT);
        var fl = st.Get("float")?.Trim().ToLowerInvariant();
        if (fl is "left" or "right" && st.Get("position") is not ("absolute" or "fixed"))
            el.SetProperty(Property.FLOAT, fl == "left" ? FloatPropertyValue.LEFT : FloatPropertyValue.RIGHT);
        var clr = st.Get("clear")?.Trim().ToLowerInvariant();
        if (clr is "left" or "right" or "both")
            el.SetProperty(Property.CLEAR, clr == "left" ? ClearPropertyValue.LEFT : clr == "right" ? ClearPropertyValue.RIGHT : ClearPropertyValue.BOTH);

        if (!image && !table)
        {
            // CSS box-sizing: content-box (default) heights exclude padding and borders; the layout's minimum height is the border box
            float pad = P("top") + P("bottom");
            if ((st.Get("box-sizing") ?? "").Trim().ToLowerInvariant() == "border-box") pad = 0;
            else pad += (BorderOf(st, "top")?.GetWidth() ?? 0) + (BorderOf(st, "bottom")?.GetWidth() ?? 0);
            if (st.Length("min-height") is float mh) el.SetMinHeight(mh + pad);
            if (st.Get("height") is { } hv && hv != "auto" && st.Length("height") is float h) el.SetMinHeight(h + pad);
        }
        if (st.Get("page-break-inside") == "avoid") el.SetKeepTogether(true);
        if (st.Get("page-break-after") == "avoid") el.SetKeepWithNext(true);
        ApplyEffects(el, st, avail, image, table);
        // ids become named destinations (targets for <a href="#id">)
        var id = _currentId(st);
        if (id != null) el.SetDestination(id);
    }

    /// <summary>CSS transform, position: relative offsets, overflow clipping, max-height, box-shadow and opacity of a block.</summary>
    private void ApplyEffects<T>(T el, ComputedStyle st, float avail, bool image, bool table) where T : ElementPropertyContainer<T>
    {
        if (!image && float.TryParse(st.Get("opacity"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var op) && op < 1)
            el.SetOpacity(Math.Max(0, op));
        if (st.Get("position") == "relative")
        {
            float? L = OffsetOf(st, "left", avail), R = OffsetOf(st, "right", avail), Tp = OffsetOf(st, "top", null), B = OffsetOf(st, "bottom", null);
            if (L != null || R != null || Tp != null || B != null)
            {
                el.SetProperty(Property.POSITION, LayoutPosition.RELATIVE);
                if (L != null) el.SetProperty(Property.LEFT, L.Value); else if (R != null) el.SetProperty(Property.RIGHT, R.Value);
                if (Tp != null) el.SetProperty(Property.TOP, Tp.Value); else if (B != null) el.SetProperty(Property.BOTTOM, B.Value);
            }
        }
        // pdfHTML 5 has no transform-origin (always the centre of the box)
        if (TransformOf(st, origin: !_props.PdfHtml) is { } tr) el.SetTransform(tr);
        if (el is Div pdiv && st.Get("position") is "relative" or "absolute" or "sticky" or "fixed") pdiv.ContainingBlock = true;
        if (el is Div fdiv && st.Display is "flow-root" or "inline-block" or "table-cell") fdiv.FlowRoot = true;
        string ov(string axis) => (st.Get("overflow-" + axis) ?? st.Get("overflow") ?? "visible").Trim().ToLowerInvariant().Split(' ')[0];
        bool clip = !image && (ov("x") is "hidden" or "clip" or "scroll" or "auto" || ov("y") is "hidden" or "clip" or "scroll" or "auto");
        if (clip) el.SetOverflow(OverflowPropertyValue.HIDDEN);
        if (!image && !table)
        {
            float pad = (st.Length("padding-top", avail) ?? 0) + (st.Length("padding-bottom", avail) ?? 0);
            if ((st.Get("box-sizing") ?? "").Trim().ToLowerInvariant() == "border-box") pad = 0;
            else pad += (BorderOf(st, "top")?.GetWidth() ?? 0) + (BorderOf(st, "bottom")?.GetWidth() ?? 0);
            float? max = st.Length("max-height");
            // a fixed height is also the most the box grows: content that does not fit overflows (or is clipped)
            if (st.Get("height") is { } hv && hv != "auto" && st.Length("height") is float h) max = max == null ? h : Math.Min(max.Value, h);
            if (max != null) el.SetMaxHeight(max.Value + pad);
        }
        if (BoxShadowsOf(st) is { } shadows) el.SetBoxShadow(shadows);
    }

    /// <param name="width">for left/right: the width calc() mixing percentages and lengths resolves against (the
    /// parent's content width, which is the containing block of the usual absolute box inside a relative parent)</param>
    private static UnitValue? OffsetValue(ComputedStyle st, string side, float? width = null)
    {
        var v = st.Get(side);
        if (v == null || v.Trim() == "auto") return null;
        if (st.Percent(side) is float pct) return UnitValue.CreatePercentValue(pct);
        if (width != null && v.Contains("(") && st.Length(side, width) is float mixed) return UnitValue.CreatePointValue(mixed);
        return st.Length(side) is float l ? UnitValue.CreatePointValue(l) : null;
    }

    private bool HasPositionedAncestor(HtmlNode n)
    {
        for (var p = n.Parent; p != null && p.Tag is not ("body" or "html"); p = p.Parent)
            if (!p.IsText && Style(p).Get("position") is "relative" or "absolute" or "fixed" or "sticky") return true;
        return false;
    }

    /// <summary>Absolutely positioned boxes without a positioned ancestor (first page) and fixed boxes (every page).</summary>
    private readonly List<(Div box, AbsPosition pos, bool everyPage)> _pageBoxes = new();

    /// <summary>Draws the page-level positioned boxes relative to the page area (x, y = bottom left, w, h).</summary>
    public void InstallPositioned(PdfDocument pdf, float left, float bottom, float right, float top, float[]? firstPage = null)
    {
        if (_pageBoxes.Count == 0) return;
        var boxes = _pageBoxes.ToList();
        pdf.AddEventHandler(PdfDocumentEvent.END_PAGE, e =>
        {
            var page = e.GetPage();
            int n = e.GetDocument().GetPageNumber(page);
            var size = page.GetPageSize();
            var area = n == 1 && firstPage is { } f   // page 1's area (@page :first): top, right, bottom, left
                ? new Rectangle(f[3], f[2], size.GetWidth() - f[3] - f[1], size.GetHeight() - f[0] - f[2])
                : new Rectangle(left, bottom, size.GetWidth() - left - right, size.GetHeight() - top - bottom);
            var cb = new Div();
            cb.ContainingBlock = true;
            cb.SetMargin(0).SetPadding(0).SetMinHeight(area.GetHeight());
            foreach (var (box, pos, every) in boxes)
            {
                if (!every && n != 1) continue;
                box.Abs = pos;
                cb.Add(box);
            }
            if (cb.IsEmpty()) return;
            using var canvas = new Canvas(page, area);
            canvas.Add(cb);
        });
    }

    private static float? OffsetOf(ComputedStyle st, string side, float? pctBase)
    {
        var v = st.Get(side);
        if (v == null || v.Trim() == "auto") return null;
        return st.Length(side, pctBase);
    }

    /// <summary>Parses CSS transform functions (2D) and transform-origin.</summary>
    private static Transform? TransformOf(ComputedStyle st, bool origin)
    {
        var v = st.Get("transform")?.Trim();
        if (string.IsNullOrEmpty(v) || v == "none") return null;
        var tr = new Transform();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(v!, @"([a-zA-Z0-9]+)\(([^()]*)\)"))
        {
            string fn = m.Groups[1].Value.ToLowerInvariant();
            var args = m.Groups[2].Value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(a => a.Trim()).ToList();
            float Num(int i, float def) => i < args.Count && float.TryParse(args[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : def;
            UnitValue Len(int i)
            {
                if (i >= args.Count) return UnitValue.CreatePointValue(0);
                var l = CssValues.Length(args[i], st.FontSize, st.RootFontSize, out var pct);
                return pct != null ? UnitValue.CreatePercentValue(pct.Value) : UnitValue.CreatePointValue(l ?? 0);
            }
            float Ang(int i)
            {
                if (i >= args.Count) return 0;
                var a = args[i].ToLowerInvariant();
                double n(string suffix) => double.TryParse(a.Substring(0, a.Length - suffix.Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
                if (a.EndsWith("deg")) return (float)(n("deg") * Math.PI / 180);
                if (a.EndsWith("grad")) return (float)(n("grad") * Math.PI / 200);
                if (a.EndsWith("rad")) return (float)n("rad");
                if (a.EndsWith("turn")) return (float)(n("turn") * 2 * Math.PI);
                return (float)(n("") * Math.PI / 180);
            }
            var zero = UnitValue.CreatePointValue(0);
            Transform.SingleTransform? t = fn switch
            {
                "matrix" when args.Count >= 6 => new(Num(0, 1), Num(1, 0), Num(2, 0), Num(3, 1), UnitValue.CreatePointValue(Num(4, 0) * 0.75f), UnitValue.CreatePointValue(Num(5, 0) * 0.75f)),
                "translate" => new(1, 0, 0, 1, Len(0), args.Count > 1 ? Len(1) : zero),
                "translatex" => new(1, 0, 0, 1, Len(0), zero),
                "translatey" => new(1, 0, 0, 1, zero, Len(0)),
                "scale" => new(Num(0, 1), 0, 0, args.Count > 1 ? Num(1, 1) : Num(0, 1), zero, zero),
                "scalex" => new(Num(0, 1), 0, 0, 1, zero, zero),
                "scaley" => new(1, 0, 0, Num(0, 1), zero, zero),
                "rotate" or "rotatez" => new((float)Math.Cos(Ang(0)), (float)Math.Sin(Ang(0)), -(float)Math.Sin(Ang(0)), (float)Math.Cos(Ang(0)), zero, zero),
                "skew" => new(1, (float)Math.Tan(Ang(1)), (float)Math.Tan(Ang(0)), 1, zero, zero),
                "skewx" => new(1, 0, (float)Math.Tan(Ang(0)), 1, zero, zero),
                "skewy" => new(1, (float)Math.Tan(Ang(0)), 0, 1, zero, zero),
                _ => null
            };
            if (t != null) tr.AddSingleTransform(t);
        }
        if (tr.Items.Count == 0) return null;
        if (origin && st.Get("transform-origin") is { } originValue)
        {
            var parts = CssValues.Tokens(originValue);
            UnitValue? ox = null, oy = null;
            foreach (var p in parts.Take(2))
            {
                switch (p.ToLowerInvariant())
                {
                    case "left": ox = UnitValue.CreatePercentValue(0); break;
                    case "right": ox = UnitValue.CreatePercentValue(100); break;
                    case "top": oy = UnitValue.CreatePercentValue(0); break;
                    case "bottom": oy = UnitValue.CreatePercentValue(100); break;
                    case "center": if (ox == null) ox = UnitValue.CreatePercentValue(50); else oy = UnitValue.CreatePercentValue(50); break;
                    default:
                    {
                        var l = CssValues.Length(p, st.FontSize, st.RootFontSize, out var pct);
                        var u = pct != null ? UnitValue.CreatePercentValue(pct.Value) : UnitValue.CreatePointValue(l ?? 0);
                        if (ox == null) ox = u; else oy = u;
                        break;
                    }
                }
            }
            tr.SetOrigin(ox ?? UnitValue.CreatePercentValue(50), oy ?? UnitValue.CreatePercentValue(50));
        }
        return tr;
    }

    /// <summary>Parses CSS box-shadow: [inset] x y [blur [spread]] [color], comma separated.</summary>
    private static BoxShadow[]? BoxShadowsOf(ComputedStyle st)
    {
        var v = st.Get("box-shadow")?.Trim();
        if (string.IsNullOrEmpty(v) || v == "none") return null;
        var list = new List<BoxShadow>();
        foreach (var part in CssParser.SplitTopLevel(v!, ','))
        {
            bool inset = false;
            var lens = new List<float>();
            Color color = ColorConstants.BLACK; float alpha = 1;
            bool ok = true;
            foreach (var tok in CssValues.Tokens(part))
            {
                if (tok.Equals("inset", StringComparison.OrdinalIgnoreCase)) { inset = true; continue; }
                var l = CssValues.Length(tok, st.FontSize, st.RootFontSize, out var pct);
                if (l != null && pct == null) { lens.Add(l.Value); continue; }
                if (CssValues.ParseColor(tok, out var a) is { } c) { color = c; alpha = a; continue; }
                ok = false;
            }
            // CSS needs at least the two offsets ("box-shadow: 0" is invalid and ignored)
            if (!ok || lens.Count < 2 || lens.Count > 4) return null;
            list.Add(new BoxShadow(color, lens[0], lens[1], lens.Count > 2 ? lens[2] : 0, lens.Count > 3 ? lens[3] : 0, inset, alpha));
        }
        return list.Count == 0 ? null : list.ToArray();
    }

    private string? _currentId(ComputedStyle st) => _nodeOf.TryGetValue(st, out var n) && n.Id.Length > 0 ? n.Id : null;

    /// <summary>
    /// A block without content, height, padding or border (an empty <c>&lt;p&gt;&lt;/p&gt;</c>): its top and bottom margins
    /// collapse with each other and with the next sibling's top margin (CSS 2.1 8.3.1; Chrome and pdfHTML).
    /// </summary>
    private static bool CollapsesThrough(IBlockElement b)
    {
        if (b is not (Paragraph or Div) || b is Div { Abs: not null } or Div { OutOfFlow: true } || IsFloat(b)) return false;
        if (b is Paragraph p ? p.GetChildren().Count > 0 : ((Div)b).GetChildren().Any(k => k is not IBlockElement kb || !CollapsesThrough(kb))) return false;
        foreach (var prop in new[] { Property.PADDING_TOP, Property.PADDING_BOTTOM, Property.HEIGHT, Property.MIN_HEIGHT })
            if (b.GetOwnProperty(prop) is float f && f > 0 || b.GetOwnProperty(prop) is UnitValue u && u.GetValue() > 0) return false;
        foreach (var prop in new[] { Property.BORDER_TOP, Property.BORDER_BOTTOM })
            if (b.GetOwnProperty(prop) is Border br && br.GetWidth() > 0) return false;
        return true;
    }

    /// <summary>CSS collapsing of vertical margins between adjacent siblings.</summary>
    private static void CollapseSiblingMargins(List<IBlockElement> blocks)
    {
        foreach (var b in blocks) OwnMargins.Remember(b);
        for (int i = 0; i < blocks.Count; i++)
        {
            if (!CollapsesThrough(blocks[i])) continue;
            float m = Math.Max(blocks[i].GetOwnProperty(Property.MARGIN_TOP) as float? ?? 0, blocks[i].GetOwnProperty(Property.MARGIN_BOTTOM) as float? ?? 0);
            if (m <= 0) continue;
            int k = i + 1;
            while (k < blocks.Count && IsFloat(blocks[k])) k++;
            blocks[i].SetProperty(Property.MARGIN_BOTTOM, 0f);
            if (k < blocks.Count && blocks[k] is not AreaBreak)
            {
                blocks[i].SetProperty(Property.MARGIN_TOP, 0f);
                blocks[k].SetProperty(Property.MARGIN_TOP, Math.Max(blocks[k].GetOwnProperty(Property.MARGIN_TOP) as float? ?? 0, m));
            }
            else blocks[i].SetProperty(Property.MARGIN_TOP, m);
        }
        for (int i = 1; i < blocks.Count; i++)
        {
            // floats do not take part: an in-flow block collapses with the previous in-flow block
            // an empty block that passed its margins on is skipped too
            int j = i - 1;
            while (j > 0 && (IsFloat(blocks[j]) || CollapsesThrough(blocks[j]) && blocks[j].GetOwnProperty(Property.MARGIN_TOP) is 0f or null
                && blocks[j].GetOwnProperty(Property.MARGIN_BOTTOM) is 0f or null)) j--;
            if (blocks[i] is AreaBreak || blocks[j] is AreaBreak || IsFloat(blocks[i]) || IsFloat(blocks[j])) continue;
            if (blocks[j].GetOwnProperty(Property.MARGIN_BOTTOM) is float prevB && blocks[i].GetOwnProperty(Property.MARGIN_TOP) is float curT
                && prevB > 0 && curT > 0)
                blocks[i].SetProperty(Property.MARGIN_TOP, Math.Max(0, Math.Max(prevB, curT) - prevB));
        }
    }

    private static bool IsFloat(IBlockElement b) => b.GetOwnProperty(Property.FLOAT) is FloatPropertyValue.LEFT or FloatPropertyValue.RIGHT;

    /// <summary>First/last child margins collapse through a parent without padding or border.</summary>
    private void CollapseIntoParent(IBlockElement parent, List<IBlockElement> kids, ComputedStyle st)
    {
        if (kids.Count == 0 || IsFloat(kids[0]) || IsFloat(kids[^1])) return;
        OwnMargins.Remember(parent);
        foreach (var k in kids) OwnMargins.Remember(k);
        // a box that establishes a block formatting context keeps its children's margins (CSS 2.1 8.3.1)
        if (!_props.PdfHtml && (st.Get("position") is "absolute" or "fixed"
            || (st.Get("overflow") ?? "visible") is not "visible" || st.Display is "flow-root" or "inline-block")) return;
        if ((st.Length("padding-top") ?? 0) == 0 && BorderOf(st, "top") == null && kids[0].GetOwnProperty(Property.MARGIN_TOP) is float ct && ct > 0)
        {
            float pt = parent.GetOwnProperty(Property.MARGIN_TOP) as float? ?? 0;
            parent.SetProperty(Property.MARGIN_TOP, Math.Max(pt, ct));
            kids[0].SetProperty(Property.MARGIN_TOP, 0f);
        }
        if ((st.Length("padding-bottom") ?? 0) == 0 && BorderOf(st, "bottom") == null && kids[^1].GetOwnProperty(Property.MARGIN_BOTTOM) is float cb && cb > 0)
        {
            float pb = parent.GetOwnProperty(Property.MARGIN_BOTTOM) as float? ?? 0;
            parent.SetProperty(Property.MARGIN_BOTTOM, Math.Max(pb, cb));
            kids[^1].SetProperty(Property.MARGIN_BOTTOM, 0f);
        }
    }
}
